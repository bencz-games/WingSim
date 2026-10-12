using WingSim.Environment.Celestial;

namespace WingSim.Engine.Graphics.Post;

/// <summary>
/// Parameters of the <see cref="Tonemapper.Photographic"/> tone scale (PostFinal.fx, <c>LookParams</c>).
/// </summary>
/// <param name="Contrast">
/// Log-log slope of the tone scale through middle grey (system gamma). 1 reproduces scene contrast; ~1.15
/// is what a dim-surround display needs to look like the bright original (Hunt, "The Reproduction of
/// Colour", §6: system gamma 1.0 bright / 1.25 dim / 1.5 dark surround; camera picture styles sit at
/// 1.1–1.2).
/// </param>
/// <param name="Shoulder">
/// Sharpness p of the highlight roll-off y = g / (1 + g^p)^(1/p): larger keeps diffuse white brighter and
/// spends less range above it. 3 puts the ColorChecker white (ρ 0.90) at sRGB ~236 and reaches 99 % of
/// display white ~1.5 stops above diffuse white, like a camera JPEG.
/// </param>
/// <param name="PathToWhite">
/// Exponent of the highlight desaturation weight (1 − compressed/uncompressed)^q: where the shoulder
/// compresses, colours move towards the achromatic axis so the sun, bright cloud tops and specular
/// glints go white instead of skewing to saturated primaries.
/// </param>
/// <param name="Saturation">
/// Chroma gain about the luminance axis, applied in scene-linear before the tone scale and limited per
/// pixel so no channel goes negative (hue is preserved exactly). Colourfulness falls with luminance
/// (Hunt effect; CIECAM02 M = C·F_L^¼ predicts ×1.47 to match a ~2 000 cd/m² outdoor adaptation on a
/// ~20 cd/m² display adaptation); 1.2 is a partial compensation, about what camera "standard" styles do.
/// </param>
public readonly record struct PhotographicLook(double Contrast, double Shoulder, double PathToWhite, double Saturation)
{
    /// <summary>The default: photographic contrast and colourfulness, colorimetric hues (mean ColorChecker ΔE00 ≈ 2.5).</summary>
    public static readonly PhotographicLook Natural = new(1.15, 3.0, 2.0, 1.2);

    /// <summary>Optional mild "filmic" look: more contrast and colour, a longer, softer shoulder.</summary>
    public static readonly PhotographicLook Filmic = new(1.3, 2.2, 2.0, 1.3);
}

/// <summary>
/// CPU reference of the display transforms in PostFinal.fx (same formulas, double precision). The
/// colorimetric tests run the published ColorChecker through it, and the <c>--scene colorchecker</c>
/// capture compares it with what the GPU produced. Input: scene-referred linear Rec.709 already scaled by
/// the exposure (<see cref="Photometry.DisplayExposure"/>: a lit diffuse white = 1). Output: linear
/// display Rec.709 in [0, 1] (the sRGB OETF and 8-bit quantisation follow).
/// </summary>
public static class DisplayTransform
{
    /// <summary>Middle grey, the pivot of the tone scales (scene and display).</summary>
    public const double MiddleGrey = 0.18;

    /// <summary>Applies <paramref name="tonemapper"/> (with <paramref name="look"/> for the photographic one).</summary>
    public static Rgb Apply(Rgb c, Tonemapper tonemapper, PhotographicLook look) => tonemapper switch
    {
        Tonemapper.Photographic => Photographic(c, look),
        Tonemapper.PbrNeutral => PbrNeutral(c),
        Tonemapper.AgX => Agx(c),
        _ => new Rgb(Math.Clamp(c.R, 0, 1), Math.Clamp(c.G, 0, 1), Math.Clamp(c.B, 0, 1)),
    };

    /// <summary>
    /// Hue-preserving photographic tone scale. The curve acts on the largest channel (so the result stays
    /// inside the display gamut) and RGB ratios are kept, which keeps hue through the whole range, like
    /// the luminance/ratio approach of Frostbite (Fry 2017, "HDR color grading and display in Frostbite");
    /// highlights then desaturate along <see cref="PhotographicLook.PathToWhite"/>. Tone scale:
    /// g = 0.18^(1−a)·x^a (contrast a about middle grey), y = g / (1 + g^p)^(1/p). The desaturation follows
    /// how far the shoulder compresses the luminance, not the largest channel: a saturated emitter (a red
    /// Annex 14 sign, a 2 700 K window) at +4–5 EV has its dominant channel deep in the shoulder while its
    /// luminance is two stops lower, and it used to go pinkish or cream white; a neutral highlight (Y = max)
    /// goes white as before.
    /// </summary>
    public static Rgb Photographic(Rgb c, PhotographicLook look)
    {
        c = new Rgb(Math.Max(c.R, 0), Math.Max(c.G, 0), Math.Max(c.B, 0));
        c = SaturateInGamut(c, look.Saturation);
        double n = Math.Min(c.Max, 1e6);
        if (n <= 1e-12)
            return default;
        double g = Math.Pow(MiddleGrey, 1 - look.Contrast) * Math.Pow(n, look.Contrast);
        double y = g / Math.Pow(1 + Math.Pow(g, look.Shoulder), 1 / look.Shoulder);
        double yc = Math.Max(c.Luminance, 1e-12);
        double gy = Math.Pow(MiddleGrey, 1 - look.Contrast) * Math.Pow(yc, look.Contrast);
        double ty = gy / Math.Pow(1 + Math.Pow(gy, look.Shoulder), 1 / look.Shoulder);
        double k = Math.Pow(Math.Clamp(1 - ty / gy, 0, 1), look.PathToWhite);
        double r = c.R / n, gr = c.G / n, b = c.B / n;
        return new Rgb(y * (r + (1 - r) * k), y * (gr + (1 - gr) * k), y * (b + (1 - b) * k));
    }

    /// <summary>Luminance-preserving chroma scale about the grey axis, limited so no channel goes below zero.</summary>
    public static Rgb SaturateInGamut(Rgb c, double saturation)
    {
        double y = c.Luminance;
        double min = Math.Min(c.R, Math.Min(c.G, c.B));
        double s = min < y ? Math.Min(saturation, y / Math.Max(y - min, 1e-12)) : saturation;
        return new Rgb(y + s * (c.R - y), y + s * (c.G - y), y + s * (c.B - y));
    }

    /// <summary>Khronos PBR Neutral (2024), https://github.com/KhronosGroup/ToneMapping/blob/main/PBR_Neutral/README.md.</summary>
    public static Rgb PbrNeutral(Rgb c)
    {
        const double StartCompression = 0.8 - 0.04, Desaturation = 0.15;
        double x = Math.Min(c.R, Math.Min(c.G, c.B));
        double offset = x < 0.08 ? x - 6.25 * x * x : 0.04;
        c = c - new Rgb(offset, offset, offset);
        double peak = c.Max;
        if (peak < StartCompression)
            return c;
        const double D = 1 - StartCompression;
        double newPeak = 1 - D * D / (peak + D - StartCompression);
        c = c * (newPeak / peak);
        double g = 1 - 1 / (Desaturation * (peak - newPeak) + 1);
        return c * (1 - g) + new Rgb(newPeak, newPeak, newPeak) * g;
    }

    /// <summary>Minimal AgX base (Sobotka; Wrensch/iolite 2023 fit), decoded to linear display.</summary>
    public static Rgb Agx(Rgb c)
    {
        // Inset matrix (rows of the GLSL column-major literals = columns here).
        double r = Math.Max(c.R, 1e-10), g = Math.Max(c.G, 1e-10), b = Math.Max(c.B, 1e-10);
        double ir = 0.842479062253094 * r + 0.0784335999999992 * g + 0.0792237451477643 * b;
        double ig = 0.0423282422610123 * r + 0.878468636469772 * g + 0.0791661274605434 * b;
        double ib = 0.0423756549057051 * r + 0.0784336 * g + 0.879142973793104 * b;
        ir = AgxCurve(ir);
        ig = AgxCurve(ig);
        ib = AgxCurve(ib);
        double or = 1.19687900512017 * ir - 0.0980208811401368 * ig - 0.0990297440797205 * ib;
        double og = -0.0528968517574562 * ir + 1.15190312990417 * ig - 0.0989611768448433 * ib;
        double ob = -0.0529716355144438 * ir - 0.0980434501171241 * ig + 1.15107367264116 * ib;
        return new Rgb(Math.Pow(Math.Clamp(or, 0, 1), 2.2), Math.Pow(Math.Clamp(og, 0, 1), 2.2), Math.Pow(Math.Clamp(ob, 0, 1), 2.2));
    }

    private static double AgxCurve(double v)
    {
        double x = (Math.Clamp(Math.Log2(v), -12.47393, 4.026069) + 12.47393) / 16.499999;
        double x2 = x * x, x4 = x2 * x2;
        return 15.5 * x4 * x2 - 40.14 * x4 * x + 31.96 * x4 - 6.868 * x2 * x + 0.4298 * x2 + 0.1191 * x - 0.00232;
    }
}
