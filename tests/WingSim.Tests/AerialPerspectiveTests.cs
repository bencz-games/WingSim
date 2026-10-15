using WingSim.Core.Mathematics;
using WingSim.Environment.Celestial;

namespace WingSim.Tests;

/// <summary>
/// Aerial perspective as the sky model's own march along a finite path (AtmosphericScattering.AerialPerspectiveSplit,
/// the sky texture's aerial slices, R-FIX item 9). The shaders hazed a hill with the sky table's value along its direction,
/// clamped at 0.02 rad below the horizontal, where the table switches from rays to space to rays that end on the sea-level
/// ground: the sea horizon was drawn across the hills that rise above it (a step of 106 → 84 levels on a hill at Rio). A
/// finite path crosses the same air on both sides of the dip.
/// </summary>
public sealed class AerialPerspectiveTests
{
    private static readonly AtmosphericScattering Air = new();

    private static Vec3d View(double zenith) => new(Math.Sin(zenith), 0, Math.Cos(zenith));

    [Fact]
    public void FinitePathsAreContinuousAcrossTheHorizonDip()
    {
        const double altitude = 900;
        var sun = new Vec3d(Math.Cos(5 * Math.PI / 180) * Math.Cos(1.2), Math.Cos(5 * Math.PI / 180) * Math.Sin(1.2), Math.Sin(5 * Math.PI / 180));
        double dip = AtmosphericScattering.HorizonZenithAngle(altitude);
        double[] distances = [5_000, 20_000];
        Span<Rgb> aboveR = stackalloc Rgb[2], aboveM = stackalloc Rgb[2], belowR = stackalloc Rgb[2], belowM = stackalloc Rgb[2];
        Air.AerialPerspectiveSplit(altitude, View(dip - 0.002), sun, distances, aboveR, aboveM);
        Air.AerialPerspectiveSplit(altitude, View(dip + 0.002), sun, distances, belowR, belowM);
        for (int k = 0; k < distances.Length; k++)
        {
            Assert.InRange(belowR[k].Luminance / aboveR[k].Luminance, 0.98, 1.02);
            Assert.InRange(belowM[k].Luminance / aboveM[k].Luminance, 0.98, 1.02);
        }
    }

    [Fact]
    public void SlicesGrowWithTheirPathAndStopAtTheGround()
    {
        const double altitude = 900;
        var sun = new Vec3d(0, 0.6, 0.8);
        double[] distances = [250, 500, 1_000, 2_000, 4_000, 8_000, 16_000, 32_000, 64_000, 128_000, 256_000];
        Span<Rgb> r = stackalloc Rgb[distances.Length], m = stackalloc Rgb[distances.Length];
        // Horizontal: the in-scatter grows with the path and stays below the whole ray's.
        Air.AerialPerspectiveSplit(altitude, View(Math.PI / 2), sun, distances, r, m);
        for (int k = 1; k < distances.Length; k++)
            Assert.True(r[k].Luminance >= r[k - 1].Luminance && m[k].Luminance >= m[k - 1].Luminance);
        Air.SkyRadianceSplit(altitude, View(Math.PI / 2), sun, out var sky, out _);
        Assert.True(r[^1].Luminance <= sky.Luminance * 1.01);
        // Straight down from 900 m: past the ground (slice 1000 m and beyond) nothing more is added.
        Air.AerialPerspectiveSplit(altitude, View(Math.PI), sun, distances, r, m);
        Assert.Equal(r[2].Luminance, r[^1].Luminance, 9);
        Assert.True(r[1].Luminance < r[2].Luminance);
    }

    [Fact]
    public void ShaderAndTableAgreeOnTheSlices()
    {
        // Atmosphere/Sky.hlsli reads the slices SkyLighting writes: same count, same first distance.
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "WingSim.sln")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        string sky = File.ReadAllText(Path.Combine(dir.FullName, "src", "WingSim.Shaders", "Atmosphere", "Sky.hlsli"));
        Assert.Contains($"static const float AerialSlices = {WingSim.Engine.Graphics.SkyLighting.AerialSlices}.0;", sky, StringComparison.Ordinal);
        Assert.Contains($"static const float AerialFirstDistance = {WingSim.Engine.Graphics.SkyLighting.AerialFirstDistance}.0;", sky, StringComparison.Ordinal);
    }
}
