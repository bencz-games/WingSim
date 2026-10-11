using System.Collections.Concurrent;
using System.Globalization;
using WingSim.World.Terrain.Sources;

namespace WingSim.World.Terrain.Layers.Sources;

/// <summary>
/// ESA WorldCover 2021 v200 (10 m land cover, CC-BY 4.0, AWS Open Data <c>esa-worldcover</c>): 3° × 3°
/// Cloud-Optimized GeoTIFFs in latitude/longitude (0.3″ pixels, overviews down to ~600 m), read by HTTP range
/// requests through the shared block cache. Tiles that do not exist (open ocean) read as no data.
/// </summary>
public sealed class WorldCoverDataset
{
    public static readonly Uri BaseUri = new("https://esa-worldcover.s3.eu-central-1.amazonaws.com/v200/2021/map/");

    private readonly string _cacheRoot;
    private readonly bool _offline;
    private readonly RasterBlockCache _cache;
    private readonly ConcurrentDictionary<(int Lat, int Lon), Lazy<TiffFile?>> _files = new();

    public WorldCoverDataset(string dataDirectory, bool offline, RasterBlockCache cache)
    {
        _cacheRoot = Path.Combine(dataDirectory, "sources", "worldcover");
        _offline = offline;
        _cache = cache;
    }

    /// <summary>File name of the 3° tile whose south-west corner is (<paramref name="south"/>, <paramref name="west"/>).</summary>
    public static string FileName(int south, int west) => string.Create(CultureInfo.InvariantCulture,
        $"ESA_WorldCover_10m_2021_v200_{(south < 0 ? 'S' : 'N')}{Math.Abs(south):00}{(west < 0 ? 'W' : 'E')}{Math.Abs(west):000}_Map.tif");

    /// <summary>
    /// WorldCover code (10 … 100, 0 = no data) at a point, nearest pixel of the overview whose pixels are at most
    /// <paramref name="maxPixelDegrees"/>.
    /// </summary>
    public int Code(double latitudeDeg, double longitudeDeg, double maxPixelDegrees, CancellationToken cancellation)
    {
        int south = (int)Math.Floor(latitudeDeg / 3) * 3, west = (int)Math.Floor(longitudeDeg / 3) * 3;
        var file = _files.GetOrAdd((south, west), key => new Lazy<TiffFile?>(() => Open(key.Lat, key.Lon), LazyThreadSafetyMode.ExecutionAndPublication)).Value;
        if (file is null)
            return 0;
        // 36 000 pixels over 3°; overview k has 36 000 / 2^k.
        int overview = 0;
        while (overview + 1 < file.Images.Count && 3.0 / file.Images[overview + 1].Width <= maxPixelDegrees)
            overview++;
        var image = file.Images[overview];
        int col = (int)((longitudeDeg - west) / 3.0 * image.Width);
        int row = (int)((south + 3 - latitudeDeg) / 3.0 * image.Height);
        col = Math.Clamp(col, 0, image.Width - 1);
        row = Math.Clamp(row, 0, image.Height - 1);
        int bx = col / image.BlockWidth, by = row / image.BlockHeight;
        var block = _cache.Get(image, bx, by, cancellation);
        return (int)block[(row - by * image.BlockHeight) * image.BlockWidth + (col - bx * image.BlockWidth)];
    }

    private TiffFile? Open(int south, int west)
    {
        string name = FileName(south, west);
        IRangeReader inner = _offline ? new OfflineRangeReader(name) : new HttpRangeReader(new Uri(BaseUri, name));
        var reader = new CachingRangeReader(inner, _cacheRoot, name);
        if (reader.KnownMissing)
            return null;
        try
        {
            return TiffFile.Open(reader, CancellationToken.None);
        }
        catch (RemoteFileMissingException)
        {
            return null; // open ocean: WorldCover has no tile
        }
        catch (IOException) when (_offline)
        {
            return null;
        }
    }
}

/// <summary>
/// Exact Euclidean distance transform of a binary grid (Felzenszwalb &amp; Huttenlocher 2012, "Distance
/// Transforms of Sampled Functions": two passes of the 1-D lower envelope of parabolas), O(n) per row and
/// column. Used for the signed distance to the shoreline in the surface layer.
/// </summary>
public static class DistanceTransform
{
    private const float Infinity = 1e12f;

    /// <summary>
    /// Squared distance (in samples) from every sample to the nearest sample where <paramref name="target"/> is
    /// true (0 on those samples). Grid is row-major <paramref name="width"/> × <paramref name="height"/>.
    /// </summary>
    public static float[] SquaredDistance(ReadOnlySpan<bool> target, int width, int height)
    {
        var f = new float[width * height];
        for (int k = 0; k < f.Length; k++)
            f[k] = target[k] ? 0 : Infinity;
        int n = Math.Max(width, height);
        var line = new float[n];
        var output = new float[n];
        var v = new int[n];
        var z = new double[n + 1];
        for (int x = 0; x < width; x++)
        {
            for (int y = 0; y < height; y++)
                line[y] = f[y * width + x];
            Transform1D(line, height, output, v, z);
            for (int y = 0; y < height; y++)
                f[y * width + x] = output[y];
        }
        for (int y = 0; y < height; y++)
        {
            f.AsSpan(y * width, width).CopyTo(line);
            Transform1D(line, width, output, v, z);
            output.AsSpan(0, width).CopyTo(f.AsSpan(y * width, width));
        }
        return f;
    }

    /// <summary>
    /// Signed distance to the boundary between true and false samples, in samples: positive inside
    /// (<paramref name="inside"/> true), negative outside, ±½ on the samples next to the boundary, so the zero
    /// crossing lies halfway between them.
    /// </summary>
    public static float[] SignedDistance(ReadOnlySpan<bool> inside, int width, int height)
    {
        var outside = new bool[inside.Length];
        for (int k = 0; k < inside.Length; k++)
            outside[k] = !inside[k];
        var toInside = SquaredDistance(inside, width, height);
        var toOutside = SquaredDistance(outside, width, height);
        var signed = new float[inside.Length];
        for (int k = 0; k < signed.Length; k++)
            signed[k] = inside[k] ? MathF.Sqrt(toOutside[k]) - 0.5f : 0.5f - MathF.Sqrt(toInside[k]);
        return signed;
    }

    // Standard lower envelope in double: the sentinel (1e12, above any squared distance on these grids) keeps
    // the q² terms representable, which a float with a 1e20 sentinel would swallow.
    private static void Transform1D(float[] f, int n, float[] d, int[] v, double[] z)
    {
        int k = 0;
        v[0] = 0;
        z[0] = double.NegativeInfinity;
        z[1] = double.PositiveInfinity;
        for (int q = 1; q < n; q++)
        {
            double s = Intersection(f, q, v[k]);
            while (s <= z[k])
            {
                k--;
                s = Intersection(f, q, v[k]);
            }
            k++;
            v[k] = q;
            z[k] = s;
            z[k + 1] = double.PositiveInfinity;
        }
        k = 0;
        for (int q = 0; q < n; q++)
        {
            while (z[k + 1] < q)
                k++;
            double dq = q - v[k];
            d[q] = (float)Math.Min(dq * dq + f[v[k]], Infinity);
        }
    }

    private static double Intersection(float[] f, int q, int p) => ((f[q] + (double)q * q) - (f[p] + (double)p * p)) / (2.0 * (q - p));
}
