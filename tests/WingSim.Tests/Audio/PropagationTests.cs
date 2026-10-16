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
/// retarded-time solution, the arrival delay r/c and the ground reflection.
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

    /// <summary>
    /// The ground reflection against its definitions: the impedance is Delany &amp; Bazley's (1970) original SI form,
    /// Z = 1 + 0.0571 X^−0.754 − i 0.087 X^−0.732 with X = ρf/σ (σ in Pa·s/m², ρ = 1.2 kg/m³), which the
    /// implementation writes in kPa·s/m² with Embleton's rounded constants (within 1.5 % over the measured range
/// 0.01 ≤ X ≤ 1); over a rigid ground (Q → 1) the two paths of Lloyd's mirror add to
    /// 20 log(1 + r₁/r₂) where they are a wavelength apart and to 20 log(1 − r₁/r₂) half a wavelength apart; a comb finer
    /// than the filter resolves adds in energy, 10 log(1 + (r₁/r₂)²); the Faddeeva function of the spherical-wave
    /// coefficient against Abramowitz &amp; Stegun's table; at grazing incidence over grass the plane wave alone would cancel
    /// the source (Q → −1) while the ground wave keeps the low frequencies; far from grazing Q is the plane-wave
    /// coefficient; on pavement |Q| stays near 1.
    /// </summary>
    [Fact]
    public void GroundReflectionIsLloydsMirror()
    {
        int compared = 0;
        foreach (double sigma in new[] { 10.0, 50, 200 })
        {
            foreach (double f in new[] { 250.0, 500, 1000, 2000, 4000, 8000 })
            {
                double x = 1.2 * f / (sigma * 1000);
                if (x is < 0.01 or > 1)
                    continue; // outside the range of Delany and Bazley's measurements
                var reference = new System.Numerics.Complex(1 + 0.0571 * Math.Pow(x, -0.754), -0.087 * Math.Pow(x, -0.732));
                var z = GroundReflection.Impedance(f, sigma);
                Assert.True((z - reference).Magnitude / reference.Magnitude < 0.015, $"σ {sigma} f {f}: {z} vs {reference}");
                compared++;
            }
        }
        Assert.True(compared >= 10, $"{compared} impedances compared");

        const double c = 340.0;
        double r1 = 100, r2 = 102; // Δr = 2 m
        var rigid = new GroundReflection(r1, r2, 1, 1e12, 1);
        double ratio = r1 / r2;
        Assert.Equal(20 * Math.Log10(1 + ratio), rigid.GainDb(c / 2, c), 2);       // Δr = λ
        Assert.Equal(20 * Math.Log10(1 - ratio), rigid.GainDb(c / 4, c), 1);       // Δr = λ/2
        var unresolved = new GroundReflection(r1, r2, 1, 1e12, 1000);              // comb spacing 170 Hz < 1 kHz
        Assert.Equal(10 * Math.Log10(1 + ratio * ratio), unresolved.GainDb(c / 4, c), 2);

        // The Faddeeva function against its tabulated values (Abramowitz & Stegun Table 7.9; w(iy) = e^(y²) erfc y).
        foreach (var (z, expected) in new[]
        {
            (new System.Numerics.Complex(0, 0), new System.Numerics.Complex(1, 0)),
            (new System.Numerics.Complex(1, 0), new System.Numerics.Complex(0.3678794412, 0.6071577058)),
            (new System.Numerics.Complex(1, 1), new System.Numerics.Complex(0.3047442052, 0.2082189382)),
            (new System.Numerics.Complex(0, 2), new System.Numerics.Complex(0.2553956763, 0)),
            // These two by quadrature of w(z) = (i/π)∫e^(−t²)/(z − t) dt (step 10⁻⁵ over ±12).
            (new System.Numerics.Complex(3, 0.5), new System.Numerics.Complex(0.0371263661, 0.1929837553)),
            (new System.Numerics.Complex(0.5, 0.2), new System.Numerics.Complex(0.6632226250, 0.3507512817)),
        })
        {
            var got = GroundReflection.Faddeeva(z);
            Assert.True((got - expected).Magnitude <= 2e-4 * Math.Max(expected.Magnitude, 0.05), $"w({z}) = {got}, expected {expected}");
            // The lower half plane through w(-z) = 2e^(-z²) - w(z), checked both ways.
            var mirrored = GroundReflection.Faddeeva(-z);
            Assert.True((mirrored - (2 * System.Numerics.Complex.Exp(-z * z) - expected)).Magnitude <= 2e-4 * Math.Max(mirrored.Magnitude, 0.05) || z.Imaginary == 0,
                $"w({-z}) = {mirrored}");
        }

        // A source 2 m above grass heard 1.2 km away at 1.6 m (grazing): the plane wave alone reflects with Q → −1 and
        // would cancel it at every frequency; the ground wave keeps the low frequencies (pressure doubling at 50 Hz) and
        // leaves the dip of the excess attenuation in the hundreds of hertz.
        double d = 1200, hs = 2, hr = 1.6;
        double r1g = Math.Sqrt(d * d + (hs - hr) * (hs - hr)), r2g = Math.Sqrt(d * d + (hs + hr) * (hs + hr));
        var grazingGrass = new GroundReflection(r1g, r2g, (hs + hr) / r2g, 200, 1);
        double planeOnly = 20 * Math.Log10((1 + grazingGrass.PlaneWaveCoefficient(50) * (r1g / r2g)).Magnitude);
        Assert.True(planeOnly < -10, $"plane wave alone at grazing, 50 Hz: {planeOnly:0.0} dB");
        Assert.True(grazingGrass.GainDb(50, c) > 3, $"50 Hz at grazing {grazingGrass.GainDb(50, c):0.0} dB");
        Assert.True(grazingGrass.GainDb(500, c) < -5, $"500 Hz at grazing {grazingGrass.GainDb(500, c):0.0} dB");
        // Far from grazing the ground wave vanishes: Q is the plane-wave coefficient.
        var steep = new GroundReflection(100, 101, 0.5, 200, 1);
        Assert.True((steep.Coefficient(2000, c) - steep.PlaneWaveCoefficient(2000)).Magnitude < 0.05, $"steep {steep.Coefficient(2000, c)} vs {steep.PlaneWaveCoefficient(2000)}");
        var pavement = new GroundReflection(100, 101, 0.5, 20000, 1);
        Assert.True(pavement.Coefficient(1000, c).Magnitude > 0.9, $"pavement {pavement.Coefficient(1000, c)}");
        output.WriteLine(FormattableString.Invariant($"grazing over grass at 1.2 km: {grazingGrass.GainDb(50, c):0.0} dB at 50 Hz, {grazingGrass.GainDb(200, c):0.0} at 200 Hz, {grazingGrass.GainDb(500, c):0.0} at 500 Hz, {grazingGrass.GainDb(2000, c):0.0} at 2 kHz (plane wave alone at 50 Hz: {planeOnly:0.0} dB)"));
        // The per-bin spectrum the path filter uses gives GainDb at every bin.
        foreach (var g in new[] { rigid, unresolved, grazingGrass, pavement, new GroundReflection(812, 815.3, 0.21, 200, BusFilter.ResolutionHz) })
        {
            const double binHz = 48000.0 / 2048;
            var impedance = new System.Numerics.Complex[1025];
            GroundReflection.ImpedanceSpectrum(impedance, g.FlowResistivity, binHz);
            var amplitude = new double[1025];
            Array.Fill(amplitude, 1.0);
            g.GainSpectrum(amplitude, impedance, binHz, c);
            for (int k = 0; k < amplitude.Length; k++)
                Assert.Equal(g.GainDb(Math.Max(k * binHz, 1), c), 20 * Math.Log10(amplitude[k]), 6);
        }
        output.WriteLine($"rigid in phase {rigid.GainDb(c / 2, c):0.00} dB, out of phase {rigid.GainDb(c / 4, c):0.0} dB, energy sum {unresolved.GainDb(c / 4, c):0.00} dB");
    }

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

    /// <summary>
    /// A redesigned path filter fades in over a block instead of replacing the old one at a block boundary (the owner's
    /// report of stepped sound while zooming, 2026-10-16). A 1 kHz tone heard 1.6 m over grass, its source jumping
    /// between 20 m and 2 m high every 4 blocks (the ground comb moves across 1 kHz: the largest change a redesign
    /// meets): the waveform's largest second difference (a click is a jump in slope) stays within 1.5× that of the tone
    /// itself with the crossfade (measured 1.08×), while swapping the designs at the block boundary clicks over twice as hard (2.5×). (With
    /// the gradual changes of a real zoom, redesigns every 40 ms, the swap does not click measurably either.)
    /// </summary>
    [Fact]
    public void PathFilterGlidesBetweenDesigns()
    {
        double Run(bool crossfade)
        {
            var air = AtmosphericAbsorption.Air.FromRh(288.15, 0.7, AtmosphericAbsorption.ReferencePressure);
            var alpha = new double[BusFilter.FftSize / 2 + 1];
            for (int k = 0; k < alpha.Length; k++)
                alpha[k] = air.DbPerMetre((double)k * AudioFormat.SampleRate / BusFilter.FftSize);
            var filter = new BusFilter(alpha) { Crossfade = crossfade };
            var block = new float[AudioFormat.BlockSamples];
            double worst = 0, prev1 = 0, prev2 = 0;
            long n = 0;
            for (int b = 0; b < 400; b++)
            {
                if (b % 4 == 0)
                {
                    double hs = b / 4 % 2 == 0 ? 20 : 2, hr = 1.6, d = 40;
                    double r1 = Math.Sqrt(d * d + (hs - hr) * (hs - hr)), r2 = Math.Sqrt(d * d + (hs + hr) * (hs + hr));
                    filter.Design(r1, null, new GroundReflection(r1, r2, (hs + hr) / r2, 200, BusFilter.ResolutionHz));
                }
                for (int i = 0; i < AudioFormat.BlockFrames; i++, n++)
                    block[2 * i] = block[2 * i + 1] = (float)(0.5 * Math.Sin(2 * Math.PI * 1000 * n / AudioFormat.SampleRate));
                filter.Process(block);
                for (int i = 0; i < AudioFormat.BlockFrames; i++)
                {
                    double y = block[2 * i];
                    if (b > 20)
                        worst = Math.Max(worst, Math.Abs(y - 2 * prev1 + prev2));
                    prev2 = prev1;
                    prev1 = y;
                }
            }
            return worst;
        }
        double smooth = 0.5 * Math.Pow(2 * Math.PI * 1000 / AudioFormat.SampleRate, 2) * 1.3; // the tone's own, at the ground's +2.3 dB
        double faded = Run(true), swapped = Run(false);
        output.WriteLine(FormattableString.Invariant($"largest second difference: crossfade {faded:0.0000}, swap {swapped:0.0000}, the tone's own ≈ {smooth:0.0000}"));
        Assert.True(faded < 1.5 * smooth, $"crossfade {faded:0.0000}");
        Assert.True(swapped > 2 * faded, $"the swap should click: {swapped:0.0000}");
    }

    [Fact]
    public void PathFilterRealisesTheWall()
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
    public void DopplerAndDelayAreExact()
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
