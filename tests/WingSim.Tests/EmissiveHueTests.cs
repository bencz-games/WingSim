using WingSim.Core.Mathematics;
using WingSim.Engine.Graphics.Post;
using WingSim.Environment.Celestial;

namespace WingSim.Tests;

/// <summary>
/// Night emitters through the photographic tone scale (<see cref="DisplayTransform.Photographic"/>, mirrored by
/// PostFinal.fx). An Annex 14 mandatory sign (red ≈ 11 cd/m² with a 100 cd/m² white legend) and lit windows
/// (25 cd/m², 2 700 K) sit 4–5 EV above middle grey at a night exposure. Driving the path to white by the
/// largest channel turned the red into pinkish white and the windows into cream white; driven by the
/// luminance they keep their hue and much of their chroma, while neutral highlights still go white.
/// </summary>
public class EmissiveHueTests
{
    private static readonly PhotographicLook Look = PhotographicLook.Natural;

    // Scene-linear Rec.709 colour of the given chromaticity scaled to `stops` above middle grey in luminance.
    private static Rgb At(Rgb colour, double stops) => colour * (DisplayTransform.MiddleGrey * Math.Pow(2, stops) / colour.Luminance);

    private static (double Hue, double Chroma, double L) Lch(Rgb linear)
    {
        var lab = CieLab.FromLinearSrgb(linear);
        return (Math.Atan2(lab.B, lab.A) * 180 / Math.PI, Math.Sqrt(lab.A * lab.A + lab.B * lab.B), lab.L);
    }

    private static double HueDifference(double a, double b)
    {
        double d = Math.Abs(a - b) % 360;
        return d > 180 ? 360 - d : d;
    }

    [Theory]
    [InlineData(1.0, 0.06, 0.04, 4.5, 50.0)]   // signal red (sign background)
    [InlineData(1.0, 0.55, 0.24, 4.0, 30.0)]   // 2 700 K incandescent-like window
    [InlineData(1.0, 0.30, 0.02, 4.5, 50.0)]   // amber (taxiway edge, sodium)
    public void SaturatedEmittersKeepHueAndChroma(double r, double g, double b, double stops, double minChroma)
    {
        var colour = new Rgb(r, g, b);
        var input = Lch(colour);
        var output = Lch(DisplayTransform.Photographic(At(colour, stops), Look));
        Assert.True(HueDifference(input.Hue, output.Hue) < 12, $"hue {input.Hue:0}° → {output.Hue:0}°");
        Assert.True(output.Chroma > minChroma, $"chroma {output.Chroma:0.0} (input {input.Chroma:0.0})");
    }

    [Theory]
    [InlineData(3.0)]
    [InlineData(5.0)]
    public void NeutralHighlightsStillGoWhite(double stops)
    {
        // Warm-ish white (a sign legend, a cloud top): nearly achromatic once the shoulder compresses it.
        var output = Lch(DisplayTransform.Photographic(At(new Rgb(1.0, 0.95, 0.9), stops), Look));
        Assert.True(output.Chroma < 6, $"chroma {output.Chroma:0.0}");
        Assert.True(output.L > 90, $"L* {output.L:0.0}");
    }
}
