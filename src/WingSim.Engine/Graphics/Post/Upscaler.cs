namespace WingSim.Engine.Graphics.Post;

/// <summary>
/// How a render scale below 1 reaches the output resolution. FSR 2/3 (compute dispatched outside the effect system)
/// and DLSS/XeSS (vendor SDKs, licence review against the GPL first) are later steps of
/// docs/research/12-monogame-backend.md; they join this list when they exist and the device supports them.
/// </summary>
public enum Upscaler
{
    /// <summary>The measured better of the two for the anti-aliasing mode (<see cref="Upscalers.Effective"/>).</summary>
    Auto,

    /// <summary>
    /// Temporal upsampling: the TAA resolve writes the output resolution itself, accumulating the jittered samples of
    /// several frames per output pixel. Without TAA, a Catmull-Rom resample.
    /// </summary>
    Taau,

    /// <summary>AMD FidelityFX Super Resolution 1: edge-adaptive spatial upsampling (EASU) + robust sharpening (RCAS).</summary>
    Fsr1,
}

/// <summary>Parsing, labels and the automatic choice of <see cref="Upscaler"/>.</summary>
public static class Upscalers
{
    /// <summary><c>auto | taau | fsr1</c> (case-insensitive; <c>fsr</c> is FSR 1).</summary>
    public static Upscaler Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return text.Trim().ToUpperInvariant() switch
        {
            "AUTO" => Upscaler.Auto,
            "TAAU" => Upscaler.Taau,
            "FSR1" or "FSR" => Upscaler.Fsr1,
            _ => throw new ArgumentException($"Upscaler must be auto|taau|fsr1, got '{text}'.", nameof(text)),
        };
    }

    /// <summary>Short label.</summary>
    public static string Label(Upscaler upscaler) => upscaler switch
    {
        Upscaler.Taau => "TAAU",
        Upscaler.Fsr1 => "FSR 1",
        _ => "Auto",
    };

    /// <summary>
    /// The upscaler that runs for <paramref name="choice"/> with <paramref name="antiAliasing"/>. Auto picks what the
    /// anti-aliasing matrix measured as closer to the 4 × 4 supersampled reference at the same render scale
    /// (docs/research/12-monogame-backend.md, final sweep, item e): TAAU with TAA (the temporal samples beat any spatial
    /// reconstruction), FSR 1 without it (sharper than Catmull-Rom at the same cost class).
    /// </summary>
    public static Upscaler Effective(Upscaler choice, AntiAliasingMode antiAliasing) => choice switch
    {
        Upscaler.Auto => antiAliasing == AntiAliasingMode.Taa ? Upscaler.Taau : Upscaler.Fsr1,
        _ => choice,
    };
}
