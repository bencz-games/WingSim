using WingSim.Audio;
using WingSim.Audio.Codecs;
using Xunit.Abstractions;

namespace WingSim.Tests.Audio;

/// <summary>
/// The package sound codecs: the FLAC decoder against the reference encoder (libFLAC 1.5.0 <c>flac -8</c>: LPC
/// subframes, Rice2, stereo decorrelation; fixtures in <c>Data/Audio</c> synthesised by the test kit), and the importer's
/// FLAC encoder round-tripping bit-exactly and deterministically.
/// </summary>
public sealed class CodecTests(ITestOutputHelper output)
{
    private static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "Data", "Audio", name);

    [Theory]
    [InlineData("lpc_mono")]
    [InlineData("lpc_stereo")]
    public void FlacDecoderMatchesTheReferenceEncoder(string name)
    {
        var wav = WavFile.Read(Fixture(name + ".wav"));
        var flac = FlacDecoder.Read(Fixture(name + ".flac"));
        Assert.Equal(wav.SampleRate, flac.SampleRate);
        Assert.Equal(wav.Channels, flac.Channels);
        Assert.Equal(wav.Samples.Length, flac.Samples.Length);
        Assert.True(wav.Samples.AsSpan().SequenceEqual(flac.Samples), "decoded samples differ from the WAV");
    }

    [Fact]
    public void FlacEncoderRoundTripsBitExactly()
    {
        var rng = new Random(11);
        foreach (var (rate, channels, seconds) in new[] { (22050, 1, 1.3), (48000, 2, 0.7), (11025, 1, 0.01) })
        {
            int frames = (int)(rate * seconds);
            var samples = new short[frames * channels];
            for (int i = 0; i < frames; i++)
            {
                double t = (double)i / rate;
                for (int c = 0; c < channels; c++)
                {
                    double v = 20000 * Math.Sin(2 * Math.PI * (300 + 200 * c) * t) + rng.NextDouble() * 2000 - 1000;
                    if (t > 0.3 && t < 0.5)
                        v = 0;
                    if (i % 997 == 0)
                        v = c == 0 ? short.MaxValue : short.MinValue; // full-scale extremes
                    samples[i * channels + c] = (short)Math.Clamp(v, short.MinValue, short.MaxValue);
                }
            }
            var pcm = new PcmData(rate, channels, samples);
            byte[] encoded = FlacEncoder.Encode(pcm);
            var decoded = FlacDecoder.Decode(encoded);
            Assert.Equal(rate, decoded.SampleRate);
            Assert.Equal(channels, decoded.Channels);
            Assert.True(samples.AsSpan().SequenceEqual(decoded.Samples), $"{rate} Hz × {channels}: round trip differs");
            Assert.True(encoded.AsSpan().SequenceEqual(FlacEncoder.Encode(pcm)), "the encoder is not deterministic");
            output.WriteLine($"{rate} Hz × {channels}, {seconds} s: {samples.Length * 2} bytes PCM → {encoded.Length} bytes FLAC");
        }
    }

    [Fact]
    public void FlacEncoderCompressesRealRecordingsLikeTheReference()
    {
        var wav = WavFile.Read(Fixture("lpc_stereo.wav"));
        int ours = FlacEncoder.Encode(wav).Length;
        long reference = new FileInfo(Fixture("lpc_stereo.flac")).Length;
        output.WriteLine($"ours {ours} bytes, flac -8 {reference} bytes ({(double)ours / reference:P1})");
        // Fixed predictors only, channels independent: within 25 % of flac -8 on this noisy, correlated pair.
        Assert.True(ours < reference * 1.25, $"{ours} vs {reference}");
    }

    [Fact]
    public void WavRoundTrips()
    {
        string path = Path.Combine(Path.GetTempPath(), $"wingsim-wav-{Guid.NewGuid():N}.wav");
        try
        {
            var samples = new short[] { 0, 1, -1, short.MaxValue, short.MinValue, 1234, -4321, 7 };
            WavFile.Write16(path, 44100, 2, samples);
            var back = WavFile.Read(path);
            Assert.Equal(44100, back.SampleRate);
            Assert.Equal(2, back.Channels);
            Assert.Equal(samples, back.Samples);
            using (var w = WavFile.CreateFloat(path, 48000, 1))
                w.Write([0.5f, -0.25f, 1.5f]);
            var f = WavFile.Read(path);
            Assert.Equal([16384, -8192, 32767], f.Samples.Select(s => (int)s).ToArray());
        }
        finally
        {
            File.Delete(path);
        }
    }
}
