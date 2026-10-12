using WingSim.World.Terrain;

namespace WingSim.World.City;

/// <summary>
/// Regional distribution of storey counts of the buildings that are tagged (<c>building:levels</c>, or
/// <c>height</c> ÷ storey height), by class group (residential: generic/house/apartments; commercial and civic;
/// industrial) and footprint area bin (&lt; 60, 60–150, 150–400, 400–1 000, 1 000–3 000, &gt; 3 000 m²), in city-tile
/// cells. A query merges the 3 × 3 tiles around the point (≈ 7 km) and needs <see cref="MinSamples"/>; failing that
/// the level-11 cell (≈ 10 km) around it, then the whole baked region. Built at bake time from the extract itself,
/// so Copacabana's untagged blocks get Copacabana's towers and a suburb's untagged houses its houses.
/// </summary>
public sealed class StoreyStatistics : IStoreyStatistics
{
    /// <summary>Samples a distribution needs before it is used.</summary>
    public const int MinSamples = 12;

    private const int RegionLevel = 11;
    private readonly Dictionary<(int Level, int X, int Y, int Group, int Bin), List<float>> _cells = [];
    private readonly Dictionary<(int Group, int Bin), List<float>> _global = [];
    private readonly List<float> _merge = [];
    private bool _frozen;

    /// <summary>Class group of the statistics (−1: the class keeps its defaults).</summary>
    public static int GroupOf(BuildingClass cls) => cls switch
    {
        BuildingClass.Generic or BuildingClass.House or BuildingClass.Apartments => 0,
        BuildingClass.Commercial or BuildingClass.Civic => 1,
        BuildingClass.Industrial => 2,
        _ => -1,
    };

    /// <summary>Footprint area bin.</summary>
    public static int BinOf(double area) => area < 60 ? 0 : area < 150 ? 1 : area < 400 ? 2 : area < 1000 ? 3 : area < 3000 ? 4 : 5;

    /// <summary>Adds a tagged building.</summary>
    public void Add(BuildingClass cls, double area, double latitude, double longitude, double levels)
    {
        if (_frozen)
            throw new InvalidOperationException("Statistics are frozen.");
        int group = GroupOf(cls);
        if (group < 0 || !(levels >= 1) || levels > 200)
            return;
        int bin = BinOf(area);
        foreach (int level in (ReadOnlySpan<int>)[CityTiles.Level, RegionLevel])
        {
            var id = TileId.FromDegrees(level, latitude, longitude);
            var key = (level, id.X, id.Y, group, bin);
            if (!_cells.TryGetValue(key, out var list))
                _cells[key] = list = [];
            list.Add((float)levels);
        }
        if (!_global.TryGetValue((group, bin), out var g))
            _global[(group, bin)] = g = [];
        g.Add((float)levels);
    }

    /// <summary>Number of tagged samples.</summary>
    public int Count => _global.Values.Sum(l => l.Count);

    /// <summary>Sorts the samples; no more <see cref="Add"/> afterwards.</summary>
    public void Freeze()
    {
        foreach (var l in _cells.Values)
            l.Sort();
        foreach (var l in _global.Values)
            l.Sort();
        _frozen = true;
    }

    /// <inheritdoc />
    public bool TryLevels(BuildingClass cls, double area, double latitude, double longitude, double quantile, out double levels)
    {
        levels = 0;
        int group = GroupOf(cls);
        if (group < 0)
            return false;
        if (!_frozen)
            Freeze();
        int bin = BinOf(area);
        lock (_merge)
        {
            _merge.Clear();
            var centre = TileId.FromDegrees(CityTiles.Level, latitude, longitude);
            for (int dy = -1; dy <= 1; dy++)
            {
                for (int dx = -1; dx <= 1; dx++)
                {
                    if (_cells.TryGetValue((CityTiles.Level, centre.X + dx, centre.Y + dy, group, bin), out var l))
                        _merge.AddRange(l);
                }
            }
            List<float>? source = null;
            if (_merge.Count >= MinSamples)
            {
                _merge.Sort();
                source = _merge;
            }
            else
            {
                var region = TileId.FromDegrees(RegionLevel, latitude, longitude);
                if (_cells.TryGetValue((RegionLevel, region.X, region.Y, group, bin), out var r) && r.Count >= MinSamples)
                    source = r;
                else if (_global.TryGetValue((group, bin), out var g) && g.Count >= MinSamples)
                    source = g;
            }
            if (source is null)
                return false;
            levels = source[(int)Math.Clamp(Math.Floor(quantile * source.Count), 0, source.Count - 1)];
        }
        // Classes narrower than their group: a house stays a house, apartments are not bungalows.
        levels = cls switch
        {
            BuildingClass.House => Math.Min(levels, 3),
            BuildingClass.Apartments => Math.Max(levels, 3),
            _ => levels,
        };
        return true;
    }
}
