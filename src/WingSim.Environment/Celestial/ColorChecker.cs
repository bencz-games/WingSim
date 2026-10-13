namespace WingSim.Environment.Celestial;

/// <summary>One patch of a colour reference chart: name and published sRGB value (D65, 8 bit).</summary>
public readonly record struct ColorPatch(string Name, int R, int G, int B)
{
    /// <summary>
    /// Linear sRGB of the published value. For the ColorChecker this is the patch's reflectance as seen by
    /// a D65-balanced camera exposed so that a perfect white diffuser maps to 1 (white 9.5 ≈ 0.90).
    /// </summary>
    public Rgb Linear => CieLab.FromSrgb8(R, G, B);

    /// <summary>CIELAB (D65) of the published value.</summary>
    public Lab Lab => CieLab.FromLinearSrgb(Linear);
}

/// <summary>
/// Reference charts for the colour validation of the rendering pipeline.
/// <para>
/// <see cref="Classic"/>: the X-Rite (Macbeth) ColorChecker Classic, 24 patches, sRGB values computed for
/// D65 from the averaged spectral measurements of BabelColor (D. Pascale, "RGB coordinates of the Macbeth
/// ColorChecker", 2006, https://www.babelcolor.com/index_htm_files/RGB%20Coordinates%20of%20the%20Macbeth%20ColorChecker.pdf;
/// the same values are listed on https://en.wikipedia.org/wiki/ColorChecker). Patch order: rows from the
/// top-left (dark skin) to the bottom-right (black 2).
/// </para>
/// <para>
/// <see cref="AlbedoPanels"/>: neutral panels at the broadband visible albedos of real airfield surfaces
/// (fresh/aged asphalt, concrete, runway paint, aircraft white) for checking the lightness mapping.
/// </para>
/// </summary>
public static class ColorChecker
{
    /// <summary>The 24 patches of the classic ColorChecker, row by row from dark skin to black.</summary>
    public static readonly ColorPatch[] Classic =
    [
        new("dark skin", 115, 82, 68),
        new("light skin", 194, 150, 130),
        new("blue sky", 98, 122, 157),
        new("foliage", 87, 108, 67),
        new("blue flower", 133, 128, 177),
        new("bluish green", 103, 189, 170),
        new("orange", 214, 126, 44),
        new("purplish blue", 80, 91, 166),
        new("moderate red", 193, 90, 99),
        new("purple", 94, 60, 108),
        new("yellow green", 157, 188, 64),
        new("orange yellow", 224, 163, 46),
        new("blue", 56, 61, 150),
        new("green", 70, 148, 73),
        new("red", 175, 54, 60),
        new("yellow", 231, 199, 31),
        new("magenta", 187, 86, 149),
        new("cyan", 8, 133, 161),
        new("white 9.5", 243, 243, 242),
        new("neutral 8", 200, 200, 200),
        new("neutral 6.5", 160, 160, 160),
        new("neutral 5", 122, 122, 121),
        new("neutral 3.5", 85, 85, 85),
        new("black 2", 52, 52, 52),
    ];

    /// <summary>Columns and rows of the Classic chart.</summary>
    public const int Columns = 6, Rows = 4;

    /// <summary>
    /// Neutral reference panels (linear albedo): fresh asphalt 0.05, aged asphalt 0.15, middle grey 0.18,
    /// concrete 0.30, runway paint 0.65, aircraft white paint 0.80 (mid-points of the measured ranges in
    /// docs/research/05 and the airport pavement literature).
    /// </summary>
    public static readonly (string Name, double Albedo)[] AlbedoPanels =
    [
        ("fresh asphalt", 0.05),
        ("aged asphalt", 0.15),
        ("middle grey", 0.18),
        ("concrete", 0.30),
        ("runway paint", 0.65),
        ("aircraft white", 0.80),
    ];
}
