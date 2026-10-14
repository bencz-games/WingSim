using WingSim.Engine.Graphics;

namespace WingSim.Tests;

public class FrameGlitchCheckTests
{
    private const int W = 64, H = 36;

    /// <summary>A grey frame, optionally with the top-left block region set to <paramref name="patch"/>.</summary>
    private static byte[] Frame(byte grey, byte? patch = null, int patchWidth = W / FrameGlitchCheck.GridX)
    {
        var rgba = new byte[W * H * 4];
        for (int y = 0; y < H; y++)
        {
            for (int x = 0; x < W; x++)
            {
                int i = (y * W + x) * 4;
                byte v = patch is { } p && x < patchWidth && y < H / FrameGlitchCheck.GridY ? p : grey;
                rgba[i] = rgba[i + 1] = rgba[i + 2] = v;
                rgba[i + 3] = 255;
            }
        }
        return rgba;
    }

    [Fact]
    public void SteadyFramesPass()
    {
        var check = new FrameGlitchCheck();
        for (int f = 0; f < 10; f++)
            check.Add(Frame(120), W, H, (ulong)f, true);
        Assert.True(check.Passed);
        Assert.Equal(0, check.MissingFrames());
    }

    [Fact]
    public void BlackAndUndrawnFramesFail()
    {
        var check = new FrameGlitchCheck();
        for (int f = 0; f < 6; f++)
            check.Add(Frame(f == 2 ? (byte)0 : (byte)120), W, H, (ulong)f, f != 4);
        Assert.False(check.Passed);
        Assert.Equal([2], check.BlackFrames());
        Assert.Equal([4], check.UndrawnFrames());
        // The black frame is not also reported as an excursion of its neighbours.
        Assert.Empty(check.ExcursionFrames());
    }

    [Fact]
    public void RegionThatJumpsAndComesBackIsAnExcursion()
    {
        // The owner's pavement: one block 37 levels darker for one frame, then back.
        var check = new FrameGlitchCheck();
        for (int f = 0; f < 8; f++)
            check.Add(Frame(120, f == 3 ? (byte)83 : null), W, H, (ulong)f, true);
        Assert.False(check.Passed);
        Assert.Equal([3], check.ExcursionFrames());
        var e = Assert.Single(check.Excursions());
        Assert.Equal(1, e.Length);
        Assert.Equal(0, e.Block);
        Assert.Equal(-37, e.Jump, 1);
    }

    [Fact]
    public void LastingChangeIsNotAnExcursion()
    {
        // A step that stays (a light switched on, a cut) or a slow drift is a change of the scene, not a glitch.
        var check = new FrameGlitchCheck();
        for (int f = 0; f < 12; f++)
            check.Add(Frame(120, f >= 4 ? (byte)180 : (byte)(120 + f)), W, H, (ulong)f, true);
        Assert.True(check.Passed);
    }

    [Fact]
    public void ExcursionsLongerThanTheLimitAreNotCounted()
    {
        var check = new FrameGlitchCheck();
        for (int f = 0; f < 14; f++)
            check.Add(Frame(120, f is >= 3 and < 3 + FrameGlitchCheck.MaxExcursionFrames + 2 ? (byte)60 : null), W, H, (ulong)f, true);
        Assert.Empty(check.Excursions());
    }

    [Fact]
    public void MissingFrameNumbersAreCounted()
    {
        var check = new FrameGlitchCheck();
        check.Add(Frame(100), W, H, 10, true);
        check.Add(Frame(100), W, H, 11, true);
        check.Add(Frame(100), W, H, 14, true);
        Assert.Equal(2, check.MissingFrames());
    }
}
