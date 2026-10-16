using System.Diagnostics;
using System.Globalization;
using System.Text;
using WingSim.World.City;
using WingSim.World.City.Osm;
using WingSim.World.Terrain;

namespace WingSim.WorldGen;

public static partial class Program
{
    /// <summary>
    /// <c>city</c>: OSM buildings, building parts, landmarks and bridge decks of a region into city tiles
    /// (docs/WORLD_DATA.md §9), plus procedural infill where OSM is thin (unless <c>--no-infill</c>).
    /// </summary>
    private static int City(Options o)
    {
        var region = o.Region ?? throw new ArgumentException("city needs --region S,W,N,E.");
        if (o.Pbf.Count == 0)
            throw new ArgumentException("city needs --pbf EXTRACT.osm.pbf (e.g. a Geofabrik or openstreetmap.fr extract).");
        var timer = Stopwatch.StartNew();
        var report = new CityBakeReport();
        var buildings = new List<BakedBuilding>();
        var bridges = new List<(CityBridge, (double, double)[])>();
        var roads = new List<OsmLineFeature>();
        var areas = new List<OsmAreaFeature>();
        var aeroways = new List<OsmLineFeature>();
        var railways = new List<OsmLineFeature>();
        var models = LandmarkModels.Load(o.Landmarks ?? Path.Combine(WingSim.Core.IO.DataPaths.Root, "world", "landmarks.json"));
        if (models.Count > 0)
            Console.WriteLine($"Landmark models: {models.Count}");
        foreach (var pbf in o.Pbf)
        {
            var extract = CityExtractor.Extract(pbf, region.S, region.W, region.N, region.E, o.Threads, Console.WriteLine);
            buildings.AddRange(CityBaker.Buildings(extract, report, Console.WriteLine, models));
            bridges.AddRange(CityBaker.Bridges(extract, report));
            roads.AddRange(extract.Roads);
            areas.AddRange(extract.Areas);
            aeroways.AddRange(extract.Aeroways);
            railways.AddRange(extract.Railways);
        }
        if (o.Infill)
        {
            var infill = CityInfill.Generate(o.DataDirectory, buildings, roads, new CityConstraints(areas, aeroways, railways), region.S, region.W, region.N, region.E, o.Threads, Console.WriteLine);
            report.Synthetic = infill.Count;
            buildings.AddRange(infill);
        }
        // Airports: W3 renders their buildings, and nothing of the city may stand on their pavement, aerodrome or service
        // roads (the same layouts the game builds, from OurAirports and the cached OSM).
        var keepOuts = AirportKeepOuts(region);
        if (keepOuts.Count > 0)
        {
            int before = buildings.Count;
            var keep = new bool[buildings.Count];
            Parallel.For(0, buildings.Count, new ParallelOptions { MaxDegreeOfParallelism = o.Threads }, i =>
            {
                var ring = buildings[i].Rings[0];
                keep[i] = !keepOuts.Any(k => k.Violation(ring) is not null);
            });
            int removedSynthetic = 0;
            var kept = new List<BakedBuilding>(buildings.Count);
            for (int i = 0; i < buildings.Count; i++)
            {
                if (keep[i])
                    kept.Add(buildings[i]);
                else if ((buildings[i].Record.Flags & BuildingTraits.Synthetic) != 0)
                    removedSynthetic++;
            }
            buildings = kept;
            Console.WriteLine($"  airports: {keepOuts.Count} layouts ({string.Join(" ", keepOuts.Select(k => k.Code))}); removed {before - buildings.Count} buildings on their grounds ({removedSynthetic} synthetic)");
        }
        var tiles = CityBaker.Tiles(buildings, bridges, region.S, region.W, region.N, region.E);
        var store = new CityTileStore(o.DataDirectory);
        long bytes = 0;
        foreach (var tile in tiles.Values)
        {
            store.Save(tile);
            bytes += new FileInfo(store.PathOf(tile.Id)).Length;
        }
        report.Tiles = tiles.Count;
        store.AddCoverage(region.S, region.W, region.N, region.E, string.Join("+", o.Pbf.Select(Path.GetFileName)));
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"""
            City tiles: {report.Tiles} (level {CityTiles.Level}), {bytes / 1048576.0:0.0} MB, {timer.Elapsed.TotalSeconds:0} s
              buildings {report.Buildings:N0} (parts {report.Parts:N0}; outlines replaced by parts {report.OutlinesReplacedByParts:N0}; dropped {report.Dropped:N0}; on aerodromes, left to the airports {report.InsideAerodromes:N0})
              heights: tagged {report.HeightTagged:N0}, from levels {report.LevelsTagged:N0}, estimated {report.Estimated:N0}, impossible tags rejected {report.ImplausibleTags:N0}
              landmarks from nodes {report.Landmarks}, bridges {report.Bridges:N0}, procedural infill {report.Synthetic:N0}
            """));
        return 0;
    }

    /// <summary>Keep-outs of every airport (small, medium, large) in a region, from the database and the cached OSM.</summary>
    private static List<AirportKeepOut> AirportKeepOuts((double S, double W, double N, double E) region)
    {
        var db = WingSim.World.Airports.Database.AirportDataStore.Open(_ => { });
        if (db is null)
        {
            Console.WriteLine("  airports: no database (run the game once); airport grounds are not cleared");
            return [];
        }
        using var client = new WingSim.World.Airports.Osm.OverpassClient();
        var list = new List<int>();
        double lat = 0.5 * (region.S + region.N), lon = 0.5 * (region.W + region.E);
        double radius = 0.5 * Math.Sqrt(Math.Pow((region.N - region.S) * 111_195, 2) + Math.Pow((region.E - region.W) * 111_195 * Math.Cos(lat * Math.PI / 180), 2)) + 5_000;
        db.FindNear(lat, lon, radius, list);
        var result = new List<AirportKeepOut>();
        foreach (int i in list)
        {
            var type = db.TypeOf(i);
            if (type is not (WingSim.World.Airports.Database.AirportType.SmallAirport or WingSim.World.Airports.Database.AirportType.MediumAirport
                or WingSim.World.Airports.Database.AirportType.LargeAirport))
                continue;
            var airport = db.GetAirport(i);
            var runways = db.GetRunways(i);
            if (runways.Count == 0)
                continue;
            try
            {
                var layout = WingSim.World.Airports.AirportLayoutFactory.Build(airport, runways, client.TryLoadCached(airport.Code), null, null);
                result.Add(new AirportKeepOut(layout));
            }
            catch (Exception e) when (e is InvalidOperationException or ArgumentException or InvalidDataException)
            {
                Console.WriteLine($"  airports: {airport.Code} skipped ({e.Message})");
            }
        }
        return result;
    }

    /// <summary><c>city-info</c>: what the baked city tiles of a region hold.</summary>
    private static int CityInfo(Options o)
    {
        var region = o.Region ?? throw new ArgumentException("city-info needs --region S,W,N,E.");
        var store = new CityTileStore(o.DataDirectory);
        int tiles = 0, buildings = 0, synthetic = 0, bridges = 0;
        long bytes = 0;
        float tallest = 0;
        string tallestId = "";
        foreach (var id in TilesIn(region, CityTiles.Level))
        {
            var tile = store.Load(id);
            if (tile is null)
                continue;
            tiles++;
            bytes += new FileInfo(store.PathOf(id)).Length;
            buildings += tile.Buildings.Length;
            bridges += tile.Bridges.Length;
            foreach (var b in tile.Buildings)
            {
                if ((b.Flags & BuildingTraits.Synthetic) != 0)
                    synthetic++;
                if (b.Height > tallest)
                {
                    tallest = b.Height;
                    tallestId = b.OsmId.ToString(CultureInfo.InvariantCulture);
                }
            }
        }
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"{tiles} tiles, {bytes / 1048576.0:0.0} MB, {buildings:N0} buildings ({synthetic:N0} synthetic), {bridges:N0} bridges; tallest {tallest:0.0} m (OSM {tallestId})"));
        return 0;
    }

    /// <summary><c>osm-points</c>: tagged nodes of interest (peaks with <c>ele</c>, statues, towers) as CSV.</summary>
    private static int OsmPoints(Options o)
    {
        var region = o.Region ?? throw new ArgumentException("osm-points needs --region S,W,N,E.");
        var output = o.Output ?? throw new ArgumentException("osm-points needs --out FILE.csv.");
        var sb = new StringBuilder("id,lat,lon,kind,ele,height,name\n");
        foreach (var pbf in o.Pbf)
        {
            var extract = CityExtractor.Extract(pbf, region.S, region.W, region.N, region.E, o.Threads, Console.WriteLine);
            foreach (var p in extract.Points)
            {
                if (p.Lat < region.S || p.Lat > region.N || p.Lon < region.W || p.Lon > region.E)
                    continue;
                string kind = p.Tags.GetValueOrDefault("natural") ?? p.Tags.GetValueOrDefault("man_made") ?? p.Tags.GetValueOrDefault("historic") ?? "";
                string name = (p.Tags.GetValueOrDefault("name") ?? "").Replace('"', '\'');
                sb.Append(CultureInfo.InvariantCulture, $"{p.Id},{p.Lat:0.0000000},{p.Lon:0.0000000},{kind},{p.Tags.GetValueOrDefault("ele")},{p.Tags.GetValueOrDefault("height")},\"{name}\"\n");
            }
        }
        File.WriteAllText(output, sb.ToString());
        Console.WriteLine($"Wrote {output}");
        return 0;
    }

    /// <summary><c>osm-find</c>: elements whose name contains a text (landmark tagging checks).</summary>
    private static int OsmFind(Options o)
    {
        var name = o.Name ?? throw new ArgumentException("osm-find needs --name TEXT.");
        var lines = new System.Collections.Concurrent.ConcurrentBag<string>();
        foreach (var pbf in o.Pbf)
        {
            var blobs = OsmPbfReader.Index(pbf);
            OsmPbfReader.ForEachBlock(pbf, blobs, (_, block) =>
            {
                string Format(int[] keys, int[] values) => string.Join("; ", keys.Select((k, i) => $"{block.Strings[k]}={block.Strings[values[i]]}"));
                foreach (var w in block.Ways)
                {
                    if (block.Tag(w.Keys, w.Values, "name") is { } n && n.Contains(name, StringComparison.OrdinalIgnoreCase))
                        lines.Add($"way {w.Id} ({w.Refs.Length} nodes): {Format(w.Keys, w.Values)}");
                }
                foreach (var r in block.Relations)
                {
                    if (block.Tag(r.Keys, r.Values, "name") is { } n && n.Contains(name, StringComparison.OrdinalIgnoreCase))
                        lines.Add($"relation {r.Id} ({r.MemberIds.Length} members): {Format(r.Keys, r.Values)}");
                }
                for (int i = 0; i < block.NodeIds.Count; i++)
                {
                    int t0 = block.NodeTagStart[i], t1 = block.NodeTagStart[i + 1];
                    for (int t = t0; t < t1; t += 2)
                    {
                        if (block.Strings[block.NodeTags[t]] == "name" && block.Strings[block.NodeTags[t + 1]].Contains(name, StringComparison.OrdinalIgnoreCase))
                        {
                            var tags = string.Join("; ", Enumerable.Range(0, (t1 - t0) / 2).Select(k => $"{block.Strings[block.NodeTags[t0 + 2 * k]]}={block.Strings[block.NodeTags[t0 + 2 * k + 1]]}"));
                            lines.Add(string.Create(CultureInfo.InvariantCulture, $"node {block.NodeIds[i]} ({block.NodeLat[i] * 1e-7:0.000000}, {block.NodeLon[i] * 1e-7:0.000000}): {tags}"));
                        }
                    }
                }
            }, o.Threads);
        }
        foreach (var l in lines.Order(StringComparer.Ordinal))
            Console.WriteLine(l);
        return 0;
    }

    /// <summary>
    /// <c>city-check --airports SBGR,SBRJ</c>: no baked city building on an airport's pavement, aerodrome or service
    /// roads (W3's layout from the cached OSM extract); exit code 1 when any is found.
    /// </summary>
    private static int CityCheck(Options o)
    {
        var codes = (o.Name ?? throw new ArgumentException("city-check needs --airports A,B,…")).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var db = WingSim.World.Airports.Database.AirportDataStore.Open(Console.WriteLine) ?? throw new InvalidOperationException("No airport database (run the game or airport-tool download/build once).");
        using var client = new WingSim.World.Airports.Osm.OverpassClient();
        var store = new CityTileStore(o.DataDirectory);
        int total = 0;
        foreach (var code in codes)
        {
            int index = db.Find(code);
            if (index < 0)
            {
                Console.WriteLine($"{code}: unknown airport");
                return 2;
            }
            var airport = db.GetAirport(index);
            var osm = client.TryLoadCached(airport.Code);
            var layout = WingSim.World.Airports.AirportLayoutFactory.Build(airport, db.GetRunways(index), osm, null, null);
            var tiles = CityAirportCheck.TilesAround(store, layout, 8_000).ToList();
            var violations = CityAirportCheck.Check(layout, tiles);
            int buildings = tiles.Sum(t => t.Buildings.Length);
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"{code}: {tiles.Count} city tiles, {buildings:N0} buildings within 8 km, OSM {(osm is null ? "not cached" : "cached")}, boundary rings {layout.Features.Boundary.Count}: {violations.Count} violations ({violations.Count(v => v.Synthetic)} synthetic)"));
            foreach (var v in violations.Take(20))
                Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"   {(v.Synthetic ? "synthetic" : $"OSM {v.OsmId}")} at {v.Latitude:0.000000}, {v.Longitude:0.000000}: {v.Reason}"));
            total += violations.Count;
        }
        return total == 0 ? 0 : 1;
    }
}
