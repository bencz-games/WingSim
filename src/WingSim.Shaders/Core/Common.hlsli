// Shared constants and small helpers of the SM 6.0 library. Conventions of every shader:
//  - render space is Y-up and camera-relative (camera at the origin);
//  - colours are linear Rec.709 in photometric units (cd/m², lux), and every light or radiance constant arrives
//    multiplied by the frame's pre-exposure: scene passes write L·PreExposure into the RGBA16F scene target and never
//    tonemap (exposure, tonemapping and the display encoding happen once, in PostFinal);
//  - each effect has exactly one cbuffer per stage (MonoGame's Vulkan effects), ordered frame block → pass block →
//    draw block, and every texture and sampler has an explicit register.
#ifndef WINGSIM_CORE_COMMON
#define WINGSIM_CORE_COMMON

static const float PI = 3.14159265358979;

// Linear depth written by the sky (clouds and the TAA treat anything beyond 1e8 m as sky).
static const float SkyLinearDepth = 1.0e9;

// Largest finite half float, and the cap the HDR passes keep below it.
static const float HalfMax = 65504.0;
static const float HdrCap = 60000.0;

// Rec.709 luminance weights.
static const float3 LuminanceWeights = float3(0.2126, 0.7152, 0.0722);

float Luminance(float3 c)
{
    return dot(c, LuminanceWeights);
}

// Sanitising of values written to temporal histories (TAA, cloud reconstruction, near cloud medium). A history feeds
// itself: one NaN or Inf (an fp16 overflow in an additive pass, a division by a vanishing transmittance) would stay in
// it for good and spread through the bilinear and bicubic lookups. The range test is false for NaN and ±Inf, which
// become 0; a select, not a multiply, because NaN·0 is NaN.
float4 Finite(float4 c, float4 lo, float4 hi)
{
    bool4 ok = abs(c) <= HalfMax;
    return clamp(select(ok, c, (float4)0.0), lo, hi);
}

#endif
