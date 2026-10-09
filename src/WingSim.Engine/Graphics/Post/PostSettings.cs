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

    public bool Fxaa { get; set; } = true;

    /// <summary>Sun glare sprite (veiling halo + diffraction spikes).</summary>
    public bool SunGlare { get; set; } = true;

    /// <summary>Lens ghosts: external "spotter" cameras only, never the pilot's eye.</summary>
    public bool LensGhosts { get; set; } = true;
}
