using WingSim.Core.Mathematics;

namespace WingSim.Audio.Dsp;

/// <summary>
/// One-third-octave bands (IEC 61260 base-10: mid-band f_m = 1000·10^(n/10) Hz, edges f_m·10^(±1/20)) and the
/// analysis the acceptance tests and captures use: band levels of a signal from a Welch-averaged power spectrum, and
/// the A-weighting (IEC 61672-1).
/// </summary>
public static class ThirdOctave
{
    /// <summary>Nominal mid-band frequencies from 25 Hz to 20 kHz (labels), Hz.</summary>
    public static IReadOnlyList<double> Nominal { get; } =
    [
        25, 31.5, 40, 50, 63, 80, 100, 125, 160, 200, 250, 315, 400, 500, 630, 800, 1000, 1250, 1600, 2000, 2500,
        3150, 4000, 5000, 6300, 8000, 10000, 12500, 16000, 20000,
    ];

    /// <summary>Exact mid-band frequency of the band with the nominal value <paramref name="nominal"/>, Hz.</summary>
    /// <param name="nominal">Nominal frequency (a member of <see cref="Nominal"/>).</param>
    /// <returns>The exact base-10 frequency.</returns>
    public static double Exact(double nominal) => 1000.0 * Math.Pow(10, Math.Round(10 * Math.Log10(nominal / 1000.0)) / 10.0);

    /// <summary>A-weighting of a frequency, dB (IEC 61672-1 eq. E.6, normalised to 0 dB at 1 kHz).</summary>
    /// <param name="f">Hz.</param>
    /// <returns>dB.</returns>
    public static double AWeightingDb(double f)
    {
        double f2 = f * f;
        double ra = 12194.0 * 12194.0 * f2 * f2 /
                    ((f2 + 20.6 * 20.6) * Math.Sqrt((f2 + 107.7 * 107.7) * (f2 + 737.9 * 737.9)) * (f2 + 12194.0 * 12194.0));
        return 20 * Math.Log10(ra) + 2.00;
    }

    /// <summary>
    /// Band levels of a signal, dB re full scale (a full-scale sine reads −3.01 dB): Hann-windowed segments of
    /// <paramref name="fftSize"/> with half overlap, power summed over the bins inside each band's edges.
    /// </summary>
    /// <param name="signal">Mono samples.</param>
    /// <param name="sampleRate">Hz.</param>
    /// <param name="fftSize">Segment length (power of two; its resolution must resolve the lowest band).</param>
    /// <returns>One level per <see cref="Nominal"/> band (−200 when empty).</returns>
    public static double[] BandLevels(ReadOnlySpan<float> signal, int sampleRate, int fftSize = 16384)
    {
        var power = PowerSpectrum(signal, fftSize);
        var levels = new double[Nominal.Count];
        for (int b = 0; b < levels.Length; b++)
        {
            double fm = Exact(Nominal[b]);
            double lo = fm * Math.Pow(10, -0.05), hi = fm * Math.Pow(10, 0.05);
            double sum = 0;
            for (int k = 1; k < power.Length; k++)
            {
                double f = (double)k * sampleRate / fftSize;
                if (f >= lo && f < hi)
                    sum += power[k];
            }
            levels[b] = sum > 0 ? 10 * Math.Log10(sum) : -200;
        }
        return levels;
    }

    /// <summary>
    /// Band levels over time, dB re full scale (mean square, a full-scale sine reads −3.01 dB): every
    /// <paramref name="step"/> seconds, a Hann-windowed segment of <paramref name="window"/> seconds centred there, the
    /// power of both channels added (what one microphone at the listener records: the stereo pan keeps the power).
    /// ICAO Annex 16 takes spectra every 0.5 s with a "slow" detector (1 s time constant): a 1 s Hann segment every 0.5 s.
    /// </summary>
    /// <param name="interleaved">Interleaved stereo samples.</param>
    /// <param name="sampleRate">Hz.</param>
    /// <param name="bands">Nominal mid-band frequencies (exact base-10 values are used).</param>
    /// <param name="step">Time between spectra, s.</param>
    /// <param name="window">Segment length, s.</param>
    /// <returns>One array of band levels per instant (−200 when empty).</returns>
    public static List<double[]> StereoSeries(ReadOnlySpan<float> interleaved, int sampleRate, IReadOnlyList<double> bands,
        double step = 0.5, double window = 1.0)
    {
        ArgumentNullException.ThrowIfNull(bands);
        int frames = interleaved.Length / 2;
        int w = (int)Math.Round(window * sampleRate);
        int n = 1;
        while (n < w)
            n <<= 1;
        var fft = new Fft(n);
        var re = new double[n];
        var im = new double[n];
        var hann = new double[w];
        double wss = 0;
        for (int i = 0; i < w; i++)
        {
            hann[i] = 0.5 - 0.5 * Math.Cos(2 * Math.PI * (i + 0.5) / w);
            wss += hann[i] * hann[i];
        }
        var lo = new int[bands.Count];
        var hi = new int[bands.Count];
        for (int b = 0; b < bands.Count; b++)
        {
            double fm = Exact(bands[b]);
            lo[b] = (int)Math.Ceiling(fm * Math.Pow(10, -0.05) * n / sampleRate);
            hi[b] = (int)Math.Ceiling(fm * Math.Pow(10, 0.05) * n / sampleRate);
        }
        var result = new List<double[]>();
        int hop = (int)Math.Round(step * sampleRate);
        for (int start = 0; start + w <= frames; start += hop)
        {
            var power = new double[bands.Count];
            for (int ch = 0; ch < 2; ch++)
            {
                Array.Clear(re);
                Array.Clear(im);
                for (int i = 0; i < w; i++)
                    re[i] = interleaved[2 * (start + i) + ch] * hann[i];
                fft.Forward(re, im);
                for (int b = 0; b < bands.Count; b++)
                {
                    double sum = 0;
                    for (int k = lo[b]; k < hi[b] && k < n / 2; k++)
                        sum += re[k] * re[k] + im[k] * im[k];
                    power[b] += 2 * sum / (wss * n);
                }
            }
            for (int b = 0; b < bands.Count; b++)
                power[b] = power[b] > 0 ? 10 * Math.Log10(power[b]) : -200;
            result.Add(power);
        }
        return result;
    }

    /// <summary>A-weighted overall level of band levels, dB.</summary>
    /// <param name="bandLevels">Levels per <see cref="Nominal"/> band.</param>
    /// <returns>dB(A).</returns>
    public static double AWeightedLevel(IReadOnlyList<double> bandLevels)
    {
        ArgumentNullException.ThrowIfNull(bandLevels);
        double sum = 0;
        for (int b = 0; b < bandLevels.Count; b++)
            sum += Math.Pow(10, (bandLevels[b] + AWeightingDb(Exact(Nominal[b]))) / 10);
        return 10 * Math.Log10(Math.Max(sum, 1e-30));
    }

    /// <summary>
    /// One-sided power spectrum (Welch, Hann, half overlap), scaled so that the sum over bins is the signal's mean
    /// square (Parseval) for a stationary signal.
    /// </summary>
    /// <param name="signal">Samples.</param>
    /// <param name="fftSize">Segment length (power of two).</param>
    /// <returns>Power per bin 0..N/2.</returns>
    public static double[] PowerSpectrum(ReadOnlySpan<float> signal, int fftSize)
    {
        var fft = new Fft(fftSize);
        var re = new double[fftSize];
        var im = new double[fftSize];
        var power = new double[fftSize / 2 + 1];
        var window = new double[fftSize];
        double wss = 0;
        for (int i = 0; i < fftSize; i++)
        {
            window[i] = 0.5 - 0.5 * Math.Cos(2 * Math.PI * i / fftSize);
            wss += window[i] * window[i];
        }
        int hop = fftSize / 2, segments = 0;
        for (int start = 0; start + fftSize <= signal.Length; start += hop, segments++)
        {
            for (int i = 0; i < fftSize; i++)
            {
                re[i] = signal[start + i] * window[i];
                im[i] = 0;
            }
            fft.Forward(re, im);
            for (int k = 0; k <= fftSize / 2; k++)
            {
                double p = (re[k] * re[k] + im[k] * im[k]) / (wss * fftSize) * (k == 0 || k == fftSize / 2 ? 1 : 2);
                power[k] += p;
            }
        }
        if (segments > 0)
        {
            for (int k = 0; k < power.Length; k++)
                power[k] /= segments;
        }
        return power;
    }
}
