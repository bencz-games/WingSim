using WingSim.Audio;
using WingSim.Audio.Document;
using WingSim.Audio.Dsp;
using WingSim.Audio.Mixing;
using WingSim.Audio.Model;
using WingSim.Core.Mathematics;
using Xunit.Abstractions;

namespace WingSim.Tests.Audio;

/// <summary>
/// Research 14 E2 §5.2: the propagation physics against analytic and published values — ISO 9613-1 absorption against
/// the standard's table, the path filter against α·r, the inverse-distance law, the exact Doppler shift of the
/// retarded-time solution and the arrival delay r/c.
/// </summary>
public sealed class PropagationTests(ITestOutputHelper output)
{
    /// <summary>
    /// ISO 9613-2:1996 Table 2 (computed from ISO 9613-1 at the exact octave mid-band frequencies, 101.325 kPa), dB/km at
    /// 63 … 8000 Hz.
    /// </summary>
    private static readonly (double C, double Rh, double[] DbPerKm)[] IsoTable =
    [
        (10, 0.70, [0.1, 0.4, 1.0, 1.9, 3.7, 9.7, 32.8, 117]),
        (20, 0.70, [0.1, 0.3, 1.1, 2.8, 5.0, 9.0, 22.9, 76.6]),
        (30, 0.70, [0.1, 0.3, 1.0, 3.1, 7.4, 12.7, 23.1, 59.3]),
        (15, 0.20, [0.3, 0.6, 1.2, 2.7, 8.2, 28.2, 88.8, 202]),
        (15, 0.50, [0.1, 0.5, 1.2, 2.2, 4.2, 10.8, 36.2, 129]),
        (15, 0.80, [0.1, 0.3, 1.1, 2.4, 4.1, 8.3, 23.7, 82.8]),
    ];

    private static readonly double[] Octaves = [63, 125, 250, 500, 1000, 2000, 4000, 8000];

    [Fact]
    public void AtmosphericAbsorptionFollowsIso9613()
    {
        foreach (var (c, rh, table) in IsoTable)
        {
            var air = AtmosphericAbsorption.Air.FromRh(c + 273.15, rh, AtmosphericAbsorption.ReferencePressure);
            for (int i = 0; i < Octaves.Length; i++)
            {
                double alpha = air.DbPerMetre(ThirdOctave.Exact(Octaves[i])) * 1000;
                // The table is rounded to one decimal (three significant figures above 100 dB/km), and its own values
                // were computed with the standard's coefficients rounded: 1 % on top of the rounding (15 °C, 80 %, 1 kHz:
                // the formula gives 4.151 dB/km, the table 4.1).
                double tolerance = (table[i] >= 100 ? 0.5 : 0.05) + 0.01 * table[i];
                Assert.True(Math.Abs(alpha - table[i]) <= tolerance + 1e-9,
                    $"{c} °C {rh:P0} {Octaves[i]} Hz: {alpha:0.000} dB/km, ISO {table[i]}");
            }
        }
    }

    /// <summary>
    /// Research 14 E2 §3.1: the bus filter realises α·r in every third-octave band from 63 Hz to 8 kHz within 1 dB up to
    /// 3 km, wherever the attenuation is still above the audible floor (60 dB); beyond, at least 59 dB.
    /// </summary>
    [Theory]
    [InlineData(15, 0.70, 100)]
    [InlineData(15, 0.70, 1000)]
    [InlineData(15, 0.70, 3000)]
    [InlineData(-10, 0.40, 2000)]
    [InlineData(30, 0.90, 3000)]
    public void PathFilterFollowsTheAbsorption(double celsius, double rh, double distance)
    {
        var air = AtmosphericAbsorption.Air.FromRh(celsius + 273.15, rh, AtmosphericAbsorption.ReferencePressure);
        var alpha = new double[BusFilter.FftSize / 2 + 1];
        for (int k = 0; k < alpha.Length; k++)
            alpha[k] = air.DbPerMetre((double)k * AudioFormat.SampleRate / BusFilter.FftSize);
        var filter = new BusFilter(alpha);
        filter.Design(distance, null);
        double worst = 0;
        foreach (double nominal in ThirdOctave.Nominal.Where(f => f >= 63 && f <= 8000))
        {
            double f = ThirdOctave.Exact(nominal);
            double target = air.DbPerMetre(f) * distance;
            double realised = filter.ResponseLossDb(f);
            if (target <= 60)
            {
                worst = Math.Max(worst, Math.Abs(realised - target));
                Assert.True(Math.Abs(realised - target) <= 1.0, $"{nominal} Hz at {distance} m: {realised:0.00} dB, ISO {target:0.00} dB");
            }
            else
            {
                Assert.True(realised >= 59, $"{nominal} Hz at {distance} m: {realised:0.0} dB, ISO {target:0.0} dB");
            }
        }
        output.WriteLine($"{celsius} °C {rh:P0} {distance} m: worst band error {worst:0.000} dB");
    }

    [Fact]
    public void FuselageTransmissionLossApplied()
    {
        var wall = new FuselageTransmission(12, 1e-4);
        var filter = new BusFilter(new double[BusFilter.FftSize / 2 + 1]);
        filter.Design(0, wall);
        double worst = 0;
        foreach (double nominal in ThirdOctave.Nominal.Where(f => f >= 63 && f <= 8000))
        {
            double f = ThirdOctave.Exact(nominal);
            double realised = filter.ResponseLossDb(f), target = wall.LossDb(f);
            worst = Math.Max(worst, Math.Abs(realised - target));
            Assert.True(Math.Abs(realised - target) <= 0.5, $"{nominal} Hz: {realised:0.00} dB, mass law {target:0.00} dB");
        }
        // The mass law itself: 20·log10(f·m) − 47 dB well above the corner and below the leakage floor.
        Assert.Equal(20 * Math.Log10(500 * 12) - 47, wall.LossDb(500) , 0.3);
        output.WriteLine($"worst band error {worst:0.000} dB; corner {wall.CornerHz:0.0} Hz, 1 kHz {wall.LossDb(1000):0.0} dB");
    }

    /// <summary>Research 14 E2 §5.2 InverseDistanceLaw: −6.0 ± 0.1 dB per doubling beyond the reference distance.</summary>
    [Fact]
    public void InverseDistanceLaw()
    {
        using var kit = new AudioTestKit();
        string file = kit.Sine("tone", 125, 1.0);
        var doc = new SoundDocument { Sounds = { AudioTestKit.Loop("tone", file) } };
        var air = PropagationAir.Standard;
        var absorption = AtmosphericAbsorption.Air.FromRh(air.Temperature, 0.7, air.Pressure);
        double? previous = null;
        foreach (double r in new[] { 50.0, 100, 200, 400, 800 })
        {
            var (scene, emitter, mixer, _) = kit.Scene(doc);
            var stereo = AudioTestKit.Render(scene, emitter, mixer, 4.0, 1 / 60.0,
                _ => AudioTestKit.At(Vec3d.Zero), _ => AudioTestKit.Listener(new Vec3d(0, 0, r)));
            var left = AudioTestKit.Channel(stereo, 0);
            double level = 20 * Math.Log10(AudioTestKit.Rms(left.AsSpan(left.Length / 2)));
            if (previous is { } p)
            {
                // Spreading −6.02 dB, plus the extra absorption of the added path at 125 Hz.
                double expected = -20 * Math.Log10(2) - absorption.DbPerMetre(125) * r / 2;
                output.WriteLine($"{r / 2} → {r} m: {level - p:0.000} dB (expected {expected:0.000})");
                Assert.Equal(expected, level - p, 0.1);
            }
            previous = level;
        }
    }

    /// <summary>
    /// Research 14 E2 §5.2 DopplerAndDelayAreExact: a 500 Hz source passing at 100 m/s, 300 m abeam of a fixed listener.
    /// The received instantaneous frequency (from the analytic signal of the render) equals f·c/(c − v·cos θ) of the
    /// retarded geometry to 0.1 %.
    /// </summary>
    [Fact]
    public void DopplerShiftIsExact()
    {
        using var kit = new AudioTestKit();
        const double f = 500, v = 100, abeam = 300, seconds = 12;
        string file = kit.Sine("tone", f, 1.0);
        var doc = new SoundDocument { Sounds = { AudioTestKit.Loop("tone", file) } };
        var (scene, emitter, mixer, _) = kit.Scene(doc);
        var air = PropagationAir.Standard;
        double c = air.SpeedOfSound;
        // Flight along +x through x = 0 at t = 6 s; listener at (0, abeam, 0).
        Vec3d SourceAt(double t) => new(v * (t - 6), 0, 0);
        var listenerPos = new Vec3d(0, abeam, 0);
        var stereo = AudioTestKit.Render(scene, emitter, mixer, seconds, 1 / 60.0,
            t => AudioTestKit.At(SourceAt(t), new Vec3d(v, 0, 0)), _ => AudioTestKit.Listener(listenerPos), air);
        var y = AudioTestKit.Channel(stereo, 0).Select(x => (double)x).ToArray();
        var frequency = InstantaneousFrequency(y, AudioFormat.SampleRate);
        double latency = (double)Mixer.ExteriorLatencyFrames / AudioFormat.SampleRate;
        double worst = 0;
        for (double t = 2; t <= 10; t += 0.25)
        {
            // Analytic: emission time t_e with |L − S(t_e)| = c (t − t_e); f' = f · c / (c − v·cos θ), θ between the
            // velocity and the source→listener direction at emission.
            double te = t;
            for (int i = 0; i < 50; i++)
                te = t - Vec3d.Distance(listenerPos, SourceAt(te)) / c;
            var n = (listenerPos - SourceAt(te)).Normalized();
            double expected = f * c / (c - v * n.X);
            int index = (int)Math.Round(t * AudioFormat.SampleRate);
            double measured = frequency[index];
            double error = Math.Abs(measured / expected - 1);
            worst = Math.Max(worst, error);
            Assert.True(error < 1e-3, $"t {t:0.00} s: {measured:0.000} Hz, analytic {expected:0.000} Hz");
        }
        output.WriteLine($"worst relative error {worst:0.00000} over 2–10 s (latency of the path filter {latency * 1000:0.0} ms compensated)");
    }

    /// <summary>
    /// The arrival: a click emitted at t = 0.5 s by a source 300 m away is heard r/c later, to one sample, the path
    /// filter's group delay included.
    /// </summary>
    [Fact]
    public void ArrivalDelayIsRangeOverSpeedOfSound()
    {
        using var kit = new AudioTestKit();
        string file = kit.Click("click");
        var def = AudioTestKit.Loop("click", file);
        def.Mode = SoundMode.Once;
        def.When = new WingSim.Systems.Document.FgCondition { Kind = "var", Var = "trigger" };
        var doc = new SoundDocument { Sounds = { def } };
        var (scene, emitter, mixer, bus) = kit.Scene(doc, "trigger");
        const double r = 300, emitAt = 0.5;
        var air = PropagationAir.Standard;
        var stereo = AudioTestKit.Render(scene, emitter, mixer, 2.0, 1 / 60.0,
            _ => AudioTestKit.At(Vec3d.Zero), _ => AudioTestKit.Listener(new Vec3d(r, 0, 0)), air,
            perFrame: t => bus["trigger"] = t >= emitAt - 1e-9 ? 1 : 0);
        var y = AudioTestKit.Channel(stereo, 0);
        int peak = 0;
        for (int i = 1; i < y.Length; i++)
        {
            if (Math.Abs(y[i]) > Math.Abs(y[peak]))
                peak = i;
        }
        // The trigger rises at the first frame at or after 0.5 s.
        double frameTime = Math.Ceiling(emitAt * 60 - 1e-9) / 60;
        double expected = (frameTime + r / air.SpeedOfSound) * AudioFormat.SampleRate;
        output.WriteLine($"peak at sample {peak}, expected {expected:0.0} (r/c = {r / air.SpeedOfSound * 1000:0.000} ms)");
        Assert.True(Math.Abs(peak - expected) <= 1.0, $"peak {peak}, expected {expected:0.0}");
    }

    /// <summary>Instantaneous frequency from the analytic signal (FFT Hilbert transform), Hz per sample.</summary>
    internal static double[] InstantaneousFrequency(double[] x, int rate)
    {
        int n = 1;
        while (n < x.Length)
            n <<= 1;
        var fft = new Fft(n);
        var re = new double[n];
        var im = new double[n];
        Array.Copy(x, re, x.Length);
        fft.Forward(re, im);
        for (int k = 1; k < n / 2; k++)
        {
            re[k] *= 2;
            im[k] *= 2;
        }
        for (int k = n / 2 + 1; k < n; k++)
            re[k] = im[k] = 0;
        fft.Inverse(re, im);
        var freq = new double[x.Length];
        for (int i = 1; i < x.Length; i++)
        {
            // Phase difference of consecutive samples: arg(z_i · conj(z_{i−1})).
            double a = re[i] * re[i - 1] + im[i] * im[i - 1];
            double b = im[i] * re[i - 1] - re[i] * im[i - 1];
            freq[i] = Math.Atan2(b, a) * rate / (2 * Math.PI);
        }
        // Smooth over 10 ms (the analytic signal of a gain-ramped tone wobbles slightly at block edges).
        var smooth = new double[x.Length];
        int w = rate / 100;
        double sum = 0;
        for (int i = 0; i < x.Length; i++)
        {
            sum += freq[i];
            if (i >= w)
                sum -= freq[i - w];
            smooth[Math.Max(0, i - w / 2)] = sum / Math.Min(i + 1, w);
        }
        return smooth;
    }
}
