namespace WingSim.World.Terrain.Sources;

/// <summary>Geoid undulation N (m): ellipsoidal height h = orthometric height H + N.</summary>
public interface IGeoidModel
{
    /// <summary>Undulation at (lat, lon), degrees.</summary>
    double Undulation(double latitudeDeg, double longitudeDeg, CancellationToken cancellation);
}

/// <summary>
/// EGM2008 geoid from a grid of undulations (ETOPO 2022's 60″ geoid grid, derived by NOAA from NGA's
/// EGM2008 2.5′ grid; public domain), bilinear. Copernicus DEM and ETOPO heights are EGM2008 orthometric
/// heights; the physics (and so every tile) uses WGS-84 ellipsoidal heights, h = H + N. The undulation
/// varies from −107 m (Indian Ocean) to +86 m (New Guinea); at São Paulo it is about −3 m.
/// </summary>
public sealed class GridGeoid(GeoGridDataset grid) : IGeoidModel
{
    public GeoGridDataset Grid { get; } = grid;

    public double Undulation(double latitudeDeg, double longitudeDeg, CancellationToken cancellation)
    {
        double n = Grid.Sample(latitudeDeg, longitudeDeg, 0, out _, cancellation);
        return double.IsNaN(n) ? 0 : n;
    }
}

/// <summary>
/// Builds terrain tiles from the source datasets, downloading the blocks it needs (docs/WORLD_DATA.md §6).
/// Sources by level (sample spacing in parentheses):
/// <list type="bullet">
/// <item>0–5 (≥ 79″, 2.4 km): ETOPO 2022 60″ — global relief and bathymetry;</item>
/// <item>6–7 (39.6″, 19.8″): ETOPO 2022 15″ tiles;</item>
/// <item>8–9 (9.9″, 4.9″ ≈ 150 m): Copernicus GLO-90 (6″ overview, then 3″);</item>
/// <item>10+ (2.5″, 1.24″ ≈ 38 m): Copernicus GLO-30 (2″ overview, then 1″), GLO-90 where GLO-30 has no tile.</item>
/// </list>
/// Every sample averages n × n bilinear reads over its own cell (n = spacing / source spacing, ≤ 4), so a
/// coarse level is a filtered view of the data, not an aliased one. Over the sea (Copernicus: exactly 0;
/// ETOPO: below 0 for most of the cell) the surface is the sea level and the water layer stores the depth
/// from ETOPO; finally the EGM2008 undulation turns every height into a WGS-84 ellipsoidal height.
/// </summary>
public sealed class TerrainTileBuilder : ITerrainTileBuilder
{
    /// <summary>First level built from ETOPO 15″, first from GLO-90, first from GLO-30.</summary>
    public const int Etopo15Level = 6, Copernicus90Level = 8, Copernicus30Level = 10;

    private readonly EtopoGrid _etopo60, _etopo15;
    private readonly CopernicusDem _cop90, _cop30;
    private readonly GridGeoid _geoid;
    private readonly SummitCorrections? _summits;

    /// <param name="dataDirectory">Data root; downloads go to <c>sources/</c> below it.</param>
    /// <param name="offline">Build only from already downloaded blocks.</param>
    /// <param name="blockCacheBytes">Memory for decoded source blocks.</param>
    public TerrainTileBuilder(string dataDirectory, bool offline = false, long blockCacheBytes = 192L << 20)
    {
        string sources = Path.Combine(dataDirectory, "sources");
        var blocks = new RasterBlockCache(blockCacheBytes);
        _etopo60 = new EtopoGrid(EtopoGrid.Product.Surface60, sources, blocks, offline);
        _etopo15 = new EtopoGrid(EtopoGrid.Product.Surface15, sources, blocks, offline);
        _cop90 = new CopernicusDem(90, sources, blocks, offline);
        _cop30 = new CopernicusDem(30, sources, blocks, offline, _cop90);
        _geoid = new GridGeoid(new EtopoGrid(EtopoGrid.Product.Geoid60, sources, blocks, offline));
        // Surveyed summits the radar DEM cuts short (Sugarloaf, Corcovado): SummitCorrections.
        var summits = SummitCorrections.Load(dataDirectory);
        if (summits.Count > 0)
        {
            _summits = new SummitCorrections(summits, (lat, lon) =>
            {
                double v = _cop30.Sample(lat, lon, 0, out _, CancellationToken.None);
                return double.IsNaN(v) ? _cop90.Sample(lat, lon, 0, out _, CancellationToken.None) : v;
            });
        }
    }

    /// <summary>Summit corrections in use (null without <c>sources/summits/*.csv</c>).</summary>
    public SummitCorrections? Summits => _summits;

    public IGeoidModel Geoid => _geoid;

    public TerrainTile? Build(TileId id, CancellationToken cancellation)
    {
        var heights = TerrainTile.RentArray();
        var depth = TerrainTile.RentArray();
        bool water = false;
        var sources = TerrainSources.Geoid | (id.Level < Etopo15Level ? TerrainSources.Etopo60
            : id.Level < Copernicus90Level ? TerrainSources.Etopo15
            : id.Level < Copernicus30Level ? TerrainSources.Copernicus90 | TerrainSources.Etopo15
            : TerrainSources.Copernicus30 | TerrainSources.Copernicus90 | TerrainSources.Etopo15);
        try
        {
            double spacing = id.Spacing;
            for (int j = -TerrainGrid.Border; j < TerrainGrid.Samples + TerrainGrid.Border; j++)
            {
                cancellation.ThrowIfCancellationRequested();
                for (int i = -TerrainGrid.Border; i < TerrainGrid.Samples + TerrainGrid.Border; i++)
                {
                    var (lat, lon) = Normalise(id.SampleLatitude(j), id.SampleLongitude(i));
                    var (h, d) = SampleSurface(id.Level, lat, lon, spacing, cancellation);
                    int k = TerrainGrid.Index(i, j);
                    heights[k] = (float)(h + _geoid.Undulation(lat, lon, cancellation));
                    depth[k] = (float)d;
                    water |= d > 0;
                }
            }
        }
        catch
        {
            TerrainTile.ReturnArray(heights);
            TerrainTile.ReturnArray(depth);
            throw;
        }
        float[]? waterLayer = depth;
        if (!water)
        {
            TerrainTile.ReturnArray(depth);
            waterLayer = null;
        }
        return new TerrainTile(id, heights, waterLayer, sources);
    }

    /// <summary>
    /// Orthometric surface height (sea level over water) and water depth at a sample, averaged over its cell
    /// of <paramref name="spacing"/> degrees.
    /// </summary>
    public (double Height, double WaterDepth) SampleSurface(int level, double lat, double lon, double spacing, CancellationToken cancellation)
    {
        if (level < Copernicus90Level)
        {
            var grid = level < Etopo15Level ? _etopo60 : _etopo15;
            int n = SubSamples(spacing, grid.Spacing);
            double land = 0, sea = 0;
            int seaCount = 0;
            for (int a = 0; a < n; a++)
            {
                for (int b = 0; b < n; b++)
                {
                    var (sLat, sLon) = SubSample(lat, lon, spacing, n, a, b);
                    double v = grid.Sample(sLat, sLon, 0, out _, cancellation);
                    if (double.IsNaN(v)) v = 0;
                    if (v < 0)
                    {
                        sea += v;
                        seaCount++;
                    }
                    land += Math.Max(v, 0);
                }
            }
            if (seaCount * 2 > n * n)
                return (0, Math.Max(1.0, -sea / seaCount));
            return (land / (n * n), 0);
        }

        var dem = level >= Copernicus30Level ? _cop30 : _cop90;
        int overview = dem.OverviewFor(spacing);
        int m = SubSamples(spacing, dem.RowSpacing(overview));
        double sum = 0, seaWeight = 0;
        for (int a = 0; a < m; a++)
        {
            for (int b = 0; b < m; b++)
            {
                var (sLat, sLon) = SubSample(lat, lon, spacing, m, a, b);
                double v = dem.Sample(sLat, sLon, overview, out double zero, cancellation);
                if (double.IsNaN(v) && dem == _cop30)
                    v = _cop90.Sample(sLat, sLon, _cop90.OverviewFor(spacing), out zero, cancellation);
                if (double.IsNaN(v))
                {
                    v = _etopo15.Sample(sLat, sLon, 0, out _, cancellation);
                    if (double.IsNaN(v)) v = 0;
                    zero = v < 0 ? 1 : 0;
                    v = Math.Max(v, 0);
                }
                if (_summits is not null)
                    v = _summits.Correct(sLat, sLon, v);
                sum += v;
                seaWeight += zero;
            }
        }
        if (seaWeight * 2 > m * m)
        {
            double bathymetry = _etopo15.Sample(lat, lon, 0, out _, cancellation);
            return (0, double.IsNaN(bathymetry) ? 1.0 : Math.Max(1.0, -bathymetry));
        }
        return (sum / (m * m), 0);
    }

    /// <summary>Sub-samples per axis so that each source pixel is read about once: ceil(spacing / source), 1–4.</summary>
    private static int SubSamples(double spacing, double sourceSpacing) =>
        Math.Clamp((int)Math.Ceiling(spacing / sourceSpacing - 1e-6), 1, 4);

    private static (double Lat, double Lon) SubSample(double lat, double lon, double spacing, int n, int a, int b)
    {
        if (n == 1)
            return (lat, lon);
        double dy = ((a + 0.5) / n - 0.5) * spacing, dx = ((b + 0.5) / n - 0.5) * spacing;
        return Normalise(lat + dy, lon + dx);
    }

    /// <summary>Brings a sample position back onto the globe: across a pole (border rows) and across ±180°; the poles themselves are one point.</summary>
    public static (double Lat, double Lon) Normalise(double lat, double lon)
    {
        if (lat > 90)
        {
            lat = 180 - lat;
            lon += 180;
        }
        else if (lat < -90)
        {
            lat = -180 - lat;
            lon += 180;
        }
        if (Math.Abs(lat) >= 90 - 1e-12)
            lon = 0;
        while (lon >= 180) lon -= 360;
        while (lon < -180) lon += 360;
        return (lat, lon);
    }
}
