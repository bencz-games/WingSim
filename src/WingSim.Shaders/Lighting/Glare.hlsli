// Disability glare of the human eye: the point-spread function that turns a lamp into a bright point with a halo.
// CIE 146:2002 general disability glare equation (Vos 2003), the standard fit of the veiling luminance a point source
// of illuminance E (lux at the eye) produces θ degrees away:
//   L_veil / E = 10/θ³ + (5/θ² + 0.1 p/θ) · (1 + (A/62.5)⁴) + 0.0025 p      [sr⁻¹, θ in degrees]
// for an observer of age A = 40 and pigmentation p = 0.5 (brown eyes). Below 0.1° (the equation's range) the PSF is
// regularised as PSF(√(θ² + 0.1²)), whose integral over the plane equals the scatter beyond 0.1° (27.7 % of the light,
// LightSpriteMath.GlareShare); the rest is the sharp image of the lamp. The uniform 0.0025 p term (< 1 % of the light,
// spread over the whole field) is not drawn. CPU twin and tests: Graphics/Lights/LightSpriteMath.cs.
#ifndef WINGSIM_LIGHTING_GLARE
#define WINGSIM_LIGHTING_GLARE

static const float GlareAgeFactor = 1.167772;    // 1 + (40 / 62.5)⁴
static const float GlarePigmentation = 0.5;
static const float GlareCoreAngle = 0.1;         // degrees: lower limit of CIE 146
static const float DegreesPerRadian = 57.2957795;

// Veiling luminance per unit illuminance θ degrees from the source, sr⁻¹.
float GlarePsf(float thetaDeg)
{
    float t = sqrt(thetaDeg * thetaDeg + GlareCoreAngle * GlareCoreAngle);
    float inv = 1.0 / t;
    return 10.0 * inv * inv * inv + (5.0 * inv * inv + 0.1 * GlarePigmentation * inv) * GlareAgeFactor;
}

// Angle (degrees) beyond which a source of display-referred illuminance e (display white = 1 per lux·sr) adds less than
// `threshold` (display units) of glare: the larger of the 1/θ² and 1/θ³ solutions.
float GlareRadius(float e, float threshold)
{
    float r = e / max(threshold, 1e-6);
    return max(sqrt(5.0 * GlareAgeFactor * r), pow(abs(10.0 * r), 1.0 / 3.0));
}

#endif
