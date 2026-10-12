namespace WingSim.World.Terrain.Layers;

/// <summary>
/// Upward artificial light of the ground around a position: a <see cref="GridSize"/>² grid of cells (4 km by
/// default, 64 km square) of the mean luminance the ground emits with the lights on, cd/m², from the night-light
/// channel of the surface tiles (NASA Black Marble 2016, VIIRS day/night band).
/// <para>
/// Why a coarse grid: city skyglow is light scattered by the air column above tens of kilometres of city
/// (Walker's law, sky brightness ∝ flux · d^−2.5; Garstang's model integrates the same source map), so the
/// renderer needs the source distribution at kilometre scale around the viewer, not the street-level pattern
/// the terrain shader draws. The values average radiance linearly (the tiles store a log code), from tiles of
/// about the cell size / 8 (level 6, ~600 m texels, for 4 km cells), so the totals match what the terrain
/// emits.
/// </para>
/// <para>
/// The grid is centred on the viewer snapped to whole cells and is rebuilt only when the snapped centre moves
/// or new surface tiles arrive (<see cref="Version"/> counts the rebuilds, so a GPU copy is refreshed only
/// then). Where no surface tiles are baked the cells are 0. Allocation-free after construction.
/// </para>
/// </summary>
public sealed class NightLightField
{
    /// <summary>Cells per side.</summary>
    public const int GridSize = 16;

    /// <summary>Default cell size, m.</summary>
    public const double DefaultCellMetres = 4000;

    /// <summary>
    /// Luminous efficacy of city light as the VIIRS day/night band sees it, lm/W: 683 ∫V·S / ∫R_DNB·S for
    /// high-pressure sodium and 4000 K LED street lighting is 270–330 lm/W (the band spans 500–900 nm and misses
    /// the LED blue); 300 taken.
    /// </summary>
    public const double LuminousEfficacy = 300;

    /// <summary>Ground luminance per unit of day/night-band radiance, cd m⁻² per nW cm⁻² sr⁻¹ (1 nW cm⁻² sr⁻¹ = 10⁻⁵ W m⁻² sr⁻¹).</summary>
    public const double LuminancePerRadiance = 1e-5 * LuminousEfficacy;

    private const int SamplesPerCell = 8;
    private const double DegreesToRadians = Math.PI / 180;

    private static readonly float[] LuminanceOfCode = BuildDecodeTable();

    private readonly SurfaceTileCache _tiles;
    private readonly float[] _luminance = new float[GridSize * GridSize];
    private int _generation = -1;
    private bool _built;

    /// <param name="tiles">Surface tiles (shared with the physics; this adds at most four coarse tiles).</param>
    /// <param name="cellMetres">Cell size, m.</param>
    public NightLightField(SurfaceTileCache tiles, double cellMetres = DefaultCellMetres)
    {
        ArgumentNullException.ThrowIfNull(tiles);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(cellMetres);
        _tiles = tiles;
        CellMetres = cellMetres;
        // The finest level whose texels are no smaller than a sample spacing.
        int level = tiles.MinLevel;
        for (int l = tiles.MaxLevel; l >= tiles.MinLevel; l--)
        {
            if (TileId.SpanDegrees(l) / SurfaceTile.Size * TileId.MetresPerDegree >= cellMetres / SamplesPerCell)
            {
                level = l;
                break;
            }
        }
        Level = level;
    }

    /// <summary>Cell size, m.</summary>
    public double CellMetres { get; }

    /// <summary>Surface-tile level sampled.</summary>
    public int Level { get; }

    /// <summary>Grid centre (a cell corner), degrees.</summary>
    public double CentreLatitude { get; private set; }

    /// <summary>Grid centre (a cell corner), degrees.</summary>
    public double CentreLongitude { get; private set; }

    /// <summary>Incremented on every rebuild of <see cref="Luminance"/>.</summary>
    public int Version { get; private set; }

    /// <summary>
    /// Cells with surface data under at least one sample: 0 means "no data here" (outside the baked region),
    /// not "dark"; a renderer falls back to its own default then.
    /// </summary>
    public int ValidCells { get; private set; }

    /// <summary>Mean upward luminance of each cell with the lights on, cd/m², row-major: row 0 is the northernmost, column 0 the westernmost.</summary>
    public ReadOnlySpan<float> Luminance => _luminance;

    /// <summary>
    /// Fraction of the street lighting that is on for a sun elevation, degrees: off with the sun 3° up, full at
    /// 4° down (lights switch on through civil twilight). The terrain fades its lights with the same curve.
    /// </summary>
    public static double LightsOn(double sunElevationDeg) => Math.Clamp((3 - sunElevationDeg) / 7, 0, 1);

    /// <summary>Offset of a cell centre from the grid centre, metres east and north on the local tangent plane.</summary>
    public (double East, double North) CellOffset(int row, int column) =>
        ((column - (GridSize - 1) * 0.5) * CellMetres, ((GridSize - 1) * 0.5 - row) * CellMetres);

    /// <summary>Mean luminance, cd/m², over the cells whose centres lie within a radius of the grid centre (at least the central four).</summary>
    public double MeanWithin(double radiusMetres)
    {
        double sum = 0;
        int count = 0;
        double r2 = Math.Max(radiusMetres * radiusMetres, 0.5 * CellMetres * CellMetres);
        for (int row = 0; row < GridSize; row++)
        {
            for (int column = 0; column < GridSize; column++)
            {
                var (e, n) = CellOffset(row, column);
                if (e * e + n * n > r2)
                    continue;
                sum += _luminance[row * GridSize + column];
                count++;
            }
        }
        return count > 0 ? sum / count : 0;
    }

    /// <summary>
    /// Re-centres the grid on a position (degrees) and rebuilds it when the snapped centre moved or new surface
    /// tiles arrived. Call once per frame; returns true when <see cref="Luminance"/> changed.
    /// </summary>
    public bool Update(double latitudeDeg, double longitudeDeg)
    {
        double dLat = CellMetres / TileId.MetresPerDegree;
        double centreLat = Math.Clamp(Math.Round(latitudeDeg / dLat) * dLat, -85, 85);
        double dLon = dLat / Math.Cos(centreLat * DegreesToRadians);
        double centreLon = Math.Round(longitudeDeg / dLon) * dLon;
        int generation = _tiles.Generation;
        if (_built && generation == _generation && centreLat == CentreLatitude && centreLon == CentreLongitude)
            return false;
        _generation = generation; // read first: a tile arriving while sampling triggers another rebuild
        _built = true;
        CentreLatitude = centreLat;
        CentreLongitude = centreLon;

        SurfaceTile? tile = null;
        int valid = 0;
        double step = 1.0 / SamplesPerCell;
        for (int row = 0; row < GridSize; row++)
        {
            for (int column = 0; column < GridSize; column++)
            {
                double sum = 0;
                bool covered = false;
                for (int b = 0; b < SamplesPerCell; b++)
                {
                    double lat = centreLat + ((GridSize * 0.5 - row) - (b + 0.5) * step) * dLat;
                    for (int a = 0; a < SamplesPerCell; a++)
                    {
                        double lon = centreLon + ((column - GridSize * 0.5) + (a + 0.5) * step) * dLon;
                        if (tile is null || tile.Id.Level != Level || !tile.Id.Contains(lat, lon))
                        {
                            tile = _tiles.AtLevel(Level, lat, lon);
                            if (tile is null)
                                continue;
                        }
                        covered = true;
                        var (x, y) = tile.TexelCoordinates(lat, lon);
                        int i = Math.Clamp((int)Math.Round(x), 0, SurfaceTile.Size - 1);
                        int j = Math.Clamp((int)Math.Round(y), 0, SurfaceTile.Size - 1);
                        int k = (j * SurfaceTile.Size + i) * 4;
                        sum += LuminanceOfCode[tile.Rgba[k + 3]] * SurfaceTile.RoadCoverage(tile.Rgba[k + 2]); // area mean where the tile has streets
                    }
                }
                _luminance[row * GridSize + column] = (float)(sum / (SamplesPerCell * SamplesPerCell));
                valid += covered ? 1 : 0;
            }
        }
        ValidCells = valid;
        Version++;
        return true;
    }

    private static float[] BuildDecodeTable()
    {
        var table = new float[256];
        for (int v = 0; v < 256; v++)
            table[v] = (float)(SurfaceTile.DecodeLight((byte)v) * LuminancePerRadiance);
        return table;
    }
}
