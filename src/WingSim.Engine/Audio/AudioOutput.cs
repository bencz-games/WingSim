using Microsoft.Xna.Framework.Audio;
using WingSim.Audio;
using WingSim.Audio.Mixing;

namespace WingSim.Engine.Audio;

/// <summary>
/// The only point of the audio path that touches MonoGame (research 14 E2 §2): one streaming
/// <see cref="DynamicSoundEffectInstance"/> (48 kHz stereo, FAudio in the runtime fork) fed by WingSim's own mixer from
/// a dedicated thread. The thread keeps <see cref="QueuedBlocks"/> blocks of 10 ms queued in the device (≈ 30 ms of
/// latency), renders each with <see cref="Mixer.Render"/> and converts it to 16-bit PCM in a reused buffer; it does not
/// depend on the frame rate (MonoGame's <c>BufferNeeded</c> event is raised from the game loop, so a 30 fps frame would
/// starve it). Allocation-free after start. Without an audio device the game runs silent and says so.
/// </summary>
public sealed class AudioOutput : IDisposable
{
    /// <summary>Blocks kept queued in the device.</summary>
    public const int QueuedBlocks = 3;

    private readonly Mixer _mixer;
    private readonly DynamicSoundEffectInstance _voice;
    private readonly Thread _thread;
    private readonly float[] _block = new float[AudioFormat.BlockSamples];
    private readonly byte[] _pcm = new byte[AudioFormat.BlockSamples * 2];
    private volatile bool _running = true;
    private long _underruns;

    private AudioOutput(Mixer mixer, DynamicSoundEffectInstance voice)
    {
        _mixer = mixer;
        _voice = voice;
        _thread = new Thread(Run) { IsBackground = true, Name = "WingSim audio", Priority = ThreadPriority.AboveNormal };
    }

    /// <summary>Times the device ran dry (the audio thread was late).</summary>
    public long Underruns => Interlocked.Read(ref _underruns);

    /// <summary>CPU time of the last block's mix, ms (the budget is 10 ms per block; the target 0.3 ms).</summary>
    public double LastMixMilliseconds { get; private set; }

    /// <summary>Opens the device and starts the audio thread; null (with the reason logged) when there is no device.</summary>
    /// <param name="mixer">The mixer to play.</param>
    /// <param name="log">Where a missing device is reported.</param>
    /// <returns>The output, or null.</returns>
    public static AudioOutput? TryStart(Mixer mixer, Action<string> log)
    {
        ArgumentNullException.ThrowIfNull(mixer);
        ArgumentNullException.ThrowIfNull(log);
        DynamicSoundEffectInstance voice;
        try
        {
            voice = new DynamicSoundEffectInstance(AudioFormat.SampleRate, AudioChannels.Stereo);
        }
        catch (Exception ex) when (ex is NoAudioHardwareException or InvalidOperationException or DllNotFoundException)
        {
            log($"AUDIO no output device ({ex.Message}): the simulator runs without sound.");
            return null;
        }
        var output = new AudioOutput(mixer, voice);
        voice.Play();
        output._thread.Start();
        return output;
    }

    private void Run()
    {
        var clock = new System.Diagnostics.Stopwatch();
        while (_running)
        {
            int pending = _voice.PendingBufferCount;
            if (pending == 0)
                Interlocked.Increment(ref _underruns);
            if (pending < QueuedBlocks)
            {
                clock.Restart();
                _mixer.Render(_block);
                LastMixMilliseconds = clock.Elapsed.TotalMilliseconds;
                ToPcm16(_block, _pcm);
                _voice.SubmitBuffer(_pcm, 0, _pcm.Length);
                continue;
            }
            Thread.Sleep(2);
        }
    }

    /// <summary>Float samples (±1 = full scale) to little-endian 16-bit PCM, clamped, rounded to nearest.</summary>
    /// <param name="samples">The samples.</param>
    /// <param name="pcm">Output, two bytes per sample.</param>
    public static void ToPcm16(ReadOnlySpan<float> samples, Span<byte> pcm)
    {
        if (pcm.Length < samples.Length * 2)
            throw new ArgumentException("The PCM buffer is too short.", nameof(pcm));
        for (int i = 0; i < samples.Length; i++)
        {
            float v = samples[i] * 32767f;
            short s = v >= 32767f ? short.MaxValue : v <= -32768f ? short.MinValue : (short)MathF.Round(v);
            pcm[2 * i] = (byte)s;
            pcm[2 * i + 1] = (byte)(s >> 8);
        }
    }

    /// <summary>Stops the thread and closes the device.</summary>
    public void Dispose()
    {
        _running = false;
        _thread.Join(500);
        _voice.Stop();
        _voice.Dispose();
    }
}
