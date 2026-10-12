namespace WingSim.World.Terrain.Layers;

/// <summary>
/// Blue Marble: Next Generation colour → linear surface albedo, so the base map of levels 4–6 continues the
/// Sentinel-2 tiles (BOA reflectance = albedo, §8.4) without a colour step where they meet.
/// <para>
/// BMNG is MODIS surface reflectance (bands 1/4/3) stretched to 8 bits for display (Stöckli et al. 2005), so it
/// is not albedo after sRGB decoding. The per-channel power law albedo = a · v^γ (v = the sRGB-decoded BMNG
/// value) is fitted by <c>worldgen basemap-calibrate</c>: quantile matching of BMNG against the Sentinel-2 L2A
/// albedo of the baked level-7 tiles, averaged over each 15″ land pixel. São Paulo (1.0 M pixels) gave
/// red 0.529·v^0.719, green 0.500·v^0.672, blue 0.816·v^0.730; Canberra (0.44 M) gave red 0.564·v^0.576,
/// green 0.443·v^0.551, blue 0.495·v^0.549. The two differ mostly by season (BMNG is July 2004; Canberra's
/// Sentinel-2 dates are drier), so the lines are averaged in log–log. The fitted range is v ≈ 0.002–0.18; the
/// curves imply that BMNG saturates near an albedo of 0.5, so saturated white pixels (snow, ice, salt pans) are
/// taken towards fresh-snow albedo instead of being extrapolated.
/// </para>
/// </summary>
public static class BlueMarbleColour
{
    /// <summary>Fitted (a, γ) for red, green, blue (the log–log mean of the São Paulo and Canberra fits).</summary>
    private static readonly (double A, double Gamma)[] Fit = [(0.546, 0.648), (0.471, 0.612), (0.635, 0.640)];

    /// <summary>Albedo of fresh snow, the target of saturated pixels.</summary>
    public const float SnowAlbedo = 0.85f;

    /// <summary>Albedo of one channel (0 red, 1 green, 2 blue) from its sRGB-decoded BMNG value, on the fitted curve.</summary>
    public static float Channel(float linear, int channel)
    {
        var (a, gamma) = Fit[channel];
        return (float)(a * Math.Pow(Math.Clamp(linear, 0, 1), gamma));
    }

    /// <summary>Albedo of a BMNG colour (sRGB-decoded, linear): the fitted curves, going to snow as all channels saturate.</summary>
    public static (float R, float G, float B) ToAlbedo(float red, float green, float blue)
    {
        float r = Channel(red, 0), g = Channel(green, 1), b = Channel(blue, 2);
        float white = Math.Clamp((Math.Min(red, Math.Min(green, blue)) - 0.6f) / 0.35f, 0, 1);
        white *= white * (3 - 2 * white);
        return (r + (SnowAlbedo - r) * white, g + (SnowAlbedo - g) * white, b + (SnowAlbedo - b) * white);
    }
}
