using Microsoft.Xna.Framework;
using WingSim.Engine.Graphics;
using Xunit;

namespace WingSim.Tests;

public sealed class TemporalStabilityTests
{
    private static Color[] Frame(int n, byte value, int blinkCount = 0, byte blinkValue = 0)
    {
        var f = new Color[n];
        for (int i = 0; i < n; i++)
            f[i] = new Color(value, value, value);
        for (int i = 0; i < blinkCount; i++)
            f[i] = new Color(blinkValue, blinkValue, blinkValue);
        return f;
    }

    [Fact]
    public void StaticFramesHaveNoFlicker()
    {
        var s = new TemporalStability();
        for (int k = 0; k < 5; k++)
            s.Add(Frame(1000, 120));
        Assert.Equal(4, s.Frames);
        Assert.Equal(0, s.Mean);
        Assert.Equal(0, s.Percentile(0.999));
    }

    [Fact]
    public void BlinkingSliverShowsInTheTail()
    {
        // 2 pixels in 1000 alternate between 120 and 220 (a sub-pixel roof edge losing its history): the mean barely
        // moves, the 99.9th percentile catches it.
        var s = new TemporalStability();
        for (int k = 0; k < 10; k++)
            s.Add(k % 2 == 0 ? Frame(1000, 120) : Frame(1000, 120, 2, 220));
        Assert.True(s.Mean < 0.25);
        Assert.Equal(100, s.Percentile(0.999));
        Assert.Equal(0, s.Percentile(0.99));
        Assert.Equal(0.002, s.FractionAbove(8), 6);
    }
}
