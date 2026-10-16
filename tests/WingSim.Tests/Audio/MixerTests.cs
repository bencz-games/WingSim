using System.Diagnostics;
using WingSim.Audio;
using WingSim.Audio.Document;
using WingSim.Audio.Model;
using WingSim.Core.Mathematics;
using WingSim.Systems.Document;
using Xunit.Abstractions;

namespace WingSim.Tests.Audio;

/// <summary>
/// Research 14 E2 §5.2: the mixer and the sound model allocate nothing per block or per frame with a full voice pool,
/// fit the CPU budget, render bit-identically from the same inputs, and keep the voice limit with priorities.
/// </summary>
public sealed class MixerTests(ITestOutputHelper output)
{
    /// <summary>128 looping sounds around a moving listener: a full pool.</summary>
    private static (SoundScene Scene, SoundEmitter Emitter, WingSim.Audio.Mixing.Mixer Mixer) FullPool(AudioTestKit kit, int sounds = 128)
    {
        var doc = new SoundDocument();
        var files = new[] { kit.Sine("a", 220, 0.7, 22050), kit.Sine("b", 330, 0.9, 44100), kit.Sine("c", 440, 1.3) };
        for (int i = 0; i < sounds; i++)
        {
            var def = AudioTestKit.Loop($"s{i}", files[i % 3], [-(i % 30), (i % 7) - 3, 0]);
            def.ReferenceDistance = 30;
            def.Volume.Add(new SoundTerm { Input = Expr.Variable("level"), Factor = 0.01 });
            def.Pitch.Add(new SoundTerm { Input = Expr.Variable("n1"), Factor = 0.01, Offset = 0.2 });
            def.Axis = [1, 0, 0];
            def.Cone = new SoundCone { Inner = 90, Outer = 270, OuterGain = 0.3 };
            doc.Sounds.Add(def);
        }
        var (scene, emitter, mixer, bus) = kit.Scene(doc, "level", "n1");
        bus["level"] = 50;
        bus["n1"] = 80;
        return (scene, emitter, mixer);
    }

    private static void Frame(SoundScene scene, SoundEmitter emitter, double t)
    {
        var pose = AudioTestKit.At(new Vec3d(70 * t, 0, 0), new Vec3d(70, 0, 0));
        emitter.Update(t, 1 / 60.0, pose);
        scene.Update(t, AudioTestKit.Listener(new Vec3d(0, 150, 0)), PropagationAir.Standard);
    }

    [Fact]
    public void MixerAllocatesNothing()
    {
        using var kit = new AudioTestKit();
        var (scene, emitter, mixer) = FullPool(kit);
        var block = new float[AudioFormat.BlockSamples];
        double t = 0;
        // Warm up: voices acquired, filters designed, JIT done.
        for (int i = 0; i < 120; i++, t += 1 / 60.0)
        {
            Frame(scene, emitter, t);
            mixer.Render(block);
        }
        Assert.Equal(128, scene.VoicesInUse);
        long frames = AllocationAssert.SteadyState(() =>
        {
            for (int i = 0; i < 60; i++)
            {
                Frame(scene, emitter, t);
                t += 1 / 60.0;
            }
        });
        long blocks = AllocationAssert.SteadyState(() =>
        {
            for (int i = 0; i < 100; i++)
                mixer.Render(block);
        });
        output.WriteLine($"bytes per 60 frames of the sound model: {frames}; per 100 mixer blocks: {blocks}");
        Assert.Equal(0, frames);
        Assert.Equal(0, blocks);
    }

    /// <summary>
    /// Research 14 E2 §5.2 MixerCpuBudget: one 10 ms block with 128 voices and an emitter path filter on one core, rendered
    /// as in the game: the sound model publishes a frame every 1/60 s of the clock and the mixer renders the blocks in
    /// between (moving source: Doppler slopes, the path filter redesigned as the distance changes). The specification's
    /// target is 0.3 ms on the owner's PC; the assertion is loose (CI machines are slower and shared), the measured value
    /// (the best of three one-second runs) is printed.
    /// </summary>
    [Fact]
    public void MixerCpuBudget()
    {
        using var kit = new AudioTestKit();
        var (scene, emitter, mixer) = FullPool(kit);
        var block = new float[AudioFormat.BlockSamples];
        mixer.SetClock(0);
        double t = 0, nextFrame = 0;
        double Run(int blocks, Stopwatch? mixing)
        {
            for (int i = 0; i < blocks; i++)
            {
                double blockTime = mixer.BlockTime;
                while (nextFrame <= blockTime)
                {
                    Frame(scene, emitter, nextFrame);
                    t = nextFrame;
                    nextFrame += 1 / 60.0;
                }
                mixing?.Start();
                mixer.Render(block);
                mixing?.Stop();
            }
            return mixing is null ? 0 : mixing.Elapsed.TotalMilliseconds / blocks;
        }
        Run(200, null);
        var best = double.MaxValue;
        for (int run = 0; run < 3; run++)
            best = Math.Min(best, Run(100, new Stopwatch()));
        var swModel = Stopwatch.StartNew();
        for (int i = 0; i < 600; i++, t += 1 / 60.0)
            Frame(scene, emitter, t);
        double modelMs = swModel.Elapsed.TotalMilliseconds / 600;
        output.WriteLine($"mixer: {best:0.000} ms per 10 ms block with {scene.VoicesInUse} voices ({best / 10 * 100:0.0} % of a core); " +
                         $"sound model + scene: {modelMs:0.000} ms per frame");
        Assert.True(best < 3.0, $"{best:0.000} ms per block");
        Assert.True(modelMs < 2.0, $"{modelMs:0.000} ms per frame");
    }

    [Fact]
    public void OfflineRenderIsDeterministic()
    {
        float[] RenderOnce()
        {
            using var kit = new AudioTestKit();
            var (scene, emitter, mixer) = FullPool(kit, 40);
            return AudioTestKit.Render(scene, emitter, mixer, 3.0, 1 / 60.0,
                t => AudioTestKit.At(new Vec3d(70 * t, 0, 0), new Vec3d(70, 0, 0)),
                _ => AudioTestKit.Listener(new Vec3d(0, 150, 0)));
        }
        var a = RenderOnce();
        var b = RenderOnce();
        Assert.Equal(a.Length, b.Length);
        Assert.True(a.AsSpan().SequenceEqual(b), "two offline renders of the same trace differ");
        Assert.True(AudioTestKit.Rms(a) > 1e-3);
    }

    /// <summary>With more audible sounds than voices, the warnings (priority 10) keep theirs and the pool stays full.</summary>
    [Fact]
    public void VoiceLimitKeepsThePriorities()
    {
        using var kit = new AudioTestKit();
        var doc = new SoundDocument();
        string file = kit.Sine("tone", 300, 0.5);
        for (int i = 0; i < 160; i++)
        {
            var def = AudioTestKit.Loop($"s{i}", file);
            // The warnings come last: they must take their voices from the louder-listed engine sounds.
            def.Priority = i >= 150 ? 10 : 1;
            def.Space = i >= 150 ? SoundSpace.Cockpit : SoundSpace.Exterior;
            def.Crosses = true;
            doc.Sounds.Add(def);
        }
        var (scene, emitter, mixer, _) = kit.Scene(doc);
        var listener = AudioTestKit.Listener(new Vec3d(5, 0, 0)) with { InsideEmitter = 0, Space = SoundSpace.Cockpit };
        var block = new float[AudioFormat.BlockSamples];
        for (int f = 0; f < 30; f++)
        {
            emitter.Update(f / 60.0, 1 / 60.0, AudioTestKit.At(Vec3d.Zero));
            scene.Update(f / 60.0, listener, PropagationAir.Standard);
            mixer.Render(block);
            mixer.Render(block);
        }
        Assert.Equal(128, scene.VoicesInUse);
        Assert.Equal(32, scene.Virtualised);
        for (int i = 150; i < 160; i++)
            Assert.True(emitter.Sounds[i].Voice >= 0, $"warning {i} has no voice");
    }
}
