// Scene lighting shared by every lit pass (aircraft, ground, runway, buildings): sun shadows (cascaded shadow maps with
// contact-hardening soft shadows), image-based lighting from the live sky (L2 SH irradiance + GGX-prefiltered specular
// with multiple-scattering compensation), screen-space ambient occlusion (GTAO), cloud shadows, the lit ground seen from
// below and the local lights. A pass only calls ShadeSurface. Units follow Core/Common.hlsli: pre-exposed photometric
// radiance.
//
// Direct light (sun, Moon, lamps) is the only shadowed term; ambient light comes from the IBL and is occluded by AO only
// (never by the shadow map), which keeps shadowed areas sky-lit and blue-ish.
//
// Requires, declared before inclusion: FRAME_CONSTANTS, LIGHTING_CONSTANTS (+ LOCAL_SHADOW_CONSTANTS with
// LOCAL_LIGHT_SHADOWS), LIGHTING_RESOURCES (+ LOCAL_SHADOW_RESOURCES), and the cloud shadow (Atmosphere/CloudShadow).
#ifndef WINGSIM_LIGHTING_SHADING
#define WINGSIM_LIGHTING_SHADING

#include "Brdf.hlsli"
#include "../Core/Depth.hlsli"
#include "Octahedral.hlsli"

// ---- Screen mapping -----------------------------------------------------------------------------------------------
float2 ScreenUv(float3 p)
{
    float4 clip = mul(float4(p, 1.0), ScreenViewProj);
    return float2(clip.x / clip.w * 0.5 + 0.5, 0.5 - clip.y / clip.w * 0.5);
}

// Interleaved gradient noise (Jimenez 2014): per-pixel rotation of the shadow filter kernels.
float InterleavedGradientNoise(float2 pixel)
{
    return frac(52.9829189 * frac(dot(pixel, float2(0.06711056, 0.00583715))));
}

// ---- Cascaded sun shadows -----------------------------------------------------------------------------------------
// Focus cascade: an orthographic map fitted tightly around the aircraft (≈2 cm texels), used wherever a receiver
// projects inside it, which includes the aircraft's whole shadow on the ground. View cascades: practical-split,
// sphere-fitted, texel-snapped maps of the view frustum for every other caster, side by side in one atlas.

// Vogel disk (golden-angle spiral), radius 1: uniform area density, no clumping, cheap to rotate.
static const float2 Vogel16[16] =
{
    float2(0.1768, 0.0000), float2(-0.2258, 0.2068), float2(0.0346, -0.3938), float2(0.2846, 0.3712),
    float2(-0.5222, -0.0924), float2(0.4947, -0.3147), float2(-0.1655, 0.6155), float2(-0.3156, -0.6076),
    float2(0.6846, 0.2500), float2(-0.7123, 0.2940), float2(0.3434, -0.7337), float2(0.2537, 0.8089),
    float2(-0.7647, -0.4432), float2(0.8971, -0.1972), float2(-0.5475, 0.7788), float2(-0.1265, -0.9761),
};

static const float2 Vogel8[8] =
{
    float2(0.2500, 0.0000), float2(-0.3193, 0.2925), float2(0.0489, -0.5569), float2(0.4024, 0.5249),
    float2(-0.7385, -0.1306), float2(0.6996, -0.4450), float2(-0.2340, 0.8705), float2(-0.4463, -0.8593),
};

float2 RotateTap(float2 tap, float2 cs)
{
    return float2(tap.x * cs.x - tap.y * cs.y, tap.x * cs.y + tap.y * cs.x);
}

// Normal-offset receiver position: pushes the lookup off the surface by a slope-dependent number of texels, which
// removes acne without the light leaks of a large constant depth bias (Holbert 2011).
float3 ShadowOffsetPosition(float3 p, float3 ng, float nl, float texel)
{
    float sinL = sqrt(saturate(1.0 - nl * nl));
    return p + ng * texel * (0.5 + 1.5 * sinL);
}

static const float FocusNormalOffsetTexels = 3.0;

float FocusDepth(float2 uv)
{
    return CsmFocusMap.SampleLevel(CsmFocusSampler, uv, 0).r;
}

// The share of the focus map lit at uv for receiver depth zr, bilinear between the four texels around it (one gather):
// continuous in uv, so a filter of such taps is smooth without a per-pixel rotation.
float FocusLit(float2 uv, float zr)
{
    float2 t = uv / CsmFocusParams.z - 0.5;
    float2 f = frac(t);
    float4 d = CsmFocusMap.GatherRed(CsmFocusSampler, (floor(t) + 1.0) * CsmFocusParams.z);
    float4 lit = float4(d.x >= zr, d.y >= zr, d.z >= zr, d.w >= zr);   // gather: x (0,1), y (1,1), z (1,0), w (0,0)
    return lerp(lerp(lit.w, lit.z, f.x), lerp(lit.x, lit.y, f.x), f.y);
}

// Share of the per-pixel rotation of a filter of the given radius (texels). A disc of bilinear taps a few texels wide
// is smooth unrotated; the interleaved-gradient rotation (fixed per pixel, the TAA's jitter moves the surface under
// it, not the pattern) left a fixed dither over every narrow penumbra: the sun patch on the flight deck read as a
// checkered grid (owner, 2026-10-16; FECHA 4.11). Wide penumbrae (a tail's shadow on the runway at a low sun) keep it:
// unrotated, their sixteen taps would show as stacked copies of the edge.
float FilterRotationShare(float radiusTexels)
{
    return saturate((radiusTexels - 3.0) / 6.0);
}

// Contact-hardening filter for the focus cascade (PCSS, Fernando 2005) with the physical sun: the penumbra width is
// (receiver − blocker distance) · tan(angular radius), so the wing root shadow on the fuselage is crisp and the tail
// shadow on the runway at sunset is metres wide. filterTaps: 16, or 8 where the pass is cost-bound (pavement).
float FocusShadow(float3 p, float3 ng, float nl, float rotation, uint filterTaps)
{
    float texel = CsmFocusParams.x;
    float range = CsmFocusParams.y;
    // Normal offset of three texels' worth: one texel left shadow acne on the A320 flight deck, whose panels carry
    // coplanar overlay layers (labels, bezels) a few millimetres in front of them; the hatched acne slid with every
    // change of attitude (the map follows the aircraft unsnapped) and blinked frame to frame without TAA (owner's video,
    // 2026-10-14, SMAA: 1 950 ppm of blinking pixels on the sunlit knee panel; 4 texels: 205).
    float3 q = ShadowOffsetPosition(p, ng, nl, FocusNormalOffsetTexels * texel);
    float3 m = mul(float4(q, 1.0), CsmFocusTransform).xyz;
    float2 uv = m.xy;
    if (CsmFocusParams.w < 0.5 || any(abs(uv - 0.5) > 0.5))
        return 1.0;
    // Slope-scaled depth bias (one texel of depth at grazing incidence, capped).
    float tanL = sqrt(saturate(1.0 - nl * nl)) / max(nl, 0.25);
    float zr = m.z - texel * (0.6 + 1.2 * tanL) / range;

    // Blocker search over the largest penumbra this receiver can have (unrotated: it only sets the penumbra's width, and
    // a rotated search made that width, and the filter, vary from pixel to pixel).
    float search = clamp(m.z * range * CsmSettings.x / texel, 2.0, CsmSettings.z) * CsmFocusParams.z;
    float blockerSum = 0.0;
    uint blockers = 0;
    [unroll] for (uint i = 0; i < 8; i++)
    {
        float d = FocusDepth(uv + Vogel8[i] * search);
        if (d < zr)
        {
            blockerSum += d;
            blockers++;
        }
    }
    if (blockers == 0)
        return 1.0;
    // Every search tap occluded: the (smaller) filter region is in the umbra too.
    if (blockers == 8)
        return 0.0;

    float penumbra = (zr - blockerSum / blockers) * range * CsmSettings.x / texel; // texels (half width)
    // At least 1.5 texels: below that the 2 cm texels show as stair steps in close-ups (cockpit).
    float radiusTexels = clamp(penumbra, 1.5, CsmSettings.z);
    float radius = radiusTexels * CsmFocusParams.z;
    float angle = rotation * FilterRotationShare(radiusTexels);
    float2 cs = float2(cos(angle), sin(angle));
    float lit = 0.0;
    if (filterTaps == 8)
    {
        [unroll] for (uint k = 0; k < 8; k++)
            lit += FocusLit(uv + RotateTap(Vogel8[k], cs) * radius, zr);
        return lit / 8.0;
    }
    [unroll] for (uint k = 0; k < 16; k++)
        lit += FocusLit(uv + RotateTap(Vogel16[k], cs) * radius, zr);
    return lit / 16.0;
}

// View cascades: fixed 1.5-texel PCF of bilinear taps, unrotated (their casters are distant; the focus cascade does the
// close-ups). A per-pixel rotation of eight point taps left the dither of FilterRotationShare over every edge.
float ViewShadow(float3 p, float3 ng, float nl, float viewDepth)
{
    if (CsmSettings.y < 0.5 || viewDepth > CsmViewParams[2].w)
        return 1.0;
    uint tile = viewDepth < CsmViewParams[0].w ? 0 : viewDepth < CsmViewParams[1].w ? 1 : 2;
    float4 P = CsmViewParams[tile];
    float3 q = ShadowOffsetPosition(p, ng, nl, P.x);
    float3 m = mul(float4(q, 1.0), CsmViewTransform[tile]).xyz;
    if (any(abs(m.xy - 0.5) > 0.5))
        return 1.0;
    float tanL = sqrt(saturate(1.0 - nl * nl)) / max(nl, 0.25);
    float zr = m.z - P.x * (0.6 + 1.2 * tanL) / P.y;
    float size = 1.0 / P.z;   // tile texels per side
    float lit = 0.0;
    [unroll] for (uint i = 0; i < 8; i++)
    {
        // The gather's 2×2 texels stay inside this cascade's tile of the atlas.
        float2 t = clamp(m.xy + Vogel8[i] * 1.5 * P.z, P.z, 1.0 - P.z);
        float2 a = float2((tile + t.x) * size, t.y * size) - 0.5;
        float2 f = frac(a);
        float4 d = CsmViewMap.GatherRed(CsmViewSampler, (floor(a) + 1.0) / float2(3.0 * size, size));
        float4 l = float4(d.x >= zr, d.y >= zr, d.z >= zr, d.w >= zr);
        lit += lerp(lerp(l.w, l.z, f.x), lerp(l.x, l.y, f.x), f.y);
    }
    return lit / 8.0;
}

// Visibility of the shadow-casting light (the sun by day, the Moon at night) at camera-relative p.
float LightVisibility(float3 p, float3 ng, float nl, float viewDepth, float2 pixel, uint focusTaps)
{
    float rotation = InterleavedGradientNoise(pixel) * (2.0 * PI);
    return min(FocusShadow(p, ng, nl, rotation, focusTaps), ViewShadow(p, ng, nl, viewDepth));
}

// ---- Ground seen from below ---------------------------------------------------------------------------------------
// The IBL's lower hemisphere is the sunlit ground. Under the wings and in the wheel wells most of that ground is in the
// aircraft's own shadow, so the ground term is attenuated by the shadow of the ground point the surface faces (focus
// cascade, 4 taps) and by the cloud shadow there.
float3 GroundBounceVisibility(float3 p, float3 n)
{
    float3 g = n - float3(0.0, 1.0, 0.0);
    float len = length(g);
    float h = p.y - GroundBounce.x;
    if (GroundBounce.y < 0.5 || len < 0.2 || h < 0.02)
        return 1.0;
    g /= len;
    float3 q = p + g * (h / max(-g.y, 0.3));
    float lit = 1.0;
    float3 m = mul(float4(q, 1.0), CsmFocusTransform).xyz;
    if (CsmFocusParams.w > 0.5 && all(abs(m.xy - 0.5) < 0.5))
    {
        float z = m.z - 0.02 / CsmFocusParams.y;
        float radius = 0.35 * h / CsmFocusParams.x * CsmFocusParams.z;
        lit = 0.0;
        [unroll] for (uint i = 0; i < 4; i++)
            lit += FocusDepth(m.xy + Vogel8[i * 2 + 1] * radius) < z ? 0.0 : 0.25;
    }
    // Cloud shadow on that ground point; from high up the surface sees kilometres of ground, whose mean cloud
    // shadowing a point lookup cannot represent, so fade it out with height.
    lit *= lerp(CloudShadow(q), 1.0, saturate(h / 100.0));
    return lerp(GroundShadowFactor, 1.0, lit);
}

// ---- Image-based lighting -----------------------------------------------------------------------------------------
// Specular: octahedral atlas of the environment prefiltered for 5 roughness levels (r = level / 4): level k is a
// (128 / 2^k)² tile at x = 256 − 256 / 2^k of a 256 × 128 texture (EnvironmentLighting.cs).
static const float IblLevels = 4.0;   // last level index
static const float DfgSize = 32.0;

// Same basis order and constants as Lighting/SphericalHarmonics.cs.
float3 ShIrradiance(float4 c[9], float3 n)
{
    return c[0].xyz * 0.282095
         + c[1].xyz * (0.488603 * n.y) + c[2].xyz * (0.488603 * n.z) + c[3].xyz * (0.488603 * n.x)
         + c[4].xyz * (1.092548 * n.x * n.y) + c[5].xyz * (1.092548 * n.y * n.z)
         + c[6].xyz * (0.315392 * (3.0 * n.z * n.z - 1.0))
         + c[7].xyz * (1.092548 * n.x * n.z) + c[8].xyz * (0.546274 * (n.x * n.x - n.y * n.y));
}

float3 SkyIrradiance(float3 n)
{
    return ShIrradiance(IblShSky, n);
}

float3 GroundIrradiance(float3 n)
{
    return ShIrradiance(IblShGround, n);
}

float3 IblTile(float2 oct, float level)
{
    float s = exp2(-level);
    float size = 128.0 * s;
    float2 texel = clamp(oct * size, 0.5, size - 0.5);
    float2 uv = float2((256.0 - 256.0 * s + texel.x) / 256.0, texel.y / 128.0);
    return IblSpecularMap.SampleLevel(IblSpecularSampler, uv, 0).rgb;
}

// Prefiltered environment radiance along r for a perceptual roughness (two levels, blended).
float3 IblSpecular(float3 r, float roughness)
{
    float2 oct = OctEncode(r);
    float level = saturate(roughness) * IblLevels;
    float l0 = min(floor(level), IblLevels - 1.0);
    float3 a = IblTile(oct, l0);
    float3 b = IblTile(oct, l0 + 1.0);
    return lerp(a, b, saturate(level - l0)) * IblParams.x;
}

// Split-sum DFG table: x = n·v, y = perceptual roughness → (A, B), directional albedo = F0·A + B.
float2 EnvDfg(float nv, float roughness)
{
    float2 uv = (float2(nv, roughness) * (DfgSize - 1.0) + 0.5) / DfgSize;
    return IblDfgLut.SampleLevel(IblDfgSampler, uv, 0).rg;
}

// ---- Ambient occlusion --------------------------------------------------------------------------------------------
// Joint-bilateral upsampling of the half-resolution GTAO (Ao.fx): the four nearest half-res texels, bilinear weights
// damped by how far their depth is from this pixel's, so AO does not bleed across silhouettes.
float ScreenAmbientOcclusion(float2 uv, float viewDepth)
{
    if (AoEnabled < 0.5)
        return 1.0;
    float2 t = uv * AoParams.xy - 0.5;
    float2 f = frac(t);
    float2 base = (floor(t) + 0.5) * AoParams.zw;
    float2 s00 = AoMap.SampleLevel(AoSampler, base, 0).rg;
    float2 s10 = AoMap.SampleLevel(AoSampler, base + float2(AoParams.z, 0), 0).rg;
    float2 s01 = AoMap.SampleLevel(AoSampler, base + float2(0, AoParams.w), 0).rg;
    float2 s11 = AoMap.SampleLevel(AoSampler, base + AoParams.zw, 0).rg;
    float4 depths = float4(s00.y, s10.y, s01.y, s11.y);
    float4 bilinear = float4((1 - f.x) * (1 - f.y), f.x * (1 - f.y), (1 - f.x) * f.y, f.x * f.y);
    float4 w = bilinear * (1.0 / (1e-3 + abs(depths - viewDepth) / (0.03 * viewDepth))) + 1e-6;
    return dot(w, float4(s00.x, s10.x, s01.x, s11.x)) / dot(w, 1.0);
}

// Multiple-bounce approximation of the occluded light reflected by bright surroundings (Jimenez et al. 2016,
// "Practical Real-Time Strategies for Accurate Indirect Occlusion").
float3 MultiBounceOcclusion(float visibility, float3 albedo)
{
    float3 a = 2.0404 * albedo - 0.3324;
    float3 b = -4.7951 * albedo + 0.6417;
    float3 c = 2.7552 * albedo + 0.6903;
    float x = visibility;
    return max(x, ((x * a + b) * x + c) * x);
}

// Specular occlusion from AO (Lagarde & de Rousiers 2014, "Moving Frostbite to PBR").
float SpecularOcclusion(float nv, float ao, float roughness)
{
    return saturate(pow(abs(nv + ao), exp2(-16.0 * roughness - 1.0)) - 1.0 + ao);
}

// ---- Local light shadow maps (Graphics/Lighting/LocalShadows.cs) --------------------------------------------------
// Passes that define LOCAL_LIGHT_SHADOWS (the aircraft, the pavement): two of the local lights (apron floodlights over
// the aircraft, its own landing and taxi lamps) have a perspective map of the aircraft in a 2 × 1 atlas of 1024² tiles,
// depth (d − near)/(far − near) linear along the light's view axis; cleared texels (1) are lit.
#ifdef LOCAL_LIGHT_SHADOWS

// Visibility of slot s's light at p: normal-offset lookup, slope-scaled bias, rotated PCF of 1.5 texels, 8 taps or every
// other one of them (taps 4, where the pass is cost-bound: the pavement).
float LocalShadowSlot(uint s, float3 p, float3 ng, float rotation, uint taps)
{
    float4 A = LocalShadowSlots[s * 3], B = LocalShadowSlots[s * 3 + 1], C = LocalShadowSlots[s * 3 + 2];
    float d = dot(p - A.xyz, B.xyz);
    if (d <= B.w)
        return 1.0;
    float shadowTexel = LocalShadowLights.w;             // one texel of a tile (LightingSettings.LocalShadowSize)
    float texel = 2.0 * shadowTexel / A.w * d;           // texel footprint at this depth, m
    float3 q = p + ng * (1.5 * texel) - A.xyz;
    float dq = dot(q, B.xyz);
    float2 ndc = float2(dot(q, C.xyz), dot(q, cross(C.xyz, B.xyz))) * (A.w / dq);
    if (any(abs(ndc) > 0.995))
        return 1.0;
    float2 uv = float2(ndc.x, -ndc.y) * 0.5 + 0.5;
    float z = (dq - B.w - 1.5 * texel) * C.w;
    float2 cs = float2(cos(rotation), sin(rotation));
    uint lit = 0;
    uint step = taps < 8 ? 2u : 1u;
    [loop] for (uint k = 0; k < 8; k += step)
    {
        float2 t = clamp(uv + RotateTap(Vogel8[k], cs) * (1.5 * shadowTexel), 0.5 * shadowTexel, 1.0 - 0.5 * shadowTexel);
        float stored = LocalShadowMap.SampleLevel(LocalShadowSampler, float2((s + t.x) * 0.5, t.y), 0).r;
        lit += (stored > 0.99999 || z <= stored) ? 1u : 0u;
    }
    return lit * (float)step / 8.0;
}

// Illuminance (lux) the shadowed apron floodlights do not deliver at ground point p: the pavement carries every mast's
// light per vertex and takes this back out (Pavement.fx). Their axis is the local vertical.
float FloodlightShadowLoss(float3 p)
{
    float loss = 0.0;
    [branch] if (LocalShadowFlood.x + LocalShadowFlood.y <= 0.0)
        return loss;   // no floodlight has a map
    float rotation = InterleavedGradientNoise(ScreenUv(p) * LightScreenSize) * (2.0 * PI);
    float3 ng = float3(0.0, 1.0, 0.0);
    [unroll] for (uint s = 0; s < 2; s++)
    {
        [branch] if (LocalShadowLights[s] >= 0.0 && LocalShadowFlood[s] > 0.0)
        {
            float3 toLight = LocalShadowSlots[s * 3].xyz - p;
            float d2 = dot(toLight, toLight);
            float3 l = toLight * rsqrt(max(d2, 1e-6));
            float c = l.y;   // cosine from the mast's downward axis
            float shape = exp(LocalShadowLights.z * (c - 1.0)) * saturate((c - LocalShadowFlood.z) * LocalShadowFlood.w);
            float e = LocalShadowFlood[s] * shape * c / max(d2, 1.0);
            [branch] if (e > 0.01)
                loss += e * (1.0 - LocalShadowSlot(s, p, ng, rotation, 4u));
        }
    }
    return loss;
}
#endif

// ---- Local lights -------------------------------------------------------------------------------------------------
// Every light that can be seen, culled per 32-pixel screen tile on the GPU (Graphics/Lighting/LocalLightGrid,
// Passes/LightCull.fx): a pixel loops over the lights its tile's mask holds, read from the table in constants with a
// tile-uniform index. Each light is a point source with a two-lobe angular distribution about its axis,
// I(c) = Color · (core.w·e^{a1 (c−1)} + spill.w·e^{a2 (c−1)}) · saturate((c − cosCutoff) · fade), inverse-square falloff
// (clamped inside the lens) and an optional shadow plane per lamp (the surface it is mounted on, the wing it shines
// across). A lamp lights only surfaces whose geometric normal faces it, so a logo light paints the fin from its own side
// and the upper beacon never lights the ground through the fuselage.

// Bits of a mask word `w` (lights 24w … 24w + 23) that are below `limit`.
uint LocalLightWordMask(uint limit, uint w)
{
    uint below = (uint)clamp((int)limit - (int)(w * 24u), 0, 24);
    return (1u << below) - 1u;
}

// Mask words with light `id` set (none for a negative id).
uint2 LocalLightBit(float id)
{
    uint k = (uint)max(id, 0.0);
    uint bit = id < 0.0 ? 0u : 1u << (k % 24u);
    return k < 24u ? uint2(bit, 0u) : uint2(0u, bit);
}

// The lights of the table below `count` (the table lists lamps, then apron floodlights, then pool bounces, so a pass that
// must not see the last groups passes a smaller count) that reach the tile of `pixel` (render-target pixels): its opaque
// mask (the surfaces the pre-pass saw), or its glass mask (camera to the farthest surface) for surfaces the pre-pass does
// not hold. An interior surface (inside the pressure hull) receives only the lights with a shadow map: the hull casts into
// it and its glass does not, so they light it through the windows; the others would light it through the skin. With the
// cabin map (cabin) a lamp whose direction meets no window is skipped before its shadow map is filtered.
// shadowMaps: the lights with a local shadow map read it (LOCAL_LIGHT_SHADOWS); a literal false compiles it out.
void AddLocalLights(float3 p, float3 ng, float3 n, float3 v, float3 albedo, float3 f0, float metallic, float a, float count,
                    bool shadowMaps, bool glass, bool interior, bool cabin, uint shadowTaps, float2 pixel, inout float3 diffuse,
                    inout float3 specular)
{
    [branch] if (count < 0.5)
        return;
    uint2 tile = min((uint2)max(pixel / LocalLightGrid.y, 0.0), (uint2)LocalLightGrid.xz - 1u);
    uint index = tile.y * (uint)LocalLightGrid.x + tile.x;
    float4 masks = LocalLightData.SampleLevel(LocalLightSampler, (float2(index & 255u, index >> 8) + 0.5) / float2(256.0, LocalLightGrid.w), 0);
    uint limit = (uint)count;
    uint2 words = (uint2)(glass ? masks.zw : masks.xy) & uint2(LocalLightWordMask(limit, 0u), LocalLightWordMask(limit, 1u));
#ifdef LOCAL_LIGHT_SHADOWS
    if (interior)
        words &= shadowMaps ? LocalLightBit(LocalShadowLights.x) | LocalLightBit(LocalShadowLights.y) : 0u;
#else
    if (interior)
        words = 0u;
#endif
#ifdef LOCAL_LIGHT_SHADOWS
    float rotation = InterleavedGradientNoise(pixel) * (2.0 * PI);
#endif
    [loop] while (any(words != 0u))
    {
        // The lowest light left.
        uint id;
        [branch] if (words.x != 0u)
        {
            id = firstbitlow(words.x);
            words.x &= words.x - 1u;
        }
        else
        {
            id = 24u + firstbitlow(words.y);
            words.y &= words.y - 1u;
        }
        float4 position = LocalLightPosition[id];
        float4 colour = LocalLightColor[id];
        float4 axis = LocalLightAxis[id];
        float4 lobe = LocalLightLobe[id];
        float3 toLight = position.xyz - p;
        float d2 = dot(toLight, toLight);
        float3 l = toLight * rsqrt(max(d2, 1e-6));
        float c = -dot(l, axis.xyz);
        // Outside the cutoff cone the lobe is zero, and below the cut-off of the skip at the end at any angle (the peak over
        // the distance²): most pixels are one or the other for most lights.
        float peak = Luminance(colour.rgb) * (lobe.x + lobe.z);
        [branch] if (c <= colour.w || peak <= 1e-4 * max(d2, position.w))
            continue;
#ifdef CABIN_VISIBILITY
        // Inside the hull, a lamp whose direction meets no window lights nothing here: skip its shadow map's filtering.
        [branch] if (cabin && CabinCoarseVisibility(l) < 0.01)
            continue;
#endif
        float shape = lobe.x * exp(axis.w * (c - 1.0)) + lobe.z * exp(lobe.y * (c - 1.0));
        shape *= saturate((c - colour.w) * lobe.w);
        // Surfaces facing away from the lamp (geometric normal) receive nothing: no light through skins.
        float facing = saturate(dot(ng, l) * 16.0);
        float4 plane = LocalLightClip[id];
        facing *= saturate((dot(plane.xyz, p) + plane.w) * 20.0);   // 5 cm soft edge
#ifdef LOCAL_LIGHT_SHADOWS
        // Its shadow map, when it has one (LocalShadows).
        [branch] if (shadowMaps && facing > 0.0)
        {
            float lightId = (float)id;
            if (abs(LocalShadowLights.x - lightId) < 0.5) facing *= LocalShadowSlot(0, p, ng, rotation, shadowTaps);
            if (abs(LocalShadowLights.y - lightId) < 0.5) facing *= LocalShadowSlot(1, p, ng, rotation, shadowTaps);
        }
#endif
        float3 illuminance = colour.rgb * (shape * facing / max(d2, position.w));
        // Skip the BRDF where the lamp adds less than ~1e-4 of display white (illuminance is pre-exposed; the culling's
        // reach uses the same cut-off, LocalLightGrid.IlluminanceCutoff).
        [branch] if (Luminance(illuminance) > 1e-4)
            AddDirectLight(l, illuminance, n, v, albedo, f0, metallic, a, diffuse, specular);
    }
}

// ---- Surface shading ----------------------------------------------------------------------------------------------
struct SurfaceLighting
{
    float3 Position;          // camera-relative render space, m
    float3 GeometricNormal;   // unit, facing the viewer: shadow normal offset and horizon occlusion
    float ViewDepth;          // m (the linear-depth value)
    float Occlusion;          // material ambient occlusion (1 = none)
    bool ScreenSpace;         // apply GTAO (opaque pass); false where not available (transparents)
    float LocalLights;        // local lights to evaluate (LocalLightCount; fewer where a pass knows they cannot reach)
    bool Interior;            // inside the pressure hull: only the local lights with a shadow map (they cast the hull)
    bool Cabin;               // inside the hull with the cabin map (CABIN_VISIBILITY): environment light through the windows
    bool LocalShadowMaps;     // read the local shadow maps (LOCAL_LIGHT_SHADOWS); a literal false compiles them out
    uint FocusTaps;           // 16, or 8 where the pass is cost-bound (pavement; its local shadow maps take 4 taps then)
};

SurfaceLighting MakeSurfaceLighting(float3 position, float3 geometricNormal, float viewDepth)
{
    SurfaceLighting s;
    s.Position = position;
    s.GeometricNormal = geometricNormal;
    s.ViewDepth = viewDepth;
    s.Occlusion = 1.0;
    s.ScreenSpace = true;
    s.LocalLights = LocalLightCount;
    s.Interior = false;
    s.Cabin = false;
    s.LocalShadowMaps = true;
    s.FocusTaps = 16;
    return s;
}

struct ShadingResult
{
    float3 Diffuse;
    float3 Specular;
    float3 EnvFresnel;        // environment specular albedo (glass coverage)
    float SunVisibility;      // shadow maps × cloud shadow (layers shaded on top: clear coat)
};

// Diffuse and specular radiance kept apart (glass needs them apart). n is the shading normal, v the unit vector to the
// camera, a the GGX alpha already widened by SpecularAntiAliasedAlpha (computed in uniform control flow by the caller,
// so this can run inside a dynamic branch).
ShadingResult ShadeSurfaceWithAlpha(float3 albedo, float metallic, float roughness, float a, float3 n, float3 v, SurfaceLighting s)
{
    ShadingResult o;
    float3 f0 = lerp(0.04, albedo, metallic);
    float3 diffuseColor = albedo * (1.0 - metallic);
    float nv = max(dot(n, v), 1e-3);

    // Split-sum terms with multiple-scattering compensation (Fdez-Agüera 2019).
    float2 dfg = EnvDfg(nv, roughness);
    float3 fr = max(1.0 - roughness, f0) - f0;
    float3 kS = f0 + fr * pow(1.0 - nv, 5.0);
    float3 fssEss = kS * dfg.x + dfg.y;
    float ess = dfg.x + dfg.y;
    float ems = 1.0 - ess;
    float3 fAvg = f0 + (1.0 - f0) / 21.0;
    float3 fmsEms = ems * fssEss * fAvg / (1.0 - ems * fAvg);
    float3 energy = 1.0 + f0 * (1.0 / max(ess, 0.05) - 1.0);

    // Direct light: sun and Moon, shadowed by the cascades and the clouds.
    float2 uv = ScreenUv(s.Position);
    float nlLight = dot(s.GeometricNormal, ShadowLightDirection);
    float visibility = 0.0;
    if (nlLight > 0.0)
        visibility = LightVisibility(s.Position, s.GeometricNormal, nlLight, s.ViewDepth, uv * LightScreenSize, s.FocusTaps);
    float cloud = CloudShadow(s.Position);
    o.SunVisibility = visibility * cloud;
    o.Diffuse = 0;
    o.Specular = 0;
    AddDirectLight(SunDirection, SunColor * (visibility * cloud), n, v, albedo, f0, metallic, a, o.Diffuse, o.Specular);
    AddDirectLight(MoonDirection, MoonColor * visibility, n, v, albedo, f0, metallic, a, o.Diffuse, o.Specular);
    AddLocalLights(s.Position, s.GeometricNormal, n, v, albedo, f0, metallic, a, s.LocalLights, s.LocalShadowMaps, !s.ScreenSpace, s.Interior, s.Cabin,
                   s.FocusTaps < 16 ? 4u : 8u,
                   uv * LightScreenSize, o.Diffuse, o.Specular);
    o.Specular *= energy;

    // Ambient occlusion: material AO combined with GTAO, multi-bounce for the diffuse term.
    float ao = s.Occlusion;
    if (s.ScreenSpace)
        ao = min(ao, ScreenAmbientOcclusion(uv, s.ViewDepth));
    float3 diffuseOcclusion = MultiBounceOcclusion(ao, diffuseColor);
    float specularOcclusion = SpecularOcclusion(nv, ao, roughness);

    // Diffuse IBL: sky + lit ground (shadowed where the aircraft hides the sun from it).
    float3 groundVisibility = GroundBounceVisibility(s.Position, n);
    float3 irradiance = max(SkyIrradiance(n) + GroundIrradiance(n) * groundVisibility, 0.0);
    // Inside the hull the outdoors' light comes in through the windows only (Graphics/Models/CabinVisibility); what the hull
    // hides is replaced by the cabin's walls lit by what came in. The light entering is the mean outdoor irradiance plus
    // the sun through the windows when it is in their direction (half its normal illuminance on average over the panes'
    // tilt). Through windows that are the share V̄ of the cabin's surroundings it gives the walls E_in·V̄/(1 − V̄) on
    // average, and the walls (ρ ≈ 0.35, grey trim) return it with its interreflections, ρ / (1 − ρ (1 − V̄)):
    // E ≈ E_out·V(n) + (1 − V(n))·E_cabin (a room with an opening, the radiosity of one uniform wall).
    float specularCabin = 1.0;
    float3 cabinRadiance = 0.0;
#ifdef CABIN_VISIBILITY
    [branch] if (s.Cabin)
    {
        const float wallAlbedo = 0.35;
        float mean = CabinMeanVisibility();
        float3 meanOutdoor = max((IblShSky[0].xyz + IblShGround[0].xyz) * 0.282095, 0.0);
        float3 sunIn = SunColor * (0.5 * CabinSunVisibility() * CloudShadow(s.Position));
        float3 cabinIrradiance = (meanOutdoor + sunIn) * (wallAlbedo * mean / ((1.0 - mean) * (1.0 - wallAlbedo * (1.0 - mean))));
        cabinRadiance = cabinIrradiance / PI;
        float diffuseCabin = CabinDiffuseVisibility(n);
        irradiance = irradiance * diffuseCabin + (1.0 - diffuseCabin) * cabinIrradiance;
        specularCabin = CabinSpecularVisibility(reflect(-v, n), roughness);
    }
#endif
    float3 meanRadiance = irradiance / PI;
    float3 kD = diffuseColor * saturate(1.0 - fssEss - fmsEms);
    o.Diffuse += kD * meanRadiance * diffuseOcclusion;

    // Specular IBL: prefiltered environment, ground part shadowed like the diffuse one, faded where the reflected ray
    // would leave through the geometric surface (horizon occlusion).
    float3 r = reflect(-v, n);
    float3 env = IblSpecular(r, roughness);
    env *= lerp(1.0, groundVisibility, smoothstep(0.02, -0.1, r.y));
    env = env * specularCabin + (1.0 - specularCabin) * cabinRadiance;
    float horizon = saturate(1.0 + dot(r, s.GeometricNormal));
    horizon *= horizon;
    o.EnvFresnel = fssEss + fmsEms;
    o.Specular += (fssEss * env + fmsEms * meanRadiance) * (specularOcclusion * horizon);

    // Debug views (LightingSettings.Debug): grey surfaces showing one term at sky-lit brightness.
    uint debugView = (uint)(LightingDebug + 0.5);
    if (debugView >= 1 && debugView <= 3)
    {
        float3 grey = SkyAmbient * 2.0;
        float term = debugView == 1 ? ao : debugView == 2 ? visibility * cloud : 1.0;
        o.Diffuse = debugView <= 2 ? grey * term : meanRadiance + IblSpecular(r, roughness) * o.EnvFresnel;
        o.Specular = 0;
    }
    return o;
}

ShadingResult ShadeSurface(float3 albedo, float metallic, float roughness, float3 n, float3 v, SurfaceLighting s)
{
    float a = SpecularAntiAliasedAlpha(n, max(roughness * roughness, 0.002));
    return ShadeSurfaceWithAlpha(albedo, metallic, roughness, a, n, v, s);
}

// Debug view 4 (debug-haze): every lit surface becomes the same grey (sky-lit brightness) before the aerial
// perspective, so the image shows only what the atmosphere adds and removes.
float3 DebugAerialPerspectiveInput(float3 radiance)
{
    return LightingDebug > 3.5 ? SkyAmbient * 2.0 : radiance;
}

// ---- Pass helpers -------------------------------------------------------------------------------------------------
// Depth/normal pre-pass at half resolution (input of GTAO): SV_Target0 R32F view depth (m), SV_Target1 RGBA8
// render-space normal, and the log depth.
struct PrepassOutput
{
    float4 Depth : SV_Target0;
    float4 Normal : SV_Target1;
    float Z : SV_Depth;
};

PrepassOutput MakePrepassOutput(float viewDepth, float3 normal)
{
    PrepassOutput o;
    o.Depth = float4(viewDepth, 0, 0, 1);
    o.Normal = float4(normalize(normal) * 0.5 + 0.5, 1);
    o.Z = LogDepth(viewDepth);
    return o;
}

// Shadow casters write their light-space depth (0..1, the orthographic clip z) as colour.
float4 ShadowCasterColor(float depth01)
{
    return float4(depth01, 0, 0, 1);
}

#endif
