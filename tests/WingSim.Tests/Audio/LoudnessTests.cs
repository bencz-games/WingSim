using WingSim.Audio.Analysis;
using Xunit.Abstractions;

namespace WingSim.Tests.Audio;

/// <summary>
/// ITU-R BS.1770-4 loudness (<see cref="Loudness"/>) against EBU Tech 3341 (2016) §2.9, Table 1, the minimum
/// requirements of an "EBU Mode" meter: test 1, a 1 kHz stereo sine at −23 dBFS for 20 s → −23.0 LUFS; test 2, at
/// −33 dBFS → −33.0 LUFS; test 3, −36/−23/−36 dBFS for 10/60/10 s → −23.0 LUFS (the relative gate); test 4,
/// −72/−36/−23/−36/−72 dBFS for 10/10/60/10/10 s → −23.0 LUFS (both gates). Tolerance ±0.1 LU.
/// </summary>
public sealed class LoudnessTests(ITestOutputHelper output)
{
    private static float[] Sine(params (double Dbfs, double Seconds)[] parts)
    {
        int total = 0;
        foreach (var p in parts)
            total += (int)(p.Seconds * Loudness.SampleRate);
        var x = new float[2 * total];
        int i = 0;
        foreach (var (dbfs, seconds) in parts)
        {
            double a = Math.Pow(10, dbfs / 20);
            int n = (int)(seconds * Loudness.SampleRate);
            for (int k = 0; k < n; k++, i++)
            {
                float v = (float)(a * Math.Sin(2 * Math.PI * 1000 * i / Loudness.SampleRate));
                x[2 * i] = v;
                x[2 * i + 1] = v;
            }
        }
        return x;
    }

    [Theory]
    [InlineData(1, -23.0)]
    [InlineData(2, -33.0)]
    [InlineData(3, -23.0)]
    [InlineData(4, -23.0)]
    public void EbuTech3341MinimumRequirements(int test, double expected)
    {
        var signal = test switch
        {
            1 => Sine((-23, 20)),
            2 => Sine((-33, 20)),
            3 => Sine((-36, 10), (-23, 60), (-36, 10)),
            _ => Sine((-72, 10), (-36, 10), (-23, 60), (-36, 10), (-72, 10)),
        };
        double lufs = Loudness.Integrated(signal);
        output.WriteLine($"EBU 3341 test {test}: {lufs:0.00} LUFS (expected {expected})");
        Assert.InRange(lufs, expected - 0.1, expected + 0.1);
    }
}
