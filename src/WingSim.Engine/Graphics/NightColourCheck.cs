using Microsoft.Xna.Framework;

namespace WingSim.Engine.Graphics;

/// <summary>
/// Colour of a night city capture (<c>--check-night-colour</c>): the correlated colour temperature of the lit pixels
/// (display codes 40–255 in the brightest channel, summed in CIE XYZ, McCamy 1992) and how dark the ground between
/// them is (median code). City light seen from the air is high-pressure sodium (≈ 2000 K) with 3000–4000 K LED: a lit
/// city reads 2000–4000 K over near-black ground. Over 4500 K the city has gone grey (lost to the Purkinje
/// desaturation, a white mix, or neutral façade light).
/// </summary>
public static class NightColourCheck
{
    public readonly record struct Result(double Cct, double X, double Y, int LitPixels, double MedianCode);

    /// <summary>Analyses rows <paramref name="firstRow"/>..<paramref name="lastRow"/> (exclusive) of a row-major image.</summary>
    public static Result Analyze(ReadOnlySpan<Color> pixels, int width, int firstRow, int lastRow)
    {
        double sx = 0, sy = 0, sz = 0;
        int lit = 0;
        Span<int> histogram = stackalloc int[256];
        int count = 0;
        for (int row = Math.Max(firstRow, 0); row < lastRow; row++)
        {
            for (int column = 0; column < width; column++)
            {
                var c = pixels[row * width + column];
                int max = Math.Max(c.R, Math.Max(c.G, c.B));
                histogram[max]++;
                count++;
                if (max < 40)
                    continue;
                double r = Linear(c.R), g = Linear(c.G), b = Linear(c.B);
                sx += 0.4124564 * r + 0.3575761 * g + 0.1804375 * b;
                sy += 0.2126729 * r + 0.7151522 * g + 0.0721750 * b;
                sz += 0.0193339 * r + 0.1191920 * g + 0.9503041 * b;
                lit++;
            }
        }
        int median = 0, seen = histogram[0];
        while (median < 255 && seen < count / 2)
            seen += histogram[++median];
        double sum = sx + sy + sz;
        if (lit == 0 || sum <= 0)
            return new Result(double.NaN, double.NaN, double.NaN, 0, median);
        double x = sx / sum, y = sy / sum;
        return new Result(Mccamy(x, y), x, y, lit, median);
    }

    /// <summary>Correlated colour temperature from CIE 1931 xy (McCamy 1992; ±2 K over 2856–6504 K).</summary>
    public static double Mccamy(double x, double y)
    {
        double n = (x - 0.3320) / (0.1858 - y);
        return 449 * n * n * n + 3525 * n * n + 6823.3 * n + 5520.33;
    }

    private static double Linear(byte code)
    {
        double v = code / 255.0;
        return v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
    }
}
