using System.Diagnostics;
using System.Globalization;
using StbImageSharp;
using WingSim.World.Terrain;
using WingSim.World.Terrain.Layers;

namespace WingSim.WorldGen;

/// <summary>
/// NASA Blue Marble: Next Generation, July 2004, base map (no relief shading, no bathymetry): eight JPEG tiles of
/// 21 600² pixels at 15″ (~460 m), each 90° × 90°, public domain (NASA Earth Observatory, Stöckli et al. 2005).
/// The base imagery of levels 4–6 where Sentinel-2 tiles are not baked (docs/WORLD_DATA.md §8.14).
/// <para>
/// July: the northern-hemisphere summer has the least seasonal snow over land (the snow of the Andes, the Alps
/// of New Zealand and Antarctica is mostly perennial); lying snow comes from the weather on top of it. The
/// relief-shaded variants (<c>world.topo.*</c>) are not used: the terrain is lit by the renderer.
/// </para>
/// </summary>
internal sealed class BlueMarble
{
    public static readonly Uri BaseUri = new("https://assets.science.nasa.gov/content/dam/science/esd/eo/images/bmng/bmng-base/july/");

    public const int Size = 21600;
    public const double PixelsPerDegree = 240;

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(20) };

    private BlueMarble(int column, int row, byte[] rgb)
    {
        Column = column;
        Row = row;
        Rgb = rgb;
    }

    /// <summary>0 = A (from 180° W) … 3 = D.</summary>
    public int Column { get; }

    /// <summary>0 = north (90° N – 0), 1 = south.</summary>
    public int Row { get; }

    public byte[] Rgb { get; }

    public double West => -180 + 90 * Column;
    public double North => 90 - 90 * Row;

    public static string FileName(int column, int row) =>
        string.Create(CultureInfo.InvariantCulture, $"world.200407.3x21600x21600.{(char)('A' + column)}{row + 1}.jpg");

    /// <summary>The tile containing a point.</summary>
    public static (int Column, int Row) TileOf(double latitudeDeg, double longitudeDeg) =>
        (Math.Clamp((int)Math.Floor((longitudeDeg + 180) / 90), 0, 3), latitudeDeg >= 0 ? 0 : 1);

    /// <summary>Downloads a tile once (to a <c>.part</c> file, renamed when complete) and decodes it (1.4 GB of RGB).</summary>
    public static BlueMarble Load(string dataDirectory, int column, int row, bool offline)
    {
        string directory = Path.Combine(dataDirectory, "sources", "bluemarble");
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, FileName(column, row));
        if (!File.Exists(path))
        {
            if (offline)
                throw new IOException($"{FileName(column, row)} is not downloaded (offline).");
            Download(new Uri(BaseUri, FileName(column, row)), path);
        }
        using var stream = File.OpenRead(path);
        var image = ImageResult.FromStream(stream, ColorComponents.RedGreenBlue);
        if (image.Width != Size || image.Height != Size)
            throw new InvalidDataException($"{path}: {image.Width} × {image.Height}, expected {Size}².");
        return new BlueMarble(column, row, image.Data);
    }

    private static void Download(Uri uri, string path)
    {
        string part = path + ".part";
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                Console.WriteLine($"  downloading {uri}");
                using (var response = Http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead).GetAwaiter().GetResult())
                {
                    response.EnsureSuccessStatusCode();
                    using var input = response.Content.ReadAsStream();
                    using var output = File.Create(part);
                    input.CopyTo(output);
                }
                File.Move(part, path, true);
                return;
            }
            catch (Exception e) when (e is HttpRequestException or IOException or TaskCanceledException && attempt < 5)
            {
                Console.Error.WriteLine($"  {uri}: {e.Message}; retrying");
                Thread.Sleep(TimeSpan.FromSeconds(5 * attempt));
            }
        }
    }

    /// <summary>
    /// Mean linear RGB (sRGB-decoded, before the albedo calibration) over a box of <paramref name="taps"/>²
    /// bilinear samples spanning <paramref name="sizeDeg"/> around a point inside this tile.
    /// </summary>
    public (float R, float G, float B) Sample(double latitudeDeg, double longitudeDeg, double sizeDeg, int taps)
    {
        float r = 0, g = 0, b = 0;
        for (int v = 0; v < taps; v++)
        {
            double lat = latitudeDeg + ((v + 0.5) / taps - 0.5) * sizeDeg;
            for (int u = 0; u < taps; u++)
            {
                double lon = longitudeDeg + ((u + 0.5) / taps - 0.5) * sizeDeg;
                double x = Math.Clamp((lon - West) * PixelsPerDegree - 0.5, 0, Size - 1.001);
                double y = Math.Clamp((North - lat) * PixelsPerDegree - 0.5, 0, Size - 1.001);
                int i = (int)x, j = (int)y;
                float fx = (float)(x - i), fy = (float)(y - j);
                long k00 = ((long)j * Size + i) * 3, k01 = k00 + (long)Size * 3;
                for (int c = 0; c < 3; c++)
                {
                    float top = Linear[Rgb[k00 + c]] * (1 - fx) + Linear[Rgb[k00 + 3 + c]] * fx;
                    float bottom = Linear[Rgb[k01 + c]] * (1 - fx) + Linear[Rgb[k01 + 3 + c]] * fx;
                    float value = top * (1 - fy) + bottom * fy;
                    if (c == 0) r += value; else if (c == 1) g += value; else b += value;
                }
            }
        }
        float n = taps * taps;
        return (r / n, g / n, b / n);
    }

    private static readonly float[] Linear = BuildLinear();

    private static float[] BuildLinear()
    {
        var table = new float[256];
        for (int v = 0; v < 256; v++)
            table[v] = ImageryColour.Srgb8ToLinear((byte)v);
        return table;
    }
}

public static partial class Program
{
    /// <summary>
    /// <c>basemap</c>: imagery tiles of levels 4–6 from Blue Marble NG, one 90° source tile at a time (each output
    /// tile lies inside one). Existing tiles (Sentinel-2, or an earlier run) are kept, so the command is
    /// idempotent and resumes where it stopped. Level 4 is written everywhere (it is what the open ocean binds);
    /// levels 5–6 only where the surface layer has land. The tiles it wrote are listed in <c>imagery/basemap.list</c>:
    /// <c>--force</c> rewrites those (after a new colour calibration) and never a Sentinel-2 tile.
    /// </summary>
    private static int BaseMap(Options o)
    {
        var region = o.Region ?? (-90, -180, 90, 180);
        int minLevel = o.LevelsGiven ? o.MinLevel : 4, maxLevel = o.LevelsGiven ? o.MaxLevel : 6;
        var timer = Stopwatch.StartNew();
        string manifestPath = Path.Combine(o.DataDirectory, "imagery", "basemap.list");
        var ours = File.Exists(manifestPath)
            ? File.ReadLines(manifestPath).Where(l => l.Length > 0).Select(WingSim.World.Terrain.TileId.Parse).ToHashSet()
            : [];
        var manifest = new System.Collections.Concurrent.ConcurrentBag<TileId>();
        long bytes = 0;
        int written = 0, ocean = 0, failed = 0;
        for (int row = 0; row < 2; row++)
        {
            for (int column = 0; column < 4; column++)
            {
                double west = -180 + 90 * column, north = 90 - 90 * row;
                if (region.E <= west || region.W >= west + 90 || region.S >= north || region.N <= north - 90)
                    continue;
                var ids = new List<TileId>();
                for (int level = minLevel; level <= maxLevel; level++)
                {
                    foreach (var id in TilesIn(region, level))
                    {
                        if (id.West >= west - 1e-9 && id.East <= west + 90 + 1e-9 && id.South >= north - 90 - 1e-9 && id.North <= north + 1e-9
                            && (!File.Exists(TerrainLayers.ImageryPath(o.DataDirectory, id)) || (o.Force && ours.Contains(id))))
                            ids.Add(id);
                    }
                }
                if (ids.Count == 0)
                    continue;
                var sourceTimer = Stopwatch.StartNew();
                var source = BlueMarble.Load(o.DataDirectory, column, row, o.Offline);
                Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                    $"  {BlueMarble.FileName(column, row)}: decoded in {sourceTimer.Elapsed.TotalSeconds:0} s, {ids.Count} tiles to build"));
                Parallel.ForEach(ids, new ParallelOptions { MaxDegreeOfParallelism = o.Threads }, id =>
                {
                    try
                    {
                        if (id.Level > 4 && AllSea(o.DataDirectory, id))
                        {
                            // Open sea (an earlier run, before the surface layer existed, may have written it).
                            if (ours.Contains(id))
                                File.Delete(TerrainLayers.ImageryPath(o.DataDirectory, id));
                            Interlocked.Increment(ref ocean);
                            return;
                        }
                        var rgb = BaseMapTile(source, id);
                        var jpeg = EncodeJpeg(rgb, TerrainLayers.ImagerySize);
                        TerrainLayers.WriteAtomic(TerrainLayers.ImageryPath(o.DataDirectory, id), jpeg);
                        manifest.Add(id);
                        Interlocked.Add(ref bytes, jpeg.Length);
                        Interlocked.Increment(ref written);
                    }
                    catch (Exception e) when (e is IOException or InvalidDataException)
                    {
                        Interlocked.Increment(ref failed);
                        Console.Error.WriteLine($"  {id}: {e.Message}");
                    }
                });
                ours.UnionWith(manifest);
                File.WriteAllLines(manifestPath, ours.Select(t => t.ToString()).Order(StringComparer.Ordinal));
                Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                    $"  {BlueMarble.FileName(column, row)}: done ({written} written so far, {timer.Elapsed.TotalMinutes:0.0} min)"));
            }
        }
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"Base map: {written} tiles, {bytes / 1048576.0:0.0} MB ({(written > 0 ? bytes / written / 1024.0 : 0):0} KB/tile), {ocean} open-sea tiles skipped, {failed} failed, {timer.Elapsed.TotalMinutes:0.0} min."));
        return failed == 0 ? 0 : 1;
    }

    /// <summary>One imagery tile from Blue Marble NG, linear albedo: a box filter of the texel footprint.</summary>
    private static float[] BaseMapTile(BlueMarble source, TileId id)
    {
        const int n = TerrainLayers.ImagerySize;
        double texel = id.Span / n;
        int taps = Math.Clamp((int)Math.Ceiling(texel * BlueMarble.PixelsPerDegree), 1, 4);
        var rgb = new float[n * n * 3];
        for (int j = 0; j < n; j++)
        {
            double lat = id.North - (j + 0.5) * texel;
            for (int i = 0; i < n; i++)
            {
                var (r, g, b) = source.Sample(lat, id.West + (i + 0.5) * texel, texel, taps);
                (r, g, b) = BlueMarbleColour.ToAlbedo(r, g, b);
                int k = (j * n + i) * 3;
                rgb[k] = r;
                rgb[k + 1] = g;
                rgb[k + 2] = b;
            }
        }
        return rgb;
    }

    /// <summary>True when the tile's surface layer exists and is open sea everywhere (no land, no shore within reach).</summary>
    private static bool AllSea(string dataDirectory, TileId id)
    {
        string path = TerrainLayers.SurfacePath(dataDirectory, id);
        if (!File.Exists(path))
            return false;
        var tile = SurfaceTileCodec.Decode(File.ReadAllBytes(path));
        for (int k = 0; k < tile.Rgba.Length; k += 4)
        {
            if (tile.Rgba[k] < 255 || tile.Rgba[k + 1] % SurfaceTile.ClassScale < SurfaceTile.SeaFlag / 2)
                return false;
        }
        return true;
    }

    /// <summary>
    /// <c>basemap-calibrate</c>: pairs Blue Marble pixels with the Sentinel-2 albedo of the level-7 imagery tiles
    /// already built (averaged over each 15″ pixel) and fits albedo = a · v^γ per channel (v = sRGB-decoded Blue
    /// Marble value) by quantile matching over land: the 2nd … 98th percentiles of both, least squares in
    /// log–log. Quantiles rather than a regression of one on the other: the two composites are years apart, and
    /// that scatter would flatten a regression (errors in the variables), whereas the base map has to reproduce the
    /// Sentinel-2 distribution of colours so that the two meet without a step.
    /// </summary>
    private static int BaseMapCalibrate(Options o)
    {
        const int level = 7;
        string root = Path.Combine(o.DataDirectory, "imagery", level.ToString(CultureInfo.InvariantCulture));
        var tiles = Directory.Exists(root)
            ? Directory.EnumerateFiles(root, "*.jpg", SearchOption.AllDirectories)
                .Select(p => new TileId(level, int.Parse(Path.GetFileName(Path.GetDirectoryName(p)!), CultureInfo.InvariantCulture),
                    int.Parse(Path.GetFileNameWithoutExtension(p), CultureInfo.InvariantCulture)))
                .Where(t => o.Region is not { } r || (t.North > r.S && t.South < r.N && t.East > r.W && t.West < r.E))
                .ToList()
            : [];
        if (tiles.Count == 0)
            throw new ArgumentException($"No level-{level} imagery tiles under {root}.");
        var marble = new[] { new List<float>(), new List<float>(), new List<float>(), new List<float>() };
        var sentinel = new[] { new List<float>(), new List<float>(), new List<float>(), new List<float>() };
        foreach (var group in tiles.GroupBy(t => BlueMarble.TileOf(t.North - t.Span / 2, t.West + t.Span / 2)))
        {
            var source = BlueMarble.Load(o.DataDirectory, group.Key.Column, group.Key.Row, o.Offline);
            foreach (var id in group)
            {
                var rgb = DecodeJpeg(File.ReadAllBytes(TerrainLayers.ImageryPath(o.DataDirectory, id)), out int n);
                double texel = id.Span / n;
                int per = (int)Math.Round(1 / BlueMarble.PixelsPerDegree / texel); // Sentinel-2 texels per Blue Marble pixel (3 at level 7)
                for (int j = 0; j + per <= n; j += per)
                {
                    for (int i = 0; i + per <= n; i += per)
                    {
                        double lat = id.North - (j + per / 2.0) * texel, lon = id.West + (i + per / 2.0) * texel;
                        var bm = source.Sample(lat, lon, per * texel, 3);
                        if (bm.R < 0.004f && bm.G < 0.006f)
                            continue; // Blue Marble water (the sea is a flat dark blue)
                        double y = 0;
                        for (int c = 0; c < 3; c++)
                        {
                            double sum = 0;
                            for (int b = 0; b < per; b++)
                                for (int a = 0; a < per; a++)
                                    sum += rgb[((j + b) * n + i + a) * 3 + c];
                            y += (c == 0 ? 0.2126 : c == 1 ? 0.7152 : 0.0722) * sum / (per * per);
                            marble[c].Add(c == 0 ? bm.R : c == 1 ? bm.G : bm.B);
                            sentinel[c].Add((float)(sum / (per * per)));
                        }
                        marble[3].Add(0.2126f * bm.R + 0.7152f * bm.G + 0.0722f * bm.B);
                        sentinel[3].Add((float)y);
                    }
                }
            }
        }
        string[] names = ["red", "green", "blue", "luminance"];
        Console.WriteLine($"{marble[0].Count} land pixels from {tiles.Count} level-{level} tiles");
        for (int c = 0; c < 4; c++)
        {
            marble[c].Sort();
            sentinel[c].Sort();
            double sw = 0, sx = 0, sy = 0, sxx = 0, sxy = 0;
            var line = new System.Text.StringBuilder();
            for (int q = 2; q <= 98; q += 2)
            {
                double v = marble[c][marble[c].Count * q / 100], albedo = sentinel[c][sentinel[c].Count * q / 100];
                if (q % 8 == 2)
                    line.Append(string.Create(CultureInfo.InvariantCulture, $" p{q}: {v:0.0000}→{albedo:0.0000}"));
                if (v <= 0 || albedo <= 0)
                    continue;
                double x = Math.Log(v), y = Math.Log(albedo);
                sw += 1; sx += x; sy += y; sxx += x * x; sxy += x * y;
            }
            double gamma = (sw * sxy - sx * sy) / (sw * sxx - sx * sx);
            double scale = Math.Exp((sy - gamma * sx) / sw);
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{names[c]}: albedo = {scale:0.0000} · v^{gamma:0.000}"));
            Console.WriteLine("  " + line);
        }
        return 0;
    }

    /// <summary>
    /// <c>summits</c>: the surveyed summits of <c>sources/summits/*.csv</c> (optionally inside a region) and the
    /// correction each gets (DEM maximum, foot, deficit), so the effect is visible before tiles are rebuilt.
    /// </summary>
    private static int Summits(Options o)
    {
        var store = o.CreateStore();
        if (store.Builder is not WingSim.World.Terrain.Sources.TerrainTileBuilder { Summits: { } summits })
        {
            Console.WriteLine("No summits (sources/summits/*.csv).");
            return 0;
        }
        var list = WingSim.World.Terrain.Sources.SummitCorrections.Load(o.DataDirectory);
        int corrected = 0, inside = 0;
        for (int k = 0; k < list.Count; k++)
        {
            var s = list[k];
            if (o.Region is { } r && (s.Latitude < r.S || s.Latitude > r.N || s.Longitude < r.W || s.Longitude > r.E))
                continue;
            inside++;
            if (summits.CorrectionOf(k) is not { } c)
                continue;
            corrected++;
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"  {s.Name,-32} {s.Latitude,10:0.00000} {s.Longitude,10:0.00000}  surveyed {s.Elevation,6:0} m  DEM {c.Maximum,6:0} m  foot {c.Base,5:0} m  +{c.Deficit:0} m"));
        }
        Console.WriteLine($"{corrected} of {inside} summits corrected.");
        return 0;
    }
}
