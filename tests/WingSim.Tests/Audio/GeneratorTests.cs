using WingSim.Audio;
using WingSim.Audio.Document;
using WingSim.Audio.Dsp;
using Xunit.Abstractions;

namespace WingSim.Tests.Audio;

/// <summary>
/// The synthesised source signals (<see cref="SignalGenerator"/>): a noise loop has the third-octave spectrum its data
/// asks for (relative band levels within 1 dB), loops without a seam, and is the same on every run; tones sit at the
/// requested frequency once the pitch correction is applied; engine orders put the blade order above its neighbours; an
/// impulse decays with its time constant; a burst starts and ends without a click.
/// </summary>
public sealed class GeneratorTests(ITestOutputHelper output)
{
    private static double[] Floats(short[] pcm) => pcm.Select(s => s / 32768.0).ToArray();

    [Fact]
    public void NoiseFollowsItsThirdOctaveSpectrum()
    {
        var spec = new GeneratorSpec
        {
            Kind = GeneratorKind.Noise,
            Seed = 5,
            Spectrum = [[63, -20], [125, -12], [250, -5], [500, 0], [1000, -2], [2000, -6], [4000, -12], [8000, -20]],
        };
        var g = SignalGenerator.Generate(spec);
        Assert.True(g.Loop);
        var x = g.Pcm.Samples.Select(s => s / 32768f).ToArray();
        var levels = ThirdOctave.BandLevels(x, AudioFormat.SampleRate, 65536);
        int ref500 = ThirdOctave.Nominal.ToList().IndexOf(500);
        double worst = 0;
        for (int b = 0; b < ThirdOctave.Nominal.Count; b++)
        {
            double f = ThirdOctave.Nominal[b];
            if (f < 80 || f > 6300)
                continue;
            double expected = SignalGenerator.BandLevelDb(spec.Spectrum, ThirdOctave.Exact(f)) - SignalGenerator.BandLevelDb(spec.Spectrum, ThirdOctave.Exact(500));
            double actual = levels[b] - levels[ref500];
            worst = Math.Max(worst, Math.Abs(actual - expected));
            Assert.True(Math.Abs(actual - expected) <= 1.0, $"{f} Hz: {actual:0.00} dB re 500 Hz, wanted {expected:0.00}");
        }
        output.WriteLine($"worst band error {worst:0.00} dB; RMS {20 * Math.Log10(Rms(x)):0.0} dBFS");
        Assert.Equal(20 * Math.Log10(SignalGenerator.LoopRms), 20 * Math.Log10(Rms(x)), 0.2);
        // Seamless: the step across the loop point is no larger than the steps inside it.
        double seam = Math.Abs(x[0] - x[^1]);
        double typical = 0;
        for (int i = 1; i < x.Length; i++)
            typical = Math.Max(typical, Math.Abs(x[i] - x[i - 1]));
        Assert.True(seam <= typical);
        // Deterministic.
        Assert.True(g.Pcm.Samples.AsSpan().SequenceEqual(SignalGenerator.Generate(spec).Pcm.Samples));
    }

    [Fact]
    public void TonesSitAtTheirFrequency()
    {
        var spec = new GeneratorSpec { Kind = GeneratorKind.Tones, FundamentalHz = 1234.5, Harmonics = [0, -10], Seed = 3 };
        var g = SignalGenerator.Generate(spec);
        var x = Floats(g.Pcm.Samples);
        // Played at pitch 1 with the correction, the fundamental is the requested frequency.
        double realised = spec.FundamentalHz / g.PitchCorrection;
        Assert.InRange(Math.Abs(realised - spec.FundamentalHz), 0, 0.5 * AudioFormat.SampleRate / x.Length + 1e-9);
        var power = ThirdOctave.PowerSpectrum(x.Select(v => (float)v).ToArray(), x.Length);
        int peak = 1;
        for (int k = 1; k < power.Length; k++)
        {
            if (power[k] > power[peak])
                peak = k;
        }
        double fPeak = (double)peak * AudioFormat.SampleRate / x.Length;
        output.WriteLine($"realised {realised:0.000} Hz, spectrum peak {fPeak:0.000} Hz, correction {g.PitchCorrection:0.000000}");
        Assert.Equal(realised, fPeak, 0.01);
        int second = (int)Math.Round(2 * fPeak * x.Length / AudioFormat.SampleRate);
        Assert.Equal(-10, 10 * Math.Log10(power[second] / power[peak]), 0.5);
    }

    [Fact]
    public void OrdersStandOutAtTheBladeOrder()
    {
        var spec = new GeneratorSpec
        {
            Kind = GeneratorKind.Orders, FundamentalHz = 60, Orders = 72, SlopeDbPerOctave = -1, SpreadDb = 3,
            EmphasisOrder = 36, EmphasisDb = 12, Seed = 9,
        };
        var x = Floats(SignalGenerator.Generate(spec).Pcm.Samples);
        var power = ThirdOctave.PowerSpectrum(x.Select(v => (float)v).ToArray(), x.Length);
        double df = (double)AudioFormat.SampleRate / x.Length;
        double Order(int k) => 10 * Math.Log10(power[(int)Math.Round(k * Math.Round(60 / df))]);
        double neighbours = (Order(33) + Order(34) + Order(35) + Order(37) + Order(38) + Order(39)) / 6;
        output.WriteLine($"order 36: {Order(36):0.0} dB, neighbours {neighbours:0.0} dB");
        Assert.True(Order(36) - neighbours > 6);
    }

    [Fact]
    public void ImpulseDecaysAndBurstHasSoftEdges()
    {
        var impulse = SignalGenerator.Generate(new GeneratorSpec
        {
            Kind = GeneratorKind.Impulse, DecaySeconds = 0.05, Seconds = 0.4, Seed = 4,
            Spectrum = [[500, -6], [2000, 0], [8000, -6]],
        });
        Assert.False(impulse.Loop);
        var x = Floats(impulse.Pcm.Samples);
        double early = Rms(x.AsSpan(1200, 1200)), late = Rms(x.AsSpan(1200 + 2400, 1200)); // 50 ms apart = one time constant
        output.WriteLine($"impulse: {20 * Math.Log10(late / early):0.0} dB over one time constant (exp: −8.7)");
        Assert.Equal(-8.686, 20 * Math.Log10(late / early), 1.5);
        Assert.Equal(SignalGenerator.ImpulsePeak, x.Max(Math.Abs), 0.01);

        var burst = SignalGenerator.Generate(new GeneratorSpec { Kind = GeneratorKind.Tones, FundamentalHz = 500, Burst = true, Seconds = 0.25 });
        var b = Floats(burst.Pcm.Samples);
        Assert.False(burst.Loop);
        Assert.Equal(0.25 * AudioFormat.SampleRate, b.Length, 1);
        Assert.True(Math.Abs(b[0]) < 1e-3 && Math.Abs(b[^1]) < 1e-3);
    }

    private static double Rms(ReadOnlySpan<double> x)
    {
        double s = 0;
        foreach (double v in x)
            s += v * v;
        return Math.Sqrt(s / Math.Max(1, x.Length));
    }

    private static double Rms(ReadOnlySpan<float> x)
    {
        double s = 0;
        foreach (float v in x)
            s += (double)v * v;
        return Math.Sqrt(s / Math.Max(1, x.Length));
    }
}
