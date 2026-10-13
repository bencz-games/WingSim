// Scene lighting shared by every lit shader (aircraft, ground, runway): sun shadows (cascaded shadow
// maps with contact-hardening soft shadows), image-based lighting from the live sky (L2 SH irradiance +
// GGX-prefiltered specular with multiple-scattering compensation), screen-space ambient occlusion
// (GTAO), cloud shadows and the "lit ground" seen from below. All parameters are uploaded by
// Graphics/Lighting/LightingUniforms.cs through SceneUniforms; a renderer only has to include this
// file and call ShadeSurface. Units follow Common.fxh: pre-exposed photometric radiance.
//
// Direct sunlight is the only term that is shadowed; ambient light comes from the IBL and is occluded
// by AO only (never by the shadow map), which is what keeps shadowed areas sky-lit and blue-ish.
//
// Uniforms deliberately avoid matrices in pixel shaders: MojoShader compacts the registers of a partly
// used matrix and MonoGame then uploads every later constant into the wrong slot (see Celestial.fx).
#include "Common.fxh"
#include "CloudsShadow.fxh"

// ---- Screen mapping --------------------------------------------------------------------------------
// Columns of ViewProj as rows: clip.x = dot(float4(p, 1), ScreenRowX), etc.
float4 ScreenRowX;
float4 ScreenRowY;
float4 ScreenRowW;
float2 LightScreenSize;   // scene target size, pixels

float2 ScreenUv(float3 p)
{
    float4 p4 = float4(p, 1.0);
    float w = dot(p4, ScreenRowW);
    return float2(dot(p4, ScreenRowX) / w * 0.5 + 0.5, 0.5 - dot(p4, ScreenRowY) / w * 0.5);
}

// Interleaved gradient noise (Jimenez 2014): per-pixel rotation for the shadow filter kernels.
float InterleavedGradientNoise(float2 pixel)
{
    return frac(52.9829189 * frac(dot(pixel, float2(0.06711056, 0.00583715))));
}

// ---- Octahedral environment mapping (render-space y is the pole; see Lighting/Octahedral.cs) -------
float2 OctSignNotZero(float2 v)
{
    return float2(v.x >= 0.0 ? 1.0 : -1.0, v.y >= 0.0 ? 1.0 : -1.0);
}

float2 OctEncode(float3 d)
{
    float2 p = d.xz / (abs(d.x) + abs(d.y) + abs(d.z));
    if (d.y < 0.0)
        p = (1.0 - abs(p.yx)) * OctSignNotZero(p);
    return p * 0.5 + 0.5;
}

float3 OctDecode(float2 uv)
{
    float2 p = uv * 2.0 - 1.0;
    float y = 1.0 - abs(p.x) - abs(p.y);
    if (y < 0.0)
        p = (1.0 - abs(p.yx)) * OctSignNotZero(p);
    return normalize(float3(p.x, y, p.y));
}

// ---- Cascaded sun shadows --------------------------------------------------------------------------
// Focus cascade: an orthographic map fitted tightly around the aircraft (≈2 cm texels), used wherever a
// receiver projects inside it, which by construction includes the aircraft's whole shadow on the
// ground. View cascades: practical-split, sphere-fitted, texel-snapped maps of the view frustum for every
// other caster. Depth is stored as 0..1 along the light (R32F colour targets; DesktopGL has no depth
// textures in MonoGame). Each cascade maps a camera-relative position p to (u, v, depth) with three rows.
texture CsmFocusMap;
sampler CsmFocusSampler : register(s6) = sampler_state
{
    Texture = <CsmFocusMap>;
    MinFilter = Point; MagFilter = Point; MipFilter = None;
    AddressU = Clamp; AddressV = Clamp;
};
texture CsmViewMap;
sampler CsmViewSampler : register(s7) = sampler_state
{
    Texture = <CsmViewMap>;
    MinFilter = Point; MagFilter = Point; MipFilter = None;
    AddressU = Clamp; AddressV = Clamp;
};

float4 CsmFocusU;
float4 CsmFocusV;
float4 CsmFocusZ;
float4 CsmFocusParams;     // x: texel size (m), y: depth range (m), z: 1 / map size, w: enabled
// Separate vectors rather than arrays: MonoGame overflows arrays the compiler trimmed.
float4 CsmViewU0, CsmViewU1, CsmViewU2;
float4 CsmViewV0, CsmViewV1, CsmViewV2;
float4 CsmViewZ0, CsmViewZ1, CsmViewZ2;
float4 CsmViewParams0, CsmViewParams1, CsmViewParams2; // x: texel (m), y: depth range (m), z: 1 / tile size, w: far split (view depth, m)
float4 CsmSettings;        // x: tan(sun angular radius), y: view cascades enabled, z: max blocker search (texels)
float3 ShadowLightDirection; // unit vector towards the light the maps were rendered for (sun, or Moon at night)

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

// Normal-offset receiver position: pushes the lookup off the surface by a slope-dependent number of
// texels, which removes acne without the light leaks of a large constant depth bias (Holbert 2011).
float3 ShadowOffsetPosition(float3 p, float3 ng, float nl, float texel)
{
    float sinL = sqrt(saturate(1.0 - nl * nl));
    return p + ng * texel * (0.5 + 1.5 * sinL);
}

// Contact-hardening filter for the focus cascade (PCSS, Fernando 2005) with the physical sun: the
// penumbra width is (receiver − blocker distance) · tan(angular radius), so the wing root shadow on the
// fuselage is crisp and the tail shadow on the runway at sunset is metres wide.
float FocusShadow(float3 p, float3 ng, float nl, float rotation)
{
    float texel = CsmFocusParams.x;
    float range = CsmFocusParams.y;
    float3 q = ShadowOffsetPosition(p, ng, nl, texel);
    float4 q4 = float4(q, 1.0);
    float2 uv = float2(dot(q4, CsmFocusU), dot(q4, CsmFocusV));
    if (CsmFocusParams.w < 0.5 || any(abs(uv - 0.5) > 0.5))
        return 1.0;
    float z = dot(q4, CsmFocusZ);
    // Slope-scaled depth bias (one texel of depth at grazing incidence, capped).
    float tanL = sqrt(saturate(1.0 - nl * nl)) / max(nl, 0.25);
    float zr = z - texel * (0.6 + 1.2 * tanL) / range;
    float2 cs = float2(cos(rotation), sin(rotation));

    // Blocker search over the largest penumbra this receiver can have.
    float search = clamp(z * range * CsmSettings.x / texel, 2.0, CsmSettings.z) * CsmFocusParams.z;
    float blockerSum = 0.0, blockers = 0.0;
    [unroll] for (int i = 0; i < 8; i++)
    {
        float d = tex2Dlod(CsmFocusSampler, float4(uv + RotateTap(Vogel8[i], cs) * search, 0, 0)).r;
        if (d < zr)
        {
            blockerSum += d;
            blockers += 1.0;
        }
    }
    if (blockers < 0.5)
        return 1.0;
    // Every search tap occluded: the (smaller) filter region is in the umbra too.
    if (blockers > 7.5)
        return 0.0;

    float penumbra = (zr - blockerSum / blockers) * range * CsmSettings.x / texel; // texels (half width)
    // At least 1.5 texels: below that the 2 cm texels show as stair steps in close-ups (cockpit).
    float radius = clamp(penumbra, 1.5, CsmSettings.z) * CsmFocusParams.z;
    float lit = 0.0;
#ifdef FOCUS_FILTER_8
    // 8 filter taps (Pavement.fx): the tap rotation varies per pixel (interleaved gradient noise) and TAA blends neighbours.
    [unroll] for (int k = 0; k < 8; k++)
    {
        float d = tex2Dlod(CsmFocusSampler, float4(uv + RotateTap(Vogel8[k], cs) * radius, 0, 0)).r;
        lit += d < zr ? 0.0 : 1.0;
    }
    return lit / 8.0;
#else
    [unroll] for (int k = 0; k < 16; k++)
    {
        float d = tex2Dlod(CsmFocusSampler, float4(uv + RotateTap(Vogel16[k], cs) * radius, 0, 0)).r;
        lit += d < zr ? 0.0 : 1.0;
    }
    return lit / 16.0;
#endif
}

// View cascades: fixed 1.5-texel PCF (their casters are distant; the focus cascade does the close-ups).
float ViewShadow(float3 p, float3 ng, float nl, float viewDepth, float rotation)
{
    if (CsmSettings.y < 0.5 || viewDepth > CsmViewParams2.w)
        return 1.0;
    float4 U = CsmViewU2, V = CsmViewV2, Z = CsmViewZ2, P = CsmViewParams2;
    float tile = 2.0;
    if (viewDepth < CsmViewParams1.w)
    {
        U = CsmViewU1; V = CsmViewV1; Z = CsmViewZ1; P = CsmViewParams1;
        tile = 1.0;
    }
    if (viewDepth < CsmViewParams0.w)
    {
        U = CsmViewU0; V = CsmViewV0; Z = CsmViewZ0; P = CsmViewParams0;
        tile = 0.0;
    }
    float3 q = ShadowOffsetPosition(p, ng, nl, P.x);
    float4 q4 = float4(q, 1.0);
    float2 uv = float2(dot(q4, U), dot(q4, V));
    if (any(abs(uv - 0.5) > 0.5))
        return 1.0;
    float tanL = sqrt(saturate(1.0 - nl * nl)) / max(nl, 0.25);
    float zr = dot(q4, Z) - P.x * (0.6 + 1.2 * tanL) / P.y;
    float2 cs = float2(cos(rotation), sin(rotation));
    float lit = 0.0;
    [unroll] for (int i = 0; i < 8; i++)
    {
        float2 t = clamp(uv + RotateTap(Vogel8[i], cs) * 1.5 * P.z, 0.5 * P.z, 1.0 - 0.5 * P.z);
        float d = tex2Dlod(CsmViewSampler, float4((tile + t.x) / 3.0, t.y, 0, 0)).r;
        lit += d < zr ? 0.0 : 1.0;
    }
    return lit / 8.0;
}

// Visibility of the shadow-casting light (the sun by day, the Moon at night) at camera-relative p.
float LightVisibility(float3 p, float3 ng, float nl, float viewDepth, float2 pixel)
{
    float rotation = InterleavedGradientNoise(pixel) * 6.2831853;
    float focus = FocusShadow(p, ng, nl, rotation);
    return min(focus, ViewShadow(p, ng, nl, viewDepth, rotation));
}

// ---- Ground seen from below ------------------------------------------------------------------------
// The IBL's lower hemisphere is the sunlit ground. Under the wings and in the wheel wells most of that
// ground is in the aircraft's own shadow, so the ground term is attenuated by the shadow of the ground
// point the surface faces (focus cascade, 4 taps) and by the cloud shadow there. A single point stands
// for the whole visible ground patch: good near the ground, where the aircraft shadow dominates it.
float4 GroundBounce;        // x: ground height (camera-relative y, m), y: enabled
float3 GroundShadowFactor;  // radiance left on shadowed ground relative to lit ground, per channel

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
    float4 q4 = float4(q, 1.0);
    float2 uv = float2(dot(q4, CsmFocusU), dot(q4, CsmFocusV));
    if (CsmFocusParams.w > 0.5 && all(abs(uv - 0.5) < 0.5))
    {
        float z = dot(q4, CsmFocusZ) - 0.02 / CsmFocusParams.y;
        float radius = 0.35 * h / CsmFocusParams.x * CsmFocusParams.z;
        lit = 0.0;
        [unroll] for (int i = 0; i < 4; i++)
        {
            float d = tex2Dlod(CsmFocusSampler, float4(uv + Vogel8[i * 2 + 1] * radius, 0, 0)).r;
            lit += d < z ? 0.0 : 0.25;
        }
    }
    // Cloud shadow on that ground point; from high up the surface sees kilometres of ground, whose
    // mean cloud shadowing a point lookup cannot represent, so fade it out with height.
    lit *= lerp(CloudShadow(q), 1.0, saturate(h / 100.0));
    return lerp(GroundShadowFactor, 1.0, lit);
}

// ---- Image-based lighting --------------------------------------------------------------------------
// Specular: octahedral atlas of the environment prefiltered for 5 roughness levels (r = level / 4):
// level k is a (128 / 2^k)² tile at x = 256 − 256 / 2^k of a 256 × 128 texture (EnvironmentLighting.cs).
texture IblSpecularMap;
sampler IblSpecularSampler : register(s8) = sampler_state
{
    Texture = <IblSpecularMap>;
    MinFilter = Linear; MagFilter = Linear; MipFilter = None;
    AddressU = Clamp; AddressV = Clamp;
};
// Split-sum DFG table: x = n·v, y = perceptual roughness → (A, B), directional albedo = F0·A + B.
texture IblDfgLut;
sampler IblDfgSampler : register(s9) = sampler_state
{
    Texture = <IblDfgLut>;
    MinFilter = Linear; MagFilter = Linear; MipFilter = None;
    AddressU = Clamp; AddressV = Clamp;
};

// Irradiance SH (cosine-convolved, pre-exposed) of the sky + haze and of the haze-attenuated lit ground.
float3 IblShSky0, IblShSky1, IblShSky2, IblShSky3, IblShSky4, IblShSky5, IblShSky6, IblShSky7, IblShSky8;
float3 IblShGround0, IblShGround1, IblShGround2, IblShGround3, IblShGround4, IblShGround5, IblShGround6, IblShGround7, IblShGround8;
float4 IblParams;        // x: specular map scale (pre-exposure now / at build), y: enabled

static const float IblLevels = 4.0;   // last level index
static const float DfgSize = 32.0;

float3 ShIrradiance(float3 c0, float3 c1, float3 c2, float3 c3, float3 c4, float3 c5, float3 c6, float3 c7, float3 c8, float3 n)
{
    // Same basis order and constants as Lighting/SphericalHarmonics.cs.
    return c0 * 0.282095
         + c1 * (0.488603 * n.y) + c2 * (0.488603 * n.z) + c3 * (0.488603 * n.x)
         + c4 * (1.092548 * n.x * n.y) + c5 * (1.092548 * n.y * n.z)
         + c6 * (0.315392 * (3.0 * n.z * n.z - 1.0))
         + c7 * (1.092548 * n.x * n.z) + c8 * (0.546274 * (n.x * n.x - n.y * n.y));
}

float3 SkyIrradiance(float3 n)
{
    return ShIrradiance(IblShSky0, IblShSky1, IblShSky2, IblShSky3, IblShSky4, IblShSky5, IblShSky6, IblShSky7, IblShSky8, n);
}

float3 GroundIrradiance(float3 n)
{
    return ShIrradiance(IblShGround0, IblShGround1, IblShGround2, IblShGround3, IblShGround4, IblShGround5, IblShGround6, IblShGround7, IblShGround8, n);
}

float3 IblTile(float2 oct, float level)
{
    float s = exp2(-level);
    float size = 128.0 * s;
    float2 texel = clamp(oct * size, 0.5, size - 0.5);
    float2 uv = float2((256.0 - 256.0 * s + texel.x) / 256.0, texel.y / 128.0);
    return tex2Dlod(IblSpecularSampler, float4(uv, 0, 0)).rgb;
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

float2 EnvDfg(float nv, float roughness)
{
    float2 uv = (float2(nv, roughness) * (DfgSize - 1.0) + 0.5) / DfgSize;
    return tex2Dlod(IblDfgSampler, float4(uv, 0, 0)).rg;
}

// ---- Ambient occlusion -----------------------------------------------------------------------------
// Half-resolution GTAO (Ao.fx), RG32F: x = visibility, y = view depth (m) of that half-res texel.
texture AoMap;
sampler AoSampler : register(s10) = sampler_state
{
    Texture = <AoMap>;
    MinFilter = Point; MagFilter = Point; MipFilter = None;
    AddressU = Clamp; AddressV = Clamp;
};
float4 AoParams;   // xy: AO map size, zw: 1 / size
float AoEnabled;   // 1: GTAO in x and pre-pass depth in y; 0.25: depth only (AO off); 0: no map

// Joint-bilateral upsampling: the four nearest half-res texels, bilinear weights damped by how far
// their depth is from this pixel's, so AO does not bleed across silhouettes.
float ScreenAmbientOcclusion(float2 uv, float viewDepth)
{
    if (AoEnabled < 0.5)
        return 1.0;
    float2 t = uv * AoParams.xy - 0.5;
    float2 f = frac(t);
    float2 base = (floor(t) + 0.5) * AoParams.zw;
    float2 s00 = tex2Dlod(AoSampler, float4(base, 0, 0)).rg;
    float2 s10 = tex2Dlod(AoSampler, float4(base + float2(AoParams.z, 0), 0, 0)).rg;
    float2 s01 = tex2Dlod(AoSampler, float4(base + float2(0, AoParams.w), 0, 0)).rg;
    float2 s11 = tex2Dlod(AoSampler, float4(base + AoParams.zw, 0, 0)).rg;
    float4 depths = float4(s00.y, s10.y, s01.y, s11.y);
    float4 bilinear = float4((1 - f.x) * (1 - f.y), f.x * (1 - f.y), (1 - f.x) * f.y, f.x * f.y);
    float4 w = bilinear * (1.0 / (1e-3 + abs(depths - viewDepth) / (0.03 * viewDepth))) + 1e-6;
    return dot(w, float4(s00.x, s10.x, s01.x, s11.x)) / dot(w, 1.0);
}

// Multiple-bounce approximation of the occluded light reflected by bright surroundings (Jimenez et
// al. 2016, "Practical Real-Time Strategies for Accurate Indirect Occlusion").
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

// ---- Local lights (workstream R5: aircraft exterior lights, later airport floodlights) ---------------
// A fixed budget chosen on the CPU (Graphics/Lights/LocalLightBudget.cs), uploaded by LightingUniforms.
// Each light is a point source with a two-lobe angular distribution about its axis,
//   I(c) = Color · (core.w·e^{a1 (c−1)} + spill.w·e^{a2 (c−1)}) · saturate((c − cosCutoff) · fade),
// inverse-square falloff (clamped inside the lens) and no shadow map: light reaches only surfaces whose
// geometric normal faces it, each lamp emits only into its own cone or hemisphere, and an optional shadow
// plane per lamp (the surface it is mounted on, the wing it shines across) darkens everything behind it.
// So a logo light paints the fin from its own side, never the ground under the stabilizer, and the upper
// beacon never lights the ground through the fuselage.
// The loop is unrolled with a dynamic exit: a dynamically indexed [loop] makes MojoShader address the
// whole constant file relatively, which cost ~4× more on a GTX 1050 Ti (≈ 6.5 ms vs 1.4 ms for 12 lights
// at 1600×900). Every element is read, so the compiler keeps the arrays whole (no trimmed uploads).
#ifndef MAX_LOCAL_LIGHTS
#define MAX_LOCAL_LIGHTS 12
#endif
float4 LocalLightPosition[MAX_LOCAL_LIGHTS];   // xyz camera-relative position (m), w source radius² (m²)
float4 LocalLightColor[MAX_LOCAL_LIGHTS];      // rgb peak intensity × PreExposure (cd), w cos(cutoff)
float4 LocalLightAxis[MAX_LOCAL_LIGHTS];       // xyz unit lobe axis, w core sharpness a1
float4 LocalLightLobe[MAX_LOCAL_LIGHTS];       // x core weight, y spill sharpness a2, z spill weight, w cutoff fade
float4 LocalLightClip[MAX_LOCAL_LIGHTS];       // shadow plane: xyz normal to the lit side, w offset; (0,0,0,1) = none
float LocalLightCount;

// ---- Local light shadow maps (Graphics/Lighting/LocalShadows.cs) ------------------------------------
// Only in shaders that define LOCAL_LIGHT_SHADOWS before including this file (Model.fx, Pavement.fx): the terrain
// shaders have no sampler left. Two of the local lights (apron floodlights over the aircraft, its own landing
// and taxi lamps) have a perspective map of the aircraft in a 2 × 1 atlas of 1024² tiles, depth (d − near)/(far − near)
// linear along the light's view axis; cleared texels (1) are lit whatever lies beyond the map's far plane. Each slot is
// three vectors (the constant file is full: the aircraft shader had room for two slots): the light's position and
// projection scale, its view axis and near plane, its right axis and depth scale.
#ifdef LOCAL_LIGHT_SHADOWS
texture LocalShadowMap;
sampler LocalShadowSampler : register(s12) = sampler_state
{
    Texture = <LocalShadowMap>;
    MinFilter = Point; MagFilter = Point; MipFilter = None;
    AddressU = Clamp; AddressV = Clamp;
};
float4 LocalShadowLights;        // xy: per slot, index of its light in the LocalLight arrays (−1 = unused); z: floodlight core sharpness
float4 LocalShadowSlots[6];      // per slot: (position, 1/tan(half angle)), (view axis, near), (right axis, 1/(far − near))
static const float LocalShadowTexel = 1.0 / 1024.0;   // LocalShadows.TileSize

// Visibility of slot s's light at p: normal-offset lookup, slope-scaled bias, 8-tap rotated PCF of 1.5 texels.
float LocalShadowSlot(int s, float3 p, float3 ng, float rotation)
{
    float4 A = LocalShadowSlots[s * 3], B = LocalShadowSlots[s * 3 + 1], C = LocalShadowSlots[s * 3 + 2];
    float d = dot(p - A.xyz, B.xyz);
    if (d <= B.w)
        return 1.0;
    float texel = 2.0 * LocalShadowTexel / A.w * d;   // texel footprint at this depth, m
    float3 q = p + ng * (1.5 * texel) - A.xyz;
    float dq = dot(q, B.xyz);
    float2 ndc = float2(dot(q, C.xyz), dot(q, cross(C.xyz, B.xyz))) * (A.w / dq);
    if (any(abs(ndc) > 0.995))
        return 1.0;
    float2 uv = float2(ndc.x, -ndc.y) * 0.5 + 0.5;
    float z = (dq - B.w - 1.5 * texel) * C.w;
    float2 cs = float2(cos(rotation), sin(rotation));
    float lit = 0.0;
    [unroll] for (int k = 0; k < 8; k++)
    {
        float2 t = clamp(uv + RotateTap(Vogel8[k], cs) * (1.5 * LocalShadowTexel), 0.5 * LocalShadowTexel, 1.0 - 0.5 * LocalShadowTexel);
        float stored = tex2Dlod(LocalShadowSampler, float4((s + t.x) * 0.5, t.y, 0, 0)).r;
        lit += (stored > 0.99999 || z <= stored) ? 1.0 : 0.0;
    }
    return lit / 8.0;
}

// Visibility of the slots' lights at p, for the local lights below `count` (the others are not shaded here); zw = 1.
float4 LocalShadowVisibility(float3 p, float3 ng, float count, float2 pixel)
{
    float4 vis = 1.0;
    [branch] if (max(LocalShadowLights.x, LocalShadowLights.y) < 0.0)
        return vis;   // no map this frame (by day, or no floodlight near)
    float rotation = InterleavedGradientNoise(pixel) * 6.2831853;
    [branch] if (LocalShadowLights.x >= 0.0 && LocalShadowLights.x < count) vis.x = LocalShadowSlot(0, p, ng, rotation);
    [branch] if (LocalShadowLights.y >= 0.0 && LocalShadowLights.y < count) vis.y = LocalShadowSlot(1, p, ng, rotation);
    return vis;
}

// Apron floodlights with a slot: xy their peak intensity (cd, not pre-exposed; 0 = not a floodlight), z cos(cutoff),
// w cutoff fade; the core sharpness is LocalShadowLights.z (FloodlightLobe). Their axis is the local vertical.
float4 LocalShadowFlood;

// Illuminance (lux) the shadowed apron floodlights do not deliver at ground point p: the pavement carries every mast's
// light per vertex and takes this back out. Evaluate after ShadeSurface (see Pavement.fx, Unity).
float FloodlightShadowLoss(float3 p)
{
    float loss = 0.0;
    [branch] if (LocalShadowFlood.x + LocalShadowFlood.y <= 0.0)
        return loss;   // no floodlight has a map
    float rotation = InterleavedGradientNoise(ScreenUv(p) * LightScreenSize) * 6.2831853;
    float3 ng = float3(0.0, 1.0, 0.0);
    [unroll] for (int s = 0; s < 2; s++)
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
                loss += e * (1.0 - LocalShadowSlot(s, p, ng, rotation));
        }
    }
    return loss;
}
#endif

void AddLocalLights(float3 p, float3 ng, float3 n, float3 v, float3 albedo, float3 f0, float metallic, float a, float count,
                    float4 shadow, inout float3 diffuse, inout float3 specular)
{
    [unroll] for (int i = 0; i < MAX_LOCAL_LIGHTS; i++)
    {
        [branch] if (i >= count)
            return;
        float4 position = LocalLightPosition[i];
        float4 colour = LocalLightColor[i];
        float4 axis = LocalLightAxis[i];
        float4 lobe = LocalLightLobe[i];
        float3 toLight = position.xyz - p;
        float d2 = dot(toLight, toLight);
        float3 l = toLight * rsqrt(max(d2, 1e-6));
        float c = -dot(l, axis.xyz);
        // Outside the cutoff cone the lobe is zero (the cutoff fade below): skip the rest. Exact, and most pixels
        // lie outside most beams (pavement by day: −0.12 ms of 2.3 on a GTX 1050 Ti).
        [branch] if (c <= colour.w)
            continue;
        float shape = lobe.x * exp(axis.w * (c - 1.0)) + lobe.z * exp(lobe.y * (c - 1.0));
        shape *= saturate((c - colour.w) * lobe.w);
        // Surfaces facing away from the lamp (geometric normal) receive nothing: no light through skins.
        float facing = saturate(dot(ng, l) * 16.0);
        float4 plane = LocalLightClip[i];
        facing *= saturate((dot(plane.xyz, p) + plane.w) * 20.0);   // 5 cm soft edge
#ifdef LOCAL_LIGHT_SHADOWS
        // Its shadow map, when it has one (LocalShadowVisibility).
        float2 slot = abs(LocalShadowLights.xy - i) < 0.5 ? 1.0 : 0.0;
        facing *= 1.0 + dot(slot, shadow.xy - 1.0);
#endif
        float3 illuminance = colour.rgb * (shape * facing / max(d2, position.w));
        // Most pixels lie outside most beams: skip the BRDF where the lamp adds less than ~1e-4 of
        // display white (illuminance is pre-exposed, so 1 ≈ the saturation level).
        [branch] if (dot(illuminance, float3(0.2126, 0.7152, 0.0722)) > 1e-4)
            AddDirectLight(l, illuminance, n, v, albedo, f0, metallic, a, diffuse, specular);
    }
}

// ---- Surface shading -------------------------------------------------------------------------------
// Sun visibility (shadow maps × cloud shadow) of the last ShadeSurface call, for layers shaded on top of it
// (Model.fx clear coat) without evaluating the soft shadow filter twice.
static float SurfaceSunVisibility = 1.0;
float LightingDebug;   // 0 off, 1 ambient occlusion, 2 direct-light visibility, 3 environment only, 4 aerial perspective

struct SurfaceLighting
{
    float3 Position;          // camera-relative render space, m
    float3 GeometricNormal;   // unit, facing the viewer: shadow normal offset and horizon occlusion
    float  ViewDepth;         // m (the linear-depth value)
    float  Occlusion;         // material ambient occlusion (1 = none)
    float  ScreenSpace;       // 1: apply GTAO (opaque pass), 0: not available (transparents)
    float  LocalLights;       // local lights to evaluate (LocalLightCount; fewer where a renderer knows they cannot reach)
    float  LocalShadowMaps;   // 1: read the local shadow maps (LOCAL_LIGHT_SHADOWS); a literal 0 compiles them out, for
                              // variants drawn only in frames without a map (Pavement.fx: by day the code cost 0.17 ms)
};

SurfaceLighting MakeSurfaceLighting(float3 position, float3 geometricNormal, float viewDepth)
{
    SurfaceLighting s;
    s.Position = position;
    s.GeometricNormal = geometricNormal;
    s.ViewDepth = viewDepth;
    s.Occlusion = 1.0;
    s.ScreenSpace = 1.0;
    s.LocalLights = LocalLightCount;
    s.LocalShadowMaps = 1.0;
    return s;
}

// Returns diffuse and specular radiance separately (glass needs them apart) and the environment
// specular albedo (for glass coverage). n is the shading normal, v the unit vector to the camera.
// ShadeSurface (below) with the GGX alpha already widened by SpecularAntiAliasedAlpha: for callers that shade inside
// a dynamic branch, where screen-space derivatives are not allowed (compute the alpha before the branch).
void ShadeSurfaceWithAlpha(float3 albedo, float metallic, float roughness, float a, float3 n, float3 v, SurfaceLighting s,
                           out float3 diffuse, out float3 specular, out float3 envFresnel)
{
    float3 f0 = lerp(float3(0.04, 0.04, 0.04), albedo, metallic);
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
        visibility = LightVisibility(s.Position, s.GeometricNormal, nlLight, s.ViewDepth, uv * LightScreenSize);
    float cloud = CloudShadow(s.Position);
    SurfaceSunVisibility = visibility * cloud;
    diffuse = 0;
    specular = 0;
    AddDirectLight(SunDirection, SunColor * (visibility * cloud), n, v, albedo, f0, metallic, a, diffuse, specular);
    AddDirectLight(MoonDirection, MoonColor * visibility, n, v, albedo, f0, metallic, a, diffuse, specular);
#ifdef LOCAL_LIGHT_SHADOWS
    float4 localShadow = 1.0;
    if (s.LocalShadowMaps > 0.5)
        localShadow = LocalShadowVisibility(s.Position, s.GeometricNormal, s.LocalLights, uv * LightScreenSize);
#else
    float4 localShadow = 1.0;
#endif
    AddLocalLights(s.Position, s.GeometricNormal, n, v, albedo, f0, metallic, a, s.LocalLights, localShadow, diffuse, specular);
    specular *= energy;

    // Ambient occlusion: material AO combined with GTAO, multi-bounce for the diffuse term.
    float ao = s.Occlusion;
    if (s.ScreenSpace > 0.5)
        ao = min(ao, ScreenAmbientOcclusion(uv, s.ViewDepth));
    float3 diffuseOcclusion = MultiBounceOcclusion(ao, diffuseColor);
    float specularOcclusion = SpecularOcclusion(nv, ao, roughness);

    // Diffuse IBL: sky + lit ground (shadowed where the aircraft hides the sun from it).
    float3 groundVisibility = GroundBounceVisibility(s.Position, n);
    float3 irradiance = max(SkyIrradiance(n) + GroundIrradiance(n) * groundVisibility, 0.0);
    float3 meanRadiance = irradiance / PI;
    float3 kD = diffuseColor * saturate(1.0 - fssEss - fmsEms);
    diffuse += kD * meanRadiance * diffuseOcclusion;

    // Specular IBL: prefiltered environment, ground part shadowed like the diffuse one, faded where the
    // reflected ray would leave through the geometric surface (horizon occlusion).
    float3 r = reflect(-v, n);
    float3 env = IblSpecular(r, roughness);
    env *= lerp(1.0, groundVisibility, smoothstep(0.02, -0.1, r.y));
    float horizon = saturate(1.0 + dot(r, s.GeometricNormal));
    horizon *= horizon;
    envFresnel = fssEss + fmsEms;
    specular += (fssEss * env + fmsEms * meanRadiance) * (specularOcclusion * horizon);

    // Debug views (LightingSettings.Debug): grey surfaces showing one term at sky-lit brightness.
    if (LightingDebug > 0.5 && LightingDebug < 3.5)
    {
        float3 grey = SkyAmbient * 2.0;
        float term = LightingDebug < 1.5 ? ao : LightingDebug < 2.5 ? visibility * cloud : 1.0;
        diffuse = LightingDebug < 2.5 ? grey * term : meanRadiance + IblSpecular(r, roughness) * envFresnel;
        specular = 0;
    }
}

void ShadeSurface(float3 albedo, float metallic, float roughness, float3 n, float3 v, SurfaceLighting s,
                  out float3 diffuse, out float3 specular, out float3 envFresnel)
{
    float a = SpecularAntiAliasedAlpha(n, max(roughness * roughness, 0.002));
    ShadeSurfaceWithAlpha(albedo, metallic, roughness, a, n, v, s, diffuse, specular, envFresnel);
}

// Debug view 4 (debug-haze): every lit surface becomes the same grey (sky-lit brightness) before the aerial
// perspective, so the image shows only what the atmosphere adds and removes. A near object must read as the
// plain grey above and below the horizon alike; distant ground fades into the horizon colour.
float3 DebugAerialPerspectiveInput(float3 radiance)
{
    return LightingDebug > 3.5 ? SkyAmbient * 2.0 : radiance;
}

// ---- Pass helpers for scene renderers ---------------------------------------------------------------
// Depth/normal pre-pass at half resolution (input of GTAO): every opaque technique needs a twin that
// writes these (COLOR0 R32F view depth in metres, COLOR1 RGBA8 render-space normal) and the log depth.
struct PrepassOutput
{
    float4 Depth  : COLOR0;
    float4 Normal : COLOR1;
    float  Z      : DEPTH0;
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
