using WingSim.World.City.Osm;
using WingSim.World.Terrain.Layers.Sources;

namespace WingSim.WorldGen;

/// <summary>
/// The streets of OSM extracts (<c>--pbf</c>) for the surface layer's street channel: every
/// <c>highway=*</c> way the night layer lights (<see cref="RoadWidths"/>), with its width from the tags, read once
/// for the whole region through the CITY extractor and indexed on a 0.05° grid for the per-tile queries.
/// <c>lit=no</c> roads are kept as unlit (they carry no light).
/// </summary>
internal sealed class OsmRoadSource : IRoadSource
{
    private const double Cell = 0.05;

    private readonly List<RoadLine> _lines = [];
    private readonly List<(double S, double W, double N, double E)> _boxes = [];
    private readonly Dictionary<(int, int), List<int>> _grid = [];

    public OsmRoadSource(IEnumerable<string> extracts, (double S, double W, double N, double E) region, int threads)
    {
        foreach (var path in extracts)
        {
            var extract = CityExtractor.Extract(path, region.S - 0.02, region.W - 0.02, region.N + 0.02, region.E + 0.02, threads, Console.WriteLine);
            foreach (var road in extract.Roads)
            {
                if (RoadWidths.FromTags(road.Tags) is not { } width || road.Points.Length < 2)
                    continue;
                bool lit = !road.Tags.TryGetValue("lit", out var l) || l != "no";
                var line = new RoadLine(road.Points, width, lit);
                double s = double.MaxValue, w = double.MaxValue, n = double.MinValue, e = double.MinValue;
                foreach (var (lat, lon) in road.Points)
                {
                    s = Math.Min(s, lat); n = Math.Max(n, lat);
                    w = Math.Min(w, lon); e = Math.Max(e, lon);
                }
                int index = _lines.Count;
                _lines.Add(line);
                _boxes.Add((s, w, n, e));
                for (int y = (int)Math.Floor(s / Cell); y <= (int)Math.Floor(n / Cell); y++)
                {
                    for (int x = (int)Math.Floor(w / Cell); x <= (int)Math.Floor(e / Cell); x++)
                    {
                        if (!_grid.TryGetValue((x, y), out var list))
                            _grid[(x, y)] = list = [];
                        list.Add(index);
                    }
                }
            }
        }
        Console.WriteLine($"Streets: {_lines.Count:N0} highway ways from {string.Join(", ", extracts.Select(Path.GetFileName))}");
    }

    public int Count => _lines.Count;

    public IReadOnlyList<RoadLine> Roads(double south, double west, double north, double east)
    {
        var seen = new HashSet<int>();
        var result = new List<RoadLine>();
        for (int y = (int)Math.Floor(south / Cell); y <= (int)Math.Floor(north / Cell); y++)
        {
            for (int x = (int)Math.Floor(west / Cell); x <= (int)Math.Floor(east / Cell); x++)
            {
                if (!_grid.TryGetValue((x, y), out var list))
                    continue;
                foreach (int index in list)
                {
                    var b = _boxes[index];
                    if (b.N >= south && b.S <= north && b.E >= west && b.W <= east && seen.Add(index))
                        result.Add(_lines[index]);
                }
            }
        }
        return result;
    }
}
