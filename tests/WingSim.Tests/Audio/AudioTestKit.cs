using WingSim.Audio;
using WingSim.Audio.Codecs;
using WingSim.Audio.Document;
using WingSim.Audio.Mixing;
using WingSim.Audio.Model;
using WingSim.Core.Mathematics;
using WingSim.Sdk.Variables;
using WingSim.Systems.Document;

namespace WingSim.Tests.Audio;

/// <summary>
/// Building blocks of the audio tests: synthetic sounds written as WAV into a temporary package folder, a scene with
/// one emitter on a small bus, and an offline render that steps the scene at a fixed frame rate (the same path as the
/// game's offline capture).
/// </summary>
internal sealed class AudioTestKit : IDisposable
{
    public string Directory { get; } = Path.Combine(Path.GetTempPath(), "wingsim-audio-" + Guid.NewGuid().ToString("N"));

    public AudioTestKit() => System.IO.Directory.CreateDirectory(Directory);

    public void Dispose()
    {
        try
        {
            System.IO.Directory.Delete(Directory, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    /// <summary>Writes a sine of <paramref name="frequency"/> Hz (an integer number of periods, so it loops seamlessly).</summary>
    public string Sine(string name, double frequency, double seconds = 1.0, int rate = 48000, double amplitude = 0.5)
    {
        int frames = (int)Math.Round(seconds * rate);
        // Whole periods: adjust the length so the loop is seamless.
        int periods = Math.Max(1, (int)Math.Round(frames * frequency / rate));
        frames = (int)Math.Round(periods * rate / frequency);
        var data = new short[frames];
        for (int i = 0; i < frames; i++)
            data[i] = (short)Math.Round(amplitude * 32767 * Math.Sin(2 * Math.PI * frequency * i / rate));
        string file = name + ".wav";
        WavFile.Write16(Path.Combine(Directory, file), rate, 1, data);
        return file;
    }

    /// <summary>Writes a single-sample click after <paramref name="leadFrames"/> zero frames.</summary>
    public string Click(string name, int leadFrames = 0, int rate = 48000)
    {
        var data = new short[leadFrames + 4800];
        data[leadFrames] = 30000;
        string file = name + ".wav";
        WavFile.Write16(Path.Combine(Directory, file), rate, 1, data);
        return file;
    }

    public static SoundDefinition Loop(string name, string file, double[]? position = null) => new()
    {
        Name = name,
        File = file,
        Mode = SoundMode.Loop,
        Space = SoundSpace.Exterior,
        When = new FgCondition { Kind = "true" },
        Position = position ?? [0, 0, 0],
        ReferenceDistance = 1,
        MaxDistance = 100_000,
    };

    /// <summary>A scene with one emitter whose sounds read <paramref name="variables"/> (registered at 0).</summary>
    public (SoundScene Scene, SoundEmitter Emitter, Mixer Mixer, VariableBus Bus) Scene(SoundDocument document, params string[] variables)
    {
        var bus = new VariableBus();
        foreach (string v in variables)
            bus.Register(v, "", 0, "test");
        bus.Freeze();
        var set = new SoundSet { Directory = Directory };
        set.Merge(document);
        var bank = new SampleBank();
        var emitter = new SoundEmitter(set, bus, bank);
        for (int i = 0; i < bank.Count; i++)
            bank.LoadNow(i);
        var mixer = new Mixer();
        var scene = new SoundScene(mixer);
        scene.Add(emitter);
        return (scene, emitter, mixer, bus);
    }

    /// <summary>
    /// Renders <paramref name="seconds"/> of audio, updating the emitter and the scene every <paramref name="frame"/>
    /// seconds at the poses the callbacks give (time → pose / listener). Returns interleaved stereo.
    /// </summary>
    public static float[] Render(SoundScene scene, SoundEmitter emitter, Mixer mixer, double seconds, double frame,
        Func<double, EmitterPose> pose, Func<double, ListenerState> listener, PropagationAir? air = null, Action<double>? perFrame = null)
    {
        var a = air ?? PropagationAir.Standard;
        int totalBlocks = (int)Math.Ceiling(seconds / AudioFormat.BlockSeconds);
        var output = new float[totalBlocks * AudioFormat.BlockSamples];
        mixer.SetClock(0);
        double nextFrame = 0;
        for (int b = 0; b < totalBlocks; b++)
        {
            double blockTime = b * AudioFormat.BlockSeconds;
            while (nextFrame <= blockTime + 1e-12)
            {
                perFrame?.Invoke(nextFrame);
                emitter.Update(nextFrame, frame, pose(nextFrame));
                scene.Update(nextFrame, listener(nextFrame), a);
                nextFrame += frame;
            }
            mixer.Render(output.AsSpan(b * AudioFormat.BlockSamples, AudioFormat.BlockSamples));
        }
        return output;
    }

    /// <summary>A stationary pose at the ECEF origin (tests use a flat local space: ECEF axes as a Cartesian frame).</summary>
    public static EmitterPose At(Vec3d position, Vec3d velocity = default) => new()
    {
        DatumPosition = position,
        BodyToEcef = Quatd.Identity,
        Velocity = velocity,
    };

    public static ListenerState Listener(Vec3d position) => new()
    {
        Position = position,
        Orientation = Quatd.Identity,
        InsideEmitter = -1,
        Space = SoundSpace.Exterior,
    };

    public static float[] Channel(float[] stereo, int channel)
    {
        var mono = new float[stereo.Length / 2];
        for (int i = 0; i < mono.Length; i++)
            mono[i] = stereo[2 * i + channel];
        return mono;
    }

    public static double Rms(ReadOnlySpan<float> x)
    {
        double s = 0;
        foreach (float v in x)
            s += (double)v * v;
        return Math.Sqrt(s / Math.Max(1, x.Length));
    }
}
