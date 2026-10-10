using WingSim.Core.Geodesy;

namespace WingSim.World.Airports;

/// <summary>
/// A point on the airport plan: metres east and north of the aerodrome reference point, in the local
/// tangent plane at field elevation. Airport layouts are drawn in this plane (like a survey chart); the
/// curvature of the Earth is applied when the plan is placed on the ellipsoid (<see cref="GroundCurvature"/>).
/// </summary>
public readonly record struct PlanPoint(double East, double North)
{
    public static PlanPoint operator +(PlanPoint a, PlanPoint b) => new(a.East + b.East, a.North + b.North);
    public static PlanPoint operator -(PlanPoint a, PlanPoint b) => new(a.East - b.East, a.North - b.North);
    public static PlanPoint operator *(PlanPoint a, double k) => new(a.East * k, a.North * k);

    public double Length => Math.Sqrt(East * East + North * North);

    /// <summary>Unit vector along a true heading (radians, clockwise from north).</summary>
    public static PlanPoint FromHeading(double heading) => new(Math.Sin(heading), Math.Cos(heading));

    /// <summary>Unit vector 90° to the right of a true heading.</summary>
    public static PlanPoint RightOf(double heading) => new(Math.Cos(heading), -Math.Sin(heading));

    public static double Dot(PlanPoint a, PlanPoint b) => a.East * b.East + a.North * b.North;

    /// <summary>Distance from <paramref name="a"/> to <paramref name="b"/>, m.</summary>
    public static double Distance(PlanPoint a, PlanPoint b) => (b - a).Length;

    /// <summary>True heading from <paramref name="a"/> towards <paramref name="b"/>, radians in [0, 2π).</summary>
    public static double Heading(PlanPoint a, PlanPoint b)
    {
        double h = Math.Atan2(b.East - a.East, b.North - a.North);
        return h < 0 ? h + 2 * Math.PI : h;
    }

    /// <summary>Plan position of a geodetic point relative to the frame origin (height ignored).</summary>
    public static PlanPoint FromGeodetic(LocalTangentFrame frame, GeodeticPosition position)
    {
        var enu = frame.EcefToLocal(Wgs84.GeodeticToEcef(position with { Height = frame.Origin.Height }));
        return new PlanPoint(enu.X, enu.Y);
    }
}

/// <summary>
/// The ellipsoid seen from the airport's tangent plane. A level surface drops below the plane by
/// ½·(e²/N + n²/M) at a horizontal offset (e, n) east/north (M, N = meridional and prime-vertical radii
/// of curvature at the reference latitude; Euler's theorem): 0.3 m at 2 km, 78 m at 32 km, the whole
/// visible horizon at altitude. Pavements, terrain and lights all use this one function, so they sit on
/// the same curved surface as the physics ground (the ellipsoid raised to field elevation, see
/// <see cref="FlatAirportWorld"/>).
/// </summary>
/// <param name="Meridional">M, radius of curvature of the meridian, m.</param>
/// <param name="PrimeVertical">N, radius of curvature of the prime vertical, m.</param>
public readonly record struct GroundCurvature(double Meridional, double PrimeVertical)
{
    /// <summary>Radii of the WGS-84 ellipsoid (plus <paramref name="height"/>) at a geodetic latitude.</summary>
    public static GroundCurvature At(double latitude, double height = 0)
    {
        const double a = 6_378_137.0;
        const double e2 = 6.69437999014e-3;
        double s = Math.Sin(latitude);
        double w2 = 1 - e2 * s * s;
        double n = a / Math.Sqrt(w2);
        double m = a * (1 - e2) / (w2 * Math.Sqrt(w2));
        return new GroundCurvature(m + height, n + height);
    }

    /// <summary>Depth of the level surface below the tangent plane at (east, north) metres from the origin.</summary>
    public double Drop(double east, double north) => 0.5 * (east * east / PrimeVertical + north * north / Meridional);
}
