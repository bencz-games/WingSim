namespace WingSim.Engine.Graphics.Post;

/// <summary>Display transform used by the final pass.</summary>
public enum Tonemapper
{
    /// <summary>AgX (Sobotka): graceful desaturation of highlights, no hue skew. Default.</summary>
    AgX,

    /// <summary>Khronos PBR Neutral: base colours preserved up to ~0.76 (livery inspection).</summary>
    PbrNeutral,
}

/// <summary>User-facing switches of the post-processing chain.</summary>
public sealed class PostSettings
{
    /// <summary>Fraction of the image replaced by its PSF-blurred copy (doc 05 §7.1: 0.03–0.06).</summary>
    public float BloomStrength { get; set; } = 0.04f;

    /// <summary>Exposure compensation on top of the automatic exposure, stops.</summary>
    public float ExposureBias { get; set; }

    /// <summary>Light adaptation time constant, s (fast).</summary>
    public float AdaptationBrighter { get; set; } = 0.7f;

    /// <summary>Dark adaptation time constant, s (slow; the physiological one takes many minutes).</summary>
    public float AdaptationDarker { get; set; } = 4f;

    public Tonemapper Tonemapper { get; set; } = Tonemapper.AgX;

    /// <summary>False-colour EV100 view for checking luminances against the reference tables.</summary>
    public bool DebugEv { get; set; }

    /// <summary>Anti-aliasing of the frame (<c>--aa</c>, F3 cycles).</summary>
    public AntiAliasingMode AntiAliasing { get; set; } = AntiAliasingMode.Taa;

    /// <summary>
    /// Scene resolution relative to the output, 0.5–2 (<c>--render-scale</c>). Above 1 the HDR scene is
    /// supersampled and filtered down (Mitchell-Netravali) before bloom and tonemapping; below 1 it is
    /// upsampled (Catmull-Rom). The post chain, AA filters on the tonemapped image and the HUD run at the
    /// output resolution.
    /// </summary>
    public float RenderScale
    {
        get => _renderScale;
        set => _renderScale = float.IsFinite(value) ? Math.Clamp(value, MinRenderScale, MaxRenderScale) : 1f;
    }

    public const float MinRenderScale = 0.5f;
    public const float MaxRenderScale = 2f;
    private float _renderScale = 1f;

    /// <summary>
    /// Contrast-adaptive sharpening (CAS-style, 0–1) applied in the tonemap pass after the TAA resolve:
    /// compensates the softness of the reconstruction filter and the history resampling. Never fed back
    /// into the history.
    /// </summary>
    public float TaaSharpness { get; set; } = 0.5f;

    /// <summary>Sun glare sprite (veiling halo + diffraction spikes).</summary>
    public bool SunGlare { get; set; } = true;

    /// <summary>Lens ghosts: external "spotter" cameras only, never the pilot's eye.</summary>
    public bool LensGhosts { get; set; } = true;
}
