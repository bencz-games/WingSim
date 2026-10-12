using StbImageSharp;

namespace WingSim.World.Terrain.Layers;

/// <summary>
/// CPU reads of the imagery layer (<see cref="TerrainLayers.ImageryPath"/>): the median linear albedo over a
/// footprint, for tools that colour things from the real ground, such as the roofs of untagged OSM buildings
/// (workstream CITY). Works offline from the baked tiles: the finest level present (11 = 9.5 m texels) down to 7.
/// <para>
/// A median, not a mean: 10 m pixels mix roof, street and shadow, and the median of the texels inside a
/// footprint rejects the part that is not roof better than the mean. Treat the result as a tint, not a texture.
/// Decoded tiles stay in a small LRU (12 MB each as linear RGB); thread-safe.
/// </para>
/// </summary>
public sealed class ImageryAlbedoReader
{
    private readonly string _dataDirectory;
    private readonly int _capacity;
    private readonly Dictionary<TileId, float[]?> _tiles = [];
    private readonly LinkedList<TileId> _order = new();
    private readonly Lock _gate = new();

    /// <param name="dataDirectory">World data directory (the <c>imagery/</c> folder is read from it).</param>
    /// <param name="capacity">Decoded tiles kept in memory.</param>
    public ImageryAlbedoReader(string dataDirectory, int capacity = 16)
    {
        ArgumentException.ThrowIfNullOrEmpty(dataDirectory);
        _dataDirectory = dataDirectory;
        _capacity = Math.Max(1, capacity);
    }

    /// <summary>Finest imagery level searched.</summary>
    public int MaxLevel { get; init; } = 11;

    /// <summary>Coarsest imagery level searched (below it a roof tint is meaningless).</summary>
    public int MinLevel { get; init; } = 7;

    /// <summary>
    /// Median linear albedo (R, G, B) of the texels whose centres lie inside a box (degrees) and, if given, inside
    /// a ring (latitudes and longitudes of its vertices, even–odd rule); the nearest texel when none does. Null
    /// when no imagery covers the box's centre.
    /// </summary>
    public (float R, float G, float B)? MedianAlbedo(double south, double west, double north, double east,
        ReadOnlySpan<double> ringLatitudes = default, ReadOnlySpan<double> ringLongitudes = default)
    {
        if (ringLatitudes.Length != ringLongitudes.Length)
            throw new ArgumentException("The ring needs as many latitudes as longitudes.", nameof(ringLongitudes));
        double lat = (south + north) / 2, lon = (west + east) / 2;
        for (int level = MaxLevel; level >= MinLevel; level--)
        {
            var id = TileId.FromDegrees(level, lat, lon);
            var rgb = Tile(id);
            if (rgb is null)
                continue;
            const int n = TerrainLayers.ImagerySize;
            double texel = id.Span / n;
            int i0 = Math.Clamp((int)Math.Floor((west - id.West) / texel), 0, n - 1), i1 = Math.Clamp((int)Math.Ceiling((east - id.West) / texel), 0, n - 1);
            int j0 = Math.Clamp((int)Math.Floor((id.North - north) / texel), 0, n - 1), j1 = Math.Clamp((int)Math.Ceiling((id.North - south) / texel), 0, n - 1);
            var r = new List<float>();
            var g = new List<float>();
            var b = new List<float>();
            for (int j = j0; j <= j1; j++)
            {
                double y = id.North - (j + 0.5) * texel;
                if (y < south || y > north)
                    continue;
                for (int i = i0; i <= i1; i++)
                {
                    double x = id.West + (i + 0.5) * texel;
                    if (x < west || x > east || (ringLatitudes.Length >= 3 && !Inside(y, x, ringLatitudes, ringLongitudes)))
                        continue;
                    int k = (j * n + i) * 3;
                    r.Add(rgb[k]);
                    g.Add(rgb[k + 1]);
                    b.Add(rgb[k + 2]);
                }
            }
            if (r.Count == 0)
            {
                int i = Math.Clamp((int)((lon - id.West) / texel), 0, n - 1), j = Math.Clamp((int)((id.North - lat) / texel), 0, n - 1);
                int k = (j * n + i) * 3;
                return (rgb[k], rgb[k + 1], rgb[k + 2]);
            }
            return (Median(r), Median(g), Median(b));
        }
        return null;
    }

    private static float Median(List<float> values)
    {
        values.Sort();
        return values[values.Count / 2];
    }

    /// <summary>Even–odd point-in-polygon test (latitude, longitude).</summary>
    private static bool Inside(double lat, double lon, ReadOnlySpan<double> lats, ReadOnlySpan<double> lons)
    {
        bool inside = false;
        for (int a = 0, b = lats.Length - 1; a < lats.Length; b = a++)
        {
            if ((lats[a] > lat) != (lats[b] > lat) && lon < (lons[b] - lons[a]) * (lat - lats[a]) / (lats[b] - lats[a]) + lons[a])
                inside = !inside;
        }
        return inside;
    }

    /// <summary>The decoded tile (linear RGB), or null when it is not on disk.</summary>
    private float[]? Tile(TileId id)
    {
        lock (_gate)
        {
            if (_tiles.TryGetValue(id, out var cached))
            {
                _order.Remove(id);
                _order.AddFirst(id);
                return cached;
            }
        }
        float[]? rgb = null;
        string path = TerrainLayers.ImageryPath(_dataDirectory, id);
        if (File.Exists(path))
        {
            var image = ImageResult.FromMemory(File.ReadAllBytes(path), ColorComponents.RedGreenBlue);
            if (image.Width == TerrainLayers.ImagerySize && image.Height == TerrainLayers.ImagerySize)
            {
                rgb = new float[image.Data.Length];
                for (int k = 0; k < rgb.Length; k++)
                    rgb[k] = ImageryColour.Srgb8ToLinear(image.Data[k]);
            }
        }
        lock (_gate)
        {
            if (!_tiles.ContainsKey(id))
            {
                _tiles[id] = rgb;
                _order.AddFirst(id);
                while (_order.Count > _capacity)
                {
                    _tiles.Remove(_order.Last!.Value);
                    _order.RemoveLast();
                }
            }
        }
        return rgb;
    }
}
