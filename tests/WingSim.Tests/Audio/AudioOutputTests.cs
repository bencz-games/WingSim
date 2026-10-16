using WingSim.Engine.Audio;
using WingSim.Engine.Settings;

namespace WingSim.Tests.Audio;

/// <summary>
/// The device end of the audio path without a device: the float → 16-bit PCM conversion the audio thread does for every
/// block (rounding, clamping, little-endian), the user's sound settings (clamped volumes), and the Delany–Bazley ground
/// classes of the listener's surface.
/// </summary>
public sealed class AudioOutputTests
{
    [Fact]
    public void FloatBlocksBecomeLittleEndianPcm16()
    {
        float[] samples = [0f, 0.5f, -0.5f, 1f, -1f, 2f, -2f, 1e-6f];
        var pcm = new byte[samples.Length * 2];
        AudioOutput.ToPcm16(samples, pcm);
        short[] expected = [0, 16384, -16384, 32767, -32767, 32767, -32768, 0];
        for (int i = 0; i < samples.Length; i++)
            Assert.Equal(expected[i], (short)(pcm[2 * i] | (pcm[2 * i + 1] << 8)));
        Assert.Throws<ArgumentException>(() => AudioOutput.ToPcm16(samples, new byte[4]));
    }

    [Fact]
    public void SettingsAreClampedAndSurfacesHaveTheirResistivity()
    {
        var s = UserSettings.Parse("""{ "audio": { "master": 3, "engines": -1, "warnings": 0.4 } }""");
        Assert.Equal(1f, s.Audio.Master);
        Assert.Equal(0f, s.Audio.Engines);
        Assert.Equal(0.4f, s.Audio.Warnings);
        Assert.True(s.Audio.Enabled && s.Audio.Compressor && !s.Audio.PlayWhilePaused);
        Assert.Equal(200, AudioEngine.FlowResistivity(WingSim.Physics.Contact.SurfaceType.Grass));
        Assert.True(AudioEngine.FlowResistivity(WingSim.Physics.Contact.SurfaceType.Concrete) >= 20_000);
    }
}
