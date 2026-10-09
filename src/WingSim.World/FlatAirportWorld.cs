using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;
using WingSim.Physics.Contact;

namespace WingSim.World;

/// <summary>A runway: threshold position, true heading (radians), length and width (m).</summary>
public sealed record Runway(string Name, GeodeticPosition Threshold, double Heading, double Length, double Width);

/// <summary>
/// Simplest world: the ground is the WGS-84 ellipsoid raised to a constant field elevation, with paved
/// runways and grass elsewhere. Used until the terrain streaming system lands; it already exercises the
/// full contact pipeline (geodetic heights, surface types, ECEF normals).
/// </summary>
public sealed class FlatAirportWorld : IGroundProvider
{
    private readonly List<(Runway Runway, LocalTangentFrame Frame)> _runways = [];

    public FlatAirportWorld(GeodeticPosition origin, double fieldElevation)
    {
        Origin = origin;
        FieldElevation = fieldElevation;
        Frame = new LocalTangentFrame(new GeodeticPosition(origin.Latitude, origin.Longitude, fieldElevation));
    }

    public GeodeticPosition Origin { get; }
    public double FieldElevation { get; }

    /// <summary>ENU frame at the airport reference point (field elevation).</summary>
    public LocalTangentFrame Frame { get; }

    public IReadOnlyList<Runway> Runways => _runways.Select(r => r.Runway).ToList();

    public void AddRunway(Runway runway) =>
        _runways.Add((runway, new LocalTangentFrame(runway.Threshold with { Height = FieldElevation })));

    public GroundSample Query(Vec3d pointEcef)
    {
        var geo = Wgs84.EcefToGeodetic(pointEcef);
        var up = Wgs84.UpEcef(geo.Latitude, geo.Longitude);
        return new GroundSample(geo.Height - FieldElevation, FieldElevation, up, SurfaceAt(pointEcef));
    }

    private SurfaceType SurfaceAt(Vec3d pointEcef)
    {
        foreach (var (runway, frame) in _runways)
        {
            var enu = frame.EcefToLocal(pointEcef);
            double along = enu.Y * Math.Cos(runway.Heading) + enu.X * Math.Sin(runway.Heading);
            double across = -enu.Y * Math.Sin(runway.Heading) + enu.X * Math.Cos(runway.Heading);
            if (along >= -60 && along <= runway.Length + 60 && Math.Abs(across) <= runway.Width * 0.5 + 7.5)
                return SurfaceType.Asphalt;
        }
        return SurfaceType.Grass;
    }
}
