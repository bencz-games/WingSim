namespace WingSim.Audio.Analysis;

/// <summary>
/// The effective perceived noise level of an aircraft noise event (ICAO Annex 16 Vol. I Appendix 2; 14 CFR Part 36
/// Appendix A §A36.4), from one-third-octave sound pressure levels of the 24 bands 50 Hz – 10 kHz every 0.5 s:
/// perceived noisiness in noys by the mathematical formulation of Table A36-3, the perceived noise level PNL, the tone
/// correction of §A36.4.3 (Table A36-2, the ten steps), its band-sharing check (§A36.4.4.2), PNLTM, the duration
/// correction D over the 10 dB-down interval (§A36.4.5, T = 10 s, Δt = 0.5 s) and EPNL = PNLTM + D. Used by the
/// certification-noise acceptance (research 14 E2 §5.1); the constants are checked by <c>EpnlTests</c>.
/// </summary>
public static class Epnl
{
    /// <summary>Number of bands (50 Hz … 10 kHz).</summary>
    public const int Bands = 24;

    /// <summary>Nominal mid-band frequencies of bands 1–24, Hz.</summary>
    public static IReadOnlyList<double> BandFrequencies { get; } =
    [
        50, 63, 80, 100, 125, 160, 200, 250, 315, 400, 500, 630, 800, 1000, 1250, 1600, 2000, 2500, 3150, 4000, 5000, 6300,
        8000, 10000,
    ];

    // Table A36-3 (14 CFR 36 App. A; ICAO Annex 16 Vol. I App. 2 Table A2-3), bands 1–24.
    private static readonly double[] SplA =
    [
        91.0, 85.9, 87.3, 79.9, 79.8, 76.0, 74.0, 74.9, 94.6, double.PositiveInfinity, double.PositiveInfinity,
        double.PositiveInfinity, double.PositiveInfinity, double.PositiveInfinity, double.PositiveInfinity,
        double.PositiveInfinity, double.PositiveInfinity, double.PositiveInfinity, double.PositiveInfinity,
        double.PositiveInfinity, double.PositiveInfinity, double.PositiveInfinity, 44.3, 50.7,
    ];

    private static readonly double[] SplB = [64, 60, 56, 53, 51, 48, 46, 44, 42, 40, 40, 40, 40, 40, 38, 34, 32, 30, 29, 29, 30, 31, 37, 41];
    private static readonly double[] SplC = [52, 51, 49, 47, 46, 45, 43, 42, 41, 40, 40, 40, 40, 40, 38, 34, 32, 30, 29, 29, 30, 31, 34, 37];
    private static readonly double[] SplD = [49, 44, 39, 34, 30, 27, 24, 21, 18, 16, 16, 16, 16, 16, 15, 12, 9, 5, 4, 5, 6, 10, 17, 21];
    private static readonly double[] SplE = [55, 51, 46, 42, 39, 36, 33, 30, 27, 25, 25, 25, 25, 25, 23, 21, 18, 15, 14, 14, 15, 17, 23, 29];

    private static readonly double[] MB =
    [
        0.043478, 0.040570, 0.036831, 0.036831, 0.035336, 0.033333, 0.033333, 0.032051, 0.030675, 0.030103, 0.030103,
        0.030103, 0.030103, 0.030103, 0.030103, 0.029960, 0.029960, 0.029960, 0.029960, 0.029960, 0.029960, 0.029960,
        0.042285, 0.042285,
    ];

    private static readonly double[] MC =
    [
        0.030103, 0.030103, 0.030103, 0.030103, 0.030103, 0.030103, 0.030103, 0.030103, 0.030103, double.NaN, double.NaN,
        double.NaN, double.NaN, double.NaN, double.NaN, double.NaN, double.NaN, double.NaN, double.NaN, double.NaN,
        double.NaN, double.NaN, 0.029960, 0.029960,
    ];

    private static readonly double[] MD =
    [
        0.079520, 0.068160, 0.068160, 0.059640, 0.053013, 0.053013, 0.053013, 0.053013, 0.053013, 0.053013, 0.053013,
        0.053013, 0.053013, 0.053013, 0.059640, 0.053013, 0.053013, 0.047712, 0.047712, 0.053013, 0.053013, 0.068160,
        0.079520, 0.059640,
    ];

    private static readonly double[] ME =
    [
        0.058098, 0.058098, 0.052288, 0.047534, 0.043573, 0.043573, 0.040221, 0.037349, 0.034859, 0.034859, 0.034859,
        0.034859, 0.034859, 0.034859, 0.034859, 0.040221, 0.037349, 0.034859, 0.034859, 0.034859, 0.034859, 0.037349,
        0.037349, 0.043573,
    ];

    /// <summary>Perceived noisiness of band <paramref name="band"/> (0-based: 0 = 50 Hz) at a sound pressure level, noy (§A36.4.7.3).</summary>
    /// <param name="band">0–23.</param>
    /// <param name="spl">Band sound pressure level, dB re 20 µPa.</param>
    /// <returns>n, noy.</returns>
    public static double Noy(int band, double spl)
    {
        if (spl >= SplA[band])
            return Math.Pow(10, MC[band] * (spl - SplC[band]));
        if (spl >= SplB[band])
            return Math.Pow(10, MB[band] * (spl - SplB[band]));
        if (spl >= SplE[band])
            return 0.3 * Math.Pow(10, ME[band] * (spl - SplE[band]));
        if (spl >= SplD[band])
            return 0.1 * Math.Pow(10, MD[band] * (spl - SplD[band]));
        return 0;
    }

    /// <summary>Perceived noise level of one spectrum, PNdB (§A36.4.2): N = n_max + 0.15 (Σn − n_max), PNL = 40 + 10/log₁₀2 · log₁₀ N.</summary>
    /// <param name="spl">The 24 band levels, dB.</param>
    /// <returns>PNL, PNdB (0 when every band is below its threshold).</returns>
    public static double Pnl(ReadOnlySpan<double> spl)
    {
        if (spl.Length != Bands)
            throw new ArgumentException($"{Bands} bands are needed.", nameof(spl));
        double sum = 0, max = 0;
        for (int i = 0; i < Bands; i++)
        {
            double n = Noy(i, spl[i]);
            sum += n;
            max = Math.Max(max, n);
        }
        double total = max + 0.15 * (sum - max);
        return total > 0 ? 40 + 10 / Math.Log10(2) * Math.Log10(total) : 0;
    }

    /// <summary>
    /// The tone correction factor C of one spectrum (§A36.4.3, steps 1–10, Table A36-2): the largest correction over
    /// bands 3–24 (80 Hz – 10 kHz) for the level differences F ≥ 1.5 dB above the smoothed background.
    /// </summary>
    /// <param name="spl">The 24 band levels, dB.</param>
    /// <param name="band">The 0-based band of the largest correction (−1 when none).</param>
    /// <returns>C, dB.</returns>
    public static double ToneCorrection(ReadOnlySpan<double> spl, out int band)
    {
        if (spl.Length != Bands)
            throw new ArgumentException($"{Bands} bands are needed.", nameof(spl));
        // 1-based arrays as in the regulation: index i = band number.
        Span<double> lv = stackalloc double[26];
        Span<double> s = stackalloc double[27];
        Span<bool> circled = stackalloc bool[26];
        Span<double> lp = stackalloc double[26];
        Span<double> sp = stackalloc double[27];
        Span<double> sbar = stackalloc double[26];
        Span<double> lpp = stackalloc double[26];
        for (int i = 1; i <= Bands; i++)
            lv[i] = spl[i - 1];
        // Step 1: slopes from band 4.
        for (int i = 4; i <= Bands; i++)
            s[i] = lv[i] - lv[i - 1];
        // Steps 2–3: encircle.
        for (int i = 5; i <= Bands; i++)
        {
            if (Math.Abs(s[i] - s[i - 1]) <= 5)
                continue;
            if (s[i] > 0 && s[i] > s[i - 1])
                circled[i] = true;
            else if (s[i] <= 0 && s[i - 1] > 0)
                circled[i - 1] = true;
        }
        // Step 4: new levels.
        for (int i = 1; i <= Bands; i++)
        {
            if (!circled[i])
                lp[i] = lv[i];
            else if (i < Bands)
                lp[i] = 0.5 * (lv[i - 1] + lv[i + 1]);
            else
                lp[i] = lv[Bands - 1] + s[Bands - 1];
        }
        // Step 5: new slopes, an imaginary 25th band.
        for (int i = 4; i <= Bands; i++)
            sp[i] = lp[i] - lp[i - 1];
        sp[3] = sp[4];
        sp[Bands + 1] = sp[Bands];
        // Step 6: average of three adjacent slopes.
        for (int i = 3; i <= Bands - 1; i++)
            sbar[i] = (sp[i] + sp[i + 1] + sp[i + 2]) / 3;
        // Step 7: final background levels.
        lpp[3] = lv[3];
        for (int i = 4; i <= Bands; i++)
            lpp[i] = lpp[i - 1] + sbar[i - 1];
        // Steps 8–10.
        double best = 0;
        band = -1;
        for (int i = 3; i <= Bands; i++)
        {
            double f = lv[i] - lpp[i];
            if (f < 1.5)
                continue;
            double c = Factor(BandFrequencies[i - 1], f);
            if (c > best)
            {
                best = c;
                band = i - 1;
            }
        }
        return best;
    }

    /// <summary>Table A36-2: the tone correction of a level difference <paramref name="f"/> (≥ 1.5 dB) in a band.</summary>
    /// <param name="frequency">Nominal mid-band frequency, Hz.</param>
    /// <param name="f">Level difference F, dB.</param>
    /// <returns>C, dB.</returns>
    public static double Factor(double frequency, double f)
    {
        if (f < 1.5)
            return 0;
        bool mid = frequency >= 500 && frequency <= 5000;
        if (f < 3)
            return mid ? 2 * f / 3 - 1 : f / 3 - 0.5;
        if (f < 20)
            return mid ? f / 3 : f / 6;
        return mid ? 20.0 / 3 : 10.0 / 3;
    }

    /// <summary>The result of an event.</summary>
    /// <param name="EpnlDb">EPNL, EPNdB.</param>
    /// <param name="PnltmDb">Maximum tone-corrected perceived noise level, TPNdB.</param>
    /// <param name="DurationDb">Duration correction D, dB.</param>
    /// <param name="ToneDb">Tone correction at PNLTM (after the band-sharing check), dB.</param>
    /// <param name="PeakIndex">Index of PNLTM in the series.</param>
    /// <param name="DurationSeconds">Length of the 10 dB-down interval, s.</param>
    public readonly record struct Result(double EpnlDb, double PnltmDb, double DurationDb, double ToneDb, int PeakIndex, double DurationSeconds);

    /// <summary>EPNL of a series of spectra taken every <paramref name="step"/> seconds (§A36.4.4–A36.4.6).</summary>
    /// <param name="spectra">24 band levels per instant.</param>
    /// <param name="step">Δt, s (0.5 in the regulation).</param>
    /// <returns>The result.</returns>
    public static Result Compute(IReadOnlyList<double[]> spectra, double step = 0.5)
    {
        ArgumentNullException.ThrowIfNull(spectra);
        if (spectra.Count == 0)
            throw new ArgumentException("no spectra.", nameof(spectra));
        int n = spectra.Count;
        var pnl = new double[n];
        var tone = new double[n];
        var toneBand = new int[n];
        int peak = 0;
        var pnlt = new double[n];
        for (int k = 0; k < n; k++)
        {
            pnl[k] = Pnl(spectra[k]);
            tone[k] = ToneCorrection(spectra[k], out toneBand[k]);
            pnlt[k] = pnl[k] + tone[k];
            if (pnlt[k] > pnlt[peak])
                peak = k;
        }
        // §A36.4.4.2: band sharing. If C at PNLTM is below the mean C of the five intervals around it, use the mean.
        double c = tone[peak];
        int from = Math.Max(0, peak - 2), to = Math.Min(n - 1, peak + 2);
        double mean = 0;
        for (int k = from; k <= to; k++)
            mean += tone[k];
        mean /= to - from + 1;
        double pnltm = pnl[peak] + Math.Max(c, mean);
        if (Math.Max(c, mean) > c)
            pnlt[peak] = pnltm;
        // §A36.4.5: the 10 dB-down interval, the widest one (first and last points at or above PNLTM − 10).
        int k1 = 0, k2 = n - 1;
        while (k1 < peak && pnlt[k1] < pnltm - 10)
            k1++;
        while (k2 > peak && pnlt[k2] < pnltm - 10)
            k2--;
        double sum = 0;
        for (int k = k1; k <= k2; k++)
            sum += Math.Pow(10, pnlt[k] / 10);
        double d = 10 * Math.Log10(sum) - pnltm + 10 * Math.Log10(step / 10.0);
        return new Result(pnltm + d, pnltm, d, Math.Max(c, mean), peak, (k2 - k1 + 1) * step);
    }
}
