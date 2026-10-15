using Microsoft.Xna.Framework;
using WingSim.Engine.Graphics;
using Xunit;

namespace WingSim.Tests;

/// <summary>
/// The pixel analysis behind <c>--check-haze</c> (the GPU run itself needs a display: run
/// <c>WingSim --check-haze --aircraft b737-max8</c>; it exits with code 3 on a veil, measured 15 % with the
/// MojoShader 2/R bug restored against 0.5 % fixed, on the P-3C package, archived since in the git tag
/// aircraft-archive-2026-10-15; 0.2 % with the 737 MAX 8, 2026-10-15).
/// </summary>
public sealed class HazeVeilCheckTests
{
    private const int W = 64, H = 200;

    private static (Color[] Pixels, float[] Depth) Image(byte above, byte below, float horizon)
    {
        var pixels = new Color[W * H];
        var depth = new float[W * H];
        for (int y = 0; y < H; y++)
        {
            for (int x = 0; x < W; x++)
            {
                byte v = y < horizon ? above : below;
                pixels[y * W + x] = new Color(v, v, v);
                depth[y * W + x] = x < W / 2 ? 50f : 1e9f; // left half an aircraft, right half sky
            }
        }
        return (pixels, depth);
    }

    [Fact]
    public void UniformNearSurfacesPass()
    {
        var (p, d) = Image(140, 141, 100);
        var r = HazeVeilCheck.Analyze(p, d, W, H, 100);
        Assert.True(r.Passed, r.Message);
    }

    [Fact]
    public void VeilBelowEyeLevelFails()
    {
        var (p, d) = Image(140, 165, 100); // +18 %
        var r = HazeVeilCheck.Analyze(p, d, W, H, 100);
        Assert.False(r.Passed);
        Assert.True(r.Below > r.Above);
    }

    [Fact]
    public void FarPixelsAreIgnored()
    {
        var (p, d) = Image(140, 140, 100);
        for (int y = 101; y < H; y++)
            for (int x = W / 2; x < W; x++)
                p[y * W + x] = Color.White; // bright distant haze below the horizon is legitimate
        Assert.True(HazeVeilCheck.Analyze(p, d, W, H, 100).Passed);
    }

    [Fact]
    public void SceneNotStraddlingEyeLevelIsReported()
    {
        var (p, d) = Image(140, 140, 100);
        var r = HazeVeilCheck.Analyze(p, d, W, H, 5); // eye level at the top: nothing above it
        Assert.False(r.Passed);
        Assert.Contains("straddle", r.Message, StringComparison.Ordinal);
    }
}
