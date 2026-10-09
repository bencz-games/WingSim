using WingSim.Core.Mathematics;

namespace WingSim.Environment.Celestial;

/// <summary>
/// Colour science for physically based light sources and white balance: blackbody chromaticity, star
/// colour from B−V, CIE XYZ ↔ linear Rec.709/sRGB (D65) and partial chromatic adaptation (Bradford).
/// </summary>
public static class Colorimetry
{
    /// <summary>CIE 1931 chromaticity of D65, the white point of linear sRGB.</summary>
    public static readonly (double X, double Y) D65 = (0.31271, 0.32902);

    /// <summary>XYZ → linear sRGB (IEC 61966-2-1, D65).</summary>
    public static readonly Mat3d XyzToSrgb = new(
        3.2404542, -1.5371385, -0.4985314,
        -0.9692660, 1.8760108, 0.0415560,
        0.0556434, -0.2040259, 1.0572252);

    /// <summary>Linear sRGB → XYZ (IEC 61966-2-1, D65).</summary>
    public static readonly Mat3d SrgbToXyz = new(
        0.4124564, 0.3575761, 0.1804375,
        0.2126729, 0.7151522, 0.0721750,
        0.0193339, 0.1191920, 0.9503041);

    /// <summary>Bradford cone response matrix (Lam 1985; as used by ICC and Lindbloom).</summary>
    private static readonly Mat3d Bradford = new(
        0.8951, 0.2664, -0.1614,
        -0.7502, 1.7135, 0.0367,
        0.0389, -0.0685, 1.0296);

    private static readonly Mat3d BradfordInverse = Bradford.Inverted();

    /// <summary>
    /// Effective temperature of a star from its B−V colour index, K (Ballesteros 2012, EPL 97 34008,
    /// https://arxiv.org/abs/1201.1809): T = 4600 (1/(0.92 BV + 1.7) + 1/(0.92 BV + 0.62)).
    /// </summary>
    public static double ColorIndexToTemperature(double bv) => 4600 * (1 / (0.92 * bv + 1.7) + 1 / (0.92 * bv + 0.62));

    /// <summary>
    /// CIE 1931 xy of a blackbody (Planckian locus), cubic-spline fit of Kim et al. (2002), US patent
    /// 7024034, valid 1667–25 000 K (clamped outside).
    /// </summary>
    public static (double X, double Y) PlanckianChromaticity(double kelvin)
    {
        double t = Math.Clamp(kelvin, 1667, 25000);
        double t1 = 1e3 / t, t2 = t1 * t1, t3 = t2 * t1;
        double x = t <= 4000
            ? -0.2661239 * t3 - 0.2343589 * t2 + 0.8776956 * t1 + 0.179910
            : -3.0258469 * t3 + 2.1070379 * t2 + 0.2226347 * t1 + 0.240390;
        double x2 = x * x, x3 = x2 * x;
        double y = t <= 2222
            ? -1.1063814 * x3 - 1.34811020 * x2 + 2.18555832 * x - 0.20219683
            : t <= 4000
                ? -0.9549476 * x3 - 1.37418593 * x2 + 2.09137015 * x - 0.16748867
                : 3.0817580 * x3 - 5.87338670 * x2 + 3.75112997 * x - 0.37001483;
        return (x, y);
    }

    /// <summary>Linear sRGB of chromaticity (x, y) with luminance Y = 1 (may be slightly out of gamut).</summary>
    public static Rgb ChromaticityToLinearSrgb(double x, double y)
    {
        var xyz = new Vec3d(x / y, 1, (1 - x - y) / y);
        var rgb = XyzToSrgb * xyz;
        return new Rgb(rgb.X, rgb.Y, rgb.Z);
    }

    /// <summary>
    /// Colour of a blackbody of temperature <paramref name="kelvin"/> in linear sRGB, unit luminance,
    /// negative components clipped (then renormalised to Y = 1).
    /// </summary>
    public static Rgb BlackbodyColor(double kelvin)
    {
        var (x, y) = PlanckianChromaticity(kelvin);
        var c = ChromaticityToLinearSrgb(x, y);
        c = new Rgb(Math.Max(c.R, 0), Math.Max(c.G, 0), Math.Max(c.B, 0));
        return c * (1 / c.Luminance);
    }

    /// <summary>CIE xy chromaticity of a linear sRGB colour (D65 for black).</summary>
    public static (double X, double Y) Chromaticity(Rgb c)
    {
        var xyz = SrgbToXyz * new Vec3d(c.R, c.G, c.B);
        double sum = xyz.X + xyz.Y + xyz.Z;
        return sum > 1e-30 ? (xyz.X / sum, xyz.Y / sum) : D65;
    }

    /// <summary>
    /// Linear sRGB → linear sRGB matrix (column vectors, <c>out = M · in</c>) that adapts a scene lit by
    /// an illuminant of chromaticity <paramref name="source"/> towards D65 with degree of adaptation
    /// <paramref name="degree"/> (0 = none, 1 = complete von Kries in Bradford space). The eye only
    /// partially adapts (≈ 0.6 in daylight, ≈ 0.3 at sunset; with D = 1 a sunset turns grey).
    /// </summary>
    public static Mat3d WhiteBalance((double X, double Y) source, double degree)
    {
        var src = Bradford * new Vec3d(source.X / source.Y, 1, (1 - source.X - source.Y) / source.Y);
        var dst = Bradford * new Vec3d(D65.X / D65.Y, 1, (1 - D65.X - D65.Y) / D65.Y);
        double d = Math.Clamp(degree, 0, 1);
        var gain = Mat3d.Diagonal(
            d * dst.X / src.X + 1 - d,
            d * dst.Y / src.Y + 1 - d,
            d * dst.Z / src.Z + 1 - d);
        return XyzToSrgb * BradfordInverse * gain * Bradford * SrgbToXyz;
    }
}
