using System.Collections.Concurrent;

namespace WingSim.World.City.Osm;

/// <summary>A building outline or part from OSM: rings of (latitude, longitude) degrees, outer first then holes.</summary>
public sealed class OsmBuildingFeature
{
    /// <summary>Way id (positive) or relation id (negative).</summary>
    public long Id { get; init; }
    public required Dictionary<string, string> Tags { get; init; }
    public required List<(double Lat, double Lon)[]> Rings { get; init; }
    public bool IsPart { get; init; }
}

/// <summary>A highway or railway centre line from OSM.</summary>
public sealed class OsmLineFeature
{
    public long Id { get; init; }
    public required Dictionary<string, string> Tags { get; init; }
    public required (double Lat, double Lon)[] Points { get; init; }
}

/// <summary>A tagged node of interest (peaks, statues, towers).</summary>
public sealed record OsmPointFeature(long Id, double Lat, double Lon, Dictionary<string, string> Tags);

/// <summary>What the city bake takes from an OSM extract inside a region.</summary>
public sealed class OsmCityExtract
{
    public List<OsmBuildingFeature> Buildings { get; } = [];
    public List<OsmLineFeature> Roads { get; } = [];
    public List<OsmLineFeature> Railways { get; } = [];
    public List<OsmPointFeature> Points { get; } = [];
}

/// <summary>
/// Reads the features of the city layer out of an <c>.osm.pbf</c> extract, limited to a latitude/longitude box, in
/// three parallel passes over the file: relations (building multipolygons and the ways they need), nodes inside the
/// box (sorted id → fixed-point coordinates), ways (buildings, building parts, highways, railways, relation members).
/// Multipolygon rings are assembled from their member ways (split rings are chained by shared end nodes); a
/// feature with a node outside the box is dropped (it belongs to the neighbouring region's bake).
/// </summary>
public static class CityExtractor
{
    private static readonly HashSet<string> RoadValues =
    [
        "motorway", "trunk", "primary", "secondary", "tertiary", "unclassified", "residential", "living_street", "service",
        "motorway_link", "trunk_link", "primary_link", "secondary_link", "tertiary_link", "pedestrian", "road", "busway",
    ];

    private static readonly HashSet<string> RailValues = ["rail", "subway", "light_rail", "tram", "monorail", "narrow_gauge"];

    public static OsmCityExtract Extract(string path, double south, double west, double north, double east, int threads, Action<string>? log = null)
    {
        var blobs = OsmPbfReader.Index(path);
        log?.Invoke($"{Path.GetFileName(path)}: {blobs.Count} blobs");

        // Pass 1: relations.
        var relations = new ConcurrentBag<(long Id, Dictionary<string, string> Tags, List<(long Way, bool Inner)> Members, bool Part)>();
        OsmPbfReader.ForEachBlock(path, blobs, (_, block) =>
        {
            foreach (var r in block.Relations)
            {
                string? type = block.Tag(r.Keys, r.Values, "type");
                if (type != "multipolygon")
                    continue;
                string? building = block.Tag(r.Keys, r.Values, "building");
                string? part = block.Tag(r.Keys, r.Values, "building:part");
                if ((building is null or "no") && (part is null or "no"))
                    continue;
                var members = new List<(long, bool)>();
                for (int i = 0; i < r.MemberIds.Length; i++)
                {
                    if (r.MemberTypes[i] == PbfMemberType.Way)
                        members.Add((r.MemberIds[i], block.Strings[r.MemberRoles[i]] == "inner"));
                }
                relations.Add((r.Id, block.Tags(r.Keys, r.Values), members, building is null or "no"));
            }
        }, threads);
        var neededWays = new HashSet<long>(relations.SelectMany(r => r.Members.Select(m => m.Way)));
        log?.Invoke($"  {relations.Count} building multipolygons ({neededWays.Count} member ways)");

        // Pass 2: nodes inside the box (with a margin so edge buildings are complete).
        const double margin = 0.01;
        int s = CityTileCodec.ToFixed(south - margin), n = CityTileCodec.ToFixed(north + margin);
        int w = CityTileCodec.ToFixed(west - margin), e = CityTileCodec.ToFixed(east + margin);
        var chunks = new ConcurrentBag<(long[] Ids, int[] Lat, int[] Lon)>();
        var points = new ConcurrentBag<OsmPointFeature>();
        OsmPbfReader.ForEachBlock(path, blobs, (_, block) =>
        {
            int count = block.NodeIds.Count;
            if (count == 0)
                return;
            var ids = new List<long>();
            var lats = new List<int>();
            var lons = new List<int>();
            for (int i = 0; i < count; i++)
            {
                int la = block.NodeLat[i], lo = block.NodeLon[i];
                if (la < s || la > n || lo < w || lo > e)
                    continue;
                ids.Add(block.NodeIds[i]);
                lats.Add(la);
                lons.Add(lo);
                int t0 = block.NodeTagStart[i], t1 = block.NodeTagStart[i + 1];
                if (t1 > t0 && IsInterestingNode(block, t0, t1))
                {
                    var tags = new Dictionary<string, string>(StringComparer.Ordinal);
                    for (int t = t0; t < t1; t += 2)
                        tags[block.Strings[block.NodeTags[t]]] = block.Strings[block.NodeTags[t + 1]];
                    points.Add(new OsmPointFeature(block.NodeIds[i], la * 1e-7, lo * 1e-7, tags));
                }
            }
            if (ids.Count > 0)
                chunks.Add(([.. ids], [.. lats], [.. lons]));
        }, threads);
        int total = chunks.Sum(c => c.Ids.Length);
        var nodeIds = new long[total];
        var nodeCoords = new long[total]; // lat << 32 | (uint)lon
        int k = 0;
        foreach (var c in chunks)
        {
            for (int i = 0; i < c.Ids.Length; i++, k++)
            {
                nodeIds[k] = c.Ids[i];
                nodeCoords[k] = ((long)c.Lat[i] << 32) | (uint)c.Lon[i];
            }
        }
        Array.Sort(nodeIds, nodeCoords);
        log?.Invoke($"  {total:N0} nodes in the box, {points.Count} tagged points of interest");

        bool Resolve(long[] refs, out (double Lat, double Lon)[] coords)
        {
            coords = new (double, double)[refs.Length];
            for (int i = 0; i < refs.Length; i++)
            {
                int idx = Array.BinarySearch(nodeIds, refs[i]);
                if (idx < 0)
                    return false;
                long v = nodeCoords[idx];
                coords[i] = ((int)(v >> 32) * 1e-7, (int)(uint)v * 1e-7);
            }
            return true;
        }

        // Pass 3: ways.
        var extract = new OsmCityExtract();
        var buildings = new ConcurrentBag<OsmBuildingFeature>();
        var roads = new ConcurrentBag<OsmLineFeature>();
        var rails = new ConcurrentBag<OsmLineFeature>();
        var members = new ConcurrentDictionary<long, long[]>();
        OsmPbfReader.ForEachBlock(path, blobs, (_, block) =>
        {
            foreach (var way in block.Ways)
            {
                bool needed = neededWays.Contains(way.Id);
                string? building = block.Tag(way.Keys, way.Values, "building");
                string? part = block.Tag(way.Keys, way.Values, "building:part");
                string? highway = block.Tag(way.Keys, way.Values, "highway");
                string? railway = block.Tag(way.Keys, way.Values, "railway");
                bool isBuilding = building is not null and not "no" || part is not null and not "no";
                bool isRoad = highway is not null && RoadValues.Contains(highway);
                bool isRail = railway is not null && RailValues.Contains(railway);
                if (needed)
                    members[way.Id] = way.Refs;
                if (!isBuilding && !isRoad && !isRail)
                    continue;
                if (!Resolve(way.Refs, out var coords) || coords.Length < 2)
                    continue;
                if (isBuilding)
                {
                    if (way.Refs.Length >= 4 && way.Refs[0] == way.Refs[^1])
                        buildings.Add(new OsmBuildingFeature { Id = way.Id, Tags = block.Tags(way.Keys, way.Values), Rings = [coords], IsPart = building is null or "no" });
                }
                else if (isRoad)
                    roads.Add(new OsmLineFeature { Id = way.Id, Tags = block.Tags(way.Keys, way.Values), Points = coords });
                else
                    rails.Add(new OsmLineFeature { Id = way.Id, Tags = block.Tags(way.Keys, way.Values), Points = coords });
            }
        }, threads);

        // Multipolygon buildings: chain the member ways into rings, then give each outer ring the holes inside it.
        int assembled = 0;
        foreach (var (id, tags, list, part) in relations)
        {
            var outer = Rings(list.Where(m => !m.Inner).Select(m => members.GetValueOrDefault(m.Way)));
            var inner = Rings(list.Where(m => m.Inner).Select(m => members.GetValueOrDefault(m.Way)));
            if (outer is null || inner is null)
                continue;
            var outerCoords = new List<(double, double)[]>();
            foreach (var ring in outer)
            {
                if (Resolve(ring, out var c))
                    outerCoords.Add(c);
            }
            var innerCoords = new List<(double Lat, double Lon)[]>();
            foreach (var ring in inner)
            {
                if (Resolve(ring, out var c))
                    innerCoords.Add(c);
            }
            if (outerCoords.Count == 0)
                continue;
            for (int o = 0; o < outerCoords.Count; o++)
            {
                var rings = new List<(double Lat, double Lon)[]> { outerCoords[o] };
                foreach (var hole in innerCoords)
                {
                    if (Contains(outerCoords[o], hole[0]))
                        rings.Add(hole);
                }
                buildings.Add(new OsmBuildingFeature { Id = -id, Tags = tags, Rings = rings, IsPart = part });
            }
            assembled++;
        }
        extract.Buildings.AddRange(buildings.OrderBy(b => b.Id));
        extract.Roads.AddRange(roads.OrderBy(r => r.Id));
        extract.Railways.AddRange(rails.OrderBy(r => r.Id));
        extract.Points.AddRange(points.OrderBy(p => p.Id));
        log?.Invoke($"  {extract.Buildings.Count:N0} buildings and parts ({assembled} multipolygons), {extract.Roads.Count:N0} roads, {extract.Railways.Count:N0} railways");
        return extract;
    }

    private static bool IsInterestingNode(PbfBlock block, int t0, int t1)
    {
        for (int t = t0; t < t1; t += 2)
        {
            string key = block.Strings[block.NodeTags[t]];
            string value = block.Strings[block.NodeTags[t + 1]];
            if (key == "natural" && value is "peak" or "volcano" or "saddle")
                return true;
            if (key == "man_made" && value is "statue" or "monument" or "tower" or "mast" or "chimney" or "communications_tower" or "lighthouse" or "obelisk")
                return true;
            if (key == "historic" && value is "monument" or "memorial")
                return true;
        }
        return false;
    }

    /// <summary>Chains ways into closed node rings; null when a member way is missing (outside the extract) or a ring stays open.</summary>
    public static List<long[]>? Rings(IEnumerable<long[]?> ways)
    {
        var open = new List<long[]>();
        var rings = new List<long[]>();
        foreach (var way in ways)
        {
            if (way is null || way.Length < 2)
                return null;
            if (way[0] == way[^1])
                rings.Add(way);
            else
                open.Add(way);
        }
        while (open.Count > 0)
        {
            var chain = new List<long>(open[^1]);
            open.RemoveAt(open.Count - 1);
            bool extended = true;
            while (chain[0] != chain[^1] && extended)
            {
                extended = false;
                for (int i = 0; i < open.Count; i++)
                {
                    var wv = open[i];
                    if (wv[0] == chain[^1])
                        chain.AddRange(wv.Skip(1));
                    else if (wv[^1] == chain[^1])
                        chain.AddRange(wv.Reverse().Skip(1));
                    else if (wv[^1] == chain[0])
                        chain.InsertRange(0, wv.Take(wv.Length - 1));
                    else if (wv[0] == chain[0])
                        chain.InsertRange(0, wv.Reverse().Take(wv.Length - 1));
                    else
                        continue;
                    open.RemoveAt(i);
                    extended = true;
                    break;
                }
            }
            if (chain[0] != chain[^1])
                return null;
            rings.Add([.. chain]);
        }
        return rings;
    }

    /// <summary>Even-odd containment of a point in a ring of (lat, lon).</summary>
    public static bool Contains((double Lat, double Lon)[] ring, (double Lat, double Lon) p)
    {
        bool inside = false;
        for (int i = 0, j = ring.Length - 1; i < ring.Length; j = i++)
        {
            var a = ring[i];
            var b = ring[j];
            if ((a.Lat > p.Lat) != (b.Lat > p.Lat) && p.Lon < (b.Lon - a.Lon) * (p.Lat - a.Lat) / (b.Lat - a.Lat) + a.Lon)
                inside = !inside;
        }
        return inside;
    }
}
