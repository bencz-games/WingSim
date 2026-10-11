using System.Globalization;

namespace WingSim.World.Terrain;

/// <summary>
/// Address of a terrain tile in the global geographic quadtree (docs/WORLD_DATA.md §6).
/// <para>
/// Level 0 is two 180° × 180° tiles (western and eastern hemisphere, from the North Pole to the South
/// Pole); every level halves the span, so level L has 2^(L+1) columns and 2^L rows of square tiles in
/// latitude/longitude. X counts eastwards from the antimeridian (−180°), Y southwards from the North Pole,
/// like the rows of a raster image. A tile holds <see cref="TerrainGrid.Cells"/> × <see cref="TerrainGrid.Cells"/>
/// cells, so its sample spacing is span / 256: 1.24″ (38 m) at level 11, the resolution of Copernicus GLO-30.
/// </para>
/// <para>
/// Why geographic and not a cube-sphere: every source (Copernicus DEM, ETOPO, the geoid grids, and the
/// imagery and land cover W2 will add) is distributed in latitude/longitude, so tiles are built by plain
/// resampling without reprojection, the physics finds a sample by two multiplications, and neighbours and
/// parents are integer arithmetic. The price is the poles: tiles narrow east–west by cos(latitude), so the
/// mesh is oversampled in longitude above ~60° (2× at 60°, 6× at 80°) and the top row of the northernmost
/// tiles collapses to a point. The LOD metric uses the north–south spacing, which is the larger one, so the
/// poles cost vertices but never detail.
/// </para>
/// </summary>
/// <param name="Level">Quadtree level (0 = two hemispheres).</param>
/// <param name="X">Column, 0 at −180° longitude, increasing eastwards.</param>
/// <param name="Y">Row, 0 at +90° latitude, increasing southwards.</param>
public readonly record struct TileId(int Level, int X, int Y)
{
    /// <summary>Deepest level the addressing supports (sample spacing 0.08″ ≈ 2.4 m).</summary>
    public const int MaxLevel = 15;

    /// <summary>Number of tile columns at a level (2^(L+1)).</summary>
    public static int Columns(int level) => 2 << level;

    /// <summary>Number of tile rows at a level (2^L).</summary>
    public static int Rows(int level) => 1 << level;

    /// <summary>Angular size of a tile (both directions) at a level, degrees.</summary>
    public static double SpanDegrees(int level) => 180.0 / (1 << level);

    /// <summary>Angular sample spacing at a level, degrees.</summary>
    public static double SpacingDegrees(int level) => SpanDegrees(level) / TerrainGrid.Cells;

    /// <summary>North–south sample spacing at a level, m (the metric used for level of detail).</summary>
    public static double SpacingMetres(int level) => SpacingDegrees(level) * MetresPerDegree;

    /// <summary>Length of one degree of latitude on the mean sphere, m.</summary>
    public const double MetresPerDegree = 111_195.0;

    public double Span => SpanDegrees(Level);
    public double Spacing => SpacingDegrees(Level);
    public double West => -180.0 + X * Span;
    public double East => West + Span;
    public double North => 90.0 - Y * Span;
    public double South => North - Span;
    public double CentreLatitude => North - 0.5 * Span;
    public double CentreLongitude => West + 0.5 * Span;

    /// <summary>True when the address exists (level within range, column and row inside the level).</summary>
    public bool IsValid => Level is >= 0 and <= MaxLevel && X >= 0 && X < Columns(Level) && Y >= 0 && Y < Rows(Level);

    /// <summary>The tile one level up that contains this one (level 0 has none).</summary>
    public TileId Parent => new(Level - 1, X >> 1, Y >> 1);

    /// <summary>One of the four children: <paramref name="dx"/> 0 = west, 1 = east; <paramref name="dy"/> 0 = north, 1 = south.</summary>
    public TileId Child(int dx, int dy) => new(Level + 1, 2 * X + dx, 2 * Y + dy);

    /// <summary>The ancestor of this tile at <paramref name="level"/> (≤ <see cref="Level"/>).</summary>
    public TileId AncestorAt(int level)
    {
        int shift = Level - level;
        return shift <= 0 ? this : new TileId(level, X >> shift, Y >> shift);
    }

    /// <summary>Which quadrant of its parent this tile is: 0 NW, 1 NE, 2 SW, 3 SE.</summary>
    public int QuadrantInParent => (X & 1) | ((Y & 1) << 1);

    /// <summary>The tile at <paramref name="level"/> containing a point (degrees). Points on an edge belong to the tile to the east/south; ±90° and ±180° are clamped into range.</summary>
    public static TileId FromDegrees(int level, double latitudeDeg, double longitudeDeg)
    {
        double span = SpanDegrees(level);
        int x = (int)Math.Floor((longitudeDeg + 180.0) / span);
        int y = (int)Math.Floor((90.0 - latitudeDeg) / span);
        return new TileId(level, Math.Clamp(x, 0, Columns(level) - 1), Math.Clamp(y, 0, Rows(level) - 1));
    }

    /// <summary>True when the point (degrees) lies inside the tile, edges included.</summary>
    public bool Contains(double latitudeDeg, double longitudeDeg) =>
        latitudeDeg >= South && latitudeDeg <= North && longitudeDeg >= West && longitudeDeg <= East;

    /// <summary>Latitude of sample row <paramref name="j"/> (0 = north edge, <see cref="TerrainGrid.Cells"/> = south edge; −1 and 257 are the border rows).</summary>
    public double SampleLatitude(int j) => North - j * Spacing;

    /// <summary>Longitude of sample column <paramref name="i"/> (0 = west edge).</summary>
    public double SampleLongitude(int i) => West + i * Spacing;

    /// <summary>Continuous sample coordinates of a point (degrees): column (east) and row (south), 0..256 inside the tile.</summary>
    public (double Column, double Row) SampleCoordinates(double latitudeDeg, double longitudeDeg) =>
        ((longitudeDeg - West) / Spacing, (North - latitudeDeg) / Spacing);

    /// <summary>Relative file path of the tile in a data directory: <c>tiles/L/X/Y.wst</c>.</summary>
    public string RelativePath => Path.Combine("tiles", Level.ToString(CultureInfo.InvariantCulture), X.ToString(CultureInfo.InvariantCulture), Y.ToString(CultureInfo.InvariantCulture) + ".wst");

    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"L{Level}/{X}/{Y}");

    /// <summary>Parses <c>L11/1234/567</c> (the <see cref="ToString"/> form).</summary>
    public static TileId Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var parts = text.TrimStart('L', 'l').Split('/');
        if (parts.Length != 3)
            throw new FormatException($"Tile id '{text}' is not of the form L<level>/<x>/<y>.");
        var id = new TileId(int.Parse(parts[0], CultureInfo.InvariantCulture), int.Parse(parts[1], CultureInfo.InvariantCulture), int.Parse(parts[2], CultureInfo.InvariantCulture));
        return id.IsValid ? id : throw new FormatException($"Tile id '{text}' is out of range.");
    }
}

/// <summary>
/// The sample grid of a tile: <see cref="Cells"/> cells per side (<see cref="Samples"/> samples, edges shared
/// with the neighbours) plus <see cref="Border"/> extra sample on every side, so normals and morph targets at
/// the edges come from the same data on both sides of a seam. Arrays are row-major from the north-west
/// border sample: index = (row + Border) · <see cref="Stride"/> + (column + Border).
/// </summary>
public static class TerrainGrid
{
    public const int Cells = 256;
    public const int Samples = Cells + 1;
    public const int Border = 1;
    public const int Stride = Samples + 2 * Border;
    public const int SampleCount = Stride * Stride;

    /// <summary>Array index of sample (column <paramref name="i"/>, row <paramref name="j"/>), both in −1..257.</summary>
    public static int Index(int i, int j) => (j + Border) * Stride + i + Border;
}
