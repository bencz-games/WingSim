using WingSim.Core.Mathematics;

namespace WingSim.Environment.Weather;

/// <summary>Wind at one altitude band: direction the wind blows FROM (true, radians) and speed (m/s).</summary>
public readonly record struct WindLayer(double AltitudeMsl, double FromDirection, double Speed)
{
    /// <summary>Horizontal air velocity, NED (north, east), m/s.</summary>
    public (double North, double East) Components => (-Math.Cos(FromDirection) * Speed, -Math.Sin(FromDirection) * Speed);
}

/// <summary>
/// Surface wind as reported by a METAR (<c>dddffGggKT</c>): mean over 10 min at the reference height
/// (10 m by WMO convention) and the highest 3-s gust.
/// </summary>
/// <param name="FromDirection">True direction the wind blows from, rad.</param>
/// <param name="Speed">Mean speed at <paramref name="ReferenceHeight"/>, m/s.</param>
/// <param name="GustSpeed">Reported gust, m/s (0 or ≤ <paramref name="Speed"/> = no gust group).</param>
/// <param name="ReferenceHeight">Anemometer height, m.</param>
public readonly record struct SurfaceWind(double FromDirection, double Speed, double GustSpeed = 0, double ReferenceHeight = 10)
{
    /// <summary>
    /// Peak factor g in G = U·(1 + g·I_u) for a 3-s gust in a 10-min record. Values of 2.5–3 are typical
    /// over open terrain (Wieringa 1973; WMO/TD-1555, Harper et al. 2010). Estimate: 2.5.
    /// </summary>
    public const double PeakFactor = 2.5;

    /// <summary>Longitudinal turbulence intensity σ_u (m/s) implied by the gust: σ_u ≈ (G − U)/g.</summary>
    public double GustSigmaU => GustSpeed > Speed ? (GustSpeed - Speed) / PeakFactor : 0.0;
}

/// <summary>Shape of the mean-wind profile inside the surface layer.</summary>
public enum WindProfileLaw
{
    /// <summary>Monin–Obukhov similarity: U ∝ ln(z/z0) − ψ_m(z/L) + ψ_m(z0/L).</summary>
    MoninObukhov,

    /// <summary>Engineering power law U ∝ z^α (α ≈ 0.10 unstable, 0.14 neutral, 0.25–0.40 stable).</summary>
    PowerLaw,
}

/// <summary>Atmospheric boundary-layer parameters for the mean wind profile.</summary>
/// <param name="RoughnessLength">Aerodynamic roughness z0, m (0.03 airport / open terrain, 0.1 crops, 0.5–1.5 forest/city).</param>
/// <param name="Height">Boundary-layer depth h_BL above ground, m (200–500 stable night, 1–2 km convective day). 0 disables the profile.</param>
/// <param name="ObukhovLength">Obukhov length L, m: +∞ neutral, &gt; 0 stable, &lt; 0 unstable.</param>
/// <param name="SurfaceBacking">
/// Ekman turning, rad: how far the surface wind is backed (direction-from rotated anticlockwise) from the
/// wind at the top of the boundary layer when no surface wind is given. 15–45° in the northern hemisphere
/// (more over land and at night); use a negative value in the southern hemisphere.
/// </param>
/// <param name="Law">Profile law in the surface layer.</param>
/// <param name="PowerExponent">α for <see cref="WindProfileLaw.PowerLaw"/>.</param>
public readonly record struct BoundaryLayer(
    double RoughnessLength = 0.03,
    double Height = 500,
    double ObukhovLength = double.PositiveInfinity,
    double SurfaceBacking = 0,
    WindProfileLaw Law = WindProfileLaw.MoninObukhov,
    double PowerExponent = 0.14)
{
    /// <summary>Neutral boundary layer over an airport, 500 m deep, no Ekman turning.</summary>
    public static BoundaryLayer Default => new(0.03);

    /// <summary>Von Kármán constant (Högström 1996).</summary>
    public const double Karman = 0.40;

    /// <summary>
    /// Integrated stability function ψ_m(ζ), ζ = z/L. Stable: Businger–Dyer ψ_m = −5ζ (Dyer 1974);
    /// unstable: Paulson (1970), x = (1 − 16ζ)^¼, ψ_m = 2ln((1+x)/2) + ln((1+x²)/2) − 2atan x + π/2.
    /// </summary>
    public static double StabilityFunction(double zeta)
    {
        if (zeta >= 0)
            return -5.0 * zeta;
        double x = Math.Sqrt(Math.Sqrt(1.0 - 16.0 * zeta));
        return 2.0 * Math.Log((1.0 + x) / 2.0) + Math.Log((1.0 + x * x) / 2.0) - 2.0 * Math.Atan(x) + Math.PI / 2.0;
    }

    /// <summary>
    /// Profile shape Φ(z): for Monin–Obukhov U(z) = (u*/κ)·Φ(z) with Φ = ln(z/z0) − ψ_m(z/L) + ψ_m(z0/L).
    /// Only ratios Φ(z1)/Φ(z2) are used, so the power law can share the interface. Monotonic in z.
    /// </summary>
    public double Shape(double z)
    {
        double z0 = RoughnessLength;
        z = Math.Max(z, z0 * 1.01);
        if (Law == WindProfileLaw.PowerLaw)
            return Math.Pow(z, PowerExponent) - Math.Pow(z0, PowerExponent);
        double invL = double.IsInfinity(ObukhovLength) ? 0.0 : 1.0 / ObukhovLength;
        return Math.Log(z / z0) - StabilityFunction(z * invL) + StabilityFunction(z0 * invL);
    }

    /// <summary>Friction velocity u* (m/s) for a mean speed at a height (Monin–Obukhov law only).</summary>
    public double FrictionVelocity(double speed, double height) => Karman * speed / Shape(height);
}

/// <summary>
/// Immutable mean-wind field over one point of the ground: winds aloft (layers, interpolated by
/// components), an optional METAR surface wind and a boundary layer joining the two.
/// </summary>
/// <remarks>
/// <para>
/// Layers are interpolated component-wise (north, east), never as (direction, speed): polar interpolation
/// is ill-conditioned near calm and through large direction changes (doc 03 §3.3).
/// </para>
/// <para>
/// Boundary layer (doc 03 §3.4): inside the surface layer (z ≤ max(0.1·h_BL, z_ref)) the speed follows the
/// Monin–Obukhov (or power-law) profile scaled to the surface wind, with the surface direction. Between the
/// surface layer and h_BL speed and direction blend with a log-height weight to the free wind at h_BL — an
/// Ekman-like, monotonic veer with height. Without a METAR surface wind the profile is scaled from the
/// wind at h_BL (log law to the top of the boundary layer, which gives the typical U10/U_top ≈ 0.55–0.6
/// over land) and the surface direction is backed by <see cref="BoundaryLayer.SurfaceBacking"/>.
/// In the neutral case with no surface wind the result is exactly the log law from z0 to h_BL.
/// </para>
/// </remarks>
public sealed class WindProfile
{
    private readonly WindLayer[] _layers;
    private readonly double[] _north;
    private readonly double[] _east;

    /// <summary>No wind anywhere.</summary>
    public static WindProfile Calm { get; } = new([], BoundaryLayer.Default, null);

    /// <summary>Builds the immutable profile (layers sorted by altitude); construction allocates, queries do not.</summary>
    public WindProfile(IEnumerable<WindLayer> layers, BoundaryLayer boundaryLayer, SurfaceWind? surface = null)
    {
        _layers = [.. layers];
        Array.Sort(_layers, static (a, b) => a.AltitudeMsl.CompareTo(b.AltitudeMsl));
        _north = new double[_layers.Length];
        _east = new double[_layers.Length];
        for (int i = 0; i < _layers.Length; i++)
            (_north[i], _east[i]) = _layers[i].Components;
        BoundaryLayer = boundaryLayer;
        Surface = surface;
    }

    /// <summary>Winds aloft, sorted by altitude.</summary>
    public IReadOnlyList<WindLayer> Layers => _layers;

    /// <summary>Boundary-layer parameters below the first layer.</summary>
    public BoundaryLayer BoundaryLayer { get; }

    /// <summary>METAR surface wind, or null (derived from the winds aloft).</summary>
    public SurfaceWind? Surface { get; }

    /// <summary>True if the profile has no wind at all.</summary>
    public bool IsCalm => _layers.Length == 0 && (Surface is not { } s || (s.Speed <= 0 && s.GustSpeed <= 0));

    /// <summary>Mean wind (air velocity) in NED, m/s. Vertical component is zero. Allocation free.</summary>
    public Vec3d VelocityNed(double altitudeMsl, double heightAboveGround)
    {
        if (IsCalm)
            return Vec3d.Zero;

        var bl = BoundaryLayer;
        double h = bl.Height;
        if (h <= 0 || heightAboveGround >= h)
        {
            var (n, e) = FreeWind(altitudeMsl);
            return new Vec3d(n, e, 0);
        }

        // Wind at the top of the boundary layer over this ground point.
        double groundMsl = altitudeMsl - heightAboveGround;
        var (nTop, eTop) = FreeWind(groundMsl + h);
        double sTop = Math.Sqrt(nTop * nTop + eTop * eTop);

        double zRef, sRef, fromRef;
        if (Surface is { } sfc)
        {
            zRef = Math.Max(sfc.ReferenceHeight, bl.RoughnessLength * 2);
            sRef = sfc.Speed;
            fromRef = sfc.FromDirection;
        }
        else
        {
            zRef = Math.Min(10.0, 0.5 * h);
            sRef = sTop * bl.Shape(zRef) / bl.Shape(h);
            fromRef = FromDirectionOf(nTop, eTop) - bl.SurfaceBacking;
        }
        double fromTop = sTop > 1e-6 ? FromDirectionOf(nTop, eTop) : fromRef;
        if (sRef < 1e-6)
            fromRef = fromTop;

        double z = Math.Max(heightAboveGround, bl.RoughnessLength * 1.01);
        double zSurface = Math.Min(Math.Max(0.1 * h, zRef), h);
        double speed, from;
        if (z <= zSurface)
        {
            speed = sRef * bl.Shape(z) / bl.Shape(zRef);
            from = fromRef;
        }
        else
        {
            double sSurface = sRef * bl.Shape(zSurface) / bl.Shape(zRef);
            double w = Math.Log(z / zSurface) / Math.Log(h / zSurface);
            speed = MathUtil.Lerp(sSurface, sTop, w);
            from = fromRef + MathUtil.WrapPi(fromTop - fromRef) * w;
        }
        return new Vec3d(-Math.Cos(from) * speed, -Math.Sin(from) * speed, 0);
    }

    /// <summary>
    /// Free-atmosphere wind (above the boundary layer). From the layers when present; otherwise the
    /// surface wind extrapolated to the top of the boundary layer (and veered by the Ekman turning).
    /// </summary>
    private (double North, double East) FreeWind(double altitudeMsl)
    {
        if (_layers.Length > 0)
            return InterpolateLayers(altitudeMsl);

        var sfc = Surface!.Value;
        var bl = BoundaryLayer;
        double h = Math.Max(bl.Height, sfc.ReferenceHeight);
        double zRef = Math.Max(sfc.ReferenceHeight, bl.RoughnessLength * 2);
        double speed = sfc.Speed * bl.Shape(h) / bl.Shape(zRef);
        double from = sfc.FromDirection + bl.SurfaceBacking;
        return (-Math.Cos(from) * speed, -Math.Sin(from) * speed);
    }

    private (double North, double East) InterpolateLayers(double altitudeMsl)
    {
        int last = _layers.Length - 1;
        if (altitudeMsl <= _layers[0].AltitudeMsl)
            return (_north[0], _east[0]);
        if (altitudeMsl >= _layers[last].AltitudeMsl)
            return (_north[last], _east[last]);
        int i = 0;
        while (altitudeMsl > _layers[i + 1].AltitudeMsl)
            i++;
        double t = (altitudeMsl - _layers[i].AltitudeMsl) / (_layers[i + 1].AltitudeMsl - _layers[i].AltitudeMsl);
        return (MathUtil.Lerp(_north[i], _north[i + 1], t), MathUtil.Lerp(_east[i], _east[i + 1], t));
    }

    /// <summary>Direction the wind blows FROM (rad, true) for a NED air velocity.</summary>
    public static double FromDirectionOf(double north, double east) => Math.Atan2(-east, -north);
}
