using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;

namespace WingSim.Environment.Weather.Gusts;

/// <summary>
/// Temporal (1 − cos) gust event: rises, holds and decays in time, uniform in space. Used for training
/// scenarios such as a "gusting crosswind" (FAA FSTD Directive 2 / 14 CFR Part 60) and for response tests.
/// Phases follow JSBSim's <c>OneMinusCosineProfile</c> idea (start-up / steady / end), re-implemented.
/// </summary>
public sealed class CosineGustEvent : WindFeature
{
    /// <param name="amplitudeNed">Peak gust velocity (air velocity), NED, m/s.</param>
    /// <param name="startTime">Simulation time the rise begins, s.</param>
    /// <param name="riseTime">Duration of the (1 − cos)/2 rise, s.</param>
    /// <param name="holdTime">Duration at full amplitude, s.</param>
    /// <param name="decayTime">Duration of the (1 + cos)/2 decay, s.</param>
    public CosineGustEvent(Vec3d amplitudeNed, double startTime, double riseTime, double holdTime, double decayTime)
    {
        AmplitudeNed = amplitudeNed;
        StartTime = startTime;
        RiseTime = Math.Max(riseTime, 0);
        HoldTime = Math.Max(holdTime, 0);
        DecayTime = Math.Max(decayTime, 0);
    }

    /// <summary>Peak gust velocity (air velocity), NED, m/s.</summary>
    public Vec3d AmplitudeNed { get; }

    /// <summary>Simulation time the rise begins, s.</summary>
    public double StartTime { get; }

    /// <summary>Duration of the rise, s.</summary>
    public double RiseTime { get; }

    /// <summary>Duration at full amplitude, s.</summary>
    public double HoldTime { get; }

    /// <summary>Duration of the decay, s.</summary>
    public double DecayTime { get; }

    /// <summary>Simulation time the gust is over, s.</summary>
    public double EndTime => StartTime + RiseTime + HoldTime + DecayTime;

    /// <summary>Profile 0–1 at a time.</summary>
    public double Profile(double time)
    {
        double t = time - StartTime;
        if (t <= 0)
            return 0;
        if (t < RiseTime)
            return 0.5 * (1 - Math.Cos(Math.PI * t / RiseTime));
        t -= RiseTime;
        if (t <= HoldTime)
            return 1;
        t -= HoldTime;
        if (t < DecayTime)
            return 0.5 * (1 + Math.Cos(Math.PI * t / DecayTime));
        return 0;
    }

    /// <inheritdoc />
    public override Vec3d VelocityNed(in WindQuery query) => AmplitudeNed * Profile(query.Time);
}

/// <summary>Shape of a spatial discrete gust.</summary>
public enum GustShape
{
    /// <summary>MIL-F-8785C §3.7.4 ramp: (V_m/2)(1 − cos(πx/d_m)) for 0 ≤ x ≤ d_m, then V_m.</summary>
    Ramp,

    /// <summary>Full (1 − cos) gust over 2·d_m: rises to V_m at x = d_m and back to 0 (CS/FAR 25.341 shape with H = d_m).</summary>
    Full,
}

/// <summary>
/// Spatial (1 − cos) discrete gust (MIL-F-8785C §3.7.4): a frozen gust front, fixed to the ground or
/// drifting with a given velocity, that sweeps the airframe from nose to tail. It is a function of
/// position, so per-strip sampling (later) will make the tail meet the gust Δx/V after the wing.
/// </summary>
public sealed class SpatialCosineGust : WindFeature
{
    private readonly Vec3d _originEcef;
    private readonly Quatd _originNedToEcef;
    private readonly Vec3d _direction;

    /// <param name="origin">Point where the front is at <paramref name="startTime"/> (height ignored).</param>
    /// <param name="propagationNed">
    /// Direction the gust front advances into (from the origin), NED; normalised. Points the front has
    /// passed are inside the gust. For a ground-fixed gust (no drift) met by an aircraft flying in direction
    /// d, use −d: relative to the aircraft the front advances towards it.
    /// </param>
    /// <param name="gradientDistance">d_m (or H for CS-25.341), m.</param>
    /// <param name="amplitudeNed">Peak gust velocity V_m (air velocity), NED, m/s.</param>
    /// <param name="shape">Ramp or full gust.</param>
    /// <param name="frontVelocityNed">Drift of the frozen pattern (e.g. the mean wind), NED, m/s.</param>
    /// <param name="startTime">Time at which the front passes the origin, s.</param>
    public SpatialCosineGust(GeodeticPosition origin, Vec3d propagationNed, double gradientDistance, Vec3d amplitudeNed,
        GustShape shape = GustShape.Full, Vec3d frontVelocityNed = default, double startTime = 0)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(gradientDistance);
        _originEcef = Wgs84.GeodeticToEcef(origin with { Height = 0 });
        _originNedToEcef = Wgs84.NedToEcef(origin.Latitude, origin.Longitude);
        _direction = propagationNed.Normalized();
        GradientDistance = gradientDistance;
        AmplitudeNed = amplitudeNed;
        Shape = shape;
        FrontVelocityNed = frontVelocityNed;
        StartTime = startTime;
    }

    /// <summary>Gradient distance d_m (H for CS-25.341), m.</summary>
    public double GradientDistance { get; }

    /// <summary>Peak gust velocity V_m (air velocity), NED, m/s.</summary>
    public Vec3d AmplitudeNed { get; }

    /// <summary>Ramp or full (1 − cos) gust.</summary>
    public GustShape Shape { get; }

    /// <summary>Drift of the frozen pattern, NED, m/s.</summary>
    public Vec3d FrontVelocityNed { get; }

    /// <summary>Time at which the front passes the origin, s.</summary>
    public double StartTime { get; }

    /// <summary>Gust profile 0–1 as a function of the penetration distance x behind the front, m.</summary>
    public double Profile(double x)
    {
        double d = GradientDistance;
        if (x <= 0)
            return 0;
        if (Shape == GustShape.Ramp)
            return x >= d ? 1 : 0.5 * (1 - Math.Cos(Math.PI * x / d));
        return x >= 2 * d ? 0 : 0.5 * (1 - Math.Cos(Math.PI * x / d));
    }

    /// <summary>Distance (m) the query point lies behind the front along the propagation direction.</summary>
    public double PenetrationDistance(in WindQuery query)
    {
        var offsetNed = _originNedToEcef.InverseRotate(query.PositionEcef - _originEcef);
        var travelled = FrontVelocityNed * (query.Time - StartTime);
        // The front starts at the origin and advances along the direction with the drift; points the front
        // has already passed have positive penetration.
        return Vec3d.Dot(_direction, travelled - offsetNed);
    }

    /// <inheritdoc />
    public override Vec3d VelocityNed(in WindQuery query)
    {
        double p = Profile(PenetrationDistance(query));
        if (p == 0)
            return Vec3d.Zero;
        var vEcef = _originNedToEcef.Rotate(AmplitudeNed * p);
        return query.NedToEcef.InverseRotate(vEcef);
    }
}

/// <summary>
/// CS-25.341(a) / 14 CFR 25.341(a) tuned discrete gust: U_ds = U_ref·F_g·(H/107)^⅙ (EAS), (1 − cos) over 2H,
/// H = 9–107 m. U_ref decreases linearly from 17.07 m/s EAS at sea level to 13.41 m/s at 4572 m and to
/// 6.36 m/s at 18288 m (56, 44 and 20.86 ft/s).
/// </summary>
public static class TunedDiscreteGust
{
    /// <summary>Reference gust velocity U_ref (m/s EAS) at an altitude (m).</summary>
    public static double ReferenceVelocity(double altitude)
    {
        if (altitude <= 0)
            return 17.07;
        if (altitude <= 4572)
            return MathUtil.Lerp(17.07, 13.41, altitude / 4572);
        if (altitude <= 18288)
            return MathUtil.Lerp(13.41, 6.36, (altitude - 4572) / (18288 - 4572));
        return 6.36;
    }

    /// <summary>Design gust velocity U_ds in TAS (m/s) for gust gradient H (m), flight-profile alleviation F_g and density ratio σ.</summary>
    public static double DesignVelocity(double gradientDistance, double altitude, double flightProfileAlleviation, double densityRatio)
    {
        double h = Math.Clamp(gradientDistance, 9, 107);
        double uEas = ReferenceVelocity(altitude) * flightProfileAlleviation * Math.Pow(h / 107.0, 1.0 / 6.0);
        return uEas / Math.Sqrt(densityRatio);
    }
}
