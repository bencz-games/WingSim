namespace WingSim.Engine.Graphics.Post;

/// <summary>Display transform used by the final pass (see <see cref="DisplayTransform"/> for the CPU reference).</summary>
public enum Tonemapper
{
    /// <summary>
    /// Default. Hue-preserving photographic tone scale: middle grey 0.18 → 0.18, mid-tone contrast and
    /// colourfulness for a dim-surround display (<see cref="PhotographicLook"/>), diffuse white near display
    /// white, a short shoulder with a path to white. ColorChecker under Sunny-16 exposure: mean ΔE00 ≈ 2.5,
    /// no patch desaturated, mean hue shift &lt; 1°.
    /// </summary>
    Photographic,

    /// <summary>Khronos PBR Neutral: base colours preserved up to ~0.76 (livery inspection).</summary>
    PbrNeutral,

    /// <summary>
    /// Minimal AgX base (the previous default). Kept for comparison: its mid-tone system gamma is 0.80 and
    /// diffuse white lands at sRGB ~200, which is why it reads grey and flat without a look.
    /// </summary>
    AgX,

    /// <summary>
    /// Calibration view: linear, clipped at 1, exact sRGB. With the incident exposure a sunlit Lambertian
    /// surface of albedo ρ displays as linear ρ, so pixels read back as albedos and the ColorChecker as
    /// its published values.
    /// </summary>
    Measurement,
}

/// <summary>Look of the <see cref="Tonemapper.Photographic"/> transform.</summary>
public enum DisplayLook
{
    /// <summary><see cref="PhotographicLook.Natural"/> (default).</summary>
    Natural,

    /// <summary><see cref="PhotographicLook.Filmic"/>: optional, more contrast and colour.</summary>
    Filmic,
}

/// <summary>How the final pass white-balances the scene (always to the sRGB/D65 display white).</summary>
public enum WhiteBalanceMode
{
    /// <summary>
    /// Default: a camera set to "daylight". The illuminant of a clear noon (sun at 60° plus sky, from the
    /// atmosphere model) maps to D65 and the balance never changes: shade stays blue, low sun and sunsets
    /// stay warm, overcast is slightly cool.
    /// </summary>
    Daylight,

    /// <summary>Partial chromatic adaptation of the eye to the current illuminant (0.3 at sunset … 0.6 by day).</summary>
    Adaptive,

    /// <summary>Full adaptation to the current illuminant ("grey card"): the calibration view's balance.</summary>
    Illuminant,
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

    public Tonemapper Tonemapper { get; set; } = Tonemapper.Photographic;

    /// <summary>Look of the photographic transform (<c>--look natural|filmic</c>).</summary>
    public DisplayLook Look { get; set; } = DisplayLook.Natural;

    /// <summary>The parameters of <see cref="Look"/>.</summary>
    public PhotographicLook LookParameters => Look == DisplayLook.Filmic ? PhotographicLook.Filmic : PhotographicLook.Natural;

    /// <summary>White-balance policy (<c>--white-balance daylight|adaptive|illuminant</c>).</summary>
    public WhiteBalanceMode WhiteBalance { get; set; } = WhiteBalanceMode.Daylight;

    /// <summary>
    /// Fixed exposure, EV100 (null = automatic). Calibration captures and "manual camera" use: the meter
    /// and the adaptation are bypassed.
    /// </summary>
    public float? FixedEv100 { get; set; }

    /// <summary>
    /// Share of the incident-light reading in the automatic exposure by day, 0–1 (the rest is the
    /// reflected, centre-weighted reading). An exterior camera that meters the light falling on the scene
    /// renders surfaces by their albedo whatever the framing (the photographer's incident meter, "Sunny 16");
    /// the reflected part still adapts to dark interiors and bright cloud decks. It fades out with the sun
    /// below 20° (sunsets are exposed for the sky, as the eye does) and at night, where lamps and the
    /// Purkinje regime make the reflected reading the right one.
    /// </summary>
    public float IncidentMetering { get; set; } = 0.75f;

    /// <summary>False-colour EV100 view for checking luminances against the reference tables.</summary>
    public bool DebugEv { get; set; }

    /// <summary>Anti-aliasing of the frame (<c>--aa</c>, F3 cycles).</summary>
    public AntiAliasingMode AntiAliasing { get; set; } = AntiAliasingMode.Taa;

    /// <summary>
    /// Scene resolution relative to the output, 0.5–2 in the settings, up to 4 from the command line for
    /// reference captures (<c>--render-scale</c>). Above 1 the HDR scene is
    /// supersampled and filtered down (Mitchell-Netravali) before bloom and tonemapping; below 1 it is
    /// upsampled (Catmull-Rom). The post chain, AA filters on the tonemapped image and the HUD run at the
    /// output resolution.
    /// </summary>
    public float RenderScale
    {
        get => _renderScale;
        set => _renderScale = float.IsFinite(value) ? Math.Clamp(value, MinRenderScale, MaxReferenceRenderScale) : 1f;
    }

    /// <summary>
    /// How a render scale below 1 reaches the output (<c>--upscaler</c>): the TAA's own temporal upsampling or AMD FSR 1.
    /// </summary>
    public Upscaler Upscaler { get; set; } = Upscaler.Auto;

    public const float MinRenderScale = 0.5f;
    public const float MaxRenderScale = 2f;

    /// <summary>
    /// Largest render scale of a capture: 4 × 4 supersampling, the ground truth the temporal error of
    /// TAA is measured against (<c>--render-scale 4 --aa off</c>). Too slow to play.
    /// </summary>
    public const float MaxReferenceRenderScale = 4f;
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
