namespace WingSim.World.Terrain.Layers;

/// <summary>
/// Blue Marble: Next Generation colour → linear surface albedo, so the base map of levels 4–6 continues the
/// Sentinel-2 tiles (BOA reflectance = albedo, §8.4) without a brightness step where they meet.
/// <para>
/// BMNG is MODIS surface reflectance (bands 1/4/3) stretched to 8 bits for display (Stöckli et al. 2005), so it is
/// not albedo after sRGB decoding. The calibration maps its <b>luminance</b> through a power law
/// Y_albedo = a · Y^γ and keeps BMNG's own chromaticity: per-channel curves fitted on vegetation extrapolated to
/// lilac snow and pink desert (the green curve sat lowest above the fitted range), whereas BMNG's true-colour hue
/// is right where its brightness is not. <c>worldgen basemap-calibrate</c> fits a, γ by quantile matching against
/// the Sentinel-2 L2A albedo of the baked level-7 tiles, averaged over each 15″ land pixel: São Paulo 0.522·Y^0.687
/// (1.06 M pixels), Canberra 0.478·Y^0.563 (0.44 M), Rio de Janeiro 0.920·Y^0.801 (0.09 M), the Andes around
/// Aconcagua 0.761·Y^0.789 (0.12 M). They differ by season and haze (BMNG is July 2004); the curve used is their
/// log–log mean, within ±20 % of every site at Y = 0.04. BMNG saturates near an albedo of 0.65, so saturated white
/// (snow, ice, salt pans) goes to fresh-snow albedo instead.
/// </para>
/// </summary>
public static class BlueMarbleColour
{
    /// <summary>Luminance curve: albedo luminance = <see cref="Scale"/> · Y^<see cref="Gamma"/>.</summary>
    public const double Scale = 0.646, Gamma = 0.710;

    /// <summary>Albedo of fresh snow, the target of saturated pixels.</summary>
    public const float SnowAlbedo = 0.85f;

    /// <summary>Rec.709 luminance of a linear colour.</summary>
    public static float Luminance(float red, float green, float blue) => 0.2126f * red + 0.7152f * green + 0.0722f * blue;

    /// <summary>Albedo luminance of a BMNG luminance (sRGB-decoded, linear), on the fitted curve.</summary>
    public static double AlbedoLuminance(double luminance) => Scale * Math.Pow(Math.Clamp(luminance, 0, 1), Gamma);

    /// <summary>Albedo of a BMNG colour (sRGB-decoded, linear): its chromaticity at the calibrated luminance, going to snow as all channels saturate.</summary>
    public static (float R, float G, float B) ToAlbedo(float red, float green, float blue)
    {
        float y = Luminance(red, green, blue);
        float scale = y > 1e-5f ? (float)(AlbedoLuminance(y) / y) : 0f;
        float r = red * scale, g = green * scale, b = blue * scale;
        float white = Math.Clamp((Math.Min(red, Math.Min(green, blue)) - 0.6f) / 0.35f, 0, 1);
        white *= white * (3 - 2 * white);
        return (r + (SnowAlbedo - r) * white, g + (SnowAlbedo - g) * white, b + (SnowAlbedo - b) * white);
    }
}
