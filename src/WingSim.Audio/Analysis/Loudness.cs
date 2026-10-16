namespace WingSim.Audio.Analysis;

/// <summary>
/// Loudness of a stereo signal by ITU-R BS.1770-4 (the measure the playback calibration is set and checked with): the
/// K-weighting filter (a high-shelf pre-filter and the RLB high-pass, the standard's coefficients at 48 kHz), the mean
/// square of each channel over 400 ms blocks with 75 % overlap, L = −0.691 + 10·log10(Σ zᵢ) (left and right weighted 1),
/// and for the integrated loudness the absolute gate at −70 LUFS and the relative gate 10 LU below the mean of the blocks
/// above it. Verified against EBU Tech 3341's test signals (<c>LoudnessTests</c>).
/// </summary>
public static class Loudness
{
    // BS.1770-4 Table 1 and Table 2, 48 kHz.
    private const double ShelfB0 = 1.53512485958697, ShelfB1 = -2.69169618940638, ShelfB2 = 1.19839281085285;
    private const double ShelfA1 = -1.69065929318241, ShelfA2 = 0.73248077421585;
    private const double HighPassA1 = -1.99004745483398, HighPassA2 = 0.99007225036621;

    /// <summary>The sample rate the standard's filter coefficients are given for, Hz.</summary>
    public const int SampleRate = 48000;

    /// <summary>The loudness of each 400 ms block, stepped by 100 ms (momentary loudness), LUFS.</summary>
    /// <param name="interleavedStereo">Left/right samples, full scale ±1, at <see cref="SampleRate"/>.</param>
    /// <returns>One value per 100 ms from the first full block (−∞ for digital silence).</returns>
    public static double[] Momentary(ReadOnlySpan<float> interleavedStereo)
    {
        var power = WeightedPowerPer100Ms(interleavedStereo);
        if (power.Length < 4)
            return [];
        var blocks = new double[power.Length - 3];
        for (int i = 0; i < blocks.Length; i++)
            blocks[i] = ToLufs((power[i] + power[i + 1] + power[i + 2] + power[i + 3]) / 4);
        return blocks;
    }

    /// <summary>The integrated (gated) loudness of the whole signal, LUFS (−∞ when every block is below −70 LUFS).</summary>
    /// <param name="interleavedStereo">Left/right samples, full scale ±1, at <see cref="SampleRate"/>.</param>
    /// <returns>LUFS.</returns>
    public static double Integrated(ReadOnlySpan<float> interleavedStereo)
    {
        var power = WeightedPowerPer100Ms(interleavedStereo);
        if (power.Length < 4)
            return double.NegativeInfinity;
        var blocks = new double[power.Length - 3];
        for (int i = 0; i < blocks.Length; i++)
            blocks[i] = (power[i] + power[i + 1] + power[i + 2] + power[i + 3]) / 4;
        double sum = 0;
        int count = 0;
        foreach (double z in blocks)
        {
            if (ToLufs(z) > -70)
            {
                sum += z;
                count++;
            }
        }
        if (count == 0)
            return double.NegativeInfinity;
        double relativeGate = ToLufs(sum / count) - 10;
        sum = 0;
        count = 0;
        foreach (double z in blocks)
        {
            double l = ToLufs(z);
            if (l > -70 && l > relativeGate)
            {
                sum += z;
                count++;
            }
        }
        return count == 0 ? double.NegativeInfinity : ToLufs(sum / count);
    }

    private static double ToLufs(double power) => power > 0 ? -0.691 + 10 * Math.Log10(power) : double.NegativeInfinity;

    /// <summary>K-weighted mean square per 100 ms, summed over the two channels.</summary>
    private static double[] WeightedPowerPer100Ms(ReadOnlySpan<float> interleavedStereo)
    {
        const int step = SampleRate / 10;
        int frames = interleavedStereo.Length / 2;
        var power = new double[frames / step];
        // Per channel, the two states of each biquad (transposed direct form II).
        Span<double> s1 = stackalloc double[2];
        Span<double> s2 = stackalloc double[2];
        Span<double> h1 = stackalloc double[2];
        Span<double> h2 = stackalloc double[2];
        s1.Clear();
        s2.Clear();
        h1.Clear();
        h2.Clear();
        for (int segment = 0; segment < power.Length; segment++)
        {
            double sum = 0;
            for (int f = segment * step; f < (segment + 1) * step; f++)
            {
                for (int c = 0; c < 2; c++)
                {
                    double x = interleavedStereo[2 * f + c];
                    // Pre-filter (transposed direct form II).
                    double y = ShelfB0 * x + s1[c];
                    s1[c] = ShelfB1 * x - ShelfA1 * y + s2[c];
                    s2[c] = ShelfB2 * x - ShelfA2 * y;
                    // RLB high-pass: b = (1, −2, 1).
                    double z = y + h1[c];
                    h1[c] = -2 * y - HighPassA1 * z + h2[c];
                    h2[c] = y - HighPassA2 * z;
                    sum += z * z;
                }
            }
            power[segment] = sum / step;
        }
        return power;
    }
}
