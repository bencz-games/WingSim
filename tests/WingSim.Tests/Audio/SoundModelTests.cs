using WingSim.Audio;
using WingSim.Audio.Document;
using WingSim.Audio.Model;
using WingSim.Core.Mathematics;
using WingSim.Sdk.Audio;
using WingSim.Sdk.Scripting;
using WingSim.Sdk.Variables;
using WingSim.Systems.Document;
using Xunit.Abstractions;

namespace WingSim.Tests.Audio;

/// <summary>
/// WingSim's additions to FlightGear's sound semantics (research 14 E2 §4.1): events at a rate (evenly or Poisson),
/// a stop variable, level laws in decibels, calibrated levels, and the script hook <see cref="ISoundControl"/> that
/// plays a sound through the bus.
/// </summary>
public sealed class SoundModelTests(ITestOutputHelper output)
{
    private static SoundDefinition Once(string name, string file) => new()
    {
        Name = name,
        File = file,
        Mode = SoundMode.Once,
        Space = SoundSpace.Exterior,
        Position = [0, 0, 0],
        ReferenceDistance = 1,
        MaxDistance = 1e5,
    };

    [Fact]
    public void RepeatFiresAtItsRate()
    {
        using var kit = new AudioTestKit();
        string click = kit.Click("tick");
        var even = Once("joints", click);
        even.Mode = SoundMode.Repeat;
        even.When = new FgCondition { Kind = "true" };
        even.Rate.Add(new SoundTerm { Input = Expr.Variable("speed"), Factor = 1 / 6.0 });
        var drops = Once("drops", click);
        drops.Mode = SoundMode.Repeat;
        drops.Poisson = true;
        drops.Seed = 7;
        drops.When = new FgCondition { Kind = "true" };
        drops.Rate.Add(new SoundTerm { Factor = 50 });
        var doc = new SoundDocument { Sounds = { even, drops } };
        var (_, emitter, _, bus) = kit.Scene(doc, "speed");
        bus["speed"] = 60; // 60 m/s over 6 m slabs: 10 joints per second
        var pose = AudioTestKit.At(Vec3d.Zero);
        double t = 0;
        for (int f = 0; f < 600; f++, t += 1 / 60.0)
            emitter.Update(t, 1 / 60.0, pose);
        output.WriteLine($"joints in 10 s: {emitter.Sounds[0].Starts}; Poisson drops at 50/s: {emitter.Sounds[1].Events} events, {emitter.Sounds[1].Starts} frames with one");
        Assert.InRange(emitter.Sounds[0].Starts, 99, 101);
        Assert.Equal(emitter.Sounds[0].Starts, emitter.Sounds[0].Events);
        Assert.InRange(emitter.Sounds[1].Events, 500 - 3 * 22, 500 + 3 * 22); // mean 500, σ = √500
        Assert.True(emitter.Sounds[1].Starts <= emitter.Sounds[1].Events);
    }

    /// <summary>
    /// A one-shot whose trigger already holds at the first update after a reset (a placement on the ground: the gear
    /// already down) is armed, not played: the touchdown sounds at the next real contact, not at the placement.
    /// </summary>
    [Fact]
    public void OneShotTriggeredAtPlacementIsArmedNotPlayed()
    {
        using var kit = new AudioTestKit();
        var touchdown = Once("touchdown", kit.Click("thump"));
        touchdown.Property = "wow";
        var (_, emitter, _, bus) = kit.Scene(new SoundDocument { Sounds = { touchdown } }, "wow");
        var pose = AudioTestKit.At(Vec3d.Zero);
        bus["wow"] = 1; // placed on its wheels
        emitter.Update(0, 1 / 60.0, pose);
        emitter.Update(1 / 60.0, 1 / 60.0, pose);
        Assert.Equal(0, emitter.Sounds[0].Starts);
        bus["wow"] = 0; // lift-off
        emitter.Update(2 / 60.0, 1 / 60.0, pose);
        bus["wow"] = 1; // touchdown
        emitter.Update(3 / 60.0, 1 / 60.0, pose);
        Assert.Equal(1, emitter.Sounds[0].Starts);
        emitter.Reset(); // a new placement, on the ground again
        emitter.Update(0, 1 / 60.0, pose);
        Assert.Equal(1, emitter.Sounds[0].Starts);
    }

    [Fact]
    public void StopVariableStopsAndDecibelTermsScale()
    {
        using var kit = new AudioTestKit();
        string tone = kit.Sine("tone", 400, 1.0);
        var loop = AudioTestKit.Loop("hum", tone);
        loop.StopProperty = "stop";
        loop.Volume.Add(new SoundTerm { Input = Expr.Variable("law"), Type = "db" });
        var (scene, emitter, mixer, bus) = kit.Scene(new SoundDocument { Sounds = { loop } }, "stop", "law");
        bus["law"] = -6;
        var pose = AudioTestKit.At(Vec3d.Zero);
        emitter.Update(0, 1 / 60.0, pose);
        emitter.Update(1 / 60.0, 1 / 60.0, pose);
        Assert.Equal(Math.Pow(10, -6.0 / 20), emitter.Sounds[0].Volume, 5);
        Assert.True(emitter.Sounds[0].Active);
        bus["stop"] = 1;
        emitter.Update(2 / 60.0, 1 / 60.0, pose);
        Assert.False(emitter.Sounds[0].Active);
        _ = scene;
        _ = mixer;
    }

    [Fact]
    public void CalibratedLevelPlaysAtItsSoundPressure()
    {
        using var kit = new AudioTestKit();
        string tone = kit.Sine("tone", 1000, 1.0, amplitude: 0.1);
        var loop = AudioTestKit.Loop("cal", tone);
        loop.Position = null; // at the listener
        loop.LevelDb = 94;    // 1 Pa
        var (scene, emitter, mixer, _) = kit.Scene(new SoundDocument { Sounds = { loop } });
        scene.Dynamics = WingSim.Audio.Mixing.MasterDynamics.Measurement;
        var stereo = AudioTestKit.Render(scene, emitter, mixer, 2.0, 1 / 60.0, _ => AudioTestKit.At(Vec3d.Zero), _ => AudioTestKit.Listener(Vec3d.Zero));
        var tail = stereo.AsSpan(stereo.Length / 2);
        double l = AudioTestKit.Rms(AudioTestKit.Channel(tail.ToArray(), 0)), r = AudioTestKit.Rms(AudioTestKit.Channel(tail.ToArray(), 1));
        double spl = 10 * Math.Log10(l * l + r * r) + SoundSet.DefaultFullScaleSplDb + 3.0103;
        output.WriteLine($"calibrated 94 dB: rendered {spl:0.00} dB SPL");
        Assert.Equal(94, spl, 0.1);
    }

    private sealed class Context(VariableBus bus) : IAircraftContext
    {
        public string PackageId => "test";
        public VariableBus Variables => bus;
        public VarRef DefineVar(string name, string unit = "", double initial = 0, string description = "") => new(bus, bus.Register(name, unit, initial, "script", description));
        public VarRef GetVar(string name) => new(bus, bus.Resolve(name));
        public void Log(string message) { }
    }

    [Fact]
    public void ScriptsPlaySoundsThroughTheBus()
    {
        using var kit = new AudioTestKit();
        string tone = kit.Sine("tone", 700, 0.2);
        var bus = new VariableBus();
        IAircraftContext context = new Context(bus);
        var control = context.DefineSound("fwc.chime");
        bus.Freeze();
        Assert.Equal("sound.fwc.chime.play", control.PlayVariable);
        var chime = Once("chime", tone);
        chime.Property = control.PlayVariable;
        chime.OnChange = true;
        chime.StopProperty = control.StopVariable;
        chime.Volume.Add(new SoundTerm { Input = Expr.Variable("sound.fwc.chime.param1") });
        var set = new SoundSet { Directory = kit.Directory };
        set.Merge(new SoundDocument { Sounds = { chime } });
        using var bank = new WingSim.Audio.Mixing.SampleBank();
        var emitter = new SoundEmitter(set, bus, bank);
        Assert.Empty(emitter.Diagnostics);
        var pose = AudioTestKit.At(Vec3d.Zero);
        emitter.Update(0, 1 / 60.0, pose);
        Assert.Equal(0, emitter.Sounds[0].Starts);
        control.SetParam(1, 0.5);
        control.Play();
        emitter.Update(1 / 60.0, 1 / 60.0, pose);
        Assert.Equal(1, emitter.Sounds[0].Starts);
        Assert.Equal(0.5, emitter.Sounds[0].Volume, 6);
        control.Play();
        emitter.Update(2 / 60.0, 1 / 60.0, pose);
        Assert.Equal(2, emitter.Sounds[0].Starts);
        control.Stop();
        emitter.Update(3 / 60.0, 1 / 60.0, pose);
        Assert.False(emitter.Sounds[0].Active);
        Assert.Throws<ArgumentOutOfRangeException>(() => control.SetParam(5, 1));
    }
}
