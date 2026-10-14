using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;
using WingSim.Physics.Contact;
using WingSim.World.Airports;

namespace WingSim.World;

/// <summary>A runway: threshold position, true heading (radians), length and width (m).</summary>
public sealed record Runway(string Name, GeodeticPosition Threshold, double Heading, double Length, double Width);

/// <summary>Where a point lies relative to a runway: along the centre line from the threshold and across it (m, right positive).</summary>
public readonly record struct RunwayLocation(Runway Runway, double AlongTrack, double CrossTrack)
{
    /// <summary>True when the point is on the paved surface (threshold to end, within the width).</summary>
    public bool OnRunway => AlongTrack >= 0 && AlongTrack <= Runway.Length && Math.Abs(CrossTrack) <= Runway.Width * 0.5;
}

/// <summary>
/// Simplest world: the ground is the WGS-84 ellipsoid raised to a constant field elevation, with paved
/// runways and grass elsewhere. Used until the terrain streaming system lands; it already exercises the
/// full contact pipeline (geodetic heights, surface types, ECEF normals).
/// <para>
/// An optional uniform <see cref="SetGradient">gradient</see> tilts the whole plane. Real runways are not
/// level (ICAO Annex 14 allows up to 1 % longitudinal slope on code 4 runways), and a sloped ramp is the
/// classic test that a parked, braked aircraft truly holds still instead of creeping.
/// </para>
/// </summary>
public sealed class FlatAirportWorld : IGroundProvider
{
    private readonly List<(Runway Runway, LocalTangentFrame Frame)> _runways = [];

    // Plane gradient in the airport ENU frame: elevation = FieldElevation + _gradEast·e + _gradNorth·n.
    private double _gradEast, _gradNorth, _cosSlope = 1.0;
    private Vec3d _normalEnu = Vec3d.UnitZ;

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

    /// <summary>Ground slope as rise over run along the steepest direction (0 = level).</summary>
    public double Slope => Math.Sqrt(_gradEast * _gradEast + _gradNorth * _gradNorth);

    /// <summary>
    /// Full aerodrome layout (taxiways, aprons, shoulders). When set, surface types come from its paved
    /// elements (concrete aprons, asphalt elsewhere); without it only the runways are paved.
    /// </summary>
    public AirportLayout? Layout { get; set; }

    public void AddRunway(Runway runway) =>
        _runways.Add((runway, new LocalTangentFrame(runway.Threshold with { Height = FieldElevation })));

    /// <summary>
    /// Tilts the ground plane about the airport reference point so that it rises by <paramref name="slope"/>
    /// (rise over run, e.g. 0.01 = 1 %) towards the true heading <paramref name="uphillHeadingRad"/>.
    /// </summary>
    public void SetGradient(double uphillHeadingRad, double slope)
    {
        _gradEast = slope * Math.Sin(uphillHeadingRad);
        _gradNorth = slope * Math.Cos(uphillHeadingRad);
        _normalEnu = new Vec3d(-_gradEast, -_gradNorth, 1).Normalized();
        _cosSlope = _normalEnu.Z;
    }

    public GroundSample Query(Vec3d pointEcef)
    {
        var geo = Wgs84.EcefToGeodetic(pointEcef);
        var up = Wgs84.UpEcef(geo.Latitude, geo.Longitude);
        var surface = SurfaceAt(pointEcef);
        bool paved = surface != SurfaceType.Grass;
        int rwycc = paved ? PavementRwycc : 6;
        double depth = paved ? PavementContaminantDepth : 0;
        if (_gradEast == 0 && _gradNorth == 0)
            return new GroundSample(geo.Height - FieldElevation, FieldElevation, up, surface, rwycc, depth);

        // Tilted plane: the ellipsoidal "up" is rotated by the plane's ENU normal. Over an airport (a few km)
        // the difference between the local frame at the reference point and at the query point is negligible.
        var enu = Frame.EcefToLocal(pointEcef);
        double elevation = FieldElevation + _gradEast * enu.X + _gradNorth * enu.Y;
        var normal = Frame.EnuToEcef * _normalEnu;
        // Perpendicular distance to the plane (vertical height × cos(slope)): contact models compress along the normal.
        return new GroundSample((geo.Height - elevation) * _cosSlope, elevation, normal, surface, rwycc, depth);
    }

    /// <summary>
    /// Mean sea level above the ellipsoid here, m (default 0: the field elevation is then both MSL and ellipsoidal,
    /// as every flat-world test assumes). Tests of the MSL conversion set it; one value for the whole airport.
    /// </summary>
    public double Undulation { get; set; }

    /// <inheritdoc/>
    public double GeoidUndulation(double latitude, double longitude) => Undulation;

    /// <summary>Runway Condition Code reported for the paved surfaces (6 = dry): what the tyres see there.</summary>
    public int PavementRwycc { get; set; } = 6;

    /// <summary>Standing water / slush depth reported on the paved surfaces, m.</summary>
    public double PavementContaminantDepth { get; set; }

    /// <summary>
    /// Locates a point relative to the nearest runway (by cross-track distance), for touchdown reports and
    /// runway-condition lookups. Returns false when the world has no runways.
    /// </summary>
    public bool TryLocate(Vec3d pointEcef, out RunwayLocation location)
    {
        location = default;
        double best = double.MaxValue;
        foreach (var (runway, frame) in _runways)
        {
            var (along, across) = AlongAcross(runway, frame, pointEcef);
            double score = Math.Abs(across) + Math.Max(0, -along) + Math.Max(0, along - runway.Length);
            if (score < best)
            {
                best = score;
                location = new RunwayLocation(runway, along, across);
            }
        }
        return best < double.MaxValue;
    }

    private SurfaceType SurfaceAt(Vec3d pointEcef)
    {
        if (Layout is { } layout)
        {
            var enu = layout.Frame.EcefToLocal(pointEcef);
            if (!layout.TryGetPavement(new PlanPoint(enu.X, enu.Y), out var element))
                return SurfaceType.Grass;
            return element.Kind == PavementKind.Apron ? SurfaceType.Concrete : SurfaceType.Asphalt;
        }
        foreach (var (runway, frame) in _runways)
        {
            var (along, across) = AlongAcross(runway, frame, pointEcef);
            if (along >= -60 && along <= runway.Length + 60 && Math.Abs(across) <= runway.Width * 0.5 + 7.5)
                return SurfaceType.Asphalt;
        }
        return SurfaceType.Grass;
    }

    private static (double Along, double Across) AlongAcross(Runway runway, LocalTangentFrame frame, Vec3d pointEcef)
    {
        var enu = frame.EcefToLocal(pointEcef);
        double along = enu.Y * Math.Cos(runway.Heading) + enu.X * Math.Sin(runway.Heading);
        double across = -enu.Y * Math.Sin(runway.Heading) + enu.X * Math.Cos(runway.Heading);
        return (along, across);
    }
}
