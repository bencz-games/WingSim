using WingSim.Core.Mathematics;

namespace WingSim.Environment.Ocean;

/// <summary>
/// Animated wave slopes of a periodic patch of wind sea (Tessendorf 2001, "Simulating Ocean Water"): random
/// Gaussian amplitudes drawn once from <see cref="OceanSpectrum.WavenumberDensity"/>, advanced in time with the
/// deep-water dispersion ω = √(g k), and transformed to the surface by an inverse FFT each update.
/// <para>
/// Two cascades of <see cref="Size"/>² samples tile the spectrum without overlap: A spans
/// <see cref="PatchA"/> metres (swell and wind waves down to its Nyquist wavenumber), B spans an eighth of it
/// and carries only the wavenumbers above A's Nyquist (short waves). Only slopes are produced (what a
/// normal needs): the x and z slopes of a cascade are the real and imaginary parts of one complex transform,
/// i k_x ĥ − k_z ĥ, since both are real fields. Waves shorter than B's Nyquist are not resolved; their slope
/// variance is <see cref="UnresolvedSlopeVariance"/> and widens the BRDF instead.
/// </para>
/// Axes: x east, z south (render space). Allocation-free after construction.
/// </summary>
public sealed class OceanWaveField
{
    public const int Size = 128;
    public const int CascadeRatio = 8;

    private readonly Fft _fft = new(Size);
    private readonly double[] _h0Re = new double[2 * Size * Size], _h0Im = new double[2 * Size * Size];
    private readonly int[] _mirror = new int[Size * Size];
    private readonly double[] _omega = new double[2 * Size * Size], _kx = new double[2 * Size * Size], _kz = new double[2 * Size * Size];
    private readonly double[] _re = new double[Size * Size], _im = new double[Size * Size];
    private readonly int _seed;

    public OceanWaveField(int seed = 20_261_011)
    {
        _seed = seed;
        SlopesA = new float[2 * Size * Size];
        SlopesB = new float[2 * Size * Size];
        for (int j = 0; j < Size; j++)
        {
            for (int i = 0; i < Size; i++)
                _mirror[j * Size + i] = (Size - j) % Size * Size + (Size - i) % Size;
        }
    }

    /// <summary>Patch size of cascade A, m (ground).</summary>
    public double PatchA { get; private set; } = 512;
    public double PatchB => PatchA / CascadeRatio;

    /// <summary>10 m wind speed the spectrum was built for, m/s, and the direction it blows towards (unit, x east, z south).</summary>
    public double Wind { get; private set; }
    public (double X, double Z) WindDirection { get; private set; } = (1, 0);

    /// <summary>Interleaved (slope x, slope z) of cascade A and B, row-major, row 0 at the patch's north edge.</summary>
    public float[] SlopesA { get; }
    public float[] SlopesB { get; }

    /// <summary>Largest wavenumber of each cascade, rad/m (A's is where B starts).</summary>
    public double NyquistA => Math.PI * Size / PatchA;
    public double NyquistB => Math.PI * Size / PatchB;

    /// <summary>Mean square slope the two cascades resolve together (all of the spectrum below B's Nyquist).</summary>
    public double ResolvedSlopeVariance => OceanSpectrum.ResolvedSlopeVariance(NyquistB, Wind);

    /// <summary>The Cox–Munk total minus what the cascades resolve: the slope variance below the FFT, ≥ 0.</summary>
    public double UnresolvedSlopeVariance => Math.Max(0, OceanSpectrum.CoxMunkSlopeVariance(Wind) - ResolvedSlopeVariance);

    /// <summary>
    /// Draws the amplitudes for a wind (10 m speed, direction it blows towards) and patch size. Deterministic for a
    /// seed: the same wind always gives the same sea.
    /// </summary>
    public void Configure(double wind10, double directionX, double directionZ, double patchA)
    {
        double norm = Math.Sqrt(directionX * directionX + directionZ * directionZ);
        WindDirection = norm > 1e-9 ? (directionX / norm, directionZ / norm) : (1, 0);
        Wind = Math.Max(0, wind10);
        PatchA = patchA;
        // Seeded Gaussian draws: deterministic content, not security.
#pragma warning disable CA5394 // Do not use insecure randomness
        var random = new Random(_seed);
#pragma warning restore CA5394
        for (int cascade = 0; cascade < 2; cascade++)
        {
            double patch = cascade == 0 ? PatchA : PatchB;
            double dk = 2 * Math.PI / patch;
            for (int j = 0; j < Size; j++)
            {
                for (int i = 0; i < Size; i++)
                {
                    int k = cascade * Size * Size + j * Size + i;
                    double kx = (i < Size / 2 ? i : i - Size) * dk, kz = (j < Size / 2 ? j : j - Size) * dk;
                    double kk = Math.Sqrt(kx * kx + kz * kz);
                    bool inBand = cascade == 0 ? kk < NyquistA : kk >= NyquistA && kk < NyquistB;
                    _kx[k] = kx;
                    _kz[k] = kz;
                    _omega[k] = Math.Sqrt(OceanSpectrum.Gravity * kk);
                    double amplitude = inBand ? Math.Sqrt(OceanSpectrum.WavenumberDensity(kx, kz, Wind, WindDirection.X, WindDirection.Z) * dk * dk / 4) : 0;
                    // Each mode appears at +k and (conjugated) at −k: E|h0|² = F Δk² / 2 gives Σ E|ĥ|² = m₀.
                    var (g1, g2) = Gaussian(random);
                    _h0Re[k] = g1 * amplitude;
                    _h0Im[k] = g2 * amplitude;
                }
            }
        }
    }

    /// <summary>Evaluates the slopes at time <paramref name="time"/> (s) into <see cref="SlopesA"/> and <see cref="SlopesB"/>.</summary>
    public void Update(double time)
    {
        for (int cascade = 0; cascade < 2; cascade++)
        {
            int offset = cascade * Size * Size;
            for (int k = 0; k < Size * Size; k++)
            {
                int q = offset + k, m = offset + _mirror[k];
                double phase = _omega[q] * time;
                double c = Math.Cos(phase), s = Math.Sin(phase);
                // ĥ(k, t) = h0(k) e^{iωt} + conj(h0(−k)) e^{−iωt}: Hermitian in k, so the surface is real.
                double hr = _h0Re[q] * c - _h0Im[q] * s + _h0Re[m] * c - _h0Im[m] * s;
                double hi = _h0Re[q] * s + _h0Im[q] * c - (_h0Re[m] * s + _h0Im[m] * c);
                // C = i kx ĥ − kz ĥ: real part of the transform is ∂h/∂x, imaginary part ∂h/∂z.
                _re[k] = -_kx[q] * hi - _kz[q] * hr;
                _im[k] = _kx[q] * hr - _kz[q] * hi;
            }
            _fft.Inverse2D(_re, _im);
            var target = cascade == 0 ? SlopesA : SlopesB;
            for (int k = 0; k < Size * Size; k++)
            {
                target[2 * k] = (float)_re[k];
                target[2 * k + 1] = (float)_im[k];
            }
        }
    }

    /// <summary>Mean square slope of the current field of one cascade (diagnostics and tests).</summary>
    public double MeasuredSlopeVariance(int cascade)
    {
        var slopes = cascade == 0 ? SlopesA : SlopesB;
        double sum = 0;
        for (int k = 0; k < slopes.Length; k++)
            sum += slopes[k] * (double)slopes[k];
        return sum / (Size * Size);
    }

    private static (double, double) Gaussian(Random random)
    {
        // Box–Muller.
#pragma warning disable CA5394 // Deterministic content, not security.
        double u1 = 1 - random.NextDouble(), u2 = random.NextDouble();
#pragma warning restore CA5394
        double r = Math.Sqrt(-2 * Math.Log(u1));
        return (r * Math.Cos(2 * Math.PI * u2), r * Math.Sin(2 * Math.PI * u2));
    }
}
