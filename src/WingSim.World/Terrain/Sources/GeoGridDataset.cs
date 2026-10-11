using System.Collections.Concurrent;
using System.Globalization;

namespace WingSim.World.Terrain.Sources;

/// <summary>
/// A raster dataset in latitude/longitude, possibly split into many files (1° Copernicus tiles, 15° ETOPO
/// tiles) that share one latitude lattice per overview level. Sampling is bilinear between pixel centres
/// and crosses file boundaries: each of the two rows is interpolated in longitude inside the file that holds
/// it (neighbouring pixels are fetched from the next file when needed), then the rows are blended. This
/// keeps the interpolation exact across seams, including Copernicus' latitude zones where the column
/// spacing changes between rows.
/// </summary>
public abstract class GeoGridDataset
{
    private readonly ConcurrentDictionary<string, Lazy<TiffFile?>> _files = new();

    protected GeoGridDataset(string cacheDirectory, RasterBlockCache blocks, bool offline)
    {
        CacheDirectory = cacheDirectory;
        Blocks = blocks;
        Offline = offline;
    }

    public string CacheDirectory { get; }
    public RasterBlockCache Blocks { get; }
    public bool Offline { get; }

    /// <summary>Number of overview levels available (0 = full resolution).</summary>
    public abstract int OverviewCount { get; }

    /// <summary>Latitude spacing of the rows at an overview level, degrees.</summary>
    public abstract double RowSpacing(int overview);

    /// <summary>Latitude of the centre of global row 0 (the northernmost) at an overview level.</summary>
    public abstract double TopRowLatitude(int overview);

    /// <summary>The file and image holding the pixel centre (or point) at (lat, lon), or null when there is no file there.</summary>
    protected abstract GeoRaster? RasterAt(double latitude, double longitude, int overview, CancellationToken cancellation);

    /// <summary>Value used where <see cref="RasterAt"/> has no file (NaN = no data).</summary>
    protected virtual float MissingValue(double latitude, double longitude) => float.NaN;

    /// <summary>The coarsest overview whose rows are no wider than <paramref name="spacingDegrees"/>.</summary>
    public int OverviewFor(double spacingDegrees)
    {
        int best = 0;
        for (int k = 1; k < OverviewCount; k++)
        {
            if (RowSpacing(k) <= spacingDegrees * 1.0001)
                best = k;
        }
        return best;
    }

    /// <summary>
    /// Bilinear value at (lat, lon), degrees; NaN when any of the four pixels has no data.
    /// <paramref name="zeroWeight"/> receives the bilinear weight of pixels that are exactly 0 (Copernicus' sea).
    /// </summary>
    public double Sample(double latitude, double longitude, int overview, out double zeroWeight, CancellationToken cancellation)
    {
        double dy = RowSpacing(overview);
        double top = TopRowLatitude(overview);
        double r = (top - latitude) / dy;
        double nearest = Math.Round(r);
        if (Math.Abs(r - nearest) < 1e-7)
            r = nearest;
        long r0 = (long)Math.Floor(r);
        double t = r - r0;
        double v0 = RowValue(top - r0 * dy, longitude, overview, out double z0, cancellation);
        if (t == 0)
        {
            zeroWeight = z0;
            return v0;
        }
        double v1 = RowValue(top - (r0 + 1) * dy, longitude, overview, out double z1, cancellation);
        zeroWeight = z0 * (1 - t) + z1 * t;
        return v0 * (1 - t) + v1 * t;
    }

    private double RowValue(double rowLat, double longitude, int overview, out double zeroWeight, CancellationToken cancellation)
    {
        rowLat = Math.Clamp(rowLat, -90.0 + 1e-9, 90.0 - 1e-9);
        longitude = WrapLongitude(longitude);
        var raster = RasterAt(rowLat, longitude, overview, cancellation);
        if (raster is null)
        {
            float missing = MissingValue(rowLat, longitude);
            zeroWeight = missing == 0 ? 1 : 0;
            return missing;
        }
        double c = (longitude - raster.FirstCentreLon) / raster.PixelWidth;
        double nearest = Math.Round(c);
        if (Math.Abs(c - nearest) < 1e-7)
            c = nearest; // on a pixel centre: no neighbour needed (and none read across a file edge)
        int c0 = (int)Math.Floor(c);
        double f = c - c0;
        int row = Math.Clamp((int)Math.Round((raster.FirstCentreLat - rowLat) / raster.PixelHeight), 0, raster.Height - 1);
        float a = Pixel(raster, c0, row, rowLat, overview, cancellation);
        if (f == 0)
        {
            zeroWeight = a == 0 ? 1 : 0;
            return a;
        }
        float b = Pixel(raster, c0 + 1, row, rowLat, overview, cancellation);
        zeroWeight = (a == 0 ? 1 - f : 0) + (b == 0 ? f : 0);
        return a * (1 - f) + b * f;
    }

    private float Pixel(GeoRaster raster, int col, int row, double rowLat, int overview, CancellationToken cancellation)
    {
        if (col >= 0 && col < raster.Width)
            return raster.GetPixel(col, row, cancellation);
        // The neighbour lies in the next file east or west (same latitude zone, same row lattice).
        double lon = WrapLongitude(raster.ColumnLongitude(col));
        var other = RasterAt(rowLat, lon, overview, cancellation);
        if (other is null)
            return MissingValue(rowLat, lon);
        int c = Math.Clamp((int)Math.Round((lon - other.FirstCentreLon) / other.PixelWidth), 0, other.Width - 1);
        int r = Math.Clamp((int)Math.Round((other.FirstCentreLat - rowLat) / other.PixelHeight), 0, other.Height - 1);
        return other.GetPixel(c, r, cancellation);
    }

    public static double WrapLongitude(double longitude)
    {
        if (longitude >= 180.0) return longitude - 360.0;
        if (longitude < -180.0) return longitude + 360.0;
        return longitude;
    }

    /// <summary>
    /// Opens (once) the GeoTIFF at <paramref name="url"/> through the download cache; null when the remote file
    /// does not exist or, offline, when its header was never downloaded.
    /// </summary>
    protected TiffFile? OpenFile(string name, Uri url, CancellationToken cancellation)
    {
        var lazy = _files.GetOrAdd(name, _ => new Lazy<TiffFile?>(() =>
        {
            IRangeReader remote = Offline ? new OfflineRangeReader(url.ToString()) : new HttpRangeReader(url);
            var reader = new CachingRangeReader(remote, CacheDirectory, name);
            if (reader.KnownMissing)
                return null;
            try
            {
                return TiffFile.Open(reader, cancellation);
            }
            catch (RemoteFileMissingException)
            {
                return null;
            }
        }, LazyThreadSafetyMode.ExecutionAndPublication));
        try
        {
            return lazy.Value;
        }
        catch (Exception)
        {
            _files.TryRemove(name, out _); // transient failure (network, cancellation): try again next time
            throw;
        }
    }

    /// <summary>Formats a coordinate like "S24" / "W047".</summary>
    protected static string Hemisphere(int value, char positive, char negative, int digits) =>
        (value < 0 ? negative : positive) + Math.Abs(value).ToString(new string('0', digits), CultureInfo.InvariantCulture);
}

/// <summary>Stands in for the network when offline: everything not in the disk cache is "unavailable".</summary>
public sealed class OfflineRangeReader(string location) : IRangeReader
{
    public string Location => location;

    public byte[] Read(long offset, int count, CancellationToken cancellation) =>
        throw new IOException($"Offline: {location} is not in the download cache.");
}
