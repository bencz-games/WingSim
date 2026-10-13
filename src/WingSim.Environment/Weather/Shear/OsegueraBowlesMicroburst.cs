using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;

namespace WingSim.Environment.Weather.Shear;

/// <summary>
/// Oseguera–Bowles axisymmetric downburst (NASA TM-100632, 1988): an analytic, divergence-free,
/// infinitely differentiable microburst built on boundary-layer stagnation flow.
/// </summary>
/// <remarks>
/// <code>
/// u(r,z) = (λR²/(2r))·[1 − e^(−(r/R)²)]·[e^(−z/z*) − e^(−z/ε)]               radial, outward
/// w(r,z) = −λ·e^(−(r/R)²)·[ε(e^(−z/ε) − 1) − z*(e^(−z/z*) − 1)]               vertical, + up
/// </code>
/// R is the radius of the downdraft column, z* the height scale of the outflow above the boundary layer,
/// ε the boundary-layer thickness and λ (1/s) the intensity. Mass conservation
/// (1/r)∂(ru)/∂r + ∂w/∂z = 0 holds exactly; w(r, 0) = 0; well above the boundary layer the core downdraft
/// tends to −λ(z* − ε). The peak outflow is at r = 1.1209·R (root of 2x²e^(−x²) = 1 − e^(−x²)) and
/// z_m = ln(z*/ε)·z*ε/(z* − ε). The equations were re-derived and checked here for continuity (the NTRS scan
/// is hard to read); the model is valid in the lower kilometre — Vicroy (NASA TM-104053, 1991) adds
/// altitude shaping functions and can implement the same <see cref="WindFeature"/> contract later.
/// Strength evolves with a (1 − cos) growth / hold / decay envelope on λ and the cell may drift.
/// </remarks>
public sealed class OsegueraBowlesMicroburst : WindFeature
{
    /// <summary>x* = r_max/R of the peak outflow.</summary>
    public static readonly double PeakRadiusRatio = SolvePeakRadius();

    private readonly Vec3d _centerEcef;
    private readonly Quatd _centerNedToEcef;

    /// <param name="center">Centre of the downdraft at <paramref name="startTime"/> (height ignored).</param>
    /// <param name="radius">R, m.</param>
    /// <param name="heightScale">z*, m (≈ 200–600).</param>
    /// <param name="boundaryLayerThickness">ε, m (≈ 20–50).</param>
    /// <param name="lambda">λ, 1/s.</param>
    /// <param name="startTime">Time the growth starts, s.</param>
    /// <param name="growthTime">(1 − cos) growth, s (0 = full strength at start).</param>
    /// <param name="holdTime">Time at full strength, s (∞ = permanent).</param>
    /// <param name="decayTime">(1 + cos) decay, s.</param>
    /// <param name="driftNed">Drift of the cell (e.g. with the mean wind), NED, m/s.</param>
    public OsegueraBowlesMicroburst(GeodeticPosition center, double radius, double heightScale, double boundaryLayerThickness,
        double lambda, double startTime = 0, double growthTime = 0, double holdTime = double.PositiveInfinity,
        double decayTime = 0, Vec3d driftNed = default)
    {
        if (radius <= 0 || heightScale <= 0 || boundaryLayerThickness <= 0 || heightScale <= boundaryLayerThickness)
            throw new ArgumentException("Need R > 0 and z* > ε > 0.");
        Center = center with { Height = 0 };
        _centerEcef = Wgs84.GeodeticToEcef(Center);
        _centerNedToEcef = Wgs84.NedToEcef(center.Latitude, center.Longitude);
        Radius = radius;
        HeightScale = heightScale;
        BoundaryLayerThickness = boundaryLayerThickness;
        Lambda = lambda;
        StartTime = startTime;
        GrowthTime = Math.Max(growthTime, 0);
        HoldTime = Math.Max(holdTime, 0);
        DecayTime = Math.Max(decayTime, 0);
        DriftNed = driftNed;
    }

    /// <summary>Centre of the downdraft at <see cref="StartTime"/>, on the ellipsoid.</summary>
    public GeodeticPosition Center { get; }

    /// <summary>Downdraft radius R, m.</summary>
    public double Radius { get; }

    /// <summary>Characteristic height z* of the outflow decay, m.</summary>
    public double HeightScale { get; }

    /// <summary>Surface boundary-layer thickness ε, m.</summary>
    public double BoundaryLayerThickness { get; }

    /// <summary>Strength scale λ, 1/s.</summary>
    public double Lambda { get; }

    /// <summary>Time the growth starts, s.</summary>
    public double StartTime { get; }

    /// <summary>(1 − cos) growth duration, s.</summary>
    public double GrowthTime { get; }

    /// <summary>Time at full strength, s.</summary>
    public double HoldTime { get; }

    /// <summary>(1 + cos) decay duration, s.</summary>
    public double DecayTime { get; }

    /// <summary>Drift of the cell, NED, m/s.</summary>
    public Vec3d DriftNed { get; }

    /// <summary>Height of the peak outflow, m: z_m = ln(z*/ε)·z*ε/(z* − ε).</summary>
    public double PeakOutflowHeight => PeakHeight(HeightScale, BoundaryLayerThickness);

    /// <summary>Peak radial outflow at full strength, m/s (the headwind-to-tailwind change is twice this).</summary>
    public double PeakOutflow => RadialVelocity(PeakRadiusRatio * Radius, PeakOutflowHeight, 1.0);

    /// <summary>Core downdraft speed (positive down) at height z at full strength, m/s.</summary>
    public double CoreDowndraft(double height) => -VerticalVelocity(0, height, 1.0);

    /// <summary>
    /// Builds a microburst whose peak outflow (at r = 1.1209R, z = z_m) equals <paramref name="peakOutflow"/>.
    /// </summary>
    public static OsegueraBowlesMicroburst FromPeakOutflow(GeodeticPosition center, double peakOutflow, double radius,
        double heightScale = 400, double boundaryLayerThickness = 30, double startTime = 0, double growthTime = 0,
        double holdTime = double.PositiveInfinity, double decayTime = 0, Vec3d driftNed = default)
    {
        double zm = PeakHeight(heightScale, boundaryLayerThickness);
        double rm = PeakRadiusRatio * radius;
        double unit = radius * radius / (2 * rm) * (1 - Math.Exp(-PeakRadiusRatio * PeakRadiusRatio))
                      * (Math.Exp(-zm / heightScale) - Math.Exp(-zm / boundaryLayerThickness));
        return new OsegueraBowlesMicroburst(center, radius, heightScale, boundaryLayerThickness, peakOutflow / unit,
            startTime, growthTime, holdTime, decayTime, driftNed);
    }

    /// <summary>Strength envelope 0–1 at a time.</summary>
    public double Envelope(double time)
    {
        double t = time - StartTime;
        if (t < 0)
            return 0;
        if (t < GrowthTime)
            return 0.5 * (1 - Math.Cos(Math.PI * t / GrowthTime));
        t -= GrowthTime;
        if (t <= HoldTime)
            return 1;
        t -= HoldTime;
        if (t < DecayTime)
            return 0.5 * (1 + Math.Cos(Math.PI * t / DecayTime));
        return 0;
    }

    /// <summary>Radial (outward) velocity u(r, z) for a given envelope factor, m/s.</summary>
    public double RadialVelocity(double r, double height, double envelope)
    {
        double z = Math.Max(height, 0);
        double vertical = Math.Exp(-z / HeightScale) - Math.Exp(-z / BoundaryLayerThickness);
        double x2 = r * r / (Radius * Radius);
        // (R²/(2r))(1 − e^(−x²)) → r/2 as r → 0; use the series below x² = 1e-8 to avoid 0/0.
        double radial = x2 < 1e-8 ? 0.5 * r * (1 - 0.5 * x2) : Radius * Radius / (2 * r) * -Expm1(-x2);
        return envelope * Lambda * radial * vertical;
    }

    /// <summary>Vertical velocity w(r, z), positive up, for a given envelope factor, m/s.</summary>
    public double VerticalVelocity(double r, double height, double envelope)
    {
        double z = Math.Max(height, 0);
        double eps = BoundaryLayerThickness, zs = HeightScale;
        double bracket = eps * (Math.Exp(-z / eps) - 1) - zs * (Math.Exp(-z / zs) - 1);
        return -envelope * Lambda * Math.Exp(-r * r / (Radius * Radius)) * bracket;
    }

    /// <summary>Horizontal offset (north, east) of a point from the current centre of the cell, m.</summary>
    public (double North, double East) OffsetFromCenter(in WindQuery query)
    {
        var d = _centerNedToEcef.InverseRotate(query.PositionEcef - _centerEcef) - DriftNed * (query.Time - StartTime);
        return (d.X, d.Y);
    }

    /// <inheritdoc />
    public override Vec3d VelocityNed(in WindQuery query)
    {
        double env = Envelope(query.Time);
        if (env == 0)
            return Vec3d.Zero;
        var (n, e) = OffsetFromCenter(query);
        double r = Math.Sqrt(n * n + e * e);
        double h = query.HeightAboveGround;
        double u = RadialVelocity(r, h, env);
        double w = VerticalVelocity(r, h, env);
        var local = r > 1e-9 ? new Vec3d(u * n / r, u * e / r, -w) : new Vec3d(0, 0, -w);
        return query.NedToEcef.InverseRotate(_centerNedToEcef.Rotate(local));
    }

    /// <summary>e^x − 1, accurate for small |x|.</summary>
    private static double Expm1(double x) => Math.Abs(x) > 1e-5 ? Math.Exp(x) - 1 : x * (1 + 0.5 * x);

    private static double PeakHeight(double zs, double eps) => Math.Log(zs / eps) * zs * eps / (zs - eps);

    private static double SolvePeakRadius()
    {
        // f(x) = 1 − e^(−x²) − 2x²e^(−x²) changes sign once on (0.5, 2).
        double lo = 0.5, hi = 2.0;
        for (int i = 0; i < 100; i++)
        {
            double mid = 0.5 * (lo + hi);
            double e = Math.Exp(-mid * mid);
            double f = 1 - e - 2 * mid * mid * e;
            if (f < 0) lo = mid;
            else hi = mid;
        }
        return 0.5 * (lo + hi);
    }
}
