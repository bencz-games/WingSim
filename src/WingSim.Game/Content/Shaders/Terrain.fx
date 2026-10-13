// Globe terrain (GlobeTerrainRenderer): streamed tiles of real elevation, CDLOD-morphed in the vertex
// shader, shaded by the material hook (TerrainMaterial.fxh) through Lighting.fxh's ShadeSurface, with
// aerial perspective along the curved Earth. Writes HDR radiance (pre-exposed) to COLOR0 and the view depth
// in metres to COLOR1, like the other opaque techniques; GlobeTerrainPrepass feeds GTAO.
//
// Vertices are floats in their tile's own frame (east, up, south about the tile centre); TileToCamera*,
// composed on the CPU in double, takes them to camera-relative render space. Each vertex carries its
// position on the parent tile's surface (Morph): the CDLOD morph factor blends towards it with distance, so
// a node becomes its parent exactly before the selection switches level.
//
// Registers: same budget as Ground.fx (see GroundCommon.fxh) — the per-tile uniforms live in the vertex
// shader; the material reads its extra colours from the palette texture.
// ---- W2: the palette texture also carries the layers' per-frame parameters (texels 16+) ----
#define PALETTE_TEXELS 64.0
// ---- end W2 ----
#include "GroundCommon.fxh"

GROUND_SAMPLER(GrassAlbedo)
GROUND_SAMPLER(GrassNormal)
GROUND_SAMPLER(GrassOrh)
GROUND_SAMPLER(GrassDirtAlbedo)
GROUND_SAMPLER(GrassDirtOrh)

// Airport map of the nearest fully loaded airport (AirportGroundMap.cs, workstream W3): see Ground.fx.
texture AirportMapTexture;
sampler AirportMapSampler = sampler_state
{
    Texture = <AirportMapTexture>;
    MinFilter = Linear; MagFilter = Linear; MipFilter = None;
    AddressU = Clamp; AddressV = Clamp;
};
// Placement in the airport's plan axes (rotated against the render frame by the curvature between them):
// xy = camera-relative xz of the map centre, z = 1 / map size (m), w = unpaved runway surface (0 grass,
// 1 gravel/dirt); axes = render xz of the map's +u (plan east) and +v (plan south) axes.
float4 AirportMapPlacement;
float4 AirportMapAxes;
float4 RunwayAxis;

float2 AirportMapUv(float2 relXz)
{
    float2 d = relXz - AirportMapPlacement.xy;
    return float2(dot(d, AirportMapAxes.xy), dot(d, AirportMapAxes.zw)) * AirportMapPlacement.z + 0.5;
}
// Sphere (camera-relative centre, radius) outside which no local light (aircraft lamps) is perceptible:
// pixels beyond it skip the light loop (GlobeTerrainRenderer.PrepareLightReach).
float4 LocalLightReach;

// ---- Per-frame scalars, packed: ps_3_0 has 224 float4 constant registers and a lone float takes a whole one
// (this shader sits at the limit). Declared before the material include, which reads WeatherSnowCover.
//  x  TerrainCameraAltitude: camera height above the ellipsoid, m.
//  y  TerrainCurvature: curvature drop per squared horizontal distance, 1 / (2 R) with R = 6 371 km, 1/m. A
//     uniform, not a literal: 0.5 / R = 7.8e-8 reached the GLSL as 0.0 (MojoShader writes six decimals),
//     which flattened the Earth for the haze and the material height.
//  z  WeatherSnowCover: lying snow from the weather, 0..1 (AtmosphericMedium.SnowCover).
float4 TerrainParams;
#define TerrainCameraAltitude TerrainParams.x
#define TerrainCurvature TerrainParams.y
#define WeatherSnowCover TerrainParams.z

#include "GroundCover.fxh"
#include "TerrainMaterial.fxh"

// ---- Per tile (vertex shader) ---------------------------------------------------------------------
// Tile frame → camera-relative render space: render axis k = dot(float4(p, 1), TileToCamera{X,Y,Z}) (the columns of
// the row-vector matrix). Not a float4x4: the shader reads three of its registers and MonoGame uploads four, the
// fourth onto MorphRange.
float4 TileToCameraX;
float4 TileToCameraY;
float4 TileToCameraZ;

float3 TileToRender(float4 p)
{
    return float3(dot(p, TileToCameraX), dot(p, TileToCameraY), dot(p, TileToCameraZ));
}
float2 MorphRange;         // morph start distance (m), 1 / morph length
float4 PatternOrigin;      // pattern coordinates of the tile's north-west corner: detail xy, macro zw (wrapped)
float2 PatternExtent;      // pattern metres across the tile (east, south)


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
    float3 rel0 = TileToRender(float4(i.Position, 1.0));
    float k = saturate((length(rel0) - MorphRange.x) * MorphRange.y);
    float3 rel = TileToRender(float4(i.Position + i.Morph * k, 1.0));
    float2 nxz = lerp(i.Normals.xy, i.Normals.zw, k);
    float3 nLocal = float3(nxz.x, sqrt(saturate(1.0 - dot(nxz, nxz))), nxz.y);
    o.Position = mul(float4(rel, 1.0), ViewProj);
    o.RelDepth = float4(rel, o.Position.w);
    o.World = PatternOrigin + i.Uv.xyxy * PatternExtent.xyxy;
    o.NormalWater = float4(TileToRender(float4(nLocal, 0.0)), lerp(i.Water.x, i.Water.y, k));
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
    float rise = rel.y + dot(rel.xz, rel.xz) * TerrainCurvature;
    float k = FogDensity * exp(-max(CameraAltitude, 0.0) / FogHeight);
    float dy = rise / FogHeight;
    float opticalDepth = abs(dy) > 1e-4 ? k * dist * (1.0 - exp(-dy)) / dy : k * dist;
    float transmittance = exp(-opticalDepth);
    float3 haze = SkySample(normalize(float3(dir.x, max(dir.y, -0.02), dir.z)));
    return color * transmittance + haze * (1.0 - transmittance);
}

// True when the depth pre-pass (half resolution, in the AO map's y) shows something nearer at every one
// of the four half-resolution texels around this pixel: the fragment is hidden behind a hill or the
// aircraft. Writing depth per pixel (logarithmic) defeats the hardware's early depth test, so without this
// every layer of overlapping relief would be shaded in full. Max of four keeps silhouettes intact.
bool HiddenByPrepass(float3 rel, float depth)
{
    float2 t = ScreenUv(rel) * AoParams.xy - 0.5;
    float2 base = (floor(t) + 0.5) * AoParams.zw;
    float d00 = tex2Dlod(AoSampler, float4(base, 0, 0)).y;
    float d10 = tex2Dlod(AoSampler, float4(base + float2(AoParams.z, 0), 0, 0)).y;
    float d01 = tex2Dlod(AoSampler, float4(base + float2(0, AoParams.w), 0, 0)).y;
    float d11 = tex2Dlod(AoSampler, float4(base + AoParams.zw, 0, 0)).y;
    return AoEnabled > 0.1 && depth > max(max(d00, d10), max(d01, d11)) * 1.03 + 3.0;
}

// Beyond this view depth rough land away from the aircraft is lit by ShadeDistantGround instead of
// ShadeSurface (m): about where GTAO's half-resolution texels stop resolving ground detail. Full lighting
// over the 2.5 km used before cost ~1.5 ms on a GTX 1050 Ti (runway view, 1600×900) for no visible change.
static const float FullShadingDistance = 600.0;

// Rough ground away from the camera and the aircraft: the terms of ShadeSurface that still matter there,
// without what cannot reach it — the aircraft's shadow (outside the focus cascade), the aircraft's lamps
// (out of reach, see GlobeTerrainRenderer), screen-space AO (sub-pixel detail there) — and with the environment
// specular of a roughness ≥ 0.5 lobe taken from the irradiance SH, which is as blurry as that lobe.
// Sun and Moon diffuse with the cloud shadow, sky + lit-ground irradiance, split-sum specular energy.
float3 ShadeDistantGround(TerrainSurface s, float3 ng, float3 v, float3 rel)
{
    float3 n = s.Normal;
    float nv = max(dot(n, v), 1e-3);
    float2 dfg = EnvDfg(nv, s.Roughness);
    float3 fss = 0.04 * dfg.x + dfg.y;
    float3 kD = s.Albedo * (1.0 - fss);
    float sun = saturate(dot(n, SunDirection)) * step(0.0, dot(ng, SunDirection));
    float3 direct = SunColor * (sun * CloudShadow(rel)) + MoonColor * saturate(dot(n, MoonDirection));
    float3 irradiance = max(SkyIrradiance(n) + GroundIrradiance(n), 0.0);
    float3 reflected = max(SkyIrradiance(reflect(-v, n)) + GroundIrradiance(reflect(-v, n)), 0.0);
    return kD / PI * (direct + irradiance * s.Occlusion) + fss * reflected / PI;
}

// ---- W2 + RQ: full lighting only where its extra terms can matter (RQ): near the camera (screen-space AO,
// prefiltered specular), on glossy surfaces, inside the aircraft's focus shadow cascade (its shadow on the ground,
// at any distance) and within reach of its lamps; the distant model elsewhere. Between them a cross-fade over
// FullShadingDistance … 1.5 × (W2): a hard switch drew a line across the ground, one side darker than the other.
// lamps: LocalLightCount, or the literal 0 in a variant for nodes out of every lamp's reach, where the compiler
// then drops the unrolled light loop (and its registers) altogether.
float3 ShadeTerrain(TerrainSurface s, float alpha, float3 ng, float3 v, float3 rel, float depth, float lamps)
{
    float3 toLights = rel - LocalLightReach.xyz;
    bool inLampReach = dot(toLights, toLights) < LocalLightReach.w * LocalLightReach.w;
    float4 rel4 = float4(rel, 1.0);
    float2 focusUv = float2(dot(rel4, CsmFocusU), dot(rel4, CsmFocusV));
    bool inFocusShadow = CsmFocusParams.w > 0.5 && all(abs(focusUv - 0.5) < 0.5);
    float far = (s.Roughness < 0.5 || inFocusShadow || inLampReach) ? 0.0 : saturate((depth - FullShadingDistance) / (0.5 * FullShadingDistance));
    float3 radiance = 0;
    [branch]
    if (far < 1.0)
    {
        SurfaceLighting lighting = MakeSurfaceLighting(rel, ng, depth);
        lighting.Occlusion = s.Occlusion;
        lighting.LocalLights = inLampReach ? lamps : 0.0;
        float3 diffuse, specular, envFresnel;
        ShadeSurfaceWithAlpha(s.Albedo, 0.0, s.Roughness, alpha, s.Normal, v, lighting, diffuse, specular, envFresnel);
        radiance = diffuse + specular;
    }
    [branch]
    if (far > 0.0)
        radiance = lerp(radiance, ShadeDistantGround(s, ng, v, rel), far);
    return radiance;
}
// ---- end W2 ----

PSOut PS_Globe(GlobeVSOut i)
{
    float3 rel = i.RelDepth.xyz;
    float depth = i.RelDepth.w;
    [branch]
    if (HiddenByPrepass(rel, depth))
    {
        clip(-1.0);
        return (PSOut)0;
    }
    float dist = length(rel);
    float3 v = rel / -dist;
    float3 ng = normalize(i.NormalWater.xyz);

    // Under the pavement (drawn before, it keeps those pixels): drop the terrain fragment. Terrain in front
    // of the pavement (a hill between the camera and the runway) lies elsewhere on the map and still draws.
    // The 3 m of tolerance keep narrow grass islands (thinner than the 5 m map texels, where the bilinear
    // distance turns negative) from opening holes; inside that band the fragment is pushed back in depth
    // (below), so the pavement wins where the coarser terrain mesh bridges above it to the blend ring.
    float4 map = tex2Dlod(AirportMapSampler, float4(AirportMapUv(rel.xz), 0, 0));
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
    m.Height = TerrainCameraAltitude + rel.y + dot(rel.xz, rel.xz) * TerrainCurvature;
    m.AirportMap = float4(edge, map.g * 128.0 - 64.0, map.b * 128.0 - 64.0, map.a * 128.0 - 64.0);

    // Gradients in uniform control flow, before the material's branches.
    float2 uv = i.World.xy / 3.2;
    NoTile t = MakeNoTile(uv, Noise4(i.World.xy / 32.0).z, ddx(uv), ddy(uv));
    TerrainSurface s = EvaluateTerrainMaterial(m, t);

    float alpha = SpecularAntiAliasedAlpha(s.Normal, max(s.Roughness * s.Roughness, 0.002)); // gradients before the branch
    float3 radiance = ShadeTerrain(s, alpha, ng, v, rel, depth, LocalLightCount);   // W2 + RQ: full lighting where it matters, cross-faded

    PSOut o;
    o.Color = float4(ApplyAtmosphereCurved(DebugAerialPerspectiveInput(radiance), rel), 1.0);
    o.LinearDepth = float4(depth, 0, 0, 1);
    // Inside the pavement outline (edge < 0) the terrain loses the depth test to the pavement drawn before it:
    // up to 1 % of the distance farther (1 m at 100 m), which covers the terrain mesh rising above the shoulders.
    o.Depth = LogDepth(depth * (1.0 + saturate(-edge) * 0.01));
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

// =============================================================================================================
// ---- W2: layered technique (imagery, land class, water, night lights; TerrainLayers.fxh) ----------------------
// Tiles with layers (TerrainLayerTextures.BindTile) are drawn with this pixel shader instead of PS_Globe: its own
// constant and sampler budget, without the procedural land cover. Same vertex path, plus the layer uvs.
#include "TerrainLayers.fxh"

float4 ImageryTransform;   // VS: imagery uv = tile uv · x + yz (an ancestor's texture until the tile's own streams in)
float4 SurfaceTransform;   // VS: the same for the surface layer; w: its texels per side (512, or 1024 at level 11)
float4 LayerInfo;          // VS → PS: imagery texel (m), surface texel (m; 1e4 = no surface layer), has water, has lights
float4 LayerFrame;         // VS → PS, per frame: x animation time (s, modulo 3600)

struct GlobeLayeredVSOut
{
    float4 Position    : POSITION0;
    float4 RelDepth    : TEXCOORD0;
    float4 World       : TEXCOORD1;
    float4 NormalWater : TEXCOORD2;
    float2 Uv          : TEXCOORD3;
    float4 LayerUv     : TEXCOORD4;  // imagery uv, surface uv
    float4 Info        : TEXCOORD5;  // LayerInfo
    float4 Frame       : TEXCOORD6;  // x LayerFrame.x (animation time), y surface texels per side
};

GlobeLayeredVSOut VS_GlobeLayered(GlobeVSIn i)
{
    GlobeVSOut b = VS_Globe(i);
    GlobeLayeredVSOut o;
    o.Position = b.Position;
    o.RelDepth = b.RelDepth;
    o.World = b.World;
    o.NormalWater = b.NormalWater;
    o.Uv = b.Uv;
    o.LayerUv = float4(i.Uv * ImageryTransform.x + ImageryTransform.yz, i.Uv * SurfaceTransform.x + SurfaceTransform.yz);
    o.Info = LayerInfo;
    o.Frame = float4(LayerFrame.x, SurfaceTransform.w, 0.0, 0.0);
    return o;
}

// Three variants of one pixel shader: by day (no street lights), at night (with them), and the debug views.
#define LAYERED_PS PS_GlobeLayered
#define LAYERED_DEBUG 0
#define LAYERED_NIGHT 0
#define LAYERED_FAR 0
#include "TerrainLayeredPS.fxh"
#undef LAYERED_PS
#undef LAYERED_DEBUG
#undef LAYERED_NIGHT
#undef LAYERED_FAR
// Mid and far terrain by day (GlobeTerrainRenderer.MidShadingDistance, FarShadingDistance): the distant lighting
// model, the 40 m photo detail (mid only) and none of the near detail or full lighting, whose registers slowed
// every pixel.
// Near nodes out of every lamp's reach by day: the full material without the local-light loop.
#define LAYERED_PS PS_GlobeLayeredUnlit
#define LAYERED_DEBUG 0
#define LAYERED_NIGHT 0
#define LAYERED_FAR 0
#define LAYERED_UNLIT 1
#include "TerrainLayeredPS.fxh"
#undef LAYERED_PS
#undef LAYERED_DEBUG
#undef LAYERED_NIGHT
#undef LAYERED_FAR
#undef LAYERED_UNLIT
#define LAYERED_UNLIT 0
#define LAYERED_PS PS_GlobeLayeredMid
#define LAYERED_DEBUG 0
#define LAYERED_NIGHT 0
#define LAYERED_FAR 1
#include "TerrainLayeredPS.fxh"
#undef LAYERED_PS
#undef LAYERED_DEBUG
#undef LAYERED_NIGHT
#undef LAYERED_FAR
#define LAYERED_PS PS_GlobeLayeredFar
#define LAYERED_DEBUG 0
#define LAYERED_NIGHT 0
#define LAYERED_FAR 2
#include "TerrainLayeredPS.fxh"
#undef LAYERED_PS
#undef LAYERED_DEBUG
#undef LAYERED_NIGHT
#undef LAYERED_FAR
#define LAYERED_FAR 0
#define LAYERED_PS PS_GlobeLayeredNight
#define LAYERED_DEBUG 0
#define LAYERED_NIGHT 1
#include "TerrainLayeredPS.fxh"
#undef LAYERED_PS
#undef LAYERED_DEBUG
#undef LAYERED_NIGHT
#define LAYERED_PS PS_GlobeLayeredDebug
#define LAYERED_DEBUG 1
#define LAYERED_NIGHT 0
#include "TerrainLayeredPS.fxh"
#undef LAYERED_PS
#undef LAYERED_DEBUG
#undef LAYERED_NIGHT

technique GlobeTerrainLayered
{
    pass P0
    {
        VertexShader = compile VS_SHADERMODEL VS_GlobeLayered();
        PixelShader = compile PS_SHADERMODEL PS_GlobeLayered();
    }
}

technique GlobeTerrainLayeredUnlit
{
    pass P0
    {
        VertexShader = compile VS_SHADERMODEL VS_GlobeLayered();
        PixelShader = compile PS_SHADERMODEL PS_GlobeLayeredUnlit();
    }
}

technique GlobeTerrainLayeredMid
{
    pass P0
    {
        VertexShader = compile VS_SHADERMODEL VS_GlobeLayered();
        PixelShader = compile PS_SHADERMODEL PS_GlobeLayeredMid();
    }
}

technique GlobeTerrainLayeredFar
{
    pass P0
    {
        VertexShader = compile VS_SHADERMODEL VS_GlobeLayered();
        PixelShader = compile PS_SHADERMODEL PS_GlobeLayeredFar();
    }
}

technique GlobeTerrainLayeredNight
{
    pass P0
    {
        VertexShader = compile VS_SHADERMODEL VS_GlobeLayered();
        PixelShader = compile PS_SHADERMODEL PS_GlobeLayeredNight();
    }
}

technique GlobeTerrainLayeredDebug
{
    pass P0
    {
        VertexShader = compile VS_SHADERMODEL VS_GlobeLayered();
        PixelShader = compile PS_SHADERMODEL PS_GlobeLayeredDebug();
    }
}
// ---- end W2 --------------------------------------------------------------------------------------------------
