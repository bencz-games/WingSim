using WingSim.Audio.Document;
using WingSim.Core.Mathematics;

namespace WingSim.Audio.Dsp;

/// <summary>
/// Synthesis of the physical source signals of a package (<see cref="GeneratorSpec"/>), once at load, by frequency-domain
/// synthesis: the requested power per frequency bin with seeded random phases, one inverse FFT. A loop is then exactly
/// periodic (every component an integer number of cycles over its length), so it repeats without a seam, and its
/// spectrum is what the data says to a fraction of a decibel per third-octave band (tested). Tones sit on bins: the
/// realised fundamental differs from the requested one by less than half a bin (0.18 Hz), and
/// <see cref="Result.PitchCorrection"/> makes the playback rate exact anyway. Deterministic: the same specification
/// gives the same samples on every machine.
/// </summary>
public static class SignalGenerator
{
    /// <summary>Longest loop, samples (2²⁰ ≈ 22 s at 48 kHz).</summary>
    public const int MaxLength = 1 << 20;

    /// <summary>RMS of a generated loop, full scale = 1 (−12 dBFS: headroom for the crest factor of noise).</summary>
    public const double LoopRms = 0.25;

    /// <summary>Peak of a generated impulse, full scale = 1.</summary>
    public const double ImpulsePeak = 0.9;

    /// <summary>A generated signal.</summary>
    /// <param name="Pcm">The samples (mono, 16-bit).</param>
    /// <param name="Loop">Whether it is a seamless loop.</param>
    /// <param name="PitchCorrection">Requested over realised fundamental (1 for noise and impulses): multiplies the playback rate.</param>
    public readonly record struct Result(PcmData Pcm, bool Loop, double PitchCorrection);

    /// <summary>Synthesises a generator's signal.</summary>
    /// <param name="spec">The specification.</param>
    /// <param name="sampleRate">Sample rate, Hz.</param>
    /// <returns>The signal.</returns>
    public static Result Generate(GeneratorSpec spec, int sampleRate = AudioFormat.SampleRate)
    {
        ArgumentNullException.ThrowIfNull(spec);
        if (spec.Seconds <= 0 || spec.MaxPitch <= 0)
            throw new InvalidDataException("a generator needs a positive length and maximum pitch.");
        bool impulse = spec.Kind == GeneratorKind.Impulse;
        int wanted = (int)Math.Ceiling(spec.Seconds * sampleRate);
        int n = 1024;
        while (n < wanted && n < MaxLength)
            n <<= 1;
        double df = (double)sampleRate / n;
        double fMax = 0.5 * sampleRate / spec.MaxPitch;
        var re = new double[n];
        var im = new double[n];
        ulong rng = spec.Seed * 0x9E37_79B9_7F4A_7C15UL + 0xD1B5_4A32_D192_ED03UL;
        double correction = 1;
        switch (spec.Kind)
        {
            case GeneratorKind.Noise:
            case GeneratorKind.Impulse:
                if (spec.Spectrum.Length == 0)
                    throw new InvalidDataException("a noise generator needs a spectrum.");
                for (int k = 1; k < n / 2; k++)
                {
                    double f = k * df;
                    double band = BandLevelDb(spec.Spectrum, f);
                    // A third-octave band of level L holds 10^(L/10) over a width of 0.2316 f.
                    double psd = Math.Pow(10, band / 10) / (0.2316 * f);
                    SetBin(re, im, n, k, Math.Sqrt(psd * df) * Taper(f, fMax), ref rng);
                }
                break;
            case GeneratorKind.Tones:
            {
                double k0 = Math.Max(1, Math.Round(spec.FundamentalHz / df));
                correction = spec.FundamentalHz / (k0 * df);
                for (int h = 0; h < spec.Harmonics.Length; h++)
                    AddTone(re, im, n, k0 * (h + 1), Math.Pow(10, spec.Harmonics[h] / 20), spec.Bandwidth, df, fMax, ref rng);
                break;
            }
            case GeneratorKind.Orders:
            {
                double k0 = Math.Max(1, Math.Round(spec.FundamentalHz / df));
                correction = spec.FundamentalHz / (k0 * df);
                for (int order = 1; order <= spec.Orders; order++)
                {
                    double db = spec.SlopeDbPerOctave * Math.Log2(order) + spec.SpreadDb * Gaussian(ref rng);
                    if (spec.EmphasisOrder > 0 && order % spec.EmphasisOrder == 0)
                        db += spec.EmphasisDb;
                    AddTone(re, im, n, k0 * order, Math.Pow(10, db / 20), spec.Bandwidth, df, fMax, ref rng);
                }
                break;
            }
        }
        new Fft(n).Inverse(re, im);
        bool finite = impulse || spec.Burst;
        int length = finite ? Math.Min(n, wanted) : n;
        var signal = new double[length];
        Array.Copy(re, signal, length);
        if (impulse)
        {
            // A 1 ms raised-cosine attack, then the exponential decay.
            int attack = Math.Max(1, sampleRate / 1000);
            double tau = Math.Max(spec.DecaySeconds, 1e-4) * sampleRate;
            for (int i = 0; i < length; i++)
            {
                double env = Math.Exp(-i / tau);
                if (i < attack)
                    env *= 0.5 - 0.5 * Math.Cos(Math.PI * i / attack);
                signal[i] *= env;
            }
            double peak = 0;
            foreach (double v in signal)
                peak = Math.Max(peak, Math.Abs(v));
            Scale(signal, peak > 0 ? ImpulsePeak / peak : 0);
        }
        else
        {
            double sum = 0;
            foreach (double v in signal)
                sum += v * v;
            double rms = Math.Sqrt(sum / length);
            Scale(signal, rms > 0 ? LoopRms / rms : 0);
            if (spec.Burst)
            {
                // A beep: 5 ms raised-cosine edges, so it starts and stops without a click.
                int edge = Math.Min(length / 2, sampleRate / 200);
                for (int i = 0; i < edge; i++)
                {
                    double g = 0.5 - 0.5 * Math.Cos(Math.PI * i / edge);
                    signal[i] *= g;
                    signal[length - 1 - i] *= g;
                }
            }
        }
        var pcm = new short[length];
        for (int i = 0; i < length; i++)
            pcm[i] = (short)Math.Clamp(Math.Round(signal[i] * 32767), short.MinValue, short.MaxValue);
        return new Result(new PcmData(sampleRate, 1, pcm), !finite, correction);
    }

    /// <summary>
    /// The spectrum's band level at <paramref name="frequency"/>, dB: linear in log frequency between the points,
    /// falling 60 dB per octave beyond the first and the last.
    /// </summary>
    /// <param name="spectrum">[Hz, dB] pairs, increasing frequency.</param>
    /// <param name="frequency">Hz.</param>
    /// <returns>dB.</returns>
    public static double BandLevelDb(double[][] spectrum, double frequency)
    {
        ArgumentNullException.ThrowIfNull(spectrum);
        if (frequency <= spectrum[0][0])
            return spectrum[0][1] - 60 * Math.Log2(spectrum[0][0] / Math.Max(frequency, 1e-3));
        if (frequency >= spectrum[^1][0])
            return spectrum[^1][1] - 60 * Math.Log2(frequency / spectrum[^1][0]);
        for (int i = 1; i < spectrum.Length; i++)
        {
            if (frequency <= spectrum[i][0])
            {
                double t = Math.Log(frequency / spectrum[i - 1][0]) / Math.Log(spectrum[i][0] / spectrum[i - 1][0]);
                return spectrum[i - 1][1] + t * (spectrum[i][1] - spectrum[i - 1][1]);
            }
        }
        return spectrum[^1][1];
    }

    /// <summary>Raised-cosine roll-off over the last 10 % below the band limit.</summary>
    private static double Taper(double f, double fMax)
    {
        if (f >= fMax)
            return 0;
        double start = 0.9 * fMax;
        return f <= start ? 1 : 0.5 + 0.5 * Math.Cos(Math.PI * (f - start) / (fMax - start));
    }

    /// <summary>
    /// A tone of amplitude <paramref name="amplitude"/> at bin <paramref name="centre"/>, its power spread over a
    /// Gaussian of the relative bandwidth (full width at half power) with random phases: a haystacked tone.
    /// </summary>
    private static void AddTone(double[] re, double[] im, int n, double centre, double amplitude, double bandwidth, double df,
        double fMax, ref ulong rng)
    {
        double f = centre * df;
        if (f >= fMax || centre >= n / 2)
            return;
        double sigma = bandwidth * f / 2.3548 / df; // bins
        if (sigma < 0.5)
        {
            AccumulateBin(re, im, n, (int)centre, amplitude * Taper(f, fMax), ref rng);
            return;
        }
        int reach = (int)Math.Ceiling(4 * sigma);
        double norm = 0;
        for (int d = -reach; d <= reach; d++)
            norm += Math.Exp(-0.5 * d * d / (sigma * sigma));
        for (int d = -reach; d <= reach; d++)
        {
            int k = (int)centre + d;
            if (k < 1 || k >= n / 2)
                continue;
            double share = Math.Exp(-0.5 * d * d / (sigma * sigma)) / norm;
            AccumulateBin(re, im, n, k, amplitude * Math.Sqrt(share) * Taper(k * df, fMax), ref rng);
        }
    }

    private static void SetBin(double[] re, double[] im, int n, int k, double amplitude, ref ulong rng)
    {
        double phase = 2 * Math.PI * Uniform(ref rng);
        re[k] = amplitude * Math.Cos(phase);
        im[k] = amplitude * Math.Sin(phase);
        re[n - k] = re[k];
        im[n - k] = -im[k];
    }

    private static void AccumulateBin(double[] re, double[] im, int n, int k, double amplitude, ref ulong rng)
    {
        double phase = 2 * Math.PI * Uniform(ref rng);
        re[k] += amplitude * Math.Cos(phase);
        im[k] += amplitude * Math.Sin(phase);
        re[n - k] = re[k];
        im[n - k] = -im[k];
    }

    private static void Scale(double[] x, double factor)
    {
        for (int i = 0; i < x.Length; i++)
            x[i] *= factor;
    }

    /// <summary>SplitMix64 → [0, 1).</summary>
    private static double Uniform(ref ulong state)
    {
        ulong z = state += 0x9E37_79B9_7F4A_7C15UL;
        z = (z ^ (z >> 30)) * 0xBF58_476D_1CE4_E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D0_49BB_1331_11EBUL;
        z ^= z >> 31;
        return (z >> 11) * (1.0 / (1UL << 53));
    }

    /// <summary>Standard normal deviate (Box–Muller).</summary>
    private static double Gaussian(ref ulong state)
    {
        double u1 = Math.Max(Uniform(ref state), 1e-300), u2 = Uniform(ref state);
        return Math.Sqrt(-2 * Math.Log(u1)) * Math.Cos(2 * Math.PI * u2);
    }
}
