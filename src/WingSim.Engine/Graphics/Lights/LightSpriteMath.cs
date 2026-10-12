using System.Numerics;
using WingSim.Environment.Celestial;

namespace WingSim.Engine.Graphics.Lights;

/// <summary>Screen footprint of a light sprite (pixels) and its colour scale (see <see cref="LightSpriteMath.Footprint"/>).</summary>
/// <param name="DiscRadius">Radius of the flat lens disc, px.</param>
/// <param name="Sigma">Gaussian edge (point-spread) width, px.</param>
/// <param name="HalfSize">Half size of the quad, px.</param>
/// <param name="InverseArea">1 / ∫ kernel, px⁻²: kernel · InverseArea integrates to 1 over the screen.</param>
public readonly record struct SpriteFootprint(float DiscRadius, float Sigma, float HalfSize, float InverseArea);

/// <summary>
/// CPU math of the light sprites, shared with the tests: atmospheric transmittance along the line of
/// sight (the haze of <c>ApplyAtmosphere</c> plus Rayleigh extinction, which reddens distant lights), the
/// eye's point-spread function and an energy-conserving footprint.
/// <para>
/// A lamp's illuminance at the eye E = I·T/d² is split as the eye splits it. The disability glare is the
/// CIE 146:2002 general glare equation (Vos 2003; L_veil/E = 10/θ³ + (5/θ² + 0.1p/θ)(1 + (A/62.5)⁴) + 0.0025p,
/// θ in degrees, sr⁻¹; observer 40 years old, p = 0.5), which reproduces the classic Stiles–Holladay
/// 10 E/θ² between 1° and 30°: <see cref="GlarePsf"/> regularised below 0.1°, carrying
/// <see cref="GlareShare"/> (27.7 %) of the light. The rest is the sharp image: a flat disc of the lens'
/// angular radius with a Gaussian edge of the point-spread width, k(r) = exp(−max(r − R, 0)² / 2σ²), whose
/// integral is π (R² + √(2π) R σ + 2σ²). So a 40 cd nav light at 50 m is a bright point with a short
/// halo, a landing light in the face veils a good part of the view, and the size of what is seen follows
/// from I, d and the eye's adaptation alone — not from a bloom kernel. When the core would overflow the fp16
/// scene, σ grows a little (up to <see cref="MaxGlareSigma"/>) and the rest is clipped.
/// </para>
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

    /// <summary>Largest sprite half size, px (a lamp a few centimetres from the eye, or the glare of a landing light in the face).</summary>
    public const float MaxHalfSize = 640f;

    /// <summary>Age factor 1 + (A/62.5)⁴ of the CIE 146 glare equation for a 40-year-old observer.</summary>
    public const double GlareAgeFactor = 1.167772;

    /// <summary>Ocular pigmentation p of the CIE 146 glare equation (0.5: brown eyes).</summary>
    public const double GlarePigmentation = 0.5;

    /// <summary>Smallest angle of the CIE 146 equation, degrees: the PSF is regularised as PSF(√(θ² + θ₀²)) below it.</summary>
    public const double GlareCoreAngle = 0.1;

    /// <summary>Display-referred level (display white = 1) at which a sprite's glare halo is cut (faded) off (Lights.fx).</summary>
    public const float GlareThreshold = 0.001f;

    /// <summary>
    /// Share of a point source's light a camera lens scatters into its halo (<see cref="LightGlare.Camera"/>): 2 %, the
    /// middle of the 1–3 % veiling glare index of modern multi-coated lenses (ISO 9358). The bloom of the post chain
    /// (a further 4 % of every pixel, very wide) comes on top for every bright surface alike.
    /// </summary>
    public const double CameraVeilingGlare = 0.02;

    /// <summary>Scale of <see cref="GlarePsf"/> for the observer: 1 for the eye, the camera's share otherwise.</summary>
    public static double GlareScale(LightGlare observer) => observer == LightGlare.Eye ? 1 : CameraVeilingGlare / GlareShare;

    /// <summary>
    /// Disability-glare PSF of the eye, sr⁻¹, at <paramref name="thetaDeg"/> degrees from a point source
    /// (CIE 146:2002 without its uniform 0.0025p term, regularised below <see cref="GlareCoreAngle"/>):
    /// veiling luminance = illuminance at the eye × this. Same as <c>GlarePsf</c> in Glare.fxh.
    /// </summary>
    public static double GlarePsf(double thetaDeg)
    {
        double t = Math.Sqrt(thetaDeg * thetaDeg + GlareCoreAngle * GlareCoreAngle);
        return 10 / (t * t * t) + (5 / (t * t) + 0.1 * GlarePigmentation / t) * GlareAgeFactor;
    }

    /// <summary>
    /// Share of a point source's light the eye scatters into the glare halo: ∫ <see cref="GlarePsf"/> dΩ over the
    /// screen plane out to 90° (≈ 0.277). The sharp image carries the rest.
    /// </summary>
    public static double GlareShare { get; } = IntegrateGlare(90);

    /// <summary>∫ GlarePsf dΩ within <paramref name="maxDeg"/> of the source (flat-screen measure, as the sprite draws it).</summary>
    public static double IntegrateGlare(double maxDeg)
    {
        // Logarithmic steps: the PSF spans six decades between 0 and 1°.
        const int steps = 4000;
        double sum = 0, lo = Math.Log(1e-4), hi = Math.Log(maxDeg);
        for (int i = 0; i < steps; i++)
        {
            double x0 = Math.Exp(lo + (hi - lo) * i / steps), x1 = Math.Exp(lo + (hi - lo) * (i + 1) / steps);
            double x = 0.5 * (x0 + x1);
            sum += GlarePsf(x) * 2 * Math.PI * x * (x1 - x0);
        }
        // Inner disc below 1e-4° (constant PSF) and degrees² → sr.
        sum += GlarePsf(0) * Math.PI * 1e-8;
        return sum * (Math.PI / 180) * (Math.PI / 180);
    }

    /// <summary>
    /// Angle (degrees) beyond which a source of display-referred illuminance <paramref name="displayIlluminance"/>
    /// (display white = 1 per lux·sr) adds less than <paramref name="threshold"/> of display white: the larger of the
    /// 1/θ² and 1/θ³ solutions. Same as <c>GlareRadius</c> in Glare.fxh.
    /// </summary>
    public static double GlareRadius(double displayIlluminance, double threshold)
    {
        double r = displayIlluminance / Math.Max(threshold, 1e-6);
        return Math.Max(Math.Sqrt(5 * GlareAgeFactor * r), Math.Cbrt(10 * r));
    }

    /// <summary>
    /// Darkest adaptation (EV100) the CPU assumes when it sizes a sprite's quad for the glare: the auto exposure
    /// is metered on the GPU (no read-back), and around lit airports and aircraft at night it settles between
    /// EV −3 and 0. Under darker adaptation the halo is faded out within the quad rather than drawn to its full reach.
    /// </summary>
    public const double GlareBoundEv100 = -3;

    /// <summary>
    /// Display-referred scale of a pre-exposed value at adapted <paramref name="ev100"/> (PostFinal: night
    /// compensation, ISO 2720 incident key, user bias): display white = 1.
    /// </summary>
    public static double DisplayScale(double ev100, double preExposure, double biasStops = 0) =>
        Math.Pow(2, Photometry.ExposureCompensation(ev100) + biasStops) * Photometry.DisplayKey / (Math.Pow(2, ev100) * Math.Max(preExposure, 1e-30));

    /// <summary>
    /// Display-referred radiance (display white = 1) of a sprite <paramref name="radiusPx"/> pixels from its centre,
    /// as Lights.fx draws it: sharp image plus faded glare halo. <paramref name="displayIlluminance"/> is the
    /// lamp's illuminance at the eye times the display exposure; for the tests and calibration tables.
    /// </summary>
    public static double SpriteRadiance(double radiusPx, double displayIlluminance, SpriteFootprint footprint, double pixelAngle, LightGlare observer = LightGlare.Camera)
    {
        double scale = GlareScale(observer);
        double pixelSolidAngle = pixelAngle * pixelAngle;
        double edge = Math.Max(radiusPx - footprint.DiscRadius, 0);
        double core = Math.Exp(-edge * edge / (2 * footprint.Sigma * footprint.Sigma)) * footprint.InverseArea * (1 - scale * GlareShare) / pixelSolidAngle;
        double glare = GlareRadius(displayIlluminance * scale, GlareThreshold) / (pixelAngle * 180 / Math.PI);
        glare = glare > 1.5 ? Math.Min(glare, MaxHalfSize) : 0;
        double fade = glare > 0 ? Math.Clamp(1 - radiusPx * radiusPx / (glare * glare), 0, 1) : 0;
        double halo = scale * GlarePsf(radiusPx * pixelAngle * 180 / Math.PI) * fade * fade;
        return displayIlluminance * (core + halo);
    }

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
