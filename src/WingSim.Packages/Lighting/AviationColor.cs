using WingSim.Environment.Celestial;

namespace WingSim.Packages.Lighting;

/// <summary>
/// Colours of aircraft lights. FAR 25.1397 (and SAE AS8037) define aviation red, green and white as
/// regions of the CIE 1931 chromaticity diagram; the presets are typical LED/filtered-lamp values inside
/// those regions. Aviation red and green lie outside the sRGB gamut: <see cref="ToLinearRgb"/> clips the
/// negative components and keeps the luminance, the closest displayable colour of the same brightness.
/// </summary>
public static class AviationColor
{
    /// <summary>Aviation red: a deep red LED (≈ 630 nm), z = 0.001.</summary>
    public static readonly (double X, double Y) Red = (0.700, 0.299);

    /// <summary>Aviation green: the bluish green of navigation lights (≈ 505 nm LED behind a filter).</summary>
    public static readonly (double X, double Y) Green = (0.140, 0.520);

    /// <summary>Colour temperature of the default aviation white (halogen-like), K.</summary>
    public const double DefaultWhiteCct = 3200;

    /// <summary>FAR 25.1397(a): aviation red — y ≤ 0.335 and z ≤ 0.002.</summary>
    public static bool IsAviationRed(double x, double y) => y <= 0.335 && 1 - x - y <= 0.002;

    /// <summary>FAR 25.1397(b): aviation green — x ≤ 0.440 − 0.320 y, x ≤ y − 0.170 and y ≥ 0.390 − 0.170 x.</summary>
    public static bool IsAviationGreen(double x, double y) => x <= 0.440 - 0.320 * y && x <= y - 0.170 && y >= 0.390 - 0.170 * x;

    /// <summary>
    /// FAR 25.1397(c): aviation white — 0.300 ≤ x ≤ 0.540, y ≥ x − 0.040 or y ≥ y₀ − 0.010 (whichever is
    /// smaller, y₀ the Planckian locus at that x), y ≤ x + 0.020 and y ≤ 0.636 − 0.400 x.
    /// </summary>
    public static bool IsAviationWhite(double x, double y)
    {
        if (x < 0.300 || x > 0.540)
            return false;
        double lower = Math.Min(x - 0.040, PlanckianY(x) - 0.010);
        return y >= lower && y <= x + 0.020 && y <= 0.636 - 0.400 * x;
    }

    /// <summary>Chromaticity of a named colour (see <see cref="LightDefinition.Color"/>).</summary>
    public static (double X, double Y) Resolve(string name, double? cct, double[]? chromaticity)
    {
        if (chromaticity is { Length: 2 })
            return (chromaticity[0], chromaticity[1]);
        return name switch
        {
            "aviation-red" => Red,
            "aviation-green" => Green,
            "aviation-white" or "white" => Colorimetry.PlanckianChromaticity(cct ?? DefaultWhiteCct),
            _ => throw new ArgumentException($"Unknown light colour '{name}' (aviation-red, aviation-green, aviation-white or white).", nameof(name)),
        };
    }

    /// <summary>Linear Rec.709 colour of unit luminance, out-of-gamut components clipped and renormalised.</summary>
    public static Rgb ToLinearRgb((double X, double Y) xy)
    {
        var c = Colorimetry.ChromaticityToLinearSrgb(xy.X, xy.Y);
        c = new Rgb(Math.Max(c.R, 0), Math.Max(c.G, 0), Math.Max(c.B, 0));
        return c * (1 / c.Luminance);
    }

    /// <summary>y of the Planckian locus at chromaticity x (bisection on the temperature).</summary>
    private static double PlanckianY(double x)
    {
        // x decreases monotonically with temperature over 1 667–25 000 K.
        double lo = 1667, hi = 25000;
        for (int i = 0; i < 60; i++)
        {
            double mid = 0.5 * (lo + hi);
            if (Colorimetry.PlanckianChromaticity(mid).X > x)
                lo = mid;
            else
                hi = mid;
        }
        return Colorimetry.PlanckianChromaticity(0.5 * (lo + hi)).Y;
    }
}
