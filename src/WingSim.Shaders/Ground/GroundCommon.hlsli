// Shared code of the ground surfaces (Passes/Terrain, Ground, Pavement): value noise, anti-aliased marking primitives,
// tangent frames, stochastic tiling, pixel footprints, the airport map, the lighting entry point and the opaque output.
// Render space is camera-relative, Y up, X east, Z south.
//
// Requires, before inclusion: GROUND_CONSTANTS and GROUND_NOISE_RESOURCES (Ground/GroundDecl.hlsli), the lighting
// (Lighting/Shading.hlsli) and the aerial perspective (Atmosphere/AerialPerspective.hlsli). The airport-map helpers need
// AIRPORT_MAP_CONSTANTS and AIRPORT_MAP_RESOURCES and are compiled when GROUND_AIRPORT_MAP is defined.
#ifndef WINGSIM_GROUND_COMMON
#define WINGSIM_GROUND_COMMON

#include "../Core/Depth.hlsli"
#include "../Core/Hash.hlsli"

// sRGB → linear for the photoscan albedos (Hoffmann's cubic fit, < 0.2 % error), the curve the validated ground
// colours were tuned with.
float3 SrgbToLinearFast(float3 c)
{
    return c * (c * (c * 0.305306011 + 0.682171111) + 0.012522878);
}

// ---- Value noise ----------------------------------------------------------------------------------------------------
// Four smooth (C1) value noises in [0, 1] at lattice coordinate x (cells): one bilinear read of the 256² lattice
// texture. The lattice repeats every 256 cells, so a world-anchored pattern stays seamless over a CPU wrap that is a
// multiple of 256 cells. Explicit LOD 0: safe in any control flow; callers fade the octaves below the pixel footprint.
float4 Noise4(float2 x)
{
    float2 i = floor(x);
    float2 f = x - i;
    f = f * f * (3.0 - 2.0 * f);
    return NoiseTexture.SampleLevel(NoiseSampler, (i + f + 0.5) / 256.0, 0);
}

// Four random numbers in [0, 1] for an integer lattice cell.
float4 Cell4(float2 cell)
{
    return NoiseTexture.SampleLevel(NoiseSampler, (cell + 0.5) / 256.0, 0);
}

// Single smooth value noise (first lattice), for patterns that need not tile over a wrap.
float Noise(float2 x)
{
    return Noise4(x).x;
}

// ---- Anti-aliased marking primitives ------------------------------------------------------------------------------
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

// ---- Normals ------------------------------------------------------------------------------------------------------
float3 UnpackNormal(float3 t)
{
    float2 xy = t.xy * 2.0 - 1.0;
    return float3(xy, sqrt(saturate(1.0 - dot(xy, xy))));
}

// Tangent-space normal → render space on level ground. Texture u runs east (+X), v south (+Z), so the map's +Y
// ("image up", OpenGL convention) points north (−Z).
float3 TangentToWorld(float3 nTs, float strength)
{
    nTs.xy *= strength;
    return normalize(float3(nTs.x, nTs.z, -nTs.y));
}

// The same on a sloped surface: perturbs the geometric normal n by a tangent-space detail normal.
float3 PerturbNormal(float3 n, float3 nTs, float strength)
{
    return normalize(n + float3(nTs.x, 0.0, -nTs.y) * strength);
}

// ---- Stochastic tiling --------------------------------------------------------------------------------------------
// Quilez 2017 ("texture repetition", technique 3): a smooth noise picks a virtual tile index; the texture is read at two
// random offsets and blended, the blend sharpened by the colour difference so no ghosting appears. Explicit gradients
// avoid seams where the offsets change.
struct NoTile
{
    float2 UvA;
    float2 UvB;
    float2 Dx;
    float2 Dy;
    float Blend;   // raw fraction before the colour-aware sharpening
};

// uv: texture coordinates; index: smooth noise in [0, 1]; dx, dy: screen derivatives of uv.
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
    float diff = dot(a - b, float3(1.0, 1.0, 1.0));
    return smoothstep(0.2, 0.8, t.Blend - 0.1 * diff);
}

float4 SampleA(Texture2D<float4> map, SamplerState s, NoTile t) { return map.SampleGrad(s, t.UvA, t.Dx, t.Dy); }
float4 SampleB(Texture2D<float4> map, SamplerState s, NoTile t) { return map.SampleGrad(s, t.UvB, t.Dx, t.Dy); }

// ---- Pixel footprints ---------------------------------------------------------------------------------------------
// Footprint (m) along two ground axes from the screen derivatives of the plan position: the extent of the pixel's
// parallelogram on each axis, exact at any anisotropy (a taxiway 2 km away seen from 5 m up: a metre across the view,
// hundreds of metres along it). The plan coordinates are continuous across pavement elements, so this holds at seams.
float2 PlanFootprint(float2 dPlanX, float2 dPlanY, float2 axisA, float2 axisB)
{
    return max(float2(abs(dot(dPlanX, axisA)) + abs(dot(dPlanY, axisA)),
                      abs(dot(dPlanX, axisB)) + abs(dot(dPlanY, axisB))), 1e-3);
}

// The same from the view geometry alone (no derivatives): along and across the view on level ground.
float2 GroundFootprint(float3 rel, float dist, float2 axisA, float2 axisB)
{
    float2 h = -rel.xz / max(length(rel.xz), 1e-3);   // horizontal direction to the camera
    float2 p = float2(-h.y, h.x);
    float along = dist * PixelAngleGround / max(abs(rel.y) / dist, 0.02);
    float across = dist * PixelAngleGround;
    return float2(abs(dot(axisA, h)) * along + abs(dot(axisA, p)) * across,
                  abs(dot(axisB, h)) * along + abs(dot(axisB, p)) * across);
}

// ---- Airport map --------------------------------------------------------------------------------------------------
#ifdef GROUND_AIRPORT_MAP
// Signed distances (m) of a point to the airport's pavement edge (x), boundary (y), runway strips (z) and unpaved
// runways (w); negative inside. The map stores (d + 8) / 40 for the pavement edge and (d + 64) / 128 for the others.
float4 AirportDistances(float2 relXz)
{
    float2 d = relXz - AirportMapPlacement.xy;
    float2 uv = float2(dot(d, AirportMapAxes.xy), dot(d, AirportMapAxes.zw)) * AirportMapPlacement.z + 0.5;
    float4 map = AirportMapTexture.SampleLevel(AirportMapSampler, uv, 0);
    return float4(map.r * 40.0 - 8.0, map.gba * 128.0 - 64.0);
}
#endif

// ---- Lighting -----------------------------------------------------------------------------------------------------
// Ground surfaces are lit only through Lighting/Shading's ShadeSurface (sun shadows with cloud shadow, SH + prefiltered
// IBL, GTAO). On level ground the geometric normal is the local vertical; ao is the material occlusion (indirect light).
float3 ShadeGround(float3 albedo, float roughness, float3 n, float3 v, float ao, float3 worldPos, float viewDepth)
{
    SurfaceLighting lighting = MakeSurfaceLighting(worldPos, float3(0.0, 1.0, 0.0), viewDepth);
    lighting.Occlusion = ao;
    ShadingResult r = ShadeSurface(albedo, 0.0, roughness, n, v, lighting);
    return r.Diffuse + r.Specular;
}

// ---- Output -------------------------------------------------------------------------------------------------------
// Opaque scene output: pre-exposed HDR radiance, the view depth (m) for the linear-depth target, and the log depth.
struct GroundOutput
{
    float4 Color : SV_Target0;
    float4 LinearDepth : SV_Target1;
    float Depth : SV_Depth;
};

GroundOutput MakeGroundOutput(float3 color, float viewDepth, float depthScale)
{
    GroundOutput o;
    o.Color = float4(color, 1.0);
    o.LinearDepth = float4(viewDepth, 0.0, 0.0, 1.0);
    o.Depth = LogDepth(viewDepth * depthScale);
    return o;
}

// Radiance through the aerial perspective (flat-Earth air), written as a ground fragment.
GroundOutput FinishGround(float3 radiance, float3 rel, float viewDepth)
{
    return MakeGroundOutput(ApplyAtmosphere(DebugAerialPerspectiveInput(radiance), rel), viewDepth, 1.0);
}

#endif
