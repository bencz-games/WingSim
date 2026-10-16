namespace WingSim.Environment.Ocean;

/// <summary>
/// The wind sea of one periodic wave patch as a sum of sine components with integer wavevectors, synthesised on
/// the GPU every frame (docs/WORLD_DATA.md §8.7). The same spectrum as <see cref="OceanWaveField"/> (kept as the
/// reference FFT), but no CPU-to-GPU upload per frame: the GPU synthesises the 128² slope field in one draw from this
/// small table (uploaded when the wind changes), where a CPU field would cost its synthesis and a texture upload on
/// the graphics queue every frame (with the OpenGL backend of the time that upload drained the GPU queue: ~3–4 ms of a
/// 13 ms frame on a GTX 1050 Ti).
/// <para>
/// The band of wavenumbers [k_min, k_max] is split into <see cref="Count"/> logarithmic bands; each becomes one
/// component near its geometric centre whose slope amplitude carries exactly the band's slope variance,
/// A²/2 = T(k⁺) − T(k⁻) with T the closed form <see cref="OceanSpectrum.ResolvedSlopeVariance"/>. The wavevector
/// is rounded to whole periods of the patch (the sum tiles seamlessly), its direction follows the cos² spreading
/// about the wind (stratified quantiles), phases are random, and frequencies follow deep-water dispersion rounded
/// to whole cycles of <see cref="LoopSeconds"/>, so the animation is exactly periodic and the shader's time stays
/// small (float precision).
/// </para>
/// </summary>
public sealed class OceanWaveComponents
{
    /// <summary>Number of wave components.</summary>
    public const int Count = 64;

    /// <summary>Animation period, s: every frequency is a whole number of cycles over it.</summary>
    public const double LoopSeconds = 120;

    /// <summary>Draws the random phases (deterministic for a seed); amplitudes come from <see cref="Build"/>.</summary>
    public OceanWaveComponents(int seed)
    {
        // Deterministic content, not security.
#pragma warning disable CA5394 // Do not use insecure randomness
        var random = new Random(seed);
        for (int i = 0; i < Count; i++)
            Phase[i] = random.NextDouble() * 2 * Math.PI;
#pragma warning restore CA5394
    }

    /// <summary>Wavevector in whole periods of the patch (u, v), slope amplitude, angular frequency (rad/s), phase.</summary>
    public int[] Nu { get; } = new int[Count];

    /// <summary>Wavevector component v, in whole periods of the patch.</summary>
    public int[] Nv { get; } = new int[Count];

    /// <summary>Slope amplitude of each component.</summary>
    public double[] SlopeAmplitude { get; } = new double[Count];

    /// <summary>Angular frequency of each component, rad/s (deep-water dispersion, quantised to the loop).</summary>
    public double[] Omega { get; } = new double[Count];

    /// <summary>Random phase of each component, rad.</summary>
    public double[] Phase { get; } = new double[Count];

    /// <summary>
    /// Builds the components of a patch of <paramref name="patch"/> ground metres for wavenumbers between
    /// <paramref name="kMin"/> and <paramref name="kMax"/> (rad/m), a 10 m wind, blowing towards (dirU, dirV) in the
    /// patch's own frame.
    /// </summary>
    public void Build(double wind10, double dirU, double dirV, double patch, double kMin, double kMax)
    {
        double norm = Math.Sqrt(dirU * dirU + dirV * dirV);
        double du = norm > 1e-9 ? dirU / norm : 1, dv = norm > 1e-9 ? dirV / norm : 0;
        double ratio = Math.Pow(kMax / kMin, 1.0 / Count);
        double unit = 2 * Math.PI / patch;
        for (int i = 0; i < Count; i++)
        {
            double k0 = kMin * Math.Pow(ratio, i), k1 = k0 * ratio, k = Math.Sqrt(k0 * k1);
            double variance = Math.Max(0, OceanSpectrum.ResolvedSlopeVariance(k1, wind10) - OceanSpectrum.ResolvedSlopeVariance(k0, wind10));
            SlopeAmplitude[i] = Math.Sqrt(2 * variance);
            double theta = SpreadingQuantile((i * 0.618034 + 0.31) % 1.0);
            double c = Math.Cos(theta), s = Math.Sin(theta);
            double ku = k * (c * du - s * dv), kv = k * (s * du + c * dv);
            int nu = (int)Math.Round(ku / unit), nv = (int)Math.Round(kv / unit);
            if (nu == 0 && nv == 0)
                (nu, nv) = (Math.Abs(du) >= Math.Abs(dv) ? Math.Sign(du) : 0, Math.Abs(du) >= Math.Abs(dv) ? 0 : Math.Sign(dv));
            Nu[i] = nu;
            Nv[i] = nv;
            double kq = unit * Math.Sqrt(nu * nu + nv * nv);
            double cycles = Math.Max(1, Math.Round(Math.Sqrt(OceanSpectrum.Gravity * kq) * LoopSeconds / (2 * Math.PI)));
            Omega[i] = cycles * 2 * Math.PI / LoopSeconds;
        }
    }

    /// <summary>Total slope variance the components carry (Σ A²/2).</summary>
    public double SlopeVariance()
    {
        double sum = 0;
        foreach (double a in SlopeAmplitude)
            sum += a * a / 2;
        return sum;
    }

    /// <summary>Slope (u, v) of the sum at patch coordinates (0..1) and time (the GPU's formula, for tests).</summary>
    public (double U, double V) Slope(double u, double v, double time)
    {
        double su = 0, sv = 0;
        for (int i = 0; i < Count; i++)
        {
            double n = Math.Sqrt(Nu[i] * Nu[i] + Nv[i] * Nv[i]);
            double s = Math.Sin(2 * Math.PI * (Nu[i] * u + Nv[i] * v) + Phase[i] - Omega[i] * time);
            su -= Nu[i] / n * SlopeAmplitude[i] * s;
            sv -= Nv[i] / n * SlopeAmplitude[i] * s;
        }
        return (su, sv);
    }

    /// <summary>Angle from the wind at which the cos² spreading's CDF reaches <paramref name="u"/> (bisection).</summary>
    public static double SpreadingQuantile(double u)
    {
        // CDF of (2/π) cos²θ on [−π/2, π/2]: ½ + (θ + sin θ cos θ) / π.
        double lo = -Math.PI / 2, hi = Math.PI / 2;
        for (int i = 0; i < 50; i++)
        {
            double mid = 0.5 * (lo + hi);
            if (0.5 + (mid + Math.Sin(mid) * Math.Cos(mid)) / Math.PI < u)
                lo = mid;
            else
                hi = mid;
        }
        return 0.5 * (lo + hi);
    }
}
