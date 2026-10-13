namespace WingSim.Engine.Graphics.Post;

/// <summary>
/// Anti-aliasing of the frame. MSAA is not among them: MonoGame DesktopGL (3.8.4 to 3.8.6) allocates multisampled
/// render targets as RGBA8 whatever the requested format, and the scene is HDR (see <see cref="HdrTargets"/>).
/// </summary>
public enum AntiAliasingMode
{
    /// <summary>
    /// Temporal AA (default): jittered projection, HDR resolve with reprojection, variance clipping and
    /// motion vectors for the aircraft. Also resolves sub-pixel geometry (antennas, distant runway lines)
    /// that no post filter can reconstruct.
    /// </summary>
    Taa,

    /// <summary>SMAA 1x (Jimenez et al. 2012) on the tonemapped image: sharp edges, no temporal stability.</summary>
    Smaa,

    /// <summary>FXAA 3.11 on the tonemapped image: the cheapest option.</summary>
    Fxaa,

    /// <summary>No anti-aliasing (specular AA in the BRDF only).</summary>
    Off,
}

/// <summary>Parsing and cycling of <see cref="AntiAliasingMode"/> for the command line and the F3 key.</summary>
public static class AntiAliasingModes
{
    /// <summary><c>taa | smaa | fxaa | off</c> (case-insensitive).</summary>
    public static AntiAliasingMode Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return text.Trim().ToUpperInvariant() switch
        {
            "TAA" => AntiAliasingMode.Taa,
            "SMAA" => AntiAliasingMode.Smaa,
            "FXAA" => AntiAliasingMode.Fxaa,
            "OFF" or "NONE" => AntiAliasingMode.Off,
            _ => throw new ArgumentException($"Anti-aliasing must be taa|smaa|fxaa|off, got '{text}'.", nameof(text)),
        };
    }

    /// <summary>The next mode in the order TAA → SMAA → FXAA → off → TAA.</summary>
    public static AntiAliasingMode Next(AntiAliasingMode mode) => mode switch
    {
        AntiAliasingMode.Taa => AntiAliasingMode.Smaa,
        AntiAliasingMode.Smaa => AntiAliasingMode.Fxaa,
        AntiAliasingMode.Fxaa => AntiAliasingMode.Off,
        _ => AntiAliasingMode.Taa,
    };

    /// <summary>Short HUD label.</summary>
    public static string Label(AntiAliasingMode mode) => mode switch
    {
        AntiAliasingMode.Taa => "TAA",
        AntiAliasingMode.Smaa => "SMAA",
        AntiAliasingMode.Fxaa => "FXAA",
        _ => "off",
    };
}
