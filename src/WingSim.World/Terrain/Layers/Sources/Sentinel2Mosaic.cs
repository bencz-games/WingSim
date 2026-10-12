using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;
using WingSim.World.Terrain.Sources;

namespace WingSim.World.Terrain.Layers.Sources;

/// <summary>
/// One Sentinel-2 L2A acquisition opened for reading: the three visible 10 m bands and the 20 m scene
/// classification (SCL), each a UTM Cloud-Optimized GeoTIFF read block by block over HTTP. Overview
/// <c>o</c> of the bands has 10·2^o m pixels; the SCL's overview <c>o − 1</c> matches it.
/// </summary>
public sealed class Sentinel2Scene
{
    private readonly string _cacheRoot;
    private readonly bool _offline;
    private readonly Lazy<TiffFile> _red, _green, _blue, _scl;
    private (float R, float G, float B)? _haze;
    private readonly object _hazeLock = new();

    public Sentinel2Scene(Sentinel2Item item, string cacheRoot, bool offline)
    {
        ArgumentNullException.ThrowIfNull(item);
        Item = item;
        _cacheRoot = cacheRoot;
        _offline = offline;
        _red = Open(item.Red);
        _green = Open(item.Green);
        _blue = Open(item.Blue);
        _scl = Open(item.Scl);
    }

    public Sentinel2Item Item { get; }

    private Lazy<TiffFile> Open(Uri uri) =>
        new(() => Sentinel2Catalog.OpenCog(uri, _cacheRoot, _offline, CancellationToken.None), LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>SCL classes kept in the mosaic: dark areas, vegetation, bare soil, water, unclassified, snow.</summary>
    public static bool IsClear(int scl) => scl is 2 or 4 or 5 or 6 or 7 or 11;

    /// <summary>SCL classes that are cloud, cirrus or cloud shadow.</summary>
    public static bool IsCloudy(int scl) => scl is 3 or 8 or 9 or 10;

    /// <summary>Number of band overviews (0 = 10 m … 4 = 160 m).</summary>
    public int Overviews => _red.Value.Images.Count;

    /// <summary>Pixel size of band overview <paramref name="overview"/>, m.</summary>
    public double PixelSize(int overview)
    {
        var f = _red.Value;
        return f.PixelScale.X * f.Images[0].Width / f.Images[Math.Min(overview, f.Images.Count - 1)].Width;
    }

    /// <summary>
    /// Reflectances (red, green, blue, BOA) at a UTM point by bilinear interpolation in a band overview; false
    /// outside the granule or on no-data.
    /// </summary>
    public bool TrySample(double easting, double northing, int overview, RasterBlockCache cache, CancellationToken cancellation, out float r, out float g, out float b)
    {
        r = g = b = 0;
        if (!Position(_red.Value, easting, northing, overview, out var image, out double col, out double row))
            return false;
        int c0 = (int)Math.Floor(col), r0 = (int)Math.Floor(row);
        double fx = col - c0, fy = row - r0;
        c0 = Math.Clamp(c0, 0, image.Width - 2);
        r0 = Math.Clamp(r0, 0, image.Height - 2);
        Span<float> v = stackalloc float[4];
        Span<float> outputs = stackalloc float[3];
        var files = (_red.Value, _green.Value, _blue.Value);
        for (int band = 0; band < 3; band++)
        {
            var file = band == 0 ? files.Item1 : band == 1 ? files.Item2 : files.Item3;
            var img = file.Images[Math.Min(overview, file.Images.Count - 1)];
            v[0] = Pixel(img, c0, r0, cache, cancellation);
            v[1] = Pixel(img, c0 + 1, r0, cache, cancellation);
            v[2] = Pixel(img, c0, r0 + 1, cache, cancellation);
            v[3] = Pixel(img, c0 + 1, r0 + 1, cache, cancellation);
            if (v[0] == 0 || v[1] == 0 || v[2] == 0 || v[3] == 0)
                return false; // no-data (outside the swath)
            double dn = (v[0] * (1 - fx) + v[1] * fx) * (1 - fy) + (v[2] * (1 - fx) + v[3] * fx) * fy;
            outputs[band] = (float)(dn * Item.Scale + Item.Offset);
        }
        (r, g, b) = (outputs[0], outputs[1], outputs[2]);
        return true;
    }

    /// <summary>
    /// Scene class at a UTM point (nearest SCL pixel of the overview matching band overview <paramref name="overview"/>),
    /// and whether any pixel of its 3 × 3 neighbourhood is cloud or shadow (cloud edges are under-segmented).
    /// Returns 0 outside the granule.
    /// </summary>
    public int Classify(double easting, double northing, int overview, RasterBlockCache cache, CancellationToken cancellation, out bool cloudNearby)
    {
        cloudNearby = false;
        var file = _scl.Value;
        int o = Math.Clamp(overview - 1, 0, file.Images.Count - 1);
        if (!Position(file, easting, northing, o, out var image, out double col, out double row))
            return 0;
        int c = (int)Math.Round(col), r = (int)Math.Round(row);
        if (c < 0 || r < 0 || c >= image.Width || r >= image.Height)
            return 0;
        int centre = (int)Pixel(image, c, r, cache, cancellation);
        for (int dy = -1; dy <= 1 && !cloudNearby; dy++)
        {
            for (int dx = -1; dx <= 1; dx++)
            {
                int cc = c + dx, rr = r + dy;
                if (cc >= 0 && rr >= 0 && cc < image.Width && rr < image.Height && IsCloudy((int)Pixel(image, cc, rr, cache, cancellation)))
                {
                    cloudNearby = true;
                    break;
                }
            }
        }
        return centre;
    }

    /// <summary>
    /// The blocks a UTM box needs in band overview <paramref name=overview/>: the three bands (when
    /// <paramref name=bands/>) and the matching SCL overview. Reading them up front, many at once, is what makes
    /// the download fast: a single S3 connection from far away carries ~0.2 MB/s.
    /// </summary>
    public void AddBlocks(double minE, double minN, double maxE, double maxN, int overview, bool bands, List<(TiffImage Image, int X, int Y)> blocks)
    {
        ArgumentNullException.ThrowIfNull(blocks);
        if (bands)
        {
            foreach (var file in (ReadOnlySpan<TiffFile>)[_red.Value, _green.Value, _blue.Value])
                AddBlocks(file, Math.Min(overview, file.Images.Count - 1), minE, minN, maxE, maxN, 1, blocks);
        }
        var scl = _scl.Value;
        AddBlocks(scl, Math.Clamp(overview - 1, 0, scl.Images.Count - 1), minE, minN, maxE, maxN, 2, blocks);
    }

    private static void AddBlocks(TiffFile file, int overview, double minE, double minN, double maxE, double maxN, int marginPixels,
        List<(TiffImage Image, int X, int Y)> blocks)
    {
        var image = file.Images[overview];
        var (x0, y0) = Origin(file);
        double pixel = file.PixelScale.X * file.Images[0].Width / image.Width;
        int c0 = Math.Max(0, (int)((minE - x0) / pixel) - marginPixels), c1 = Math.Min(image.Width - 1, (int)((maxE - x0) / pixel) + marginPixels);
        int r0 = Math.Max(0, (int)((y0 - maxN) / pixel) - marginPixels), r1 = Math.Min(image.Height - 1, (int)((y0 - minN) / pixel) + marginPixels);
        if (c0 > c1 || r0 > r1)
            return;
        for (int by = r0 / image.BlockHeight; by <= r1 / image.BlockHeight; by++)
        {
            for (int bx = c0 / image.BlockWidth; bx <= c1 / image.BlockWidth; bx++)
                blocks.Add((image, bx, by));
        }
    }

    /// <summary>The blocks of the coarsest overview the haze estimate reads.</summary>
    public void AddHazeBlocks(List<(TiffImage Image, int X, int Y)> blocks)
    {
        ArgumentNullException.ThrowIfNull(blocks);
        foreach (var file in (ReadOnlySpan<TiffFile>)[_red.Value, _green.Value, _blue.Value, _scl.Value])
        {
            var image = file.Images[^1];
            for (int by = 0; by < image.BlocksDown; by++)
            {
                for (int bx = 0; bx < image.BlocksAcross; bx++)
                    blocks.Add((image, bx, by));
            }
        }
    }

    /// <summary>Downloads and decodes blocks into the cache, many at once.</summary>
    public static void Prefetch(List<(TiffImage Image, int X, int Y)> blocks, RasterBlockCache cache, int parallelism, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(blocks);
        ArgumentNullException.ThrowIfNull(cache);
        Parallel.ForEach(blocks.Distinct(), new ParallelOptions { MaxDegreeOfParallelism = parallelism, CancellationToken = cancellation }, b =>
        {
            try
            {
                cache.Get(b.Image, b.X, b.Y, cancellation);
            }
            catch (Exception e) when (e is IOException or HttpRequestException or InvalidDataException)
            {
                // Left for the sampler, which treats an unreadable block like missing data.
            }
        });
    }

    /// <summary>
    /// Residual haze of the scene (<see cref="ImageryColour.EstimateHaze"/>) from its coarsest overview's clear land
    /// pixels (vegetation and bare soil): one small read per band.
    /// </summary>
    public (float R, float G, float B) Haze(RasterBlockCache cache, CancellationToken cancellation)
    {
        lock (_hazeLock)
        {
            if (_haze is { } known)
                return known;
            var red = new List<float>();
            var green = new List<float>();
            var blue = new List<float>();
            var sclFile = _scl.Value;
            var sclImage = sclFile.Images[^1];
            int overview = Overviews - 1;
            var redImage = _red.Value.Images[overview];
            double sclPixel = sclFile.PixelScale.X * sclFile.Images[0].Width / sclImage.Width;
            double bandPixel = PixelSize(overview);
            var (x0, y0) = Origin(sclFile);
            for (int row = 0; row < sclImage.Height; row++)
            {
                for (int col = 0; col < sclImage.Width; col++)
                {
                    int s = (int)Pixel(sclImage, col, row, cache, cancellation);
                    if (s is not (4 or 5))
                        continue;
                    double e = x0 + (col + 0.5) * sclPixel, n = y0 - (row + 0.5) * sclPixel;
                    int bc = (int)((e - x0) / bandPixel), br = (int)((y0 - n) / bandPixel);
                    if (bc >= redImage.Width || br >= redImage.Height)
                        continue;
                    float r = Pixel(redImage, bc, br, cache, cancellation);
                    float g = Pixel(_green.Value.Images[overview], bc, br, cache, cancellation);
                    float b = Pixel(_blue.Value.Images[overview], bc, br, cache, cancellation);
                    if (r == 0 || g == 0 || b == 0)
                        continue;
                    red.Add((float)(r * Item.Scale + Item.Offset));
                    green.Add((float)(g * Item.Scale + Item.Offset));
                    blue.Add((float)(b * Item.Scale + Item.Offset));
                }
            }
            var haze = ImageryColour.EstimateHaze(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(red),
                System.Runtime.InteropServices.CollectionsMarshal.AsSpan(green), System.Runtime.InteropServices.CollectionsMarshal.AsSpan(blue));
            _haze = haze;
            return haze;
        }
    }

    private static (double X, double Y) Origin(TiffFile file)
    {
        var tp = file.Tiepoint;
        var (sx, sy) = file.PixelScale;
        return (tp.X - tp.I * sx, tp.Y + tp.J * sy);
    }

    private static bool Position(TiffFile file, double easting, double northing, int overview, out TiffImage image, out double col, out double row)
    {
        image = file.Images[Math.Min(overview, file.Images.Count - 1)];
        var (x0, y0) = Origin(file);
        double pixel = file.PixelScale.X * file.Images[0].Width / image.Width;
        col = (easting - x0) / pixel - 0.5;
        row = (y0 - northing) / pixel - 0.5;
        return col >= -0.5 && row >= -0.5 && col <= image.Width - 0.5 && row <= image.Height - 0.5;
    }

    private static float Pixel(TiffImage image, int col, int row, RasterBlockCache cache, CancellationToken cancellation)
    {
        int bx = col / image.BlockWidth, by = row / image.BlockHeight;
        var block = cache.Get(image, bx, by, cancellation);
        return block[(row - by * image.BlockHeight) * image.BlockWidth + (col - bx * image.BlockWidth)];
    }
}

/// <summary>
/// Cloud-free Sentinel-2 mosaic of one imagery tile (docs/WORLD_DATA.md §8.2): for every texel, the best-ranked
/// acquisition (<see cref="Sentinel2Item.Score"/>) whose scene classification says clear ground there, with a
/// one-pixel guard band around clouds and their shadows; where none is clear, the least cloudy observation;
/// where no granule has data, a hole (NaN) for the caller to fill from the parent tile. The overview read is
/// the finest whose pixels are not much smaller than the texels (10 m at level 11, 160 m from level 7 up), so
/// a coarse tile costs a few hundred kilobytes per granule. Colour: <see cref="ImageryColour"/>.
/// </summary>
public static class Sentinel2Mosaic
{
    /// <summary>Granule raster spacing used to pick the overview, m (texel ≥ 0.83 × pixel).</summary>
    private const double OverviewTolerance = 1.2;

    /// <summary>Concurrent block downloads per tile.</summary>
    public static int PrefetchParallelism { get; set; } = 24;

    /// <summary>
    /// Builds the linear albedo (RGB, row-major from the north-west, <paramref name="size"/>² texels, NaN = hole) of
    /// a tile from scenes ranked best first. Returns the number of texels filled.
    /// </summary>
    public static int Build(TileId id, int size, IReadOnlyList<Sentinel2Scene> ranked, RasterBlockCache cache, float[] rgb, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(ranked);
        ArgumentNullException.ThrowIfNull(rgb);
        Array.Fill(rgb, float.NaN);
        double texelMetres = id.Span / size * TileId.MetresPerDegree * Math.Max(0.2, Math.Cos(id.CentreLatitude * MathUtil.DegToRad));
        var scenes = new List<(Sentinel2Scene Scene, int Overview, float[] E, float[] N, (float R, float G, float B) Haze)>();
        foreach (var scene in ranked)
        {
            var b = scene.Item.Bounds;
            if (b.East < id.West || b.West > id.East || b.North < id.South || b.South > id.North)
                continue;
            int overview = 0;
            try
            {
                while (overview + 1 < scene.Overviews && scene.PixelSize(overview + 1) <= texelMetres * OverviewTolerance)
                    overview++;
            }
            catch (Exception e) when (e is IOException or InvalidDataException or HttpRequestException)
            {
                continue;
            }
            var (east, north) = UtmGrid(id, size, scene.Item.UtmZone, scene.Item.South);
            scenes.Add((scene, overview, east, north, default));
        }
        if (scenes.Count == 0)
            return 0;

        // Fetch what the texel loop will read, in parallel: haze overviews and SCL of every candidate, bands of
        // the best candidate of each granule (the others are read lazily where it is cloudy).
        var blocks = new List<(TiffImage Image, int X, int Y)>();
        var granules = new HashSet<string>();
        foreach (var (scene, overview, east, north, _) in scenes)
        {
            float minE = float.MaxValue, minN = float.MaxValue, maxE = float.MinValue, maxN = float.MinValue;
            for (int k = 0; k < east.Length; k += 97)
            {
                minE = Math.Min(minE, east[k]);
                maxE = Math.Max(maxE, east[k]);
                minN = Math.Min(minN, north[k]);
                maxN = Math.Max(maxN, north[k]);
            }
            minE = Math.Min(minE, Math.Min(east[0], east[^1]));
            maxE = Math.Max(maxE, Math.Max(east[size - 1], east[^size]));
            minN = Math.Min(minN, Math.Min(north[^1], north[^size]));
            maxN = Math.Max(maxN, Math.Max(north[0], north[size - 1]));
            try
            {
                scene.AddHazeBlocks(blocks);
                scene.AddBlocks(minE, minN, maxE, maxN, overview, granules.Add(scene.Item.Grid), blocks);
            }
            catch (Exception e) when (e is IOException or InvalidDataException or HttpRequestException)
            {
                // Unreachable scene: the texel loop skips it.
            }
        }
        Sentinel2Scene.Prefetch(blocks, cache, PrefetchParallelism, cancellation);
        for (int s = 0; s < scenes.Count; s++)
            scenes[s] = scenes[s] with { Haze = scenes[s].Scene.Haze(cache, cancellation) };

        int filled = 0;
        Parallel.For(0, size, new ParallelOptions { CancellationToken = cancellation, MaxDegreeOfParallelism = 4 }, j =>
        {
            int rowFilled = 0;
            for (int i = 0; i < size; i++)
            {
                int k = j * size + i;
                int fallback = -1, fallbackRank = int.MaxValue;
                bool done = false;
                for (int s = 0; s < scenes.Count && !done; s++)
                {
                    var (scene, overview, east, north, _) = scenes[s];
                    double e = east[k], n = north[k];
                    int scl = scene.Classify(e, n, overview, cache, cancellation, out bool cloudNearby);
                    if (scl == 0)
                        continue;
                    if (Sentinel2Scene.IsClear(scl) && !cloudNearby)
                    {
                        done = Take(scenes[s], k, e, n, rgb, cache, cancellation);
                        continue;
                    }
                    // Not clear: remember the least bad observation (shadow and thin cirrus before cloud).
                    int rank = scl is 3 or 10 ? 1 : Sentinel2Scene.IsClear(scl) ? 0 : 2;
                    if (rank < fallbackRank)
                    {
                        fallbackRank = rank;
                        fallback = s;
                    }
                }
                if (!done && fallback >= 0)
                {
                    var f = scenes[fallback];
                    done = Take(f, k, f.E[k], f.N[k], rgb, cache, cancellation);
                }
                if (done)
                    rowFilled++;
            }
            Interlocked.Add(ref filled, rowFilled);
        });
        return filled;
    }

    private static bool Take((Sentinel2Scene Scene, int Overview, float[] E, float[] N, (float R, float G, float B) Haze) s, int k, double e, double n,
        float[] rgb, RasterBlockCache cache, CancellationToken cancellation)
    {
        if (!s.Scene.TrySample(e, n, s.Overview, cache, cancellation, out float r, out float g, out float b))
            return false;
        rgb[k * 3] = ImageryColour.ToAlbedo(r, s.Haze.R);
        rgb[k * 3 + 1] = ImageryColour.ToAlbedo(g, s.Haze.G);
        rgb[k * 3 + 2] = ImageryColour.ToAlbedo(b, s.Haze.B);
        return true;
    }

    /// <summary>
    /// UTM coordinates of every texel centre in a zone, exact on a 17 × 17 lattice and bilinear between (the
    /// projection is smooth: < 1 cm error over a level-11 tile, sub-pixel at the coarsest levels).
    /// Stored as offsets in float relative to nothing would lose precision, so they are absolute but float
    /// precision (0.5 m at 7 000 km northing) is ample for 10 m pixels.
    /// </summary>
    public static (float[] East, float[] North) UtmGrid(TileId id, int size, int zone, bool south)
    {
        const int lattice = 16;
        var le = new double[(lattice + 1) * (lattice + 1)];
        var ln = new double[le.Length];
        for (int b = 0; b <= lattice; b++)
        {
            double lat = (id.North - id.Span * b / lattice) * MathUtil.DegToRad;
            for (int a = 0; a <= lattice; a++)
            {
                double lon = (id.West + id.Span * a / lattice) * MathUtil.DegToRad;
                var (e, n) = TransverseMercator.ToUtm(lat, lon, zone, south);
                le[b * (lattice + 1) + a] = e;
                ln[b * (lattice + 1) + a] = n;
            }
        }
        var east = new float[size * size];
        var north = new float[size * size];
        for (int j = 0; j < size; j++)
        {
            double v = (j + 0.5) / size * lattice;
            int b = Math.Min((int)v, lattice - 1);
            double fy = v - b;
            for (int i = 0; i < size; i++)
            {
                double u = (i + 0.5) / size * lattice;
                int a = Math.Min((int)u, lattice - 1);
                double fx = u - a;
                int k00 = b * (lattice + 1) + a;
                int k01 = k00 + lattice + 1;
                east[j * size + i] = (float)((le[k00] * (1 - fx) + le[k00 + 1] * fx) * (1 - fy) + (le[k01] * (1 - fx) + le[k01 + 1] * fx) * fy);
                north[j * size + i] = (float)((ln[k00] * (1 - fx) + ln[k00 + 1] * fx) * (1 - fy) + (ln[k01] * (1 - fx) + ln[k01 + 1] * fx) * fy);
            }
        }
        return (east, north);
    }
}
