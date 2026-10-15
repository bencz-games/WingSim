using Microsoft.Xna.Framework;
using WingSim.Engine.Graphics;
using Xunit;

namespace WingSim.Tests;

/// <summary>
/// The pixel analysis behind <c>--check-ghosts</c>. The GPU run needs a display; the regression capture is an aircraft
/// rolling against a clear sky: <c>--aircraft b737-max8 --position -23.0,-45.0,10000,90 --clouds none --set
/// controls.roll=1 --camera orbit --orbit 200,-12,70 --sim-seconds 2 --dump-frames dir --frames 80
/// --check-ghosts 50</c> (<c>tools/parity/capture.sh</c> "ghosts"). Measured over 54 frames with the E-3A package
/// (archived since in the git tag aircraft-archive-2026-10-15): cdf82a6's TAA (dotted trails behind the wing and fin)
/// mean 209, max 360 ghost pixels per frame, exit code 5; fixed in 1a817a9, mean 1.5, max 7. With the 737 MAX 8
/// (2026-10-15, research 12 §9.3): mean 0.0, max 0.
/// </summary>
public sealed class GhostTrailCheckTests
{
    private const int W = 160, H = 100;

    // A sky gradient (blue, brighter towards the bottom) with an "aircraft" block at depth 50 m.
    private static (Color[] Pixels, float[] Depth) Scene()
    {
        var pixels = new Color[W * H];
        var depth = new float[W * H];
        for (int y = 0; y < H; y++)
        {
            for (int x = 0; x < W; x++)
            {
                int i = y * W + x;
                bool aircraft = x >= 20 && x < 60 && y >= 40 && y < 60;
                pixels[i] = aircraft ? new Color(200, 200, 205) : new Color(60 + y / 4, 100 + y / 3, 180 + y / 5);
                depth[i] = aircraft ? 50f : 1e9f;
            }
        }
        return (pixels, depth);
    }

    [Fact]
    public void SmoothSkyAndSilhouettesAreNotGhosts()
    {
        var (pixels, depth) = Scene();
        var check = new GhostTrailCheck();
        Assert.Equal(0, check.Add(pixels, depth, W, H));
    }

    [Fact]
    public void ATrailOverACloudBaseCountsOnlyWithABackgroundDepth()
    {
        // The same scene with the background a cloud base 3 km away (the depth the clouds merge into the frame): the
        // default check judges only the sky and misses the trail; --ghost-background 500 judges the cloud base too.
        var (pixels, depth) = Scene();
        for (int i = 0; i < depth.Length; i++)
            depth[i] = depth[i] > 1e8f ? 3000f : depth[i];
        for (int x = 80; x < 120; x += 3)
            pixels[50 * W + x] = new Color(190, 190, 195);
        Assert.Equal(0, new GhostTrailCheck().Add(pixels, depth, W, H));
        Assert.Equal(14, new GhostTrailCheck(500f).Add(pixels, depth, W, H));
    }

    [Fact]
    public void DottedTrailOverTheSkyIsCounted()
    {
        var (pixels, depth) = Scene();
        // A dotted trail of aircraft-coloured samples 20–60 px behind the block, every third pixel.
        int expected = 0;
        for (int x = 80; x < 120; x += 3)
        {
            pixels[50 * W + x] = new Color(190, 190, 195);
            expected++;
        }
        var check = new GhostTrailCheck();
        Assert.Equal(expected, check.Add(pixels, depth, W, H));
        Assert.Equal(expected, check.Max);
    }

    [Fact]
    public void DeviationsNextToASurfaceAreNotJudged()
    {
        var (pixels, depth) = Scene();
        // Anti-aliasing fringe within the margin of the silhouette.
        for (int y = 40; y < 60; y++)
            pixels[y * W + 60 + GhostTrailCheck.Margin - 1] = new Color(150, 150, 160);
        var check = new GhostTrailCheck();
        Assert.Equal(0, check.Add(pixels, depth, W, H));
    }
}
