using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;
using WingSim.World.Terrain;

namespace WingSim.Engine.Globe;

/// <summary>
/// The globe's relief: the terrain of the session's world around the selected airport — the world's own tile cache (the
/// streamed DEM tiles, flattened at the airports, WGS-84 ellipsoidal heights) — faded out between
/// <see cref="InnerRadius"/> and <see cref="OuterRadius"/> from the airport, the ellipsoid beyond. The surface patches,
/// the markers, the airport close-up, picking and the camera's pivot all read their heights here, so the 2D layer stays on
/// the drawn ground in a tilted view. Patches inside the disc ask the cache for the tiles they need
/// (<see cref="Request"/>); <see cref="Version"/> changes when tiles arrive, and the renderer rebuilds the patches it
/// affects. Main thread only (the cache's lookups are lock-free there); allocation-free.
/// </summary>
public sealed class GlobeRelief
{
    private readonly TerrainTileCache _tiles;
    private readonly Vec3d _centre;
    private readonly double _cosOuter;

    /// <param name="tiles">The world's terrain tiles.</param>
    /// <param name="centre">The airport the relief is centred on.</param>
    /// <param name="innerRadius">Full relief within this distance, m.</param>
    /// <param name="outerRadius">No relief beyond this distance, m.</param>
    public GlobeRelief(TerrainTileCache tiles, GeodeticPosition centre, double innerRadius = 80_000, double outerRadius = 150_000)
    {
        _tiles = tiles ?? throw new ArgumentNullException(nameof(tiles));
        Centre = centre;
        InnerRadius = innerRadius;
        OuterRadius = outerRadius;
        _centre = Wgs84.GeodeticToEcef(centre with { Height = 0 }).Normalized();
        _cosOuter = Math.Cos(outerRadius / Wgs84.SemiMajorAxis);
    }

    /// <summary>Highest terrain on Earth plus a margin, m: what a relief patch's bounds add.</summary>
    public const double MaximumHeight = 9_000;

    /// <summary>The airport the relief is centred on.</summary>
    public GeodeticPosition Centre { get; }

    /// <summary>Full relief within this distance, m.</summary>
    public double InnerRadius { get; }

    /// <summary>No relief beyond this distance, m.</summary>
    public double OuterRadius { get; }

    /// <summary>Changes when the cache's tiles change (a patch built at another version may be out of date).</summary>
    public int Version => _tiles.Version;

    /// <summary>No tile is loading (captures wait for it).</summary>
    public bool Idle => _tiles.PendingCount == 0;

    /// <summary>Main thread, once per frame while the globe is drawn instead of the world: the cache's housekeeping.</summary>
    public void BeginFrame() => _tiles.BeginFrame();

    /// <summary>True when a sphere (ECEF centre, radius m) may reach into the relief disc.</summary>
    public bool Covers(Vec3d centreEcef, double radius)
    {
        double angle = Math.Acos(Math.Clamp(Vec3d.Dot(centreEcef.Normalized(), _centre), -1, 1));
        return angle * Wgs84.SemiMajorAxis - radius < OuterRadius;
    }

    /// <summary>True when a point (ECEF, near the surface) lies in the relief disc: one dot product, the test before <see cref="HeightAt"/>.</summary>
    public bool Reaches(Vec3d ecef) => Vec3d.Dot(ecef, _centre) > _cosOuter * ecef.Length;

    /// <summary>The relief's weight at a point (unit vector from the Earth's centre): 1 within the inner radius, 0 beyond the outer.</summary>
    private double Weight(Vec3d unit)
    {
        double cos = Vec3d.Dot(unit, _centre);
        if (cos <= _cosOuter)
            return 0;
        double distance = Math.Acos(Math.Min(cos, 1)) * Wgs84.SemiMajorAxis;
        double t = Math.Clamp((OuterRadius - distance) / (OuterRadius - InnerRadius), 0, 1);
        return t * t * (3 - 2 * t);
    }

    /// <summary>Ellipsoidal height of the drawn surface at a point (degrees), m: the finest resident tile, faded; 0 outside.</summary>
    public double HeightAt(double latitudeDeg, double longitudeDeg)
    {
        double lat = latitudeDeg * MathUtil.DegToRad, lon = longitudeDeg * MathUtil.DegToRad;
        double cosLat = Math.Cos(lat);
        double weight = Weight(new Vec3d(cosLat * Math.Cos(lon), cosLat * Math.Sin(lon), Math.Sin(lat)));
        if (weight <= 0)
            return 0;
        var tile = _tiles.Finest(latitudeDeg, longitudeDeg);
        if (tile is null || tile.IsPlaceholder)
            return 0;
        var (c, r) = tile.Id.SampleCoordinates(latitudeDeg, longitudeDeg);
        int i = Math.Clamp((int)Math.Floor(c), 0, TerrainGrid.Cells - 1);
        int j = Math.Clamp((int)Math.Floor(r), 0, TerrainGrid.Cells - 1);
        double u = Math.Clamp(c - i, 0, 1), v = Math.Clamp(r - j, 0, 1);
        double h = (1 - v) * ((1 - u) * tile.Height(i, j) + u * tile.Height(i + 1, j)) + v * ((1 - u) * tile.Height(i, j + 1) + u * tile.Height(i + 1, j + 1));
        return h * weight;
    }

    /// <summary>The ECEF point of the drawn surface at a point (degrees).</summary>
    public Vec3d SurfaceEcef(double latitudeDeg, double longitudeDeg) =>
        Wgs84.GeodeticToEcef(GeodeticPosition.FromDegrees(latitudeDeg, longitudeDeg, HeightAt(latitudeDeg, longitudeDeg)));

    /// <summary>
    /// Asks for the terrain tile a patch's 32 cells need (three levels coarser: 256 samples across eight patches), when the
    /// patch lies in the relief disc. Lower priority values load first.
    /// </summary>
    public void Request(TileId patch, double priority)
    {
        int level = Math.Clamp(patch.Level - 3, _tiles.MinLevel, _tiles.MaxLevel);
        var id = TileId.FromDegrees(level, patch.CentreLatitude, patch.CentreLongitude);
        if (!_tiles.IsResident(id))
            _tiles.Request(id, priority);
    }
}
