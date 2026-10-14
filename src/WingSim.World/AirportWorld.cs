using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;
using WingSim.Physics.Contact;
using WingSim.World.Airports;
using WingSim.World.Terrain;

namespace WingSim.World;

/// <summary>
/// Ground for a world of streamed airports (until the global DEM terrain of workstream W1 lands):
/// <list type="bullet">
/// <item>on an airport surface (<see cref="AirportSet.TryGetSurface(double, double, out double, out SurfaceType, out LoadedAirport?)"/>):
/// the pavement height with its profile, crown and slope, and the pavement's surface type;</item>
/// <item>elsewhere: the base terrain (<see cref="BaseTerrain"/>; by default a smooth inverse-distance blend of
/// the loaded airports' field elevations) flattened under and around the airports
/// (<see cref="AirportSet.TryFlatten"/>), grass.</item>
/// </list>
/// W1's terrain provider replaces <see cref="BaseTerrain"/> with the DEM and consumes the same
/// <see cref="AirportSet"/> through the terrain contracts, so the airports behave identically on real terrain.
/// </summary>
public sealed class AirportWorld : IGroundProvider
{
    private readonly AirportSet _airports;

    public AirportWorld(AirportSet airports, double defaultElevation)
    {
        _airports = airports;
        DefaultElevation = defaultElevation;
        BaseTerrain = InterpolatedFieldElevation;
    }

    /// <summary>Terrain height (m, ellipsoidal) before flattening, at (latitude, longitude) in radians.</summary>
    public Func<double, double, double> BaseTerrain { get; set; }

    /// <summary>Terrain height where no airport is loaded, m.</summary>
    public double DefaultElevation { get; set; }

    public AirportSet Airports => _airports;

    /// <summary>
    /// The geoid the airports' MSL elevations were converted with (their layouts are ellipsoidal); the flat world
    /// of the game uses <see cref="ZeroGeoid"/>, so MSL and ellipsoid coincide there.
    /// </summary>
    public IGeoid Geoid { get; set; } = ZeroGeoid.Instance;

    /// <inheritdoc/>
    public double GeoidUndulation(double latitude, double longitude) => Geoid.Undulation(latitude, longitude);

    public GroundSample Query(Vec3d pointEcef)
    {
        var geo = Wgs84.EcefToGeodetic(pointEcef);
        if (_airports.TryGetSurface(geo.Latitude, geo.Longitude, out double h, out var surface, out var airport))
        {
            var p = airport!.ToPlan(geo.Latitude, geo.Longitude);
            var (e, n, u) = airport.Layout.Elevation.Normal(p);
            var normal = (airport.Layout.Frame.EnuToEcef * new Vec3d(e, n, u)).Normalized();
            var condition = airport.Condition;
            return new GroundSample((geo.Height - h) * u, h, normal, surface, condition.Rwycc, condition.ContaminantDepthMm * 0.001);
        }
        double height = TerrainHeight(geo.Latitude, geo.Longitude);
        // Slope of the flattened terrain (blend rings, the interim base surface) from two neighbours 1 m away.
        const double d = 1.0;
        double dLat = d / Wgs84.SemiMajorAxis, dLon = d / (Wgs84.SemiMajorAxis * Math.Max(Math.Cos(geo.Latitude), 1e-6));
        double gx = TerrainHeight(geo.Latitude, geo.Longitude + dLon) - height;
        double gy = TerrainHeight(geo.Latitude + dLat, geo.Longitude) - height;
        var up = new Vec3d(-gx, -gy, d).Normalized();
        var ned = Wgs84.NedToEcef(geo.Latitude, geo.Longitude);
        var normalEcef = ned.Rotate(new Vec3d(up.Y, up.X, -up.Z));
        return new GroundSample((geo.Height - height) * up.Z, height, normalEcef, SurfaceType.Grass);
    }

    /// <summary>Terrain height after flattening, m.</summary>
    public double TerrainHeight(double latitude, double longitude)
    {
        double natural = BaseTerrain(latitude, longitude);
        return _airports.TryFlatten(latitude, longitude, natural, out double flat) ? flat : natural;
    }

    /// <summary>
    /// Interim base terrain: inverse-square-distance weighting of the loaded airports' field elevations, so
    /// the ground is continuous between airports at different elevations.
    /// </summary>
    private double InterpolatedFieldElevation(double latitude, double longitude)
    {
        var list = _airports.Airports;
        if (list.Count == 0)
            return DefaultElevation;
        double sumW = 0, sumH = 0;
        double latDeg = latitude * MathUtil.RadToDeg, lonDeg = longitude * MathUtil.RadToDeg;
        for (int i = 0; i < list.Count; i++)
        {
            var r = list[i].Layout.Reference;
            double dist = Airports_Distance(latDeg, lonDeg, r.LatitudeDegrees, r.LongitudeDegrees);
            double w = 1 / (dist * dist + 1e6);
            sumW += w;
            sumH += w * list[i].Layout.FieldElevation;
        }
        return sumH / sumW;
    }

    private static double Airports_Distance(double lat1, double lon1, double lat2, double lon2) =>
        WingSim.World.Airports.Database.AirportDatabase.Distance(lat1, lon1, lat2, lon2);
}
