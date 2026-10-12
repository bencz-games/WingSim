// Shared code of the ground effects (Ground.fx: terrain, Pavement.fx: airport pavements): hashing and
// value noise, stochastic tiling, tangent frames, the lighting hook and the MRT output.
//
// Lighting goes through ONE entry point, ShadeGround() below (Lighting.fxh: shadow maps, IBL, GTAO);
// every ground pixel passes albedo, roughness, normal, view, AO, position and depth through it.
//
// Coordinates: render space is camera-relative (camera at the origin), Y up, X east, Z south.
//
// Textures: the material maps declare no sampler state; the renderers set anisotropic wrap sampling on
// the device (MonoGame applies an effect's sampler_state over the device state, so declaring one would
// disable anisotropy). Registers: Lighting.fxh pins s6–s10; Material.fxh's s0–s5 are compiled out in
// Pavement.fx (MATERIAL_NO_SAMPLERS) and unused in Ground.fx; the compiler packs the ground samplers,
// the two sky tables and the cloud shadow into the remaining slots. Both effects use all 16 of ps_3_0.
//
// Constant registers are just as tight: Lighting.fxh's uniforms (CSM, SH, 12 local lights) take ~130 of
// the 224, so these shaders keep their literals few (land-cover colours come from a palette texture,
// runway markings from a distance-field atlas). Check the max ps_c index after edits.
#ifndef GROUND_COMMON_FXH
#define GROUND_COMMON_FXH
#include "Lighting.fxh"   // Common.fxh, shadows, IBL, GTAO

float4x4 ViewProj;
float PixelAngleGround;      // rad per pixel (screen centre), for pattern anti-aliasing

#define GROUND_SAMPLER(name) texture name##Texture; sampler name##Sampler = sampler_state { Texture = <name##Texture>; };

// sRGB → linear for the photoscan albedos (Hoffmann's cubic fit, < 0.2 % error; cheaper than the exact
// curve of Material.fxh, and filtering already happens in sRGB on DesktopGL).
float3 SrgbToLinearFast(float3 c)
{
    return c * (c * (c * 0.305306011 + 0.682171111) + 0.012522878);
}

// ---- Hashing and noise ----------------------------------------------------------------------------
// "Hash without sine" (Hoskins 2014): stable for the moderate lattice coordinates used here.
float Hash12(float2 p)
{
    float3 p3 = frac(float3(p.xyx) * 0.1031);
    p3 += dot(p3, p3.yzx + 33.33);
    return frac((p3.x + p3.y) * p3.z);
}

float2 Hash22(float2 p)
{
    float3 p3 = frac(float3(p.xyx) * float3(0.1031, 0.1030, 0.0973));
    p3 += dot(p3, p3.yzx + 33.33);
    return frac((p3.xx + p3.yz) * p3.zy);
}

// Value noise from a 256² RGBA texture of independent random lattices (GroundTextures.CreateNoise):
// one bilinear read gives four noises, against ~16 hashes for four procedural ones. The lattice repeats
// every 256 cells, so a world-anchored pattern stays seamless over a CPU wrap that is a multiple of
// 256 cells (Ground.fx picks its cell sizes accordingly). Explicit LOD 0: no gradients needed, so it is
// safe inside branches; callers fade the octaves that fall below the pixel footprint.
texture NoiseTexture;
sampler NoiseSampler = sampler_state
{
    Texture = <NoiseTexture>;
    MinFilter = Linear; MagFilter = Linear; MipFilter = None;
    AddressU = Wrap; AddressV = Wrap;
};

// Four smooth (C1, smoothstep-interpolated) value noises in [0, 1] at lattice coordinate x (cells).
float4 Noise4(float2 x)
{
    float2 i = floor(x);
    float2 f = x - i;
    f = f * f * (3.0 - 2.0 * f);
    return tex2Dlod(NoiseSampler, float4((i + f + 0.5) / 256.0, 0, 0));
}

// Four random numbers in [0, 1] for an integer lattice cell.
float4 Cell4(float2 cell)
{
    return tex2Dlod(NoiseSampler, float4((cell + 0.5) / 256.0, 0, 0));
}

// Single smooth value noise (first channel), any scale: for patterns that need not tile over a wrap.
float Noise(float2 x)
{
    return Noise4(x).x;
}

// ---- Anti-aliased marking primitives --------------------------------------------------------------
// Box-filtered rectangle: coverage of [lo, hi] (per axis) over a pixel footprint fw (per axis).
float Box(float2 p, float2 lo, float2 hi, float2 fw)
{
    float2 w = max(fw, 1e-4);
    float2 a = saturate((p - lo) / w + 0.5);
    float2 b = saturate((hi - p) / w + 0.5);
    return a.x * a.y * b.x * b.y;
}

// Integral of a unit square wave (on for the first `duty` of each period): box-filtered stripes.
float StripeIntegral(float x, float duty)
{
    return floor(x) * duty + min(frac(x), duty);
}

float Stripes(float x, float fw, float duty)
{
    float h = max(fw * 0.5, 1e-4);
    return (StripeIntegral(x + h, duty) - StripeIntegral(x - h, duty)) / (2.0 * h);
}

float3 UnpackNormal(float3 t)
{
    float2 xy = t.xy * 2.0 - 1.0;
    return float3(xy, sqrt(saturate(1.0 - dot(xy, xy))));
}

// Tangent-space normal → render space. Texture u runs east (+X), v runs south (+Z), so the map's +Y
// ("image up", OpenGL convention) points north (−Z).
float3 TangentToWorld(float3 nTs, float strength)
{
    nTs.xy *= strength;
    return normalize(float3(nTs.x, nTs.z, -nTs.y));
}

// Stochastic tiling (Quilez 2017, "texture repetition", technique 3): a smooth noise picks a virtual
// tile index; the texture is read at two random offsets and blended, with the blend sharpened by the
// colour difference so no ghosting appears. Two reads per map instead of the three of hex-tiling
// (Mikkelsen 2022); explicit gradients avoid seams where the offsets change.
struct NoTile
{
    float2 UvA;
    float2 UvB;
    float2 Dx;
    float2 Dy;
    float Blend;   // raw fraction before the colour-aware sharpening
};

// uv: texture coordinates; index: smooth noise in [0, 1]; dx, dy: screen derivatives of uv, taken by the
// caller in uniform control flow (derivatives inside divergent branches are undefined).
NoTile MakeNoTile(float2 uv, float index, float2 dx, float2 dy)
{
    NoTile t;
    float l = index * 8.0;
    float ia = floor(l);
    t.Blend = l - ia;
    t.UvA = uv + Hash22(float2(ia, 17.0));
    t.UvB = uv + Hash22(float2(ia + 1.0, 17.0));
    t.Dx = dx;
    t.Dy = dy;
    return t;
}

float NoTileWeight(NoTile t, float3 a, float3 b)
{
    float diff = dot(a - b, float3(1, 1, 1));
    return smoothstep(0.2, 0.8, t.Blend - 0.1 * diff);
}

float4 SampleA(sampler s, NoTile t) { return tex2Dgrad(s, t.UvA, t.Dx, t.Dy); }
float4 SampleB(sampler s, NoTile t) { return tex2Dgrad(s, t.UvB, t.Dx, t.Dy); }

// Pixel footprint on the ground along two horizontal axes (render xz unit vectors), m: the screen-space
// derivative widths, computed from the view geometry instead of fwidth. The derivative instructions of
// this long shader were rematerialised inside branches by the compiler and came back garbage there.
// Pixel footprint (m) along two ground axes from the screen derivatives of the plan position: the exact
// anisotropic footprint, the extent of the pixel's parallelogram on each axis. At grazing incidence a pixel
// covers a metre across the view and hundreds of metres along it (a taxiway 2 km away seen from 5 m up),
// beyond GroundFootprint's 50:1 limit; a line filtered with too small a footprint aliases into dashes that
// change with every jitter offset. The plan coordinates are continuous across pavement elements, so the
// derivatives hold at element seams too.
float2 PlanFootprint(float2 dPlanX, float2 dPlanY, float2 axisA, float2 axisB)
{
    return max(float2(abs(dot(dPlanX, axisA)) + abs(dot(dPlanY, axisA)),
                      abs(dot(dPlanX, axisB)) + abs(dot(dPlanY, axisB))), 1e-3);
}

float2 GroundFootprint(float3 rel, float dist, float2 axisA, float2 axisB)
{
    float2 h = -rel.xz / max(length(rel.xz), 1e-3);         // horizontal direction to the camera
    float2 p = float2(-h.y, h.x);
    float along = dist * PixelAngleGround / max(abs(rel.y) / dist, 0.02);
    float across = dist * PixelAngleGround;
    return float2(abs(dot(axisA, h)) * along + abs(dot(axisA, p)) * across,
                  abs(dot(axisB, h)) * along + abs(dot(axisB, p)) * across);
}

// ---- Lighting -------------------------------------------------------------------------------------
// The only place ground surfaces are lit: Lighting.fxh's ShadeSurface (cascaded sun shadows with cloud
// shadow, SH + prefiltered IBL, GTAO). The geometric normal is the local vertical (the curvature over a
// pixel is negligible); ao is the material occlusion, combined with GTAO there, indirect light only.
float3 ShadeGround(float3 albedo, float roughness, float3 n, float3 v, float ao, float3 worldPos, float viewDepth)
{
    SurfaceLighting lighting = MakeSurfaceLighting(worldPos, float3(0, 1, 0), viewDepth);
    lighting.Occlusion = ao;
    float3 diffuse, specular, envFresnel;
    ShadeSurface(albedo, 0.0, roughness, n, v, lighting, diffuse, specular, envFresnel);
    return diffuse + specular;
}

// The same for a unit albedo: the diffuse response of a white surface and the specular, so the caller
// can apply its albedo after the call (dielectric: the specular does not depend on the albedo; the
// multi-bounce AO is taken at albedo 1, a < 2 % difference for ground albedos).
void ShadeGroundSplit(float roughness, float3 n, float3 v, float ao, float3 worldPos, float viewDepth,
                      out float3 diffuseUnit, out float3 specular)
{
    SurfaceLighting lighting = MakeSurfaceLighting(worldPos, float3(0, 1, 0), viewDepth);
    lighting.Occlusion = ao;
    float3 envFresnel;
    ShadeSurface(float3(1, 1, 1), 0.0, roughness, n, v, lighting, diffuseUnit, specular, envFresnel);
}

struct PSOut
{
    float4 Color       : COLOR0;
    float4 LinearDepth : COLOR1;
    float  Depth       : DEPTH0;
};

PSOut Finish(float3 radiance, float3 rel, float viewDepth)
{
    PSOut o;
    o.Color = float4(ApplyAtmosphere(DebugAerialPerspectiveInput(radiance), rel), 1.0);
    o.LinearDepth = float4(viewDepth, 0, 0, 1);
    o.Depth = LogDepth(viewDepth);
    return o;
}

#endif
