// AMD FidelityFX Super Resolution 1 (Graphics/Post/FsrUpscaler.cs): the spatial upscaler for render scales below 1, an
// alternative to the TAA's own upsampling (TAAU). Ported to SM 6.0 from ffx_fsr1.h (Timothy Lottes, AMD, 2021; MIT
// licence, GPUOpen-Effects/FidelityFX-FSR, see CREDITS.md): the non-packed 32-bit EASU and RCAS paths.
//
//   Easu  edge-adaptive spatial upsampling: a 12-tap Lanczos-2 approximation whose kernel is rotated along the local
//         gradient and stretched along edges, deringed against the 4 nearest texels. Render size → output size.
//   Rcas  robust contrast-adaptive sharpening at the output size: the negative lobe is solved per pixel for the largest
//         sharpening that does not clip the 3×3 cross's range.
//
// FSR 1 expects a perceptual {0..1} input; the scene is linear pre-exposed HDR. Easu reads it through AMD's reversible
// tonemap c / (1 + max(r, g, b)) and writes that space; Rcas sharpens in it and expands back (c / (1 − max)), so the
// post chain after it (bloom, exposure, tonemap) sees linear HDR as before. The approximate reciprocals of the
// original (bit tricks) are exact here, guarded where the original relied on the trick's finite result for 0.
#include "../Core/Common.hlsli"
#include "../Core/Fullscreen.hlsli"

cbuffer PostFsrConstants : register(b0)
{
    float4 EasuScale;      // xy = input / output size, zw = 0.5 · input / output − 0.5 (FsrEasuCon con0)
    float4 SourceSize;     // xy = 1 / input size, zw = input size
    float RcasSharpness;   // linear: 2^−stops (FsrRcasCon; 1 = the strongest)
};

Texture2D<float4> Source : register(t0);
SamplerState SourceSampler : register(s0) = sampler_state { Texture = (Source); MinFilter = Point; MagFilter = Point; MipFilter = None; AddressU = Clamp; AddressV = Clamp; };

// The reversible tonemap (AMD's recommendation for HDR input) and its inverse.
float3 Compress(float3 c)
{
    c = clamp(c, 0.0, 65000.0);
    return c / (1.0 + max(c.r, max(c.g, c.b)));
}

float3 Expand(float3 c)
{
    return c / max(1.0 - max(c.r, max(c.g, c.b)), 1.0e-4);
}

// Reciprocal that stays finite at 0, as the original's approximation does (0 · rcp(0) must be 0, not NaN).
float SafeRcp(float x)
{
    return 1.0 / max(x, 1.0e-30);
}

// ---- EASU ------------------------------------------------------------------------------------------------------------

// One tap of the Lanczos-2 approximation (FsrEasuTapF).
void EasuTap(inout float3 aC, inout float aW, float2 off, float2 dir, float2 len, float lob, float clp, float3 c)
{
    float2 v;
    v.x = off.x * dir.x + off.y * dir.y;
    v.y = off.x * -dir.y + off.y * dir.x;
    v *= len;
    float d2 = min(v.x * v.x + v.y * v.y, clp);
    float wB = 2.0 / 5.0 * d2 - 1.0;
    float wA = lob * d2 - 1.0;
    wB *= wB;
    wA *= wA;
    wB = 25.0 / 16.0 * wB - (25.0 / 16.0 - 1.0);
    float w = wB * wA;
    aC += c * w;
    aW += w;
}

// Direction and edge length from one '+' of luma around a bilinear corner (FsrEasuSetF).
void EasuSet(inout float2 dir, inout float len, float w, float lA, float lB, float lC, float lD, float lE)
{
    float dc = lD - lC;
    float cb = lC - lB;
    float lenX = SafeRcp(max(abs(dc), abs(cb)));
    float dirX = lD - lB;
    dir.x += dirX * w;
    lenX = saturate(abs(dirX) * lenX);
    lenX *= lenX;
    len += lenX * w;
    float ec = lE - lC;
    float ca = lC - lA;
    float lenY = SafeRcp(max(abs(ec), abs(ca)));
    float dirY = lE - lA;
    dir.y += dirY * w;
    lenY = saturate(abs(dirY) * lenY);
    lenY *= lenY;
    len += lenY * w;
}

// The three channels of a 2×2 gather, through the reversible tonemap.
void GatherCompressed(float2 uv, out float4 r, out float4 g, out float4 b)
{
    r = clamp(Source.GatherRed(SourceSampler, uv), 0.0, 65000.0);
    g = clamp(Source.GatherGreen(SourceSampler, uv), 0.0, 65000.0);
    b = clamp(Source.GatherBlue(SourceSampler, uv), 0.0, 65000.0);
    float4 s = 1.0 / (1.0 + max(r, max(g, b)));
    r *= s;
    g *= s;
    b *= s;
}

float4 PS_Easu(FullscreenOut i) : SV_Target0
{
    // Position of 'f' (the texel up-left of the output pixel's centre) and the fraction inside it.
    float2 pp = floor(i.Position.xy) * EasuScale.xy + EasuScale.zw;
    float2 fp = floor(pp);
    pp -= fp;

    // 12-tap kernel from four gathers:      b c
    //                                     e f g h
    //                                     i j k l
    //                                       n o
    float2 p0 = fp * SourceSize.xy + float2(1.0, -1.0) * SourceSize.xy;
    float2 p1 = p0 + float2(-1.0, 2.0) * SourceSize.xy;
    float2 p2 = p0 + float2(1.0, 2.0) * SourceSize.xy;
    float2 p3 = p0 + float2(0.0, 4.0) * SourceSize.xy;
    float4 bczzR, bczzG, bczzB, ijfeR, ijfeG, ijfeB, klhgR, klhgG, klhgB, zzonR, zzonG, zzonB;
    GatherCompressed(p0, bczzR, bczzG, bczzB);
    GatherCompressed(p1, ijfeR, ijfeG, ijfeB);
    GatherCompressed(p2, klhgR, klhgG, klhgB);
    GatherCompressed(p3, zzonR, zzonG, zzonB);

    // Luma × 2 in two multiply-adds.
    float4 bczzL = bczzB * 0.5 + (bczzR * 0.5 + bczzG);
    float4 ijfeL = ijfeB * 0.5 + (ijfeR * 0.5 + ijfeG);
    float4 klhgL = klhgB * 0.5 + (klhgR * 0.5 + klhgG);
    float4 zzonL = zzonB * 0.5 + (zzonR * 0.5 + zzonG);
    float bL = bczzL.x, cL = bczzL.y;
    float iL = ijfeL.x, jL = ijfeL.y, fL = ijfeL.z, eL = ijfeL.w;
    float kL = klhgL.x, lL = klhgL.y, hL = klhgL.z, gL = klhgL.w;
    float oL = zzonL.z, nL = zzonL.w;

    // Direction and edge length, bilinearly weighted from the four '+' around f, g, j, k.
    float2 dir = 0.0;
    float len = 0.0;
    EasuSet(dir, len, (1.0 - pp.x) * (1.0 - pp.y), bL, eL, fL, gL, jL);
    EasuSet(dir, len, pp.x * (1.0 - pp.y), cL, fL, gL, hL, kL);
    EasuSet(dir, len, (1.0 - pp.x) * pp.y, fL, iL, jL, kL, nL);
    EasuSet(dir, len, pp.x * pp.y, gL, jL, kL, lL, oL);

    float2 dir2 = dir * dir;
    float dirR = dir2.x + dir2.y;
    bool zro = dirR < 1.0 / 32768.0;
    dirR = zro ? 1.0 : rsqrt(dirR);
    dir.x = zro ? 1.0 : dir.x;
    dir *= dirR;
    len = len * 0.5;
    len *= len;
    // Kernel stretch: 1 on axis-aligned edges, √2 on diagonals; along the edge 1 → stretch, across it 1 → 0.5.
    float stretch = (dir.x * dir.x + dir.y * dir.y) / max(abs(dir.x), abs(dir.y));
    float2 len2 = float2(1.0 + (stretch - 1.0) * len, 1.0 - 0.5 * len);
    float lob = 0.5 + ((1.0 / 4.0 - 0.04) - 0.5) * len;
    float clp = 1.0 / lob;

    // Dering against the 4 nearest texels (f, g, j, k).
    float3 fC = float3(ijfeR.z, ijfeG.z, ijfeB.z);
    float3 gC = float3(klhgR.w, klhgG.w, klhgB.w);
    float3 jC = float3(ijfeR.y, ijfeG.y, ijfeB.y);
    float3 kC = float3(klhgR.x, klhgG.x, klhgB.x);
    float3 min4 = min(min(fC, gC), min(jC, kC));
    float3 max4 = max(max(fC, gC), max(jC, kC));

    float3 aC = 0.0;
    float aW = 0.0;
    EasuTap(aC, aW, float2(0.0, -1.0) - pp, dir, len2, lob, clp, float3(bczzR.x, bczzG.x, bczzB.x)); // b
    EasuTap(aC, aW, float2(1.0, -1.0) - pp, dir, len2, lob, clp, float3(bczzR.y, bczzG.y, bczzB.y)); // c
    EasuTap(aC, aW, float2(-1.0, 1.0) - pp, dir, len2, lob, clp, float3(ijfeR.x, ijfeG.x, ijfeB.x)); // i
    EasuTap(aC, aW, float2(0.0, 1.0) - pp, dir, len2, lob, clp, jC);                                // j
    EasuTap(aC, aW, float2(0.0, 0.0) - pp, dir, len2, lob, clp, fC);                                // f
    EasuTap(aC, aW, float2(-1.0, 0.0) - pp, dir, len2, lob, clp, float3(ijfeR.w, ijfeG.w, ijfeB.w)); // e
    EasuTap(aC, aW, float2(1.0, 1.0) - pp, dir, len2, lob, clp, kC);                                // k
    EasuTap(aC, aW, float2(2.0, 1.0) - pp, dir, len2, lob, clp, float3(klhgR.y, klhgG.y, klhgB.y)); // l
    EasuTap(aC, aW, float2(2.0, 0.0) - pp, dir, len2, lob, clp, float3(klhgR.z, klhgG.z, klhgB.z)); // h
    EasuTap(aC, aW, float2(1.0, 0.0) - pp, dir, len2, lob, clp, gC);                                // g
    EasuTap(aC, aW, float2(1.0, 2.0) - pp, dir, len2, lob, clp, float3(zzonR.z, zzonG.z, zzonB.z)); // o
    EasuTap(aC, aW, float2(0.0, 2.0) - pp, dir, len2, lob, clp, float3(zzonR.w, zzonG.w, zzonB.w)); // n
    return float4(min(max4, max(min4, aC / aW)), 1.0);
}

// ---- RCAS ------------------------------------------------------------------------------------------------------------

// The limit of natural-looking sharpening (FSR_RCAS_LIMIT).
static const float RcasLimit = 0.25 - 1.0 / 16.0;

float4 PS_Rcas(FullscreenOut i) : SV_Target0
{
    // 3×3 cross:   b
    //            d e f
    //              h
    float3 b = Source.SampleLevel(SourceSampler, i.Uv, 0, int2(0, -1)).rgb;
    float3 d = Source.SampleLevel(SourceSampler, i.Uv, 0, int2(-1, 0)).rgb;
    float3 e = Source.SampleLevel(SourceSampler, i.Uv, 0).rgb;
    float3 f = Source.SampleLevel(SourceSampler, i.Uv, 0, int2(1, 0)).rgb;
    float3 h = Source.SampleLevel(SourceSampler, i.Uv, 0, int2(0, 1)).rgb;

    float3 mn4 = min(min(b, d), min(f, h));
    float3 mx4 = max(max(b, d), max(f, h));
    // The lobe weight at which each channel would leave {0..1}, the gentler of the two, limited and scaled.
    float3 hitMin = min(mn4, e) / max(4.0 * mx4, 1.0e-30);
    float3 hitMax = (1.0 - max(mx4, e)) / (4.0 * mn4 - 4.0);
    float3 lobeRgb = max(-hitMin, hitMax);
    float lobe = max(-RcasLimit, min(max(lobeRgb.r, max(lobeRgb.g, lobeRgb.b)), 0.0)) * RcasSharpness;
    float3 c = (lobe * (b + d + f + h) + e) / (4.0 * lobe + 1.0);
    return float4(Expand(saturate(c)), 1.0);
}

technique Easu { pass P0 { VertexShader = compile vs_6_0 VS_Fullscreen(); PixelShader = compile ps_6_0 PS_Easu(); } }
technique Rcas { pass P0 { VertexShader = compile vs_6_0 VS_Fullscreen(); PixelShader = compile ps_6_0 PS_Rcas(); } }
