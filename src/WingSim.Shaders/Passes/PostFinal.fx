// The single display transform of the frame and the post-tonemap anti-aliasing.
//  Tonemap: [CAS sharpening after TAA] → (scene + bloom) · exposure/PreExposure → white balance → mesopic shift →
//           display transform (photographic by default; PBR Neutral, AgX, measurement) → exact sRGB OETF →
//           ±1 LSB triangular dither → 8-bit target (luma in alpha, for FXAA).
//  Exposure: x = L · (π·100/C) / 2^EV100 (ISO 2720 incident calibration C = 250): a Lambertian surface of albedo ρ
//           under the light an incident meter read displays as scene value ρ, so the display transforms receive
//           diffuse white = 1 and middle grey = 0.18 (Photometry.DisplayExposure).
//  The CPU reference of every display transform is Graphics/Post/DisplayTransform.cs.
//  Fxaa:    FXAA 3.11-style edge search on the 8-bit image (SMAA: PostSmaa.fx).
#include "../Core/Common.hlsli"
#include "../Core/Fullscreen.hlsli"
#include "../Core/Color.hlsli"

cbuffer PostFinalConstants : register(b0)
{
    // Frame
    float PreExposure;
    float2 ScreenSize;
    float FrameIndex;
    // Look and display
    float3x3 WhiteBalance;      // linear sRGB → linear sRGB, row vector: c' = mul(c, WhiteBalance)
    float BloomStrength;        // fraction of the image replaced by its PSF-blurred copy
    float BloomNormalization;   // scale of the bloom pyramid (1 for a normalised pyramid)
    float ExposureBias;         // user compensation, stops
    float Tonemapper;           // 0 photographic, 1 Khronos PBR Neutral, 2 AgX, 3 measurement (linear)
    float4 LookParams;          // photographic: contrast a, shoulder p, path-to-white q, saturation s
    float DebugEv;              // 1 = false-colour EV100 of every pixel
    float Sharpness;            // contrast-adaptive sharpening after TAA, 0..1 (0 = off)
};

Texture2D<float4> Scene : register(t0);
Texture2D<float4> Bloom : register(t1);
Texture2D<float4> Exposure : register(t2);
Texture2D<float4> Ldr : register(t3);
SamplerState SceneSampler : register(s0) = sampler_state { Texture = (Scene); MinFilter = Point; MagFilter = Point; MipFilter = None; AddressU = Clamp; AddressV = Clamp; };
SamplerState BloomSampler : register(s1) = sampler_state { Texture = (Bloom); MinFilter = Linear; MagFilter = Linear; MipFilter = None; AddressU = Clamp; AddressV = Clamp; };
SamplerState ExposureSampler : register(s2) = sampler_state { Texture = (Exposure); MinFilter = Point; MagFilter = Point; MipFilter = None; AddressU = Clamp; AddressV = Clamp; };
SamplerState LdrSampler : register(s3) = sampler_state { Texture = (Ldr); MinFilter = Linear; MagFilter = Linear; MipFilter = None; AddressU = Clamp; AddressV = Clamp; };

// ---- Display transforms -------------------------------------------------------------------------------------------
// Minimal AgX (Sobotka; fit by Wrensch / iolite 2023). The GLSL matrices are column-major: the same literals with
// mul(v, M) in HLSL.
static const float3x3 AgxIn = float3x3(
    0.842479062253094, 0.0423282422610123, 0.0423756549057051,
    0.0784335999999992, 0.878468636469772, 0.0784336,
    0.0792237451477643, 0.0791661274605434, 0.879142973793104);
static const float3x3 AgxOut = float3x3(
    1.19687900512017, -0.0528968517574562, -0.0529716355144438,
    -0.0980208811401368, 1.15190312990417, -0.0980434501171241,
    -0.0990297440797205, -0.0989611768448433, 1.15107367264116);

float3 AgxContrast(float3 x)
{
    float3 x2 = x * x;
    float3 x4 = x2 * x2;
    return 15.5 * x4 * x2 - 40.14 * x4 * x + 31.96 * x4 - 6.868 * x2 * x + 0.4298 * x2 + 0.1191 * x - 0.00232;
}

// Linear display value (the AgX "display" encoding is ~2.2 gamma; decoding it lets the frame end with exact sRGB).
float3 Agx(float3 c)
{
    float3 v = mul(max(c, 1e-6), AgxIn);
    v = (clamp(log2(v), -12.47393, 4.026069) + 12.47393) / 16.499999;
    v = AgxContrast(v);
    v = saturate(mul(v, AgxOut));
    return pow(v, 2.2);
}

// Khronos PBR Neutral (2024).
float3 PbrNeutral(float3 c)
{
    const float startCompression = 0.8 - 0.04;
    const float desaturation = 0.15;
    float x = min(c.r, min(c.g, c.b));
    float offset = x < 0.08 ? x - 6.25 * x * x : 0.04;
    c -= offset;
    float peak = max(c.r, max(c.g, c.b));
    if (peak < startCompression)
        return c;
    const float d = 1.0 - startCompression;
    float newPeak = 1.0 - d * d / (peak + d - startCompression);
    c *= newPeak / peak;
    float g = 1.0 - 1.0 / (desaturation * (peak - newPeak) + 1.0);
    return lerp(c, newPeak.xxx, g);
}

// Photographic tone scale (DisplayTransform.Photographic, the CPU reference): chroma gain about the luminance axis
// limited to the gamut, then g = 0.18^(1−a) x^a on the largest channel, y = g / (1 + g^p)^(1/p), RGB ratios kept (hue
// preserved). Highlights desaturate by (1 − y/g)^q where the shoulder compresses the luminance (not the largest
// channel: a red sign at +4–5 EV has its red channel on the shoulder while its luminance is two stops lower), after
// PathToWhiteHeadroom stops past the shoulder, at constant Oklab hue.
static const float PathToWhiteHeadroom = 0.25;   // 2^−2: two stops

float ToneScale(float x, float a, float p)
{
    float g = exp2((1.0 - a) * log2(0.18) + a * log2(x));
    return g / exp2(log2(1.0 + exp2(p * log2(g))) / p) / g;   // compressed / uncompressed
}

float3 Photographic(float3 c)
{
    c = max(c, 0.0);
    float y = Luminance(c);
    float lo = min(c.r, min(c.g, c.b));
    float s = lo < y ? min(LookParams.w, y / max(y - lo, 1e-6)) : LookParams.w;
    c = y + s * (c - y);
    float n = min(max(c.r, max(c.g, c.b)), 1.0e6);
    if (n <= 1.0e-6)
        return 0.0;
    float a = LookParams.x;
    float p = LookParams.y;
    float g = exp2((1.0 - a) * log2(0.18) + a * log2(n));
    float t = g / exp2(log2(1.0 + exp2(p * log2(g))) / p);
    float yc = max(Luminance(c) * PathToWhiteHeadroom, 1.0e-6);
    float k = exp2(LookParams.z * log2(max(1.0 - ToneScale(yc, a, p), 1.0e-6)));
    // The colour at the tone scale's level (ratios kept), then towards the white of that level in Oklab: lightness
    // mixed, chroma scaled by (1 − k), hue unchanged.
    float3 o = LinearSrgbToOklab(c * (t / n));
    float whiteL = exp2(log2(max(t, 1.0e-6)) / 3.0);   // Oklab L of grey t
    o = float3(lerp(o.x, whiteL, k), o.yz * (1.0 - k));
    return saturate(OklabToLinearSrgb(o));
}

float3 DisplayTransform(float3 c)
{
    switch ((uint)(Tonemapper + 0.5))
    {
        case 0: return Photographic(c);
        case 1: return PbrNeutral(c);
        case 2: return Agx(c);
        default: return saturate(c);
    }
}

// Triangular ±1 LSB noise from two interleaved-gradient-noise samples (Jimenez 2014).
float3 Dither8(float3 c, float2 pixel)
{
    float2 p = pixel + FrameIndex * 5.588238;
    float n1 = frac(52.9829189 * frac(dot(p, float2(0.06711056, 0.00583715))));
    float n2 = frac(52.9829189 * frac(dot(p + 17.0, float2(0.06711056, 0.00583715))));
    return c + (n1 - n2) / 255.0;
}

// Exposure compensation curve: keeps night dark (Photometry.ExposureCompensation).
float ExposureCompensation(float ev)
{
    float below = 10.0 - ev;
    float stops = below <= 4.0 ? 0.25 * below : 1.0 + 0.15 * (below - 4.0);
    return -clamp(stops, 0.0, 2.5);
}

// Purkinje shift. Below ~0.1 cd/m² colour discrimination fails over two decades (Walkey, Barbur & Harlow 2005), and
// colour fades to a slightly bluish grey (Jensen et al. 2000; Kirk & O'Brien 2011). Scotopic luminance after Larson
// et al. 1997, V = Y (1.33 (1 + (Y + Z) / X) − 1.68), normalised so a white surface keeps its brightness. The rods'
// share follows the pixel's own luminance (local adaptation): a sodium-lit street keeps its orange, the starlit
// ground around it is colourless.
float3 Mesopic(float3 c, float pixelLuminance)
{
    float s = saturate((log10(max(pixelLuminance, 1e-6)) + 1.0) / -2.0);   // 0 at 0.1 cd/m², 1 at 0.001
    float3 xyz = LinearSrgbToXyz(c);
    float scotopic = max(xyz.y * (1.33 * (1.0 + (xyz.y + xyz.z) / max(xyz.x, 1e-6)) - 1.68), 0.0) / 2.31;
    float3 rodColour = scotopic * float3(0.85, 0.95, 1.25) / 0.95;
    return lerp(c, rodColour, s * 0.85);
}

// One hue per stop band: blue (dark) → green → yellow → red (bright), white above EV 16.
float3 FalseColour(float ev)
{
    float t = saturate((ev + 6.0) / 22.0);
    float band = frac(ev) < 0.06 ? 0.0 : 1.0;
    float3 c = saturate(float3(abs(t * 6.0 - 3.0) - 1.0, 2.0 - abs(t * 6.0 - 2.0), 2.0 - abs(t * 6.0 - 4.0)));
    return (ev >= 16.0 ? 1.0 : c) * band;
}

// fp16 can hold Inf after blending: keep everything finite before ratios like (Y + Z) / X.
float3 SceneAt(float2 uv)
{
    return clamp(Scene.SampleLevel(SceneSampler, uv, 0).rgb, 0.0, 65000.0);
}

// Contrast-adaptive sharpening (after AMD FidelityFX CAS, Lottes 2019) on the cross neighbourhood, per channel in a
// Reinhard space of the exposed image, so the adaptive weight sees display-like contrast and HDR highlights cannot
// ring. Undoes the softness of the TAA reconstruction and history resampling.
float3 SharpenedScene(float2 uv, float exposure)
{
    float3 c = SceneAt(uv);
    [branch] if (Sharpness <= 0.0)
        return c;
    float2 t = 1.0 / ScreenSize;
    float3 up = SceneAt(uv - float2(0, t.y)) * exposure;
    float3 left = SceneAt(uv - float2(t.x, 0)) * exposure;
    float3 right = SceneAt(uv + float2(t.x, 0)) * exposure;
    float3 down = SceneAt(uv + float2(0, t.y)) * exposure;
    float3 centre = c * exposure;
    up /= 1.0 + up;
    left /= 1.0 + left;
    right /= 1.0 + right;
    down /= 1.0 + down;
    centre /= 1.0 + centre;
    float3 lo = min(centre, min(min(up, left), min(right, down)));
    float3 hi = max(centre, max(max(up, left), max(right, down)));
    float3 amplitude = sqrt(saturate(min(lo, 1.0 - hi) / max(hi, 1.0e-5)));
    // Peak lobe −0.2 at full sharpness (CAS spans −1/8 … −1/5 with no "off"; here 0 really is off).
    float3 w = amplitude * (-0.2 * saturate(Sharpness));
    float3 r = clamp((centre + (up + left + right + down) * w) / (1.0 + 4.0 * w), 0.0, 0.999);
    return r / (1.0 - r) / max(exposure, 1.0e-6);
}

float4 PS_Tonemap(FullscreenOut i) : SV_Target0
{
    float ev = Exposure.SampleLevel(ExposureSampler, 0.5.xx, 0).r;
    // π·100/C with C = 250: 1.2566371.
    float exposure = exp2(ExposureCompensation(ev) + ExposureBias) * (PI * 0.4) / (exp2(ev) * PreExposure);

    float3 scene = SharpenedScene(i.Uv, exposure);
    float3 bloom = min(Bloom.SampleLevel(BloomSampler, i.Uv, 0).rgb * BloomNormalization, 65000.0);
    float3 hdr = lerp(scene, bloom, BloomStrength);

    float3 display;
    [branch] if (DebugEv > 0.5)
    {
        display = FalseColour(log2(max(Luminance(hdr) / PreExposure, 1e-6) * 8.0));
    }
    else
    {
        // The Purkinje shift applies to the image formed on the retina, not to the veiling glare the eye scatters
        // around bright lights: a red beacon keeps a red halo.
        float3 sharp = mul(scene * ((1.0 - BloomStrength) * exposure), WhiteBalance);
        float3 glare = mul(bloom * (BloomStrength * exposure), WhiteBalance);
        float3 c = Mesopic(max(sharp, 0.0), Luminance(scene) / PreExposure) + max(glare, 0.0);
        display = LinearToSrgb(DisplayTransform(c));
    }
    display = Dither8(display, i.Uv * ScreenSize);
    return float4(display, dot(saturate(display), float3(0.299, 0.587, 0.114)));
}

// ---- FXAA ---------------------------------------------------------------------------------------------------------
// After Lottes, "FXAA 3.11" (NVIDIA 2011), quality variant with a 12-step edge search; luma in alpha.
static const float EdgeThresholdMin = 0.0312;
static const float EdgeThresholdMax = 0.125;
static const float SubpixelQuality = 0.75;
static const float SearchSteps[10] = { 1.5, 2.0, 2.0, 2.0, 2.0, 4.0, 8.0, 8.0, 8.0, 8.0 };

float LumaAt(float2 uv)
{
    return Ldr.SampleLevel(LdrSampler, uv, 0).a;
}

float4 PS_Fxaa(FullscreenOut i) : SV_Target0
{
    float2 texel = 1.0 / ScreenSize;
    float2 uv = i.Uv;
    float4 centre = Ldr.SampleLevel(LdrSampler, uv, 0);
    float lumaC = centre.a;
    float lumaD = LumaAt(uv + float2(0, texel.y));
    float lumaU = LumaAt(uv - float2(0, texel.y));
    float lumaL = LumaAt(uv - float2(texel.x, 0));
    float lumaR = LumaAt(uv + float2(texel.x, 0));
    float lumaMin = min(lumaC, min(min(lumaD, lumaU), min(lumaL, lumaR)));
    float lumaMax = max(lumaC, max(max(lumaD, lumaU), max(lumaL, lumaR)));
    float range = lumaMax - lumaMin;
    if (range < max(EdgeThresholdMin, lumaMax * EdgeThresholdMax))
        return float4(centre.rgb, 1.0);

    float lumaDL = LumaAt(uv + float2(-texel.x, texel.y));
    float lumaUR = LumaAt(uv + float2(texel.x, -texel.y));
    float lumaUL = LumaAt(uv - texel);
    float lumaDR = LumaAt(uv + texel);
    float lumaDownUp = lumaD + lumaU;
    float lumaLeftRight = lumaL + lumaR;
    float lumaLeftCorners = lumaDL + lumaUL;
    float lumaDownCorners = lumaDL + lumaDR;
    float lumaRightCorners = lumaDR + lumaUR;
    float lumaUpCorners = lumaUR + lumaUL;
    float edgeHorizontal = abs(-2.0 * lumaL + lumaLeftCorners) + abs(-2.0 * lumaC + lumaDownUp) * 2.0 + abs(-2.0 * lumaR + lumaRightCorners);
    float edgeVertical = abs(-2.0 * lumaU + lumaUpCorners) + abs(-2.0 * lumaC + lumaLeftRight) * 2.0 + abs(-2.0 * lumaD + lumaDownCorners);
    bool isHorizontal = edgeHorizontal >= edgeVertical;

    float luma1 = isHorizontal ? lumaU : lumaL;
    float luma2 = isHorizontal ? lumaD : lumaR;
    float gradient1 = luma1 - lumaC;
    float gradient2 = luma2 - lumaC;
    bool is1Steepest = abs(gradient1) >= abs(gradient2);
    float gradientScaled = 0.25 * max(abs(gradient1), abs(gradient2));
    float stepLength = isHorizontal ? texel.y : texel.x;
    float lumaLocalAverage;
    if (is1Steepest)
    {
        stepLength = -stepLength;
        lumaLocalAverage = 0.5 * (luma1 + lumaC);
    }
    else
    {
        lumaLocalAverage = 0.5 * (luma2 + lumaC);
    }

    float2 currentUv = uv;
    if (isHorizontal)
        currentUv.y += stepLength * 0.5;
    else
        currentUv.x += stepLength * 0.5;
    float2 offset = isHorizontal ? float2(texel.x, 0.0) : float2(0.0, texel.y);
    float2 uv1 = currentUv - offset;
    float2 uv2 = currentUv + offset;
    float lumaEnd1 = LumaAt(uv1) - lumaLocalAverage;
    float lumaEnd2 = LumaAt(uv2) - lumaLocalAverage;
    bool reached1 = abs(lumaEnd1) >= gradientScaled;
    bool reached2 = abs(lumaEnd2) >= gradientScaled;
    if (!reached1) uv1 -= offset;
    if (!reached2) uv2 += offset;

    [unroll] for (uint k = 0; k < 10; k++)
    {
        if (!reached1)
        {
            lumaEnd1 = LumaAt(uv1) - lumaLocalAverage;
            reached1 = abs(lumaEnd1) >= gradientScaled;
            if (!reached1) uv1 -= offset * SearchSteps[k];
        }
        if (!reached2)
        {
            lumaEnd2 = LumaAt(uv2) - lumaLocalAverage;
            reached2 = abs(lumaEnd2) >= gradientScaled;
            if (!reached2) uv2 += offset * SearchSteps[k];
        }
    }

    float distance1 = isHorizontal ? (uv.x - uv1.x) : (uv.y - uv1.y);
    float distance2 = isHorizontal ? (uv2.x - uv.x) : (uv2.y - uv.y);
    bool isDirection1 = distance1 < distance2;
    float distanceFinal = min(distance1, distance2);
    float edgeThickness = distance1 + distance2;
    float pixelOffset = -distanceFinal / edgeThickness + 0.5;
    bool isLumaCenterSmaller = lumaC < lumaLocalAverage;
    bool correctVariation = ((isDirection1 ? lumaEnd1 : lumaEnd2) < 0.0) != isLumaCenterSmaller;
    float finalOffset = correctVariation ? pixelOffset : 0.0;

    float lumaAverage = (1.0 / 12.0) * (2.0 * (lumaDownUp + lumaLeftRight) + lumaLeftCorners + lumaRightCorners);
    float subPixelOffset1 = saturate(abs(lumaAverage - lumaC) / range);
    float subPixelOffset2 = (-2.0 * subPixelOffset1 + 3.0) * subPixelOffset1 * subPixelOffset1;
    float subPixelOffsetFinal = subPixelOffset2 * subPixelOffset2 * SubpixelQuality;
    finalOffset = max(finalOffset, subPixelOffsetFinal);

    float2 finalUv = uv;
    if (isHorizontal)
        finalUv.y += finalOffset * stepLength;
    else
        finalUv.x += finalOffset * stepLength;
    return float4(Ldr.SampleLevel(LdrSampler, finalUv, 0).rgb, 1.0);
}

technique Tonemap { pass P0 { VertexShader = compile vs_6_0 VS_Fullscreen(); PixelShader = compile ps_6_0 PS_Tonemap(); } }
technique Fxaa { pass P0 { VertexShader = compile vs_6_0 VS_Fullscreen(); PixelShader = compile ps_6_0 PS_Fxaa(); } }
