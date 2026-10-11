using System.Text.Json;

namespace WingSim.World.Airports.Osm;

/// <summary>An OSM node with tags (untagged nodes only live in <see cref="OsmData.NodePositions"/>).</summary>
public sealed record OsmNode(long Id, double Lat, double Lon, IReadOnlyDictionary<string, string> Tags);

/// <summary>An OSM way: node ids and tags.</summary>
public sealed record OsmWay(long Id, long[] Nodes, IReadOnlyDictionary<string, string> Tags)
{
    public bool IsClosed => Nodes.Length >= 4 && Nodes[0] == Nodes[^1];

    public string? Tag(string key) => Tags.TryGetValue(key, out var v) ? v : null;
}

/// <summary>A member of an OSM relation.</summary>
public readonly record struct OsmMember(string Type, long Ref, string Role);

/// <summary>An OSM relation (multipolygons: aprons, buildings, the aerodrome boundary).</summary>
public sealed record OsmRelation(long Id, OsmMember[] Members, IReadOnlyDictionary<string, string> Tags)
{
    public string? Tag(string key) => Tags.TryGetValue(key, out var v) ? v : null;
}

/// <summary>
/// The result of an Overpass API query (<c>[out:json]</c>): node positions, tagged nodes, ways and
/// relations. Data © OpenStreetMap contributors, available under the Open Database License (ODbL).
/// </summary>
public sealed class OsmData
{
    private static readonly Dictionary<string, string> NoTags = [];

    public Dictionary<long, (double Lat, double Lon)> NodePositions { get; } = [];
    public List<OsmNode> Nodes { get; } = [];
    public List<OsmWay> Ways { get; } = [];
    public List<OsmRelation> Relations { get; } = [];

    /// <summary>OSM data timestamp reported by the server ("" when absent).</summary>
    public string Timestamp { get; private set; } = "";

    public Dictionary<long, OsmWay> WaysById() => Ways.GroupBy(w => w.Id).ToDictionary(g => g.Key, g => g.First());

    public static OsmData Parse(Stream json)
    {
        using var doc = JsonDocument.Parse(json);
        return Parse(doc.RootElement);
    }

    public static OsmData Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return Parse(doc.RootElement);
    }

    private static OsmData Parse(JsonElement root)
    {
        var data = new OsmData();
        if (root.TryGetProperty("osm3s", out var meta) && meta.TryGetProperty("timestamp_osm_base", out var ts))
            data.Timestamp = ts.GetString() ?? "";
        if (!root.TryGetProperty("elements", out var elements))
            throw new InvalidDataException("Overpass response has no elements.");
        foreach (var e in elements.EnumerateArray())
        {
            string type = e.GetProperty("type").GetString() ?? "";
            long id = e.GetProperty("id").GetInt64();
            var tags = ReadTags(e);
            switch (type)
            {
                case "node":
                    if (!e.TryGetProperty("lat", out var lat) || !e.TryGetProperty("lon", out var lon))
                        break;
                    data.NodePositions[id] = (lat.GetDouble(), lon.GetDouble());
                    if (tags.Count > 0)
                        data.Nodes.Add(new OsmNode(id, lat.GetDouble(), lon.GetDouble(), tags));
                    break;
                case "way":
                    if (!e.TryGetProperty("nodes", out var nodes))
                        break;
                    var ids = new long[nodes.GetArrayLength()];
                    int i = 0;
                    foreach (var n in nodes.EnumerateArray())
                        ids[i++] = n.GetInt64();
                    if (tags.Count > 0)
                        data.Ways.Add(new OsmWay(id, ids, tags));
                    else
                        data.Ways.Add(new OsmWay(id, ids, NoTags));
                    break;
                case "relation":
                    if (!e.TryGetProperty("members", out var members))
                        break;
                    var list = new List<OsmMember>();
                    foreach (var m in members.EnumerateArray())
                        list.Add(new OsmMember(m.GetProperty("type").GetString() ?? "", m.GetProperty("ref").GetInt64(),
                            m.TryGetProperty("role", out var role) ? role.GetString() ?? "" : ""));
                    data.Relations.Add(new OsmRelation(id, [.. list], tags));
                    break;
            }
        }
        return data;
    }

    private static Dictionary<string, string> ReadTags(JsonElement e)
    {
        if (!e.TryGetProperty("tags", out var tags))
            return NoTags;
        var d = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var p in tags.EnumerateObject())
            d[p.Name] = p.Value.GetString() ?? "";
        return d;
    }

    /// <summary>Positions of a way's nodes (nodes missing from the response are skipped).</summary>
    public List<(double Lat, double Lon)> Positions(OsmWay way)
    {
        var list = new List<(double, double)>(way.Nodes.Length);
        foreach (long n in way.Nodes)
        {
            if (NodePositions.TryGetValue(n, out var p))
                list.Add(p);
        }
        return list;
    }

    /// <summary>
    /// Outer and inner rings of a multipolygon relation: member ways joined end to end (OSM splits long
    /// rings over several ways). Unclosable fragments are dropped.
    /// </summary>
    public static (List<long[]> Outer, List<long[]> Inner) Rings(OsmRelation relation, Dictionary<long, OsmWay> ways)
    {
        var outer = new List<long[]>();
        var inner = new List<long[]>();
        foreach (var role in new[] { "outer", "inner" })
        {
            var parts = new List<List<long>>();
            foreach (var m in relation.Members)
            {
                if (m.Type != "way" || !ways.TryGetValue(m.Ref, out var w) || w.Nodes.Length < 2)
                    continue;
                bool isOuter = m.Role is "outer" or "";
                if ((role == "outer") != isOuter)
                    continue;
                parts.Add([.. w.Nodes]);
            }
            var target = role == "outer" ? outer : inner;
            foreach (var ring in JoinRings(parts))
                target.Add(ring);
        }
        return (outer, inner);
    }

    private static IEnumerable<long[]> JoinRings(List<List<long>> parts)
    {
        var pending = new List<List<long>>(parts);
        while (pending.Count > 0)
        {
            var ring = pending[0];
            pending.RemoveAt(0);
            bool grown = true;
            while (ring[0] != ring[^1] && grown)
            {
                grown = false;
                for (int i = 0; i < pending.Count; i++)
                {
                    var p = pending[i];
                    if (p[0] == ring[^1]) { ring.AddRange(p.Skip(1)); }
                    else if (p[^1] == ring[^1]) { p.Reverse(); ring.AddRange(p.Skip(1)); }
                    else if (p[^1] == ring[0]) { ring.InsertRange(0, p.Take(p.Count - 1)); }
                    else if (p[0] == ring[0]) { p.Reverse(); ring.InsertRange(0, p.Take(p.Count - 1)); }
                    else continue;
                    pending.RemoveAt(i);
                    grown = true;
                    break;
                }
            }
            if (ring.Count >= 4 && ring[0] == ring[^1])
                yield return [.. ring];
        }
    }
}
