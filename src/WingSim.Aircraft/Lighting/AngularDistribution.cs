using WingSim.Core.Mathematics;

namespace WingSim.Aircraft.Lighting;

/// <summary>
/// Relative luminous intensity of a light as a function of direction, in the light's own frame
/// (x = optical axis, y = right, z = down; see <see cref="ExteriorLight"/>). Two shapes cover aircraft
/// lighting:
/// <list type="bullet">
/// <item><b>Beam</b> (landing, taxi, logo, wing lights): rotationally symmetric, a core lobe
/// <c>exp(−a (1 − cos θ))</c> whose half maximum falls at FWHM/2, plus a wider spill lobe, cut off by the housing;</item>
/// <item><b>Tables</b> (position lights, anti-collision lights): horizontal × vertical factors, the form in
/// which FAR 25.1391–25.1401 state their minimums (per dihedral angle and per elevation band).</item>
/// </list>
/// The renderer evaluates the exact distribution on the CPU for what the eye sees (light sprites) and a
/// fitted two-lobe <see cref="ShadingLobe"/> on the GPU for what the light illuminates.
/// </summary>
public sealed class AngularDistribution
{
    private const double Deg = Math.PI / 180;

    private readonly bool _beam;
    private readonly double _coreA, _coreW, _spillA, _spillW, _cosCutoff, _cutoffFade;
    private readonly double[] _hAngle = [], _hValue = [], _vAngle = [], _vValue = [];

    private AngularDistribution(bool beam, double coreA, double coreW, double spillA, double spillW, double cosCutoff, double cutoffFade)
    {
        _beam = beam;
        _coreA = coreA;
        _coreW = coreW;
        _spillA = spillA;
        _spillW = spillW;
        _cosCutoff = cosCutoff;
        _cutoffFade = cutoffFade;
        Lobe = new ShadingLobe(Vec3d.UnitX, coreA, coreW, spillA, spillW, cosCutoff, cutoffFade);
        SolidAngleIntegral = IntegrateBeam();
    }

    private AngularDistribution(double[] hAngle, double[] hValue, double[] vAngle, double[] vValue)
    {
        _hAngle = hAngle;
        _hValue = hValue;
        _vAngle = vAngle;
        _vValue = vValue;
        (SolidAngleIntegral, Lobe) = Integrate();
    }

    /// <summary>The same intensity in every direction.</summary>
    public static AngularDistribution Isotropic { get; } = FromTables(null, null);

    /// <summary>∫ factor dΩ, sr: luminous flux = peak intensity × this (importance of the light).</summary>
    public double SolidAngleIntegral { get; }

    /// <summary>Two-lobe approximation for surface lighting on the GPU.</summary>
    public ShadingLobe Lobe { get; }

    /// <summary>
    /// Rotationally symmetric beam: core of full width at half maximum <paramref name="fwhmDeg"/>, spill
    /// lobe of relative peak <paramref name="spill"/> and width <paramref name="spillFwhmDeg"/>, nothing
    /// beyond <paramref name="cutoffDeg"/> from the axis (1° fade). The factor is 1 on the axis.
    /// </summary>
    public static AngularDistribution FromBeam(double fwhmDeg, double spill, double spillFwhmDeg, double cutoffDeg)
    {
        if (fwhmDeg <= 0 || fwhmDeg >= 180 || spill < 0 || spillFwhmDeg <= 0 || spillFwhmDeg >= 360 || cutoffDeg <= 0 || cutoffDeg > 180)
            throw new ArgumentException("Beam: 0 < fwhm < 180°, spill ≥ 0, 0 < spillFwhm < 360°, 0 < cutoff ≤ 180°.");
        double coreA = HalfMaximumSharpness(fwhmDeg);
        double spillA = HalfMaximumSharpness(Math.Min(spillFwhmDeg, 359));
        double coreW = 1 / (1 + spill), spillW = spill / (1 + spill);
        double cosCutoff = Math.Cos(cutoffDeg * Deg);
        double fade = 1 / Math.Max(Math.Cos((cutoffDeg - 1) * Deg) - cosCutoff, 1e-4);
        return new AngularDistribution(true, coreA, coreW, spillA, spillW, cosCutoff, fade);
    }

    /// <summary>
    /// Horizontal × vertical tables of [angle °, factor] (azimuth −180…180, positive right; elevation
    /// −90…90, positive up), linear in between, zero outside the table's range. Null = 1 everywhere.
    /// </summary>
    public static AngularDistribution FromTables(IReadOnlyList<double[]>? horizontal, IReadOnlyList<double[]>? vertical)
    {
        var (ha, hv) = horizontal is null ? ([-180.0, 180.0], [1.0, 1.0]) : Table(horizontal, -180, 180, "horizontal");
        var (va, vv) = vertical is null ? ([-90.0, 90.0], [1.0, 1.0]) : Table(vertical, -90, 90, "vertical");
        return new AngularDistribution(ha, hv, va, vv);
    }

    /// <summary>Factor in a unit direction of the light frame (x axis, y right, z down).</summary>
    public double Factor(Vec3d local)
    {
        if (_beam)
        {
            double c = Math.Clamp(local.X, -1, 1);
            double f = _coreW * Math.Exp(_coreA * (c - 1)) + _spillW * Math.Exp(_spillA * (c - 1));
            return f * Math.Clamp((c - _cosCutoff) * _cutoffFade, 0, 1);
        }
        double azimuth = Math.Atan2(local.Y, local.X) / Deg;
        double elevation = Math.Asin(Math.Clamp(-local.Z, -1, 1)) / Deg;
        return Interpolate(_hAngle, _hValue, azimuth) * Interpolate(_vAngle, _vValue, elevation);
    }

    /// <summary>Factor at an azimuth (positive right) and elevation (positive up), degrees.</summary>
    public double Factor(double azimuthDeg, double elevationDeg)
    {
        double ce = Math.Cos(elevationDeg * Deg);
        return Factor(new Vec3d(ce * Math.Cos(azimuthDeg * Deg), ce * Math.Sin(azimuthDeg * Deg), -Math.Sin(elevationDeg * Deg)));
    }

    /// <summary>Sharpness a of exp(−a (1 − cos θ)) that halves at θ = FWHM / 2.</summary>
    public static double HalfMaximumSharpness(double fwhmDeg) => Math.Log(2) / (1 - Math.Cos(0.5 * fwhmDeg * Deg));

    private static (double[] Angles, double[] Values) Table(IReadOnlyList<double[]> rows, double min, double max, string name)
    {
        if (rows.Count < 2)
            throw new ArgumentException($"The {name} table needs at least two [angle, factor] rows.");
        var angles = new double[rows.Count];
        var values = new double[rows.Count];
        for (int i = 0; i < rows.Count; i++)
        {
            if (rows[i] is not { Length: 2 })
                throw new ArgumentException($"The {name} table rows must be [angle, factor].");
            angles[i] = rows[i][0];
            values[i] = rows[i][1];
            if (angles[i] < min || angles[i] > max || values[i] < 0 || !double.IsFinite(values[i]))
                throw new ArgumentException($"The {name} table: angles in [{min}, {max}]°, factors ≥ 0.");
            if (i > 0 && angles[i] <= angles[i - 1])
                throw new ArgumentException($"The {name} table: angles must increase.");
        }
        return (angles, values);
    }

    private static double Interpolate(double[] angles, double[] values, double x)
    {
        if (x < angles[0] || x > angles[^1])
            return 0;
        int i = 1;
        while (i < angles.Length - 1 && x > angles[i])
            i++;
        double t = (x - angles[i - 1]) / (angles[i] - angles[i - 1]);
        return values[i - 1] + (values[i] - values[i - 1]) * t;
    }

    private double IntegrateBeam()
    {
        // ∫ f dΩ = 2π ∫ f(cos θ) d(cos θ).
        const int steps = 4096;
        double sum = 0;
        for (int i = 0; i < steps; i++)
        {
            double c = -1 + 2 * (i + 0.5) / steps;
            sum += Factor(new Vec3d(c, Math.Sqrt(1 - c * c), 0));
        }
        return 2 * Math.PI * sum * 2 / steps;
    }

    /// <summary>
    /// Flux, flux-weighted mean direction and the cone around it holding 97 % of the flux: a sector light
    /// becomes a uniform cone for surface lighting (it only matters at night, as a coloured wash).
    /// </summary>
    private (double Flux, ShadingLobe Lobe) Integrate()
    {
        const int rows = 90, cols = 180;
        var samples = new (Vec3d Dir, double Weight)[rows * cols];
        double flux = 0;
        var mean = Vec3d.Zero;
        for (int r = 0; r < rows; r++)
        {
            double c = -1 + 2 * (r + 0.5) / rows;   // equal-area bands in cos(polar), polar axis = light x
            double s = Math.Sqrt(1 - c * c);
            for (int k = 0; k < cols; k++)
            {
                double phi = 2 * Math.PI * (k + 0.5) / cols;
                var d = new Vec3d(c, s * Math.Cos(phi), s * Math.Sin(phi));
                double w = Factor(d);
                samples[r * cols + k] = (d, w);
                flux += w;
                mean += d * w;
            }
        }
        double cell = 4 * Math.PI / (rows * cols);
        flux *= cell;
        if (flux <= 0)
            return (0, new ShadingLobe(Vec3d.UnitX, 0, 0, 0, 0, 1, 1));
        var axis = mean.Length > 1e-6 * flux / cell ? mean.Normalized() : Vec3d.UnitX;

        // Smooth lobe with the same flux and the same mean cosine about the axis (von Mises–Fisher moment
        // fit, mean resultant length R = coth κ − 1/κ), limited to the cone holding 99.5 % of the flux with
        // a wide fade: the wash a position light throws on the ground has no hard outline, and a beacon
        // lights only its own hemisphere.
        double resultant = Math.Clamp(mean.Length * cell / flux, 0, 0.995);
        double lo = 1e-4, hi = 400;
        for (int i = 0; i < 80; i++)
        {
            double k = 0.5 * (lo + hi);
            if (1 / Math.Tanh(k) - 1 / k < resultant)
                lo = k;
            else
                hi = k;
        }
        double kappa = 0.5 * (lo + hi);

        var cosines = new (double Cos, double Weight)[samples.Length];
        for (int i = 0; i < samples.Length; i++)
            cosines[i] = (Vec3d.Dot(samples[i].Dir, axis), samples[i].Weight);
        Array.Sort(cosines, (x, y) => y.Cos.CompareTo(x.Cos));
        double target = 0.995 * flux / cell, acc = 0, cosCutoff = -1;
        foreach (var (cos, weight) in cosines)
        {
            acc += weight;
            if (acc >= target)
            {
                cosCutoff = cos;
                break;
            }
        }
        double fade = 1 / Math.Max(0.5 * (1 - cosCutoff), 0.05);
        cosCutoff = Math.Max(cosCutoff - 0.5 / fade, -1);
        // Scale so the clipped lobe carries the whole flux: 2π ∫ e^{κ(c−1)} saturate((c − cMin)·fade) dc.
        double lobeIntegral = 0;
        const int steps = 2048;
        for (int i = 0; i < steps; i++)
        {
            double c = -1 + 2 * (i + 0.5) / steps;
            lobeIntegral += Math.Exp(kappa * (c - 1)) * Math.Clamp((c - cosCutoff) * fade, 0, 1);
        }
        lobeIntegral *= 2 * Math.PI * 2 / steps;
        return (flux, new ShadingLobe(axis, kappa, flux / lobeIntegral, 0, 0, cosCutoff, fade));
    }
}

/// <summary>
/// GPU form of a distribution: I(c) = I_peak · (CoreWeight·e^{CoreSharpness (c−1)} + SpillWeight·e^{SpillSharpness (c−1)})
/// · saturate((c − CosCutoff) · CutoffFade), with c the cosine to <see cref="Axis"/> (light frame).
/// </summary>
public readonly record struct ShadingLobe(Vec3d Axis, double CoreSharpness, double CoreWeight, double SpillSharpness,
    double SpillWeight, double CosCutoff, double CutoffFade)
{
    /// <summary>Evaluates the lobe for a unit direction of the light frame.</summary>
    public double Factor(Vec3d local)
    {
        double c = Vec3d.Dot(local, Axis);
        double f = CoreWeight * Math.Exp(CoreSharpness * (c - 1)) + SpillWeight * Math.Exp(SpillSharpness * (c - 1));
        return f * Math.Clamp((c - CosCutoff) * CutoffFade, 0, 1);
    }
}
