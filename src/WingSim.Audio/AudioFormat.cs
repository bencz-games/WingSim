namespace WingSim.Audio;

/// <summary>
/// The mixer's fixed output format. 48 kHz is the native rate of every current desktop audio device (no resampling in
/// the driver) and gives 24 kHz of bandwidth, above the 16 kHz third-octave band of the acceptance tests; a block of
/// 10 ms keeps the parameter updates (Doppler, gains) finer than the 60 Hz frame and the latency with three queued
/// blocks near 30 ms (research 14 E2 §2).
/// </summary>
public static class AudioFormat
{
    /// <summary>Output sample rate, Hz.</summary>
    public const int SampleRate = 48_000;

    /// <summary>Frames per mixer block (10 ms).</summary>
    public const int BlockFrames = 480;

    /// <summary>Output channels (stereo; 5.1 later).</summary>
    public const int Channels = 2;

    /// <summary>Samples per block (frames × channels).</summary>
    public const int BlockSamples = BlockFrames * Channels;

    /// <summary>Length of one block, s.</summary>
    public const double BlockSeconds = (double)BlockFrames / SampleRate;
}

/// <summary>
/// Decoded 16-bit PCM, interleaved. Every sound of a package is kept in this form: half the memory of floats, and the
/// FlightGear recordings are 16-bit anyway.
/// </summary>
/// <param name="SampleRate">Sample rate, Hz.</param>
/// <param name="Channels">Channel count.</param>
/// <param name="Samples">Interleaved samples (<see cref="Frames"/> × <see cref="Channels"/>).</param>
public sealed record PcmData(int SampleRate, int Channels, short[] Samples)
{
    /// <summary>Number of frames (samples per channel).</summary>
    public int Frames => Channels > 0 ? Samples.Length / Channels : 0;

    /// <summary>Duration, s.</summary>
    public double Duration => SampleRate > 0 ? (double)Frames / SampleRate : 0;
}
