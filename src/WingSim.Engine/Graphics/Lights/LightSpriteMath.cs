using System.Numerics;

namespace WingSim.Engine.Graphics.Lights;

/// <summary>Screen footprint of a light sprite (pixels) and its colour scale (see <see cref="LightSpriteMath.Footprint"/>).</summary>
/// <param name="DiscRadius">Radius of the flat lens disc, px.</param>
/// <param name="Sigma">Gaussian edge (point-spread) width, px.</param>
/// <param name="HalfSize">Half size of the quad, px.</param>
/// <param name="InverseArea">1 / ∫ kernel, px⁻²: kernel · InverseArea integrates to 1 over the screen.</param>
public readonly record struct SpriteFootprint(float DiscRadius, float Sigma, float HalfSize, float InverseArea);

/// <summary>
/// CPU math of the light sprites, shared with the tests: atmospheric transmittance along the line of
/// sight (the haze of <c>ApplyAtmosphere</c> plus Rayleigh extinction, which reddens distant lights) and
/// an energy-conserving footprint. The sprite kernel is a flat disc of the lens' angular radius with a
/// Gaussian edge of the point-spread width, k(r) = exp(−max(r − R, 0)² / 2σ²), whose integral is
/// π (R² + √(2π) R σ + 2σ²): at 10 NM a light is a 1–2 px point, at 1 m a lens disc of the right
/// luminance. When the peak would overflow the fp16 scene, σ grows a little (up to
/// <see cref="MaxGlareSigma"/>) and the rest is clipped: a lamp stays a small, intense core and its glare
/// comes from the bloom, not from a large soft blob.
/// </summary>
public static class LightSpriteMath
{
    /// <summary>Rayleigh scattering at sea level for the Rec.709 primaries, 1/m (Bruneton &amp; Neyret 2008).</summary>
    public static readonly Vector3 RayleighSeaLevel = new(5.8e-6f, 13.5e-6f, 33.1e-6f);

    /// <summary>Scale height of the Rayleigh atmosphere, m.</summary>
    public const float RayleighHeight = 8_000f;

    /// <summary>Point-spread width of a light source, px (same as the stars).</summary>
    public const float PointSpreadSigma = 0.7f;

    /// <summary>Largest pre-exposed radiance a sprite pixel may carry (fp16 holds 65 504).</summary>
    public const float MaxRadiance = 30_000f;

    /// <summary>Largest point-spread width the overflow guard may give a sprite, px.</summary>
    public const float MaxGlareSigma = 2.5f;

    /// <summary>Largest sprite half size, px (a lamp a few centimetres from the eye).</summary>
    public const float MaxHalfSize = 512f;

    /// <summary>
    /// Transmittance from the camera to a camera-relative point: exponential haze (sea-level extinction
    /// <paramref name="fogDensity"/>, scale height <paramref name="fogHeight"/>) and Rayleigh extinction,
    /// each integrated analytically along the straight path.
    /// </summary>
    public static Vector3 Transmittance(Vector3 relative, float cameraAltitude, float fogDensity, float fogHeight)
    {
        float dist = relative.Length();
        if (dist < 1e-3f)
            return Vector3.One;
        float haze = fogDensity * ExponentialPath(MathF.Max(cameraAltitude, 0f), relative.Y, dist, fogHeight);
        float air = ExponentialPath(MathF.Max(cameraAltitude, 0f), relative.Y, dist, RayleighHeight);
        var tau = new Vector3(haze) + RayleighSeaLevel * air;
        return new Vector3(MathF.Exp(-tau.X), MathF.Exp(-tau.Y), MathF.Exp(-tau.Z));
    }

    /// <summary>∫ exp(−h/H) ds along a straight path of length <paramref name="dist"/> rising by <paramref name="dy"/> from altitude h₀.</summary>
    public static float ExponentialPath(float altitude, float dy, float dist, float scaleHeight)
    {
        float start = MathF.Exp(-altitude / scaleHeight);
        float x = dy / scaleHeight;
        return MathF.Abs(x) > 1e-4f ? start * dist * (1f - MathF.Exp(-x)) / x : start * dist;
    }

    /// <summary>Integral of the sprite kernel over the screen, px².</summary>
    public static float KernelArea(float discRadius, float sigma) =>
        MathF.PI * (discRadius * discRadius + MathF.Sqrt(2f * MathF.PI) * discRadius * sigma + 2f * sigma * sigma);

    /// <summary>
    /// Footprint of a source of radius <paramref name="radius"/> at <paramref name="distance"/> whose
    /// pre-exposed illuminance at the eye has luminance <paramref name="illuminance"/> (lux · PreExposure),
    /// for pixels of <paramref name="pixelAngle"/> rad.
    /// </summary>
    public static SpriteFootprint Footprint(float distance, float radius, float illuminance, float pixelAngle)
    {
        float disc = MathF.Atan2(radius, MathF.Max(distance, 1e-3f)) / pixelAngle;
        float sigma = PointSpreadSigma;
        float pixelSolidAngle = pixelAngle * pixelAngle;
        // Peak radiance = E / (Ω_px · area): widen the edge until it fits under MaxRadiance.
        float needed = illuminance / (pixelSolidAngle * MaxRadiance);
        if (KernelArea(disc, sigma) < needed)
        {
            // Solve 2σ² + √(2π) R σ + R² − needed/π = 0 for σ.
            float b = MathF.Sqrt(2f * MathF.PI) * disc;
            float c = disc * disc - needed / MathF.PI;
            sigma = MathF.Min((-b + MathF.Sqrt(b * b - 8f * c)) / 4f, MaxGlareSigma);
        }
        // 5.5 σ: the edge of a 30 000-radiance core falls below 1e-2 before the quad ends.
        float half = MathF.Min(disc + 5.5f * sigma + 1f, MaxHalfSize);
        return new SpriteFootprint(disc, sigma, half, 1f / KernelArea(disc, sigma));
    }
}
