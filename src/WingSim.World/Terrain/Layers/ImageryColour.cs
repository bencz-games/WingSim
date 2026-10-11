namespace WingSim.World.Terrain.Layers;

/// <summary>
/// Satellite reflectance → linear albedo, consistent with the calibrated palette (docs/WORLD_DATA.md §7.3).
/// <para>
/// Sentinel-2 L2A is bottom-of-atmosphere reflectance (Sen2Cor removes Rayleigh scattering, aerosols and water
/// vapour), i.e. already the surface's directional reflectance, which for the near-Lambertian ground seen
/// from above is its albedo. No gain is applied: brightening the imagery "to look good" is exactly what
/// would break the calibrated exposure (the renderer lights it with the real sun and sky). What remains is
/// residual path radiance (haze), strongest in blue — the blue cast of raw mosaics. It is removed per scene
/// by dark-object subtraction (Chavez 1988): the darkest land pixels (dense canopy, shadowed slopes) have a
/// known floor, anything above it in the lowest percentile is atmosphere. The haze of green and red is tied
/// to the blue one by Rayleigh's λ⁻⁴ (an upper bound for aerosol-dominated haze, so it never over-corrects),
/// which keeps a scene that is genuinely bright everywhere (snow, desert) from losing real reflectance.
/// </para>
/// </summary>
public static class ImageryColour
{
    /// <summary>Centre wavelengths of Sentinel-2 B04, B03, B02 (red, green, blue), nm.</summary>
    public const double RedNm = 665, GreenNm = 560, BlueNm = 490;

    /// <summary>
    /// Reflectance floor of the darkest common land surfaces (dense forest in shadow, dark wet soil), BOA,
    /// per band: published L2A forest spectra sit at 0.01–0.02 in blue and red, 0.03–0.05 in green.
    /// </summary>
    public const float FloorRed = 0.008f, FloorGreen = 0.018f, FloorBlue = 0.010f;

    /// <summary>Largest haze removed in blue (a scene hazier than this should have been rejected as cloudy).</summary>
    public const float MaxBlueHaze = 0.04f;

    /// <summary>Percentile of land pixels taken as the dark object.</summary>
    public const double DarkPercentile = 0.005;

    /// <summary>
    /// Haze per band (red, green, blue) from the reflectances of a scene's valid land pixels (any order; the
    /// spans are reordered). Returns zero haze when there are too few pixels to judge.
    /// </summary>
    public static (float Red, float Green, float Blue) EstimateHaze(Span<float> red, Span<float> green, Span<float> blue)
    {
        if (blue.Length < 256)
            return (0, 0, 0);
        float pr = Percentile(red, DarkPercentile), pg = Percentile(green, DarkPercentile), pb = Percentile(blue, DarkPercentile);
        float hb = Math.Clamp(pb - FloorBlue, 0, MaxBlueHaze);
        float hg = Math.Clamp(pg - FloorGreen, 0, (float)(hb * Math.Pow(BlueNm / GreenNm, 4)));
        float hr = Math.Clamp(pr - FloorRed, 0, (float)(hb * Math.Pow(BlueNm / RedNm, 4)));
        return (hr, hg, hb);
    }

    /// <summary>Linear albedo of a reflectance after haze removal (never negative).</summary>
    public static float ToAlbedo(float reflectance, float haze) => Math.Max(reflectance - haze, 0f);

    /// <summary>The <paramref name="p"/> quantile (0..1) of the values (partially sorts the span).</summary>
    public static float Percentile(Span<float> values, double p)
    {
        if (values.Length == 0)
            return 0;
        values.Sort();
        int k = (int)Math.Clamp(Math.Round(p * (values.Length - 1)), 0, values.Length - 1);
        return values[k];
    }

    /// <summary>sRGB transfer function (IEC 61966-2-1), linear → encoded, 8-bit.</summary>
    public static byte LinearToSrgb8(float linear)
    {
        float c = Math.Clamp(linear, 0f, 1f);
        double s = c <= 0.0031308 ? 12.92 * c : 1.055 * Math.Pow(c, 1 / 2.4) - 0.055;
        return (byte)Math.Clamp(Math.Round(s * 255), 0, 255);
    }

    /// <summary>sRGB 8-bit → linear.</summary>
    public static float Srgb8ToLinear(byte value)
    {
        double s = value / 255.0;
        return (float)(s <= 0.04045 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4));
    }
}
