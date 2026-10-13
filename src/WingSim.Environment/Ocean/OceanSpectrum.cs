namespace WingSim.Environment.Ocean;

/// <summary>
/// Wind sea statistics for the water surface (docs/WORLD_DATA.md §8.5): the Pierson–Moskowitz spectrum of a
/// fully developed sea with a cos² directional spreading, deep-water dispersion ω² = g k, and the mean square
/// slope of Cox &amp; Munk (1954), which sets the width of the sun glint.
/// <para>
/// The spectrum's slope variance diverges logarithmically with the cut-off (the ω⁻⁵ tail), so the rendered
/// waves (an FFT up to some wavenumber) carry only part of it; the rest — short gravity and capillary waves
/// far below a pixel — is the difference to the Cox–Munk total, and goes into the BRDF's roughness. The
/// cumulative variance below a cut-off has a closed form, <see cref="ResolvedSlopeVariance"/>, which is what
/// lets the shader split "visible waves" from "glint width" consistently at any pixel footprint.
/// </para>
/// </summary>
public static class OceanSpectrum
{
    /// <summary>g, m/s² (deep-water dispersion ω² = g·k).</summary>
    public const double Gravity = 9.80665;

    /// <summary>Phillips' constant of the Pierson–Moskowitz spectrum.</summary>
    public const double Alpha = 8.1e-3;

    /// <summary>Pierson–Moskowitz shape constant (ω₀ = g / U₁₉.₅).</summary>
    public const double Beta = 0.74;

    /// <summary>Wind at 19.5 m (Pierson–Moskowitz's reference height) from the 10 m wind, neutral log profile.</summary>
    public static double Wind19(double wind10) => 1.026 * wind10;

    /// <summary>Wind at 12.5 m (Cox and Munk's anemometer height) from the 10 m wind.</summary>
    public static double Wind12(double wind10) => 1.010 * wind10;

    /// <summary>ω₀ = g / U₁₉.₅, rad/s (infinite in calm air).</summary>
    public static double Omega0(double wind10) => wind10 > 0.01 ? Gravity / Wind19(wind10) : double.PositiveInfinity;

    /// <summary>Peak angular frequency ω_p = ω₀ (4β/5)^¼ ≈ 0.877 g / U₁₉.₅, rad/s.</summary>
    public static double PeakFrequency(double wind10) => Omega0(wind10) * Math.Pow(4 * Beta / 5, 0.25);

    /// <summary>Spectral density S(ω), m² s.</summary>
    public static double Density(double omega, double wind10)
    {
        double w0 = Omega0(wind10);
        if (omega <= 0 || double.IsInfinity(w0))
            return 0;
        double r = w0 / omega;
        return Alpha * Gravity * Gravity / Math.Pow(omega, 5) * Math.Exp(-Beta * r * r * r * r);
    }

    /// <summary>Height variance m₀ = ∫S dω = α g² / (4 β ω₀⁴), m².</summary>
    public static double HeightVariance(double wind10)
    {
        double w0 = Omega0(wind10);
        return double.IsInfinity(w0) ? 0 : Alpha * Gravity * Gravity / (4 * Beta * Math.Pow(w0, 4));
    }

    /// <summary>Significant wave height H_s = 4 √m₀ ≈ 0.21 U₁₉.₅² / g, m.</summary>
    public static double SignificantWaveHeight(double wind10) => 4 * Math.Sqrt(HeightVariance(wind10));

    /// <summary>
    /// Directional density per unit area of wavenumber, F(k) such that ∫∫F dk_x dk_z = m₀: S(ω) dω/dk / k × D(θ),
    /// with D(θ) = (2/π) cos²θ about the wind (only waves running with the wind).
    /// </summary>
    public static double WavenumberDensity(double kx, double kz, double wind10, double windX, double windZ)
    {
        double k = Math.Sqrt(kx * kx + kz * kz);
        if (k < 1e-9)
            return 0;
        double c = (kx * windX + kz * windZ) / k;
        if (c <= 0)
            return 0;
        double omega = Math.Sqrt(Gravity * k);
        double sk = Density(omega, wind10) * Gravity / (2 * omega);
        return sk / k * (2 / Math.PI) * c * c;
    }

    /// <summary>
    /// Mean square slope (both axes) of the spectrum's waves with wavenumber below <paramref name="cutoff"/> (rad/m):
    /// ∫ k² S(k) dk = α/4 · E₁(β (ω₀/ω_c)⁴), ω_c = √(g k_c).
    /// </summary>
    public static double ResolvedSlopeVariance(double cutoff, double wind10)
    {
        double w0 = Omega0(wind10);
        if (double.IsInfinity(w0) || cutoff <= 0)
            return 0;
        double r2 = w0 * w0 / (Gravity * cutoff);
        return Alpha / 4 * ExponentialIntegral(Beta * r2 * r2);
    }

    /// <summary>
    /// Cox &amp; Munk (1954) mean square slope of a clean sea surface, σ² = 0.003 + 5.12·10⁻³ U₁₂.₅ (±0.004),
    /// measured from the glitter of the sun photographed from aircraft.
    /// </summary>
    public static double CoxMunkSlopeVariance(double wind10) => 0.003 + 5.12e-3 * Wind12(Math.Max(0, wind10));

    /// <summary>
    /// Slope variance of sheltered inland water: short fetch keeps the long waves out; below ~1 m/s no capillary
    /// waves form at all (the wind-wave onset), so a lake is a mirror in calm air.
    /// </summary>
    public static double InlandSlopeVariance(double wind10)
    {
        double onset = SmoothStep(0.8, 4.0, wind10);
        return 2e-4 + (CoxMunkSlopeVariance(wind10) - 0.003) * 0.7 * onset;
    }

    /// <summary>
    /// Half-width at half maximum of the glint, as the angle between the specular direction and the reflected
    /// ray, for a nadir sun and observer, with the Beckmann facet density the shader uses (m² = σ²): the
    /// density of half vectors exp(−tan²θ/m²) / cos⁴θ falls to half at θ_h, and a facet tilted by θ_h deflects
    /// the reflection by 2θ_h. For small σ this is Cox and Munk's Gaussian-slope result 2·atan(σ√ln2).
    /// </summary>
    public static double GlintHalfWidth(double slopeVariance)
    {
        double m2 = Math.Max(slopeVariance, 1e-12);
        double lo = 0, hi = Math.PI / 2 - 1e-6;
        for (int i = 0; i < 80; i++)
        {
            double mid = 0.5 * (lo + hi), t = Math.Tan(mid), c = Math.Cos(mid);
            if (Math.Exp(-t * t / m2) / (c * c * c * c) > 0.5)
                lo = mid;
            else
                hi = mid;
        }
        return lo + hi;
    }

    /// <summary>Beckmann roughness m of a surface with total mean square slope σ² (m² = σ²); GGX α ≈ m for the lobe core.</summary>
    public static double BeckmannRoughness(double slopeVariance) => Math.Sqrt(Math.Max(slopeVariance, 0));

    /// <summary>Whitecap coverage (fraction of the surface), Monahan &amp; O'Muircheartaigh (1980): W = 3.84·10⁻⁶ U₁₀^3.41.</summary>
    public static double WhitecapCoverage(double wind10) => Math.Min(1, 3.84e-6 * Math.Pow(Math.Max(0, wind10), 3.41));

    /// <summary>Exponential integral E₁(x), x &gt; 0: power series below 1, continued fraction above (rel. error &lt; 1e-12).</summary>
    public static double ExponentialIntegral(double x)
    {
        if (x <= 0)
            return double.PositiveInfinity;
        if (x < 1)
        {
            double sum = 0, term = 1;
            for (int k = 1; k < 60; k++)
            {
                term *= -x / k;
                sum += term / k;
                if (Math.Abs(term) < 1e-17)
                    break;
            }
            return -0.5772156649015329 - Math.Log(x) - sum;
        }
        // Lentz's continued fraction for e^x E1(x) = 1/(x+1-1²/(x+3-2²/(x+5-…))).
        double b = x + 1, c = 1e300, d = 1 / b, h = d;
        for (int i = 1; i < 200; i++)
        {
            double a = -(double)i * i;
            b += 2;
            d = 1 / (a * d + b);
            c = b + a / c;
            double delta = c * d;
            h *= delta;
            if (Math.Abs(delta - 1) < 1e-15)
                break;
        }
        return h * Math.Exp(-x);
    }

    private static double SmoothStep(double edge0, double edge1, double x)
    {
        double t = Math.Clamp((x - edge0) / (edge1 - edge0), 0, 1);
        return t * t * (3 - 2 * t);
    }
}
