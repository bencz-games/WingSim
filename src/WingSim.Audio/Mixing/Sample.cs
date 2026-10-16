namespace WingSim.Audio.Mixing;

/// <summary>
/// One decoded sound, laid out for the mixer's 4-point interpolation: 16-bit frames with one guard frame before the
/// first (the last frame) and three after the last (the first three), so reading any position of a looped sample, or
/// the tail of a one-shot, never branches on the ends. Mono or stereo.
/// </summary>
public sealed class Sample
{
    /// <summary>Guard frames before the audio.</summary>
    internal const int Lead = 1;

    /// <summary>Guard frames after the audio.</summary>
    internal const int Tail = 3;

    /// <summary>Wraps decoded PCM.</summary>
    /// <param name="name">Name for logs (file name).</param>
    /// <param name="pcm">The audio (1 or 2 channels, at least one frame).</param>
    /// <param name="pitchCorrection">Factor on the playback rate that makes its nominal pitch exact (generated tones, <see cref="Dsp.SignalGenerator.Result.PitchCorrection"/>).</param>
    public Sample(string name, PcmData pcm, double pitchCorrection = 1)
    {
        ArgumentNullException.ThrowIfNull(pcm);
        PitchCorrection = pitchCorrection;
        if (pcm.Channels is not (1 or 2))
            throw new ArgumentException($"{name}: only mono and stereo sounds are supported ({pcm.Channels} channels).", nameof(pcm));
        if (pcm.Frames == 0)
            throw new ArgumentException($"{name}: empty sound.", nameof(pcm));
        Name = name;
        Channels = pcm.Channels;
        SampleRate = pcm.SampleRate;
        Frames = pcm.Frames;
        int c = Channels;
        Data = new short[(Frames + Lead + Tail) * c];
        pcm.Samples.AsSpan(0, Frames * c).CopyTo(Data.AsSpan(Lead * c));
        for (int ch = 0; ch < c; ch++)
        {
            Data[ch] = pcm.Samples[(Frames - 1) * c + ch];
            for (int i = 0; i < Tail; i++)
                Data[(Lead + Frames + i) * c + ch] = pcm.Samples[(i % Frames) * c + ch];
        }
        double sum = 0;
        foreach (short s in pcm.Samples)
            sum += (double)s * s;
        Rms = Math.Sqrt(sum / pcm.Samples.Length) / 32768.0;
    }

    /// <summary>Name for logs.</summary>
    public string Name { get; }

    /// <summary>Factor on the playback rate that makes the nominal pitch exact (1 for recordings).</summary>
    public double PitchCorrection { get; }

    /// <summary>1 or 2.</summary>
    public int Channels { get; }

    /// <summary>Sample rate, Hz.</summary>
    public int SampleRate { get; }

    /// <summary>Frames of audio (without the guards).</summary>
    public int Frames { get; }

    /// <summary>Duration, s.</summary>
    public double Duration => (double)Frames / SampleRate;

    /// <summary>RMS level over the whole sound, full scale = 1 (calibrated sounds scale to their level by it).</summary>
    public double Rms { get; }

    /// <summary>Interleaved frames with the guards (see the class remarks).</summary>
    internal short[] Data { get; }

    /// <summary>Bytes held.</summary>
    public long Bytes => Data.Length * 2L;
}
