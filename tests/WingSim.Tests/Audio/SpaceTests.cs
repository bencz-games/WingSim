using WingSim.Audio;
using WingSim.Audio.Document;
using WingSim.Audio.Dsp;
using WingSim.Audio.Model;
using WingSim.Core.Mathematics;
using WingSim.Systems.Document;
using Xunit.Abstractions;

namespace WingSim.Tests.Audio;

/// <summary>
/// Research 14 E2 §3.3 and §5.2 <c>FuselageTransmissionLossApplied</c>: a listener inside the airframe hears an exterior
/// source through the package's wall, band by band, within 0.5 dB of TL(f); the interior sounds only inside their own
/// space; an exterior sound with an interior recording (<c>crosses: false</c>) not inside; an opening (an open window)
/// lets the outside in; the listener volumes of the package place the camera in its space.
/// </summary>
public sealed class SpaceTests(ITestOutputHelper output)
{
    private static readonly FuselageSpec Wall = new() { SurfaceMassKgM2 = 7.5, LiningMassKgM2 = 2.5, CavityDepthM = 0.1, ApertureFraction = 1e-6 };

    private static SoundDocument Document()
    {
        var doc = new SoundDocument
        {
            Fuselage = Wall,
            Generators = { ["pink"] = new GeneratorSpec { Kind = GeneratorKind.Noise, Seed = 2, Spectrum = [[50, 0], [10000, 0]] } },
            Spaces = { new ListenerVolume { Space = SoundSpace.Cockpit, Min = [-4, -2, -2], Max = [0, 2, 1] } },
        };
        var noise = AudioTestKit.Loop("outside", "");
        noise.File = "";
        noise.Generator = "pink";
        noise.Position = [-10, 0, 0];
        noise.ReferenceDistance = 1;
        doc.Sounds.Add(noise);
        doc.Fuselage!.Openings.Add(new OpeningSpec { Var = "test.window", Fraction = 0.01 });
        return doc;
    }

    private static double[] Levels(AudioTestKit kit, SoundDocument doc, bool inside, double open = 0)
    {
        var (scene, emitter, mixer, bus) = kit.Scene(doc, "test.window");
        bus["test.window"] = open;
        var listenerPos = new Vec3d(-2, 0, 0);
        var stereo = AudioTestKit.Render(scene, emitter, mixer, 4.0, 1 / 60.0, _ => AudioTestKit.At(Vec3d.Zero),
            _ => AudioTestKit.Listener(listenerPos) with
            {
                InsideEmitter = inside ? 0 : -1,
                Space = inside ? SoundSpace.Cockpit : SoundSpace.Exterior,
            });
        var tail = stereo.AsSpan(stereo.Length / 2).ToArray();
        var series = ThirdOctave.StereoSeries(tail, AudioFormat.SampleRate, ThirdOctave.Nominal, step: 1, window: 1);
        var mean = new double[ThirdOctave.Nominal.Count];
        foreach (var s in series)
        {
            for (int i = 0; i < mean.Length; i++)
                mean[i] += Math.Pow(10, s[i] / 10) / series.Count;
        }
        return mean.Select(p => 10 * Math.Log10(Math.Max(p, 1e-30))).ToArray();
    }

    [Fact]
    public void FuselageTransmissionLossApplied()
    {
        using var kit = new AudioTestKit();
        var doc = Document();
        var outside = Levels(kit, doc, inside: false);
        var inside = Levels(kit, doc, inside: true);
        var tl = new FuselageTransmission(Wall.SurfaceMassKgM2, Wall.ApertureFraction, Wall.LiningMassKgM2, Wall.CavityDepthM);
        double worst = 0;
        for (int b = 0; b < ThirdOctave.Nominal.Count; b++)
        {
            double f = ThirdOctave.Nominal[b];
            if (f < 100 || f > 4000)
                continue;
            double measured = outside[b] - inside[b], expected = tl.LossDb(ThirdOctave.Exact(f));
            worst = Math.Max(worst, Math.Abs(measured - expected));
            output.WriteLine($"{f,6:0} Hz: through the wall −{measured:0.0} dB, TL {expected:0.0} dB");
            Assert.True(Math.Abs(measured - expected) <= 0.5, $"{f} Hz: {measured:0.00} dB, TL {expected:0.00} dB");
        }
        output.WriteLine($"worst {worst:0.00} dB; mass–air–mass resonance {tl.ResonanceHz:0} Hz");
    }

    [Fact]
    public void AnOpenWindowLetsTheOutsideIn()
    {
        using var kit = new AudioTestKit();
        var doc = Document();
        var closed = Levels(kit, doc, inside: true, open: 0);
        var open = Levels(kit, doc, inside: true, open: 1);
        int b2k = ThirdOctave.Nominal.ToList().IndexOf(2000);
        var tl = new FuselageTransmission(Wall.SurfaceMassKgM2, 0.01 + Wall.ApertureFraction, Wall.LiningMassKgM2, Wall.CavityDepthM);
        output.WriteLine($"2 kHz: window open {open[b2k] - closed[b2k]:0.0} dB louder; TL open {tl.LossDb(2000):0.0} dB");
        Assert.True(open[b2k] - closed[b2k] > 20);
    }

    [Fact]
    public void SpacesDecideWhoIsHeard()
    {
        using var kit = new AudioTestKit();
        string tone = kit.Sine("tone", 500, 1.0);
        var doc = new SoundDocument
        {
            Spaces = { new ListenerVolume { Space = SoundSpace.Cockpit, Min = [-4, -2, -2], Max = [0, 2, 1] } },
        };
        var cockpit = AudioTestKit.Loop("chime", tone);
        cockpit.Space = SoundSpace.Cockpit;
        cockpit.Position = null;
        var recorded = AudioTestKit.Loop("engine_outside_recording", tone, [-10, 0, 0]);
        recorded.Crosses = false;
        doc.Sounds.Add(cockpit);
        doc.Sounds.Add(recorded);
        var (scene, emitter, mixer, _) = kit.Scene(doc);
        Assert.Equal(SoundSpace.Cockpit, emitter.SpaceAt(new Vec3d(-2.6, -0.45, -0.75)));
        Assert.Equal(SoundSpace.Exterior, emitter.SpaceAt(new Vec3d(-10, 0, 0)));
        double Rms(bool inside)
        {
            var stereo = AudioTestKit.Render(scene, emitter, mixer, 1.0, 1 / 60.0, _ => AudioTestKit.At(Vec3d.Zero),
                _ => AudioTestKit.Listener(new Vec3d(-2, 0, 0)) with
                {
                    InsideEmitter = inside ? 0 : -1,
                    Space = inside ? SoundSpace.Cockpit : SoundSpace.Exterior,
                });
            return AudioTestKit.Rms(stereo.AsSpan(stereo.Length / 2));
        }
        double outsideRms = Rms(inside: false);
        int chime = emitter.Definitions.ToList().FindIndex(d => d.Name == "chime");
        int engine = emitter.Definitions.ToList().FindIndex(d => d.Name == "engine_outside_recording");
        Assert.True(outsideRms > 1e-3);
        Assert.True(emitter.Sounds[chime].Voice < 0, "a cockpit sound plays outside");
        Assert.True(emitter.Sounds[engine].Voice >= 0);
        Rms(inside: true);
        Assert.True(emitter.Sounds[chime].Voice >= 0, "the cockpit sound is silent inside");
        Assert.True(emitter.Sounds[engine].Voice < 0, "an exterior recording with crosses: false plays inside");
    }
}
