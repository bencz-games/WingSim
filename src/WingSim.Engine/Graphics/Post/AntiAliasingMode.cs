namespace WingSim.Engine.Graphics.Post;

/// <summary>
/// Anti-aliasing of the frame. MSAA is not among them (evaluated for Vulkan in docs/research/12-monogame-backend.md,
/// final sweep, item e): the runtime fork resolves only the first attachment of a multisampled pass, with a box filter,
/// while the scene writes colour, linear depth and motion as MRT (<see cref="HdrTargets"/>) and every later pass (GTAO,
/// clouds, TAA) reads per-pixel depth; a box resolve of HDR edges also brings back the bright-edge aliasing a tonemapped
/// resolve avoids, and MSAA leaves shading and alpha-tested aliasing to TAA anyway. At 1600×900 4× it would hold ≈ 115 MB
/// of scene targets (colour, depth-stencil, linear depth, motion: 20 B per sample) against ≈ 29 MB.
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
