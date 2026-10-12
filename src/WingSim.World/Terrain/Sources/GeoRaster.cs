using System.Collections.Concurrent;

namespace WingSim.World.Terrain.Sources;

/// <summary>
/// One image of a geographic GeoTIFF (EPSG:4326) with its pixel lattice: where pixel centres lie in
/// latitude/longitude, following the file's raster type. PixelIsArea (ETOPO): the tiepoint is the corner of
/// pixel (0, 0), so its centre is half a pixel inside. PixelIsPoint (Copernicus DEM): the tiepoint is the
/// centre of pixel (0, 0), which sits exactly on the tile's north-west corner. Overviews cover the same
/// extent with larger pixels (GDAL convention), so their first centre moves by half their own pixel.
/// </summary>
public sealed class GeoRaster
{
    private static int s_nextId;

    public GeoRaster(TiffFile file, int imageIndex, RasterBlockCache cache)
    {
        ArgumentNullException.ThrowIfNull(file);
        File = file;
        Image = file.Images[imageIndex];
        Cache = cache;
        Id = Interlocked.Increment(ref s_nextId);
        var full = file.Images[0];
        var (sx, sy) = file.PixelScale;
        var tp = file.Tiepoint;
        double half = file.PixelIsPoint ? 0.5 : 0.0;
        double cornerLon = tp.X - (tp.I + half) * sx;
        double cornerLat = tp.Y + (tp.J + half) * sy;
        PixelWidth = sx * full.Width / Image.Width;
        PixelHeight = sy * full.Height / Image.Height;
        FirstCentreLon = cornerLon + 0.5 * PixelWidth;
        FirstCentreLat = cornerLat - 0.5 * PixelHeight;
        NoData = double.IsNaN(file.NoData) ? float.NaN : (float)file.NoData;
    }

    internal int Id { get; }
    public TiffFile File { get; }
    public TiffImage Image { get; }
    public RasterBlockCache Cache { get; }
    public int Width => Image.Width;
    public int Height => Image.Height;

    /// <summary>Pixel size, degrees of longitude and latitude.</summary>
    public double PixelWidth { get; }
    public double PixelHeight { get; }

    /// <summary>Centre of pixel (0, 0), degrees.</summary>
    public double FirstCentreLon { get; }
    public double FirstCentreLat { get; }

    public float NoData { get; }

    /// <summary>Longitude of the centre of column <paramref name="col"/>.</summary>
    public double ColumnLongitude(int col) => FirstCentreLon + col * PixelWidth;

    /// <summary>Latitude of the centre of row <paramref name="row"/>.</summary>
    public double RowLatitude(int row) => FirstCentreLat - row * PixelHeight;

    /// <summary>Value of a pixel (NaN for nodata); the pixel must lie inside the image.</summary>
    public float GetPixel(int col, int row, CancellationToken cancellation)
    {
        int bx = col / Image.BlockWidth, by = row / Image.BlockHeight;
        var block = Cache.Get(this, bx, by, cancellation);
        float v = block[(row - by * Image.BlockHeight) * Image.BlockWidth + (col - bx * Image.BlockWidth)];
        return v == NoData ? float.NaN : v;
    }
}

/// <summary>
/// Decoded blocks of every open raster, least recently used dropped beyond a memory budget. Two threads
/// asking for the same block decode it once.
/// </summary>
public sealed class RasterBlockCache(long budgetBytes)
{
    private sealed class Slot(Lazy<float[]> data)
    {
        public readonly Lazy<float[]> Data = data;
        public long LastUsed;
    }

    private readonly ConcurrentDictionary<(TiffImage Image, int X, int Y), Slot> _blocks = new();
    private long _clock, _bytes;
    private readonly object _evictLock = new();

    public long BudgetBytes { get; } = budgetBytes;

    public float[] Get(GeoRaster raster, int bx, int by, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(raster);
        return Get(raster.Image, bx, by, cancellation);
    }

    /// <summary>A decoded block of any TIFF image (projected rasters too: the Sentinel-2 granules are UTM).</summary>
    public float[] Get(TiffImage image, int bx, int by, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(image);
        var key = (image, bx, by);
        long now = Interlocked.Increment(ref _clock);
        if (_blocks.TryGetValue(key, out var slot))
        {
            slot.LastUsed = now;
            return slot.Data.Value;
        }
        var created = new Slot(new Lazy<float[]>(() => image.ReadBlock(bx, by, cancellation), LazyThreadSafetyMode.ExecutionAndPublication)) { LastUsed = now };
        slot = _blocks.GetOrAdd(key, created);
        float[] data;
        try
        {
            data = slot.Data.Value;
        }
        catch
        {
            _blocks.TryRemove(key, out _);
            throw;
        }
        if (ReferenceEquals(slot, created))
        {
            if (Interlocked.Add(ref _bytes, data.Length * sizeof(float)) > BudgetBytes)
                Evict();
        }
        return data;
    }

    private void Evict()
    {
        lock (_evictLock)
        {
            if (Interlocked.Read(ref _bytes) <= BudgetBytes)
                return;
            var entries = _blocks.ToArray();
            Array.Sort(entries, (a, b) => a.Value.LastUsed.CompareTo(b.Value.LastUsed));
            foreach (var (key, slot) in entries)
            {
                if (Interlocked.Read(ref _bytes) <= BudgetBytes * 3 / 4)
                    break;
                if (slot.Data.IsValueCreated && _blocks.TryRemove(key, out _))
                    Interlocked.Add(ref _bytes, -slot.Data.Value.Length * sizeof(float));
            }
        }
    }
}
