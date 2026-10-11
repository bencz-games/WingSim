using System.Collections.Concurrent;
using System.Globalization;

namespace WingSim.World.Terrain.Sources;

/// <summary>
/// Copernicus DEM GLO-30 / GLO-90 (ESA, DLR/Airbus; free licence with attribution) from the AWS Open Data
/// buckets <c>copernicus-dem-30m</c> / <c>copernicus-dem-90m</c>: one Cloud-Optimized GeoTIFF per 1° × 1°
/// tile, float32 heights above the EGM2008 geoid, PixelIsPoint (row 0 lies on the tile's north edge, the
/// south edge belongs to the next tile). Columns widen with latitude (1″ up to 50°, then 1.5″, 2″, 3″, 4″, 6″
/// near the poles; ×3 for GLO-90); rows are always 1″ (3″). Overviews halve the resolution (GLO-30: 2″, 4″,
/// 8″; GLO-90: 6″, 12″). Tiles exist only where there is land; the sea inside a tile is exactly 0.
/// </summary>
public sealed class CopernicusDem : GeoGridDataset
{
    private readonly ConcurrentDictionary<(int Lat, int Lon, int Overview), GeoRaster?> _rasters = new();
    private readonly Lazy<HashSet<string>?> _tiles;

    /// <param name="resolution">30 or 90 (metres).</param>
    /// <param name="sourcesDirectory">Download cache root (data directory / sources).</param>
    /// <param name="blocks">Decoded block cache.</param>
    /// <param name="offline">Use only what is already downloaded.</param>
    /// <param name="landFallback">For GLO-30: the GLO-90 dataset, whose tile list tells land tiles missing from GLO-30 (no data, not sea).</param>
    public CopernicusDem(int resolution, string sourcesDirectory, RasterBlockCache blocks, bool offline, CopernicusDem? landFallback = null)
        : base(Path.Combine(sourcesDirectory, resolution == 30 ? "copernicus-dem-30m" : "copernicus-dem-90m"), blocks, offline)
    {
        if (resolution is not (30 or 90))
            throw new ArgumentOutOfRangeException(nameof(resolution), "Copernicus DEM comes in 30 m and 90 m.");
        Resolution = resolution;
        LandFallback = landFallback;
        _tiles = new Lazy<HashSet<string>?>(LoadTileList, LazyThreadSafetyMode.ExecutionAndPublication);
    }

    public int Resolution { get; }
    public CopernicusDem? LandFallback { get; }
    private string Bucket => Resolution == 30 ? "copernicus-dem-30m" : "copernicus-dem-90m";
    private string Code => Resolution == 30 ? "10" : "30";

    /// <summary>Row spacing at full resolution, degrees (1″ or 3″).</summary>
    public double BaseSpacing => Resolution == 30 ? 1.0 / 3600 : 3.0 / 3600;

    public override int OverviewCount => Resolution == 30 ? 4 : 3;

    public override double RowSpacing(int overview) => BaseSpacing * (1 << overview);

    // Overview pixels cover the full-resolution extent, which starts half a full-resolution pixel north of the edge.
    public override double TopRowLatitude(int overview) => 90.0 + 0.5 * BaseSpacing - 0.5 * RowSpacing(overview);

    /// <summary>Tile name, e.g. <c>Copernicus_DSM_COG_10_S24_00_W047_00_DEM</c> for the tile whose south-west corner is (lat, lon).</summary>
    public string TileName(int southLat, int westLon) =>
        $"Copernicus_DSM_COG_{Code}_{Hemisphere(southLat, 'N', 'S', 2)}_00_{Hemisphere(westLon, 'E', 'W', 3)}_00_DEM";

    /// <summary>True when the dataset has a tile with this south-west corner (from the bucket's tileList.txt).</summary>
    public bool HasTile(int southLat, int westLon) => _tiles.Value?.Contains(TileName(southLat, westLon)) ?? true;

    /// <summary>Opens the tile's file (downloading its header), null where there is none.</summary>
    public TiffFile? OpenTile(int southLat, int westLon, CancellationToken cancellation)
    {
        if (!HasTile(southLat, westLon))
            return null;
        string name = TileName(southLat, westLon);
        return OpenFile(name, new Uri($"https://{Bucket}.s3.amazonaws.com/{name}/{name}.tif"), cancellation);
    }

    protected override GeoRaster? RasterAt(double latitude, double longitude, int overview, CancellationToken cancellation)
    {
        // A pixel centre on the north edge belongs to this tile (PixelIsPoint), one on the west edge too.
        int south = (int)Math.Ceiling(latitude - 1e-9) - 1;
        int west = (int)Math.Floor(longitude + 1e-9);
        if (west >= 180) west -= 360;
        var key = (south, west, overview);
        if (_rasters.TryGetValue(key, out var cached))
            return cached;
        var file = OpenTile(south, west, cancellation);
        var raster = file is null ? null : new GeoRaster(file, Math.Min(overview, file.Images.Count - 1), Blocks);
        return _rasters.GetOrAdd(key, raster);
    }

    protected override float MissingValue(double latitude, double longitude)
    {
        if (LandFallback is { } fallback)
        {
            int south = (int)Math.Ceiling(latitude - 1e-9) - 1;
            int west = (int)Math.Floor(longitude + 1e-9);
            if (fallback.HasTile(south, west))
                return float.NaN; // land without GLO-30 data: let the caller use GLO-90
        }
        return 0f; // no tile: open sea
    }

    private HashSet<string>? LoadTileList()
    {
        string path = Path.Combine(CacheDirectory, "tileList.txt");
        if (!File.Exists(path))
        {
            if (Offline)
                return null;
            var bytes = HttpRangeReader.Download(new Uri($"https://{Bucket}.s3.amazonaws.com/tileList.txt"), CancellationToken.None);
            Directory.CreateDirectory(CacheDirectory);
            File.WriteAllBytes(path, bytes);
        }
        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (var line in File.ReadLines(path))
        {
            var name = line.Trim();
            if (name.Length > 0)
                set.Add(name);
        }
        return set;
    }
}

/// <summary>
/// ETOPO 2022 (NOAA NCEI, public domain): global relief with bathymetry, heights above EGM2008. The 60″ grid
/// is one global GeoTIFF; the 15″ grid comes in 15° × 15° tiles named by their north-west corner. Both are
/// PixelIsArea with 256² internal tiles, deflate + floating-point predictor, read by range requests. The same
/// 60″ lattice also carries the EGM2008 geoid undulation (<see cref="EtopoGrid.Geoid60"/>).
/// </summary>
public sealed class EtopoGrid : GeoGridDataset
{
    private const string Root = "https://www.ngdc.noaa.gov/mgg/global/relief/ETOPO2022/data/";
    private readonly ConcurrentDictionary<(int North, int West), GeoRaster?> _rasters = new();

    public enum Product
    {
        /// <summary>60″ surface elevation (ice surface, bathymetry), one global file.</summary>
        Surface60,
        /// <summary>15″ surface elevation, 15° tiles.</summary>
        Surface15,
        /// <summary>EGM2008 geoid height above the WGS-84 ellipsoid on the 60″ lattice.</summary>
        Geoid60,
    }

    public EtopoGrid(Product product, string sourcesDirectory, RasterBlockCache blocks, bool offline)
        : base(Path.Combine(sourcesDirectory, "etopo2022"), blocks, offline)
    {
        Kind = product;
    }

    public Product Kind { get; }

    public double Spacing => Kind == Product.Surface15 ? 1.0 / 240 : 1.0 / 60;

    public override int OverviewCount => 1;
    public override double RowSpacing(int overview) => Spacing;
    public override double TopRowLatitude(int overview) => 90.0 - 0.5 * Spacing;

    protected override GeoRaster? RasterAt(double latitude, double longitude, int overview, CancellationToken cancellation)
    {
        int north = 90, west = -180;
        if (Kind == Product.Surface15)
        {
            // Pixel centres (PixelIsArea) never fall on a tile edge, so the rounding direction there is moot.
            north = Math.Clamp((int)Math.Ceiling(latitude / 15.0) * 15, -75, 90);
            west = (int)Math.Floor(longitude / 15.0) * 15;
            if (west >= 180) west -= 360;
        }
        var key = (north, west);
        if (_rasters.TryGetValue(key, out var cached))
            return cached;
        string name;
        Uri url;
        switch (Kind)
        {
            case Product.Surface60:
                name = "ETOPO_2022_v1_60s_N90W180_surface.tif";
                url = new Uri(Root + "60s/60s_surface_elev_gtif/" + name);
                break;
            case Product.Geoid60:
                name = "ETOPO_2022_v1_60s_N90W180_geoid.tif";
                url = new Uri(Root + "60s/60s_geoid_gtif/" + name);
                break;
            default:
                name = string.Create(CultureInfo.InvariantCulture, $"ETOPO_2022_v1_15s_{Hemisphere(north, 'N', 'S', 2)}{Hemisphere(west, 'E', 'W', 3)}_surface.tif");
                url = new Uri(Root + "15s/15s_surface_elev_gtif/" + name);
                break;
        }
        var file = OpenFile(name, url, cancellation);
        var raster = file is null ? null : new GeoRaster(file, 0, Blocks);
        return _rasters.GetOrAdd(key, raster);
    }
}
