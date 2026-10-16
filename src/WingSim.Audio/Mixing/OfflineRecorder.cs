using WingSim.Audio.Codecs;

namespace WingSim.Audio.Mixing;

/// <summary>
/// Renders a mixer on the simulation clock instead of a device (research 14 E2 §2, the offline mode): after each frame's
/// <see cref="Model.SoundScene.Update"/> at simulation time t, <see cref="RenderUntil"/> renders every block that starts
/// at or before t, so each block plays the parameters of the last frame before it, exactly as the audio thread would
/// with no scheduling jitter. The blocks go to a 32-bit float WAV (no rounding or clipping before analysis) and, when
/// asked, into memory. The same trace always gives the same samples (<c>OfflineRenderIsDeterministic</c>).
/// </summary>
public sealed class OfflineRecorder : IDisposable
{
    private readonly Mixer _mixer;
    private readonly WavFile.FloatWriter? _writer;
    private readonly List<float>? _memory;
    private readonly float[] _block = new float[AudioFormat.BlockSamples];

    /// <summary>Starts recording <paramref name="mixer"/> from simulation time <paramref name="startTime"/>.</summary>
    /// <param name="mixer">The mixer (put on the sample clock here).</param>
    /// <param name="startTime">Simulation time of the first sample, s.</param>
    /// <param name="wavPath">Float WAV to write, or null.</param>
    /// <param name="keepInMemory">Also keep the samples (<see cref="Samples"/>).</param>
    public OfflineRecorder(Mixer mixer, double startTime, string? wavPath, bool keepInMemory = false)
    {
        ArgumentNullException.ThrowIfNull(mixer);
        _mixer = mixer;
        _mixer.SetClock(startTime);
        if (wavPath is not null)
            _writer = WavFile.CreateFloat(wavPath, AudioFormat.SampleRate, AudioFormat.Channels);
        if (keepInMemory)
            _memory = [];
        StartTime = startTime;
    }

    /// <summary>Simulation time of the first sample, s.</summary>
    public double StartTime { get; }

    /// <summary>Blocks rendered.</summary>
    public int Blocks { get; private set; }

    /// <summary>The recorded interleaved stereo (with <c>keepInMemory</c>), else empty.</summary>
    public IReadOnlyList<float> Samples => _memory ?? (IReadOnlyList<float>)[];

    /// <summary>The recorded samples as an array (with <c>keepInMemory</c>).</summary>
    /// <returns>Interleaved stereo.</returns>
    public float[] ToArray() => _memory is null ? [] : [.. _memory];

    /// <summary>Renders every block that starts at or before <paramref name="time"/>.</summary>
    /// <param name="time">Simulation time of the parameters just published, s.</param>
    public void RenderUntil(double time)
    {
        while (_mixer.BlockTime <= time + 1e-9)
        {
            _mixer.Render(_block);
            _writer?.Write(_block);
            _memory?.AddRange(_block);
            Monitor?.Invoke(_block);
            Blocks++;
        }
    }

    /// <summary>Receives each rendered block.</summary>
    /// <param name="block">Interleaved stereo, <see cref="AudioFormat.BlockSamples"/> samples.</param>
    public delegate void BlockHandler(ReadOnlySpan<float> block);

    /// <summary>Called with every block as it is rendered (level meters of a capture), or null.</summary>
    public BlockHandler? Monitor { get; set; }

    /// <summary>Closes the WAV file.</summary>
    public void Dispose() => _writer?.Dispose();
}
