using WingSim.Core.Geodesy;
using WingSim.Physics.Contact;
using WingSim.World.Airports;

namespace WingSim.World.Terrain;

/// <summary>
/// The airport contracts for one <see cref="AirportLayout"/> (the synthetic aerodrome, until workstream W3
/// provides real airports): pavements are surfaces at field elevation, and the terrain is graded flat over
/// the airport grounds (the pavements' bounding box in the main runway's axes plus
/// <see cref="GroundsMargin"/>, the area the terrain shader mows) and blended back to the natural relief over
/// <see cref="BlendDistance"/> with a smoothstep, like cut and fill embankments.
/// </summary>
public sealed class LayoutAirportSurfaces : ITerrainFlattening, IAirportSurfaces
{
    /// <summary>Grass grounds around the pavements, m (matches AirportGroundMap's grounds).</summary>
    public const double GroundsMargin = 150;

    private readonly AirportLayout _layout;
    private readonly PavementElement _grounds;
    private readonly double _latitude, _longitude, _metresPerRadLat, _metresPerRadLon, _reach;

    public LayoutAirportSurfaces(AirportLayout layout, double blendDistance = 450)
    {
        ArgumentNullException.ThrowIfNull(layout);
        _layout = layout;
        BlendDistance = blendDistance;
        var main = layout.Runways[0];
        var threshold = layout.ThresholdOf(main);
        var axes = new PavementElement(PavementKind.Runway, threshold, main.Runway.Heading, 0, 0, 0, 0);
        double minA = double.MaxValue, maxA = double.MinValue, minC = double.MaxValue, maxC = double.MinValue, radius = 0;
        foreach (var e in layout.Elements)
        {
            foreach (var (s, t) in new[] { (e.Start, e.Offset - e.HalfWidth), (e.Start, e.Offset + e.HalfWidth), (e.End, e.Offset - e.HalfWidth), (e.End, e.Offset + e.HalfWidth) })
            {
                var p = e.ToPlan(s, t);
                var (a, c) = axes.ToLocal(p);
                minA = Math.Min(minA, a); maxA = Math.Max(maxA, a);
                minC = Math.Min(minC, c); maxC = Math.Max(maxC, c);
                radius = Math.Max(radius, p.Length);
            }
        }
        _grounds = new PavementElement(PavementKind.Runway, axes.ToPlan(0, (minC + maxC) * 0.5), main.Runway.Heading,
            minA - GroundsMargin, maxA + GroundsMargin, (maxC - minC) * 0.5 + GroundsMargin, 0);
        _latitude = layout.Reference.Latitude;
        _longitude = layout.Reference.Longitude;
        var curvature = GroundCurvature.At(_latitude, layout.FieldElevation);
        _metresPerRadLat = curvature.Meridional;
        _metresPerRadLon = curvature.PrimeVertical * Math.Cos(_latitude);
        _reach = radius + GroundsMargin + blendDistance + 100;
    }

    public AirportLayout Layout => _layout;
    public double FieldElevation => _layout.FieldElevation;

    /// <summary>Width of the embankment between the flat grounds and the natural terrain, m.</summary>
    public double BlendDistance { get; }

    public bool TryGetSurface(double latitudeRad, double longitudeRad, out double height, out int surfaceType)
    {
        height = 0;
        surfaceType = 0;
        if (!TryPlan(latitudeRad, longitudeRad, out var p) || !_layout.TryGetPavement(p, out var element))
            return false;
        height = _layout.FieldElevation;
        surfaceType = (int)(element.Kind == PavementKind.Apron ? SurfaceType.Concrete : SurfaceType.Asphalt);
        return true;
    }

    public bool TryFlatten(double latitudeRad, double longitudeRad, double terrainHeight, out double height)
    {
        height = terrainHeight;
        if (!TryPlan(latitudeRad, longitudeRad, out var p))
            return false;
        double d = SignedDistance(_grounds, p);
        if (d >= BlendDistance)
            return false;
        double t = Math.Clamp(d / BlendDistance, 0, 1);
        double s = t * t * (3 - 2 * t);
        height = _layout.FieldElevation + (terrainHeight - _layout.FieldElevation) * s;
        return true;
    }

    /// <summary>Plan position of a point, false when it is clearly outside the airport's reach (cheap reject).</summary>
    private bool TryPlan(double latitudeRad, double longitudeRad, out PlanPoint p)
    {
        double dn = (latitudeRad - _latitude) * _metresPerRadLat;
        double dl = longitudeRad - _longitude;
        if (dl > Math.PI) dl -= 2 * Math.PI;
        else if (dl < -Math.PI) dl += 2 * Math.PI;
        double de = dl * _metresPerRadLon;
        if (dn * dn + de * de > _reach * _reach)
        {
            p = default;
            return false;
        }
        p = PlanPoint.FromGeodetic(_layout.Frame, new GeodeticPosition(latitudeRad, longitudeRad, 0));
        return true;
    }

    /// <summary>Signed distance from a plan point to an element's rectangle (negative inside), m.</summary>
    private static double SignedDistance(PavementElement e, PlanPoint p)
    {
        var (a, c) = e.ToLocal(p);
        double mid = (e.Start + e.End) * 0.5, half = (e.End - e.Start) * 0.5;
        double qx = Math.Abs(a - mid) - half, qy = Math.Abs(c - e.Offset) - e.HalfWidth;
        double ox = Math.Max(qx, 0), oy = Math.Max(qy, 0);
        return Math.Sqrt(ox * ox + oy * oy) + Math.Min(Math.Max(qx, qy), 0);
    }
}
