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
    private readonly Action<string> _log;
    private volatile bool _running = true;
    private long _underruns, _blocks;
    private double _mixSum, _mixMax;
    private float _peak;
    private string? _failure;

    private AudioOutput(Mixer mixer, DynamicSoundEffectInstance voice, Action<string> log)
    {
        _mixer = mixer;
        _voice = voice;
        _log = log;
        _thread = new Thread(Run) { IsBackground = true, Name = "WingSim audio", Priority = ThreadPriority.AboveNormal };
    }

    /// <summary>Times the device ran dry after the start (the audio thread was late).</summary>
    public long Underruns => Interlocked.Read(ref _underruns);

    /// <summary>Blocks of 10 ms handed to the device since the start.</summary>
    public long BlocksSubmitted => Interlocked.Read(ref _blocks);

    /// <summary>CPU time of the last block's mix, ms (the budget is 10 ms per block; the target 0.3 ms).</summary>
    public double LastMixMilliseconds { get; private set; }

    /// <summary>
    /// The mix time per block since the last <see cref="ResetStatistics"/>: mean and maximum, ms, and the peak of the
    /// samples sent (full scale 1), so a check can tell a stream of silence from sound.
    /// </summary>
    /// <returns>Mean ms, maximum ms, peak.</returns>
    public (double MeanMs, double MaxMs, float Peak) Statistics()
    {
        lock (_statistics)
            return (_statisticBlocks > 0 ? _mixSum / _statisticBlocks : 0, _mixMax, _peak);
    }

    /// <summary>Starts the statistics again (and the underrun and block counters).</summary>
    public void ResetStatistics()
    {
        lock (_statistics)
        {
            _mixSum = _mixMax = 0;
            _peak = 0;
            _statisticBlocks = 0;
        }
        Interlocked.Exchange(ref _underruns, 0);
        Interlocked.Exchange(ref _blocks, 0);
    }

    /// <summary>Why the stream stopped (the device failed while playing), or null while it plays.</summary>
    public string? Failure => Volatile.Read(ref _failure);

    private readonly object _statistics = new();
    private long _statisticBlocks;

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
        catch (Exception ex) when (ex is NoAudioHardwareException or InvalidOperationException or DllNotFoundException
                                       or EntryPointNotFoundException or TypeInitializationException)
        {
            log($"AUDIO no output device ({ex.Message}): the simulator runs without sound.");
            return null;
        }
        log($"AUDIO output open: {AudioFormat.SampleRate} Hz stereo, {QueuedBlocks} blocks of 10 ms queued" +
            (System.Environment.GetEnvironmentVariable("SDL_AUDIODRIVER") is { Length: > 0 } driver ? $" (SDL_AUDIODRIVER={driver})" : ""));
        var output = new AudioOutput(mixer, voice, log);
        voice.Play();
        output._thread.Start();
        return output;
    }

    private void Run()
    {
        var clock = new System.Diagnostics.Stopwatch();
        try
        {
            while (_running)
            {
                int pending = _voice.PendingBufferCount;
                if (pending == 0 && Interlocked.Read(ref _blocks) >= QueuedBlocks)
                    Interlocked.Increment(ref _underruns);
                if (pending < QueuedBlocks)
                {
                    clock.Restart();
                    _mixer.Render(_block);
                    double ms = clock.Elapsed.TotalMilliseconds;
                    LastMixMilliseconds = ms;
                    float peak = ToPcm16(_block, _pcm);
                    _voice.SubmitBuffer(_pcm, 0, _pcm.Length);
                    Interlocked.Increment(ref _blocks);
                    lock (_statistics)
                    {
                        _mixSum += ms;
                        _mixMax = Math.Max(_mixMax, ms);
                        _peak = Math.Max(_peak, peak);
                        _statisticBlocks++;
                    }
                    continue;
                }
                Thread.Sleep(2);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException or ArgumentException
                                       or NoAudioHardwareException)
        {
            // The device went away while playing: the simulator goes on without sound, and says so.
            Volatile.Write(ref _failure, ex.Message);
            _log($"AUDIO output stopped ({ex.Message}): the simulator continues without sound.");
        }
    }

    /// <summary>Float samples (±1 = full scale) to little-endian 16-bit PCM, clamped, rounded to nearest.</summary>
    /// <param name="samples">The samples.</param>
    /// <param name="pcm">Output, two bytes per sample.</param>
    /// <returns>The peak magnitude of the samples (full scale 1).</returns>
    public static float ToPcm16(ReadOnlySpan<float> samples, Span<byte> pcm)
    {
        if (pcm.Length < samples.Length * 2)
            throw new ArgumentException("The PCM buffer is too short.", nameof(pcm));
        float peak = 0;
        for (int i = 0; i < samples.Length; i++)
        {
            peak = MathF.Max(peak, MathF.Abs(samples[i]));
            float v = samples[i] * 32767f;
            short s = v >= 32767f ? short.MaxValue : v <= -32768f ? short.MinValue : (short)MathF.Round(v);
            pcm[2 * i] = (byte)s;
            pcm[2 * i + 1] = (byte)(s >> 8);
        }
        return peak;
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
