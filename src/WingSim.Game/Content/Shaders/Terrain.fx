// Globe terrain (GlobeTerrainRenderer): streamed tiles of real elevation, CDLOD-morphed in the vertex
// shader, shaded by the material hook (TerrainMaterial.fxh) through Lighting.fxh's ShadeSurface, with
// aerial perspective along the curved Earth. Writes HDR radiance (pre-exposed) to COLOR0 and the view depth
// in metres to COLOR1, like the other opaque techniques; GlobeTerrainPrepass feeds GTAO.
//
// Vertices are floats in their tile's own frame (east, up, south about the tile centre); TileToCamera,
// composed on the CPU in double, takes them to camera-relative render space. Each vertex carries its
// position on the parent tile's surface (Morph): the CDLOD morph factor blends towards it with distance, so
// a node becomes its parent exactly before the selection switches level.
//
// Registers: same budget as Ground.fx (see GroundCommon.fxh) — the per-tile uniforms live in the vertex
// shader; the material reads its extra colours from the palette texture.
#include "GroundCommon.fxh"

GROUND_SAMPLER(GrassAlbedo)
GROUND_SAMPLER(GrassNormal)
GROUND_SAMPLER(GrassOrh)
GROUND_SAMPLER(GrassDirtAlbedo)
GROUND_SAMPLER(GrassDirtOrh)

// Airport map of the synthetic aerodrome (AirportGroundMap.cs): see Ground.fx.
texture AirportMapTexture;
sampler AirportMapSampler = sampler_state
{
    Texture = <AirportMapTexture>;
    MinFilter = Linear; MagFilter = Linear; MipFilter = None;
    AddressU = Clamp; AddressV = Clamp;
};
float2 AirportMapCorner;
float AirportMapInvSize;
float4 RunwayAxis;
float3 GrassMean;
float3 GrassDirtMean;

#include "GroundCover.fxh"
#include "TerrainMaterial.fxh"

// ---- Per tile (vertex shader) ---------------------------------------------------------------------
float4x4 TileToCamera;     // tile frame → camera-relative render space (row-vector)
float2 MorphRange;         // morph start distance (m), 1 / morph length
float4 PatternOrigin;      // pattern coordinates of the tile's north-west corner: detail xy, macro zw (wrapped)
float2 PatternExtent;      // pattern metres across the tile (east, south)

// ---- Per frame (pixel shader) ---------------------------------------------------------------------
float TerrainCameraAltitude;   // camera height above the ellipsoid, m

static const float EarthRadius = 6371000.0;

struct GlobeVSIn
{
    float3 Position : POSITION0;
    float3 Morph    : TEXCOORD0;
    float4 Normals  : NORMAL0;     // fine x, z; coarse x, z (tile frame, y ≥ 0)
    float2 Water    : TEXCOORD1;   // fine, coarse water depth (m)
    float2 Uv       : TEXCOORD2;   // 0..1 across the tile
};

struct GlobeVSOut
{
    float4 Position    : POSITION0;
    float4 RelDepth    : TEXCOORD0;  // camera-relative position, view depth
    float4 World       : TEXCOORD1;  // detail xy, macro zw pattern coordinates
    float4 NormalWater : TEXCOORD2;  // render-space normal, water depth
    float2 Uv          : TEXCOORD3;
};

GlobeVSOut VS_Globe(GlobeVSIn i)
{
    GlobeVSOut o;
    float3 rel0 = mul(float4(i.Position, 1.0), TileToCamera).xyz;
    float k = saturate((length(rel0) - MorphRange.x) * MorphRange.y);
    float3 rel = mul(float4(i.Position + i.Morph * k, 1.0), TileToCamera).xyz;
    float2 nxz = lerp(i.Normals.xy, i.Normals.zw, k);
    float3 nLocal = float3(nxz.x, sqrt(saturate(1.0 - dot(nxz, nxz))), nxz.y);
    o.Position = mul(float4(rel, 1.0), ViewProj);
    o.RelDepth = float4(rel, o.Position.w);
    o.World = PatternOrigin + i.Uv.xyxy * PatternExtent.xyxy;
    o.NormalWater = float4(mul(nLocal, (float3x3)TileToCamera), lerp(i.Water.x, i.Water.y, k));
    o.Uv = i.Uv;
    return o;
}

// Aerial perspective along the curved Earth: Common.fxh's exponential haze, with the altitude change along
// the ray taken from the true height of the end point (render y plus the curvature drop d²/2R) instead of
// the flat-Earth y, so the terrain towards a 400 km horizon is not drowned in sea-level haze.
float3 ApplyAtmosphereCurved(float3 color, float3 rel)
{
    float dist = length(rel);
    float3 dir = rel / max(dist, 1e-3);
    float rise = rel.y + dot(rel.xz, rel.xz) * (0.5 / EarthRadius);
    float k = FogDensity * exp(-max(CameraAltitude, 0.0) / FogHeight);
    float dy = rise / FogHeight;
    float opticalDepth = abs(dy) > 1e-4 ? k * dist * (1.0 - exp(-dy)) / dy : k * dist;
    float transmittance = exp(-opticalDepth);
    float3 haze = SkySample(normalize(float3(dir.x, max(dir.y, -0.02), dir.z)));
    return color * transmittance + haze * (1.0 - transmittance);
}

PSOut PS_Globe(GlobeVSOut i)
{
    float3 rel = i.RelDepth.xyz;
    float depth = i.RelDepth.w;
    float dist = length(rel);
    float3 v = rel / -dist;
    float3 ng = normalize(i.NormalWater.xyz);

    // Under the pavement (drawn before, it keeps those pixels): drop the terrain fragment. Terrain in front
    // of the pavement (a hill between the camera and the runway) lies elsewhere on the map and still draws.
    float4 map = tex2Dlod(AirportMapSampler, float4((rel.xz - AirportMapCorner) * AirportMapInvSize, 0, 0));
    float edge = map.r * 40.0 - 8.0;
    clip(edge + 3.0);

    TerrainMaterialInput m;
    m.Position = rel;
    m.Distance = dist;
    m.View = v;
    m.Normal = ng;
    m.WaterDepth = i.NormalWater.w;
    m.TileUv = i.Uv;
    m.World = i.World;
    m.PixelSize = dist * PixelAngleGround / max(abs(dot(v, ng)), 0.05);
    m.Height = TerrainCameraAltitude + rel.y + dot(rel.xz, rel.xz) * (0.5 / EarthRadius);
    m.AirportMap = float3(edge, map.g * 128.0 - 64.0, map.b * 128.0 - 64.0);

    // Gradients in uniform control flow, before the material's branches.
    float2 uv = i.World.xy / 3.2;
    NoTile t = MakeNoTile(uv, Noise4(i.World.xy / 32.0).z, ddx(uv), ddy(uv));
    TerrainSurface s = EvaluateTerrainMaterial(m, t);

    SurfaceLighting lighting = MakeSurfaceLighting(rel, ng, depth);
    lighting.Occlusion = s.Occlusion;
    float3 diffuse, specular, envFresnel;
    ShadeSurface(s.Albedo, 0.0, s.Roughness, s.Normal, v, lighting, diffuse, specular, envFresnel);

    PSOut o;
    o.Color = float4(ApplyAtmosphereCurved(diffuse + specular, rel), 1.0);
    o.LinearDepth = float4(depth, 0, 0, 1);
    o.Depth = LogDepth(depth);
    return o;
}

technique GlobeTerrain
{
    pass P0
    {
        VertexShader = compile VS_SHADERMODEL VS_Globe();
        PixelShader = compile PS_SHADERMODEL PS_Globe();
    }
}

PrepassOutput PS_GlobePrepass(GlobeVSOut i)
{
    return MakePrepassOutput(i.RelDepth.w, i.NormalWater.xyz);
}

technique GlobeTerrainPrepass
{
    pass P0
    {
        VertexShader = compile VS_SHADERMODEL VS_Globe();
        PixelShader = compile PS_SHADERMODEL PS_GlobePrepass();
    }
}
