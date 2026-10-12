using System.Diagnostics;
using System.Globalization;
using StbImageSharp;
using StbImageWriteSharp;
using WingSim.World.Terrain;
using WingSim.World.Terrain.Layers;
using WingSim.World.Terrain.Layers.Sources;
using WingSim.World.Terrain.Sources;

namespace WingSim.WorldGen;

/// <summary>The commands of workstream W2: imagery, surface layer (land cover, water, night lights) and previews.</summary>
public static partial class Program
{
    private const int JpegQuality = 90;

    /// <summary>
    /// <c>imagery</c>: Sentinel-2 L2A cloud-free mosaic tiles over a region, coarse levels first (whole tiles, so
    /// the coarse levels give a wide surrounding), each tile's holes filled from its parent.
    /// </summary>
    private static int Imagery(Options o)
    {
        var region = o.Region ?? throw new ArgumentException("imagery needs --region S,W,N,E.");
        int minLevel = o.LevelsGiven ? o.MinLevel : 6, maxLevel = o.LevelsGiven ? o.MaxLevel : 11;
        string sources = Path.Combine(o.DataDirectory, "sources", "sentinel2");
        var cache = new RasterBlockCache(3L << 30);

        // The catalogue covers the coarsest tiles (whole tiles are built at every level).
        var coarse = TilesIn(region, minLevel).ToList();
        var box = (coarse.Min(t => t.West), coarse.Min(t => t.South), coarse.Max(t => t.East), coarse.Max(t => t.North));
        var timer = Stopwatch.StartNew();
        var items = Sentinel2Catalog.Search(box, o.From, o.To, o.MaxCloud, sources, o.Offline, CancellationToken.None);
        var ranked = Sentinel2Catalog.Rank(items, o.ScenesPerGranule)
            .Select(i => new Sentinel2Scene(i, Path.Combine(sources, "cogs"), o.Offline))
            .ToList();
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"Sentinel-2 L2A: {items.Count} acquisitions ≤ {o.MaxCloud}% cloud over {items.Select(i => i.Grid).Distinct().Count()} granules ({o.From:yyyy-MM-dd} – {o.To:yyyy-MM-dd}); using {ranked.Count} ({timer.Elapsed.TotalSeconds:0} s)"));
        foreach (var g in ranked.GroupBy(s => s.Item.Grid).OrderBy(g => g.Key))
            Console.WriteLine($"  {g.Key}: " + string.Join(", ", g.Select(s => string.Create(CultureInfo.InvariantCulture, $"{s.Item.Date:yyyy-MM-dd} ({s.Item.CloudCover:0.#}%)"))));

        long bytes = 0;
        int written = 0, failed = 0;
        for (int level = minLevel; level <= maxLevel; level++)
        {
            var levelTimer = Stopwatch.StartNew();
            var ids = TilesIn(region, level).ToList();
            int levelWritten = 0;
            Parallel.ForEach(ids, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, o.Threads / 2) }, id =>
            {
                string path = TerrainLayers.ImageryPath(o.DataDirectory, id);
                if (!o.Force && File.Exists(path))
                    return;
                try
                {
                    var rgb = new float[TerrainLayers.ImagerySize * TerrainLayers.ImagerySize * 3];
                    int filled = Sentinel2Mosaic.Build(id, TerrainLayers.ImagerySize, ranked, cache, rgb, CancellationToken.None);
                    int total = TerrainLayers.ImagerySize * TerrainLayers.ImagerySize;
                    if (filled < total)
                        FillFromParent(o.DataDirectory, id, rgb);
                    if (!FillHoles(rgb, TerrainLayers.ImagerySize))
                        return; // nothing at all here
                    var jpeg = EncodeJpeg(rgb, TerrainLayers.ImagerySize);
                    TerrainLayers.WriteAtomic(path, jpeg);
                    Interlocked.Add(ref bytes, jpeg.Length);
                    Interlocked.Increment(ref written);
                    Interlocked.Increment(ref levelWritten);
                }
                catch (Exception e) when (e is IOException or InvalidDataException or HttpRequestException or NotSupportedException)
                {
                    Interlocked.Increment(ref failed);
                    Console.Error.WriteLine($"  {id}: {e.Message}");
                }
            });
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"  level {level,2}: {levelWritten,4}/{ids.Count,4} tiles  {TileId.SpanDegrees(level) / TerrainLayers.ImagerySize * TileId.MetresPerDegree,6:0.0} m texels  {levelTimer.Elapsed.TotalSeconds,6:0} s"));
        }
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"Imagery: {written} tiles, {bytes / 1048576.0:0.0} MB ({(written > 0 ? bytes / written / 1024.0 : 0):0} KB/tile), {failed} failed, {timer.Elapsed.TotalMinutes:0.0} min."));
        return failed == 0 ? 0 : 1;
    }

    /// <summary><c>imagery-probe LAT LON</c>: the ranked acquisitions over a point with their reflectance, class and haze.</summary>
    private static int ImageryProbe(Options o)
    {
        var (lat, lon) = o.Point ?? throw new ArgumentException("imagery-probe needs LAT LON.");
        string sources = Path.Combine(o.DataDirectory, "sources", "sentinel2");
        var cache = new RasterBlockCache(1L << 30);
        var items = Sentinel2Catalog.Search((lon - 0.01, lat - 0.01, lon + 0.01, lat + 0.01), o.From, o.To, o.MaxCloud, sources, o.Offline, CancellationToken.None);
        foreach (var item in Sentinel2Catalog.Rank(items, o.ScenesPerGranule))
        {
            var scene = new Sentinel2Scene(item, Path.Combine(sources, "cogs"), o.Offline);
            var (e, n) = WingSim.Core.Geodesy.TransverseMercator.ToUtm(lat * Math.PI / 180, lon * Math.PI / 180, item.UtmZone, item.South);
            int scl = scene.Classify(e, n, 0, cache, CancellationToken.None, out bool cloud);
            scene.TrySample(e, n, 0, cache, CancellationToken.None, out float r, out float g, out float b);
            var haze = scene.Haze(cache, CancellationToken.None);
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"{item.Id} rank {item.Rank} cloud {item.CloudCover:0.0}% offset {item.Offset}  E {e:0} N {n:0}  SCL {scl}{(cloud ? " (cloud near)" : "")}  ρ = ({r:0.0000}, {g:0.0000}, {b:0.0000})  haze = ({haze.R:0.0000}, {haze.G:0.0000}, {haze.B:0.0000})"));
        }
        return 0;
    }

    /// <summary>Fills NaN texels from the parent tile's imagery (bilinear), if the parent exists.</summary>
    private static void FillFromParent(string dataDirectory, TileId id, float[] rgb)
    {
        if (id.Level == 0)
            return;
        string path = TerrainLayers.ImageryPath(dataDirectory, id.Parent);
        if (!File.Exists(path))
            return;
        var parent = DecodeJpeg(File.ReadAllBytes(path), out int size);
        int n = TerrainLayers.ImagerySize;
        double u0 = (id.X & 1) * 0.5, v0 = (id.Y & 1) * 0.5;
        for (int j = 0; j < n; j++)
        {
            double py = (v0 + (j + 0.5) / n * 0.5) * size - 0.5;
            for (int i = 0; i < n; i++)
            {
                int k = j * n + i;
                if (!float.IsNaN(rgb[k * 3]))
                    continue;
                double px = (u0 + (i + 0.5) / n * 0.5) * size - 0.5;
                int x0 = Math.Clamp((int)Math.Floor(px), 0, size - 2), y0 = Math.Clamp((int)Math.Floor(py), 0, size - 2);
                double fx = Math.Clamp(px - x0, 0, 1), fy = Math.Clamp(py - y0, 0, 1);
                for (int c = 0; c < 3; c++)
                {
                    double a = parent[(y0 * size + x0) * 3 + c], b = parent[(y0 * size + x0 + 1) * 3 + c];
                    double d = parent[((y0 + 1) * size + x0) * 3 + c], e = parent[((y0 + 1) * size + x0 + 1) * 3 + c];
                    rgb[k * 3 + c] = (float)((a * (1 - fx) + b * fx) * (1 - fy) + (d * (1 - fx) + e * fx) * fy);
                }
            }
        }
    }

    /// <summary>Fills remaining holes from their filled neighbours (grows inwards); false when the tile is empty.</summary>
    private static bool FillHoles(float[] rgb, int n)
    {
        int holes = 0;
        for (int k = 0; k < n * n; k++)
            holes += float.IsNaN(rgb[k * 3]) ? 1 : 0;
        if (holes == n * n)
            return false;
        var next = (float[])rgb.Clone();
        for (int pass = 0; holes > 0 && pass < 4 * n; pass++)
        {
            holes = 0;
            for (int j = 0; j < n; j++)
            {
                for (int i = 0; i < n; i++)
                {
                    int k = j * n + i;
                    if (!float.IsNaN(rgb[k * 3]))
                        continue;
                    float r = 0, g = 0, b = 0;
                    int count = 0;
                    for (int dy = -1; dy <= 1; dy++)
                    {
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            int x = i + dx, y = j + dy;
                            if (x < 0 || y < 0 || x >= n || y >= n || float.IsNaN(rgb[(y * n + x) * 3]))
                                continue;
                            int q = (y * n + x) * 3;
                            r += rgb[q];
                            g += rgb[q + 1];
                            b += rgb[q + 2];
                            count++;
                        }
                    }
                    if (count == 0)
                    {
                        holes++;
                        continue;
                    }
                    next[k * 3] = r / count;
                    next[k * 3 + 1] = g / count;
                    next[k * 3 + 2] = b / count;
                }
            }
            Array.Copy(next, rgb, rgb.Length);
        }
        return true;
    }

    private static byte[] EncodeJpeg(float[] rgb, int n)
    {
        var bytes = new byte[n * n * 3];
        for (int k = 0; k < bytes.Length; k++)
            bytes[k] = ImageryColour.LinearToSrgb8(rgb[k]);
        using var stream = new MemoryStream();
        new ImageWriter().WriteJpg(bytes, n, n, StbImageWriteSharp.ColorComponents.RedGreenBlue, stream, JpegQuality);
        return stream.ToArray();
    }

    /// <summary>Decodes an imagery JPEG to linear RGB floats.</summary>
    private static float[] DecodeJpeg(byte[] jpeg, out int size)
    {
        var image = ImageResult.FromMemory(jpeg, StbImageSharp.ColorComponents.RedGreenBlue);
        size = image.Width;
        var rgb = new float[image.Width * image.Height * 3];
        for (int k = 0; k < rgb.Length; k++)
            rgb[k] = ImageryColour.Srgb8ToLinear(image.Data[k]);
        return rgb;
    }

    /// <summary>
    /// <c>layers-preview</c>: stitches a layer of the built tiles of one level over a region into a PNG (imagery
    /// as sRGB; class as a legend palette; water distance; night lights).
    /// </summary>
    private static int LayersPreview(Options o)
    {
        var region = o.Region ?? throw new ArgumentException("layers-preview needs --region S,W,N,E.");
        int level = o.Level ?? throw new ArgumentException("layers-preview needs --level L.");
        string output = o.Output ?? throw new ArgumentException("layers-preview needs --out FILE.png.");
        bool imagery = o.Layer == "imagery";
        int texels = imagery ? TerrainLayers.ImagerySize : SurfaceTile.SizeFor(level);
        double spacing = TileId.SpanDegrees(level) / texels;
        int width = (int)Math.Ceiling((region.E - region.W) / spacing), height = (int)Math.Ceiling((region.N - region.S) / spacing);
        if ((long)width * height > 80_000_000)
            throw new ArgumentException("Preview too large: pick a coarser level or a smaller region.");
        var rgb = new byte[width * height * 3];
        var tiles = new Dictionary<TileId, object?>();
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                double lat = region.N - (y + 0.5) * spacing, lon = region.W + (x + 0.5) * spacing;
                var id = TileId.FromDegrees(level, lat, lon);
                if (!tiles.TryGetValue(id, out var tile))
                    tiles[id] = tile = LoadPreviewTile(o.DataDirectory, id, imagery);
                if (tile is null)
                    continue;
                int n = tile is SurfaceTile st ? st.Size : texels;   // a level-11 tile may still be a 512² version-2 file
                int i = Math.Clamp((int)((lon - id.West) / id.Span * n), 0, n - 1);
                int j = Math.Clamp((int)((id.North - lat) / id.Span * n), 0, n - 1);
                int k = (y * width + x) * 3;
                if (tile is byte[] srgb)
                {
                    rgb[k] = srgb[(j * n + i) * 3];
                    rgb[k + 1] = srgb[(j * n + i) * 3 + 1];
                    rgb[k + 2] = srgb[(j * n + i) * 3 + 2];
                }
                else if (tile is SurfaceTile s)
                {
                    var c = SurfacePreviewColour(s, i, j, o.Layer);
                    (rgb[k], rgb[k + 1], rgb[k + 2]) = c;
                }
            }
        }
        PngWriter.WriteRgb(output, width, height, rgb);
        Console.WriteLine($"Wrote {output} ({width}×{height}, level {level}, {o.Layer}).");
        return 0;
    }

    private static object? LoadPreviewTile(string dataDirectory, TileId id, bool imagery)
    {
        if (imagery)
        {
            string path = TerrainLayers.ImageryPath(dataDirectory, id);
            return File.Exists(path) ? ImageResult.FromMemory(File.ReadAllBytes(path), StbImageSharp.ColorComponents.RedGreenBlue).Data : null;
        }
        string surface = TerrainLayers.SurfacePath(dataDirectory, id);
        return File.Exists(surface) ? SurfaceTileCodec.Decode(File.ReadAllBytes(surface)) : null;
    }

    /// <summary>ESA WorldCover's legend colours, so previews read like the product's own maps.</summary>
    private static readonly (byte R, byte G, byte B)[] ClassColours =
    [
        (0, 0, 0), (0, 100, 0), (255, 187, 34), (255, 255, 76), (240, 150, 255), (250, 0, 0), (180, 180, 180),
        (240, 240, 240), (0, 100, 200), (0, 150, 160), (0, 207, 117), (250, 230, 160),
    ];

    private static (byte, byte, byte) SurfacePreviewColour(SurfaceTile s, int i, int j, string layer)
    {
        int k = (j * s.Size + i) * 4;
        switch (layer)
        {
            case "water":
            {
                byte w = s.Rgba[k];
                bool sea = s.Rgba[k + 1] % SurfaceTile.ClassScale >= SurfaceTile.SeaFlag / 2;
                return w >= 128 ? ((byte)0, (byte)(sea ? 60 : 140), (byte)(155 + (w - 128) * 100 / 127)) : ((byte)(w * 2), (byte)(w * 2), (byte)(w * 2));
            }
            case "streets":
            {
                byte b = s.Rgba[k + 2];
                if (b == SurfaceTile.NoRoads)
                    return (20, 20, 40);
                byte v = (byte)(255 * SurfaceTile.RoadCoverage(b));
                return (v, v, (byte)(v / 2));
            }
            case "lights":
            {
                double radiance = s.TexelMeanRadiance(i, j);
                byte v = (byte)Math.Clamp(255 * Math.Log10(1 + radiance) / 3, 0, 255);
                return (v, (byte)(v * 0.8), (byte)(v * 0.5));
            }
            default:
            {
                var c = ClassColours[Math.Min(ClassColours.Length - 1, s.Rgba[k + 1] / SurfaceTile.ClassScale)];
                return (c.R, c.G, c.B);
            }
        }
    }
}
