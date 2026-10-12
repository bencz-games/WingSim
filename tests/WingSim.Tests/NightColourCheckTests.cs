using Microsoft.Xna.Framework;
using WingSim.Engine.Graphics;
using WingSim.Environment.Celestial;
using Xunit;

namespace WingSim.Tests;

/// <summary>
/// The analysis behind <c>--check-night-colour</c>: colour temperature of the lit pixels of a night capture. The GPU
/// run: <c>--position -23.62,-46.85,5000,65 --time 21:00 --check-night-colour 4000</c> (São Paulo from 5000 ft).
/// </summary>
public class NightColourCheckTests
{
    [Theory]
    [InlineData(0.31271, 0.32902, 6504)]   // D65
    [InlineData(0.44757, 0.40745, 2856)]   // illuminant A
    public void MccamyMatchesTheStandardIlluminants(double x, double y, double kelvin) =>
        Assert.InRange(NightColourCheck.Mccamy(x, y), kelvin - 2, kelvin + 2);

    // Pixels of a blackbody colour at a display level, as 8-bit sRGB.
    private static Color Blackbody(double kelvin, double level)
    {
        var c = Colorimetry.BlackbodyColor(kelvin);
        double max = Math.Max(c.R, Math.Max(c.G, c.B));
        static byte Encode(double v) => (byte)Math.Round(255 * (v <= 0.0031308 ? 12.92 * v : 1.055 * Math.Pow(v, 1 / 2.4) - 0.055));
        return new Color(Encode(c.R / max * level), Encode(c.G / max * level), Encode(c.B / max * level));
    }

    [Theory]
    [InlineData(2200)]
    [InlineData(3000)]
    [InlineData(4000)]
    public void LitPixelsGiveTheirColourTemperature(double kelvin)
    {
        const int w = 64, h = 64;
        var pixels = new Color[w * h];
        for (int i = 0; i < pixels.Length; i++)
            pixels[i] = i % 7 == 0 ? Blackbody(kelvin, 0.6) : new Color(3, 3, 4);   // lamps over near-black ground
        var r = NightColourCheck.Analyze(pixels, w, 0, h);
        Assert.InRange(r.Cct, kelvin * 0.93, kelvin * 1.07);
        Assert.True(r.MedianCode < 10);
    }
}
