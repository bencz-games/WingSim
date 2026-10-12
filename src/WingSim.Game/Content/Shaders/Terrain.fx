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
float3 ShadeTerrain(TerrainSurface s, float alpha, float3 ng, float3 v, float3 rel, float depth)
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
        lighting.LocalLights = inLampReach ? LocalLightCount : 0.0;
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
    float3 radiance = ShadeTerrain(s, alpha, ng, v, rel, depth);   // W2 + RQ: full lighting where it matters, cross-faded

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
float4 SurfaceTransform;   // VS: the same for the surface layer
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
    float4 Frame       : TEXCOORD6;  // LayerFrame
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
    o.Frame = LayerFrame;
    return o;
}

PSOut PS_GlobeLayered(GlobeLayeredVSOut i)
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

    // Every implicit-gradient read and derivative in uniform control flow, before the branches.
    float2 uvI = i.LayerUv.xy, uvS = i.LayerUv.zw;
    float2 fI = abs(ddx(uvI)) + abs(ddy(uvI));
    float2 fS = abs(ddx(uvS)) + abs(ddy(uvS));
    float3 imagery = SrgbToLinearFast(tex2D(ImagerySampler, ClampToTexture(uvI, fI, 1024.0)).rgb);
    float4 surface = tex2D(SurfaceSampler, ClampToTexture(uvS, fS, 512.0));
    // Pattern gradients from the view geometry, not ddx/ddy: in this long shader the compiler rematerialises
    // derivative instructions inside the branches, where they come back garbage (see GroundCommon.fxh) and the
    // explicit-gradient reads fell to their coarsest mip. Footprint along east and south, in pattern units
    // (Mercator metres: ground metres × sec(latitude), TerrainParam(3).w).
    float4 p0 = TerrainParam(0.0);
    float4 p2 = TerrainParam(2.0);
    float4 p3 = TerrainParam(3.0);   // cd/m² per nW cm⁻² sr⁻¹ × night × PreExposure, night, debug view, sec(latitude)
    float2 footprint = GroundFootprint(rel, dist, float2(1.0, 0.0), float2(0.0, 1.0)) * p3.w;
    float2 detailUv = i.World.xy / 3.2;
    NoTile t = MakeNoTile(detailUv, Noise4(i.World.xy / 32.0).z, float2(footprint.x / 3.2, 0.0), float2(0.0, footprint.y / 3.2));
    float2 midUv = i.World.xy / 41.0;   // the same photos at ~13× scale: texture between 100 m and 3 km
    NoTile tm = MakeNoTile(midUv, Noise4(i.World.xy / 512.0).w, float2(footprint.x / 41.0, 0.0), float2(0.0, footprint.y / 41.0));
    // Wave cascades on rotated lattices (OceanWaves.PatternPeriodB): A = (4, 3)/5 at 1/2048, B = (12, 5)/13 at 1/1024.
    float2 waveUv = float2(4.0 * i.World.x + 3.0 * i.World.y, 4.0 * i.World.y - 3.0 * i.World.x) * p2.x;
    float2 waveDx = float2(4.0, -3.0) * (footprint.x * p2.x), waveDy = float2(3.0, 4.0) * (footprint.y * p2.x);
    float2 waveUvB = float2(12.0 * i.World.x + 5.0 * i.World.y, 12.0 * i.World.y - 5.0 * i.World.x) * p2.y;
    float2 waveDxB = float2(12.0, -5.0) * (footprint.x * p2.y), waveDyB = float2(5.0, 12.0) * (footprint.y * p2.y);

    // Land class of the four nearest texels of the surface layer; their materials blend bilinearly (a class
    // read at one texel would step the roughness and detail at every 19 m class boundary).
    float hasSurface = i.Info.y < 5000.0 ? 1.0 : 0.0;
    float2 st = saturate(uvS) * 512.0 - 0.5;
    float2 sf = frac(st);
    float2 s0 = (floor(st) + 0.5) / 512.0;
    float4 classes = floor(float4(tex2Dlod(SurfaceSampler, float4(s0, 0, 0)).g, tex2Dlod(SurfaceSampler, float4(s0 + float2(1.0 / 512.0, 0), 0, 0)).g,
                                  tex2Dlod(SurfaceSampler, float4(s0 + float2(0, 1.0 / 512.0), 0, 0)).g, tex2Dlod(SurfaceSampler, float4(s0 + 1.0 / 512.0, 0, 0)).g) * 12.75 + 0.5);
    float4 bw = float4((1.0 - sf.x) * (1.0 - sf.y), sf.x * (1.0 - sf.y), (1.0 - sf.x) * sf.y, sf.x * sf.y);
    float4 m00 = TerrainParam(8.0 + classes.x), m10 = TerrainParam(8.0 + classes.y), m01 = TerrainParam(8.0 + classes.z), m11 = TerrainParam(8.0 + classes.w);
    float4 material = m00 * bw.x + m10 * bw.y + m01 * bw.z + m11 * bw.w;   // roughness, (kind), detail strength, macro variation
    float4 kinds = float4(m00.y, m10.y, m01.y, m11.y);
    float grassWeight = dot(bw, step(kinds, 0.5));
    float soilWeight = dot(bw, step(abs(kinds - 1.0), 0.5));
    float canopyWeight = dot(bw, step(abs(kinds - 2.0), 0.5));
    float landClass = classes.x;

    // Water: the shore from the signed distance (sub-texel), anti-aliased over the pixel footprint; without a
    // surface layer, the elevation tile's bathymetry.
    float shoreMetres = (surface.r * 255.0 - 128.0) / 16.0 * i.Info.y;
    float water = hasSurface > 0.5 ? saturate(shoreMetres / max(m.PixelSize, 0.5) + 0.5) : saturate(m.WaterDepth - 0.5);
    float sea = hasSurface > 0.5 ? surface.b : 1.0;
    // Never water on an aerodrome's grounds (a coarse surface tile can smear a nearby river over it while finer
    // tiles stream in).
    water *= smoothstep(-15.0, 15.0, m.AirportMap.y);

    // ---- Land: imagery albedo; mid-range variation breaks the 10 m texels, photo detail up close ----
    float3 n = ng;
    float ao = 1.0;
    float4 nz = Noise4(i.World.xy / 24.0);
    float3 albedo = imagery * (1.0 + material.w * (nz.x + nz.y - 1.0) * (1.0 - smoothstep(1500.0, 4000.0, dist)));
    // Coarse imagery magnified (the Blue Marble base, ~300 m texels, seen from a few km): W1's procedural cover
    // gives the structure the texels cannot — fields on farmland and grass, tinted by the imagery so the region
    // keeps its colour; mown grass on aerodrome grounds, where a 300 m texel of the surrounding city means nothing.
    float coarse = smoothstep(40.0, 120.0, i.Info.x) * (1.0 - smoothstep(i.Info.x * 0.15, i.Info.x * 0.5, m.PixelSize));
    [branch]
    if (coarse > 0.0)
    {
        // Parcels of 512 m in one to three strips with warped edges and darker boundaries (RuralCover's layout,
        // as a brightness and hue ratio around 1 on the imagery; written with the literals already in this shader,
        // which sits at the ps_3_0 limit of 224 constant registers — RuralCover itself does not fit).
        float2 qw = i.World.zw + (Noise4(i.World.zw / 300.0).xy - 0.5) * 90.0;
        float2 cell = floor(qw / 512.0);
        float2 local = qw / 512.0 - cell;
        float4 r = Cell4(cell);
        float k = 1.0 + floor(r.y * 3.0);
        float u = lerp(local.y, local.x, step(r.x, 0.5)) * k;
        float4 f = Cell4(cell * 3.0 + floor(u) * 9.0 + 5.0);
        float2 e = min(local, 1.0 - local) * 512.0;
        float edgeM = min(min(e.x, e.y), min(frac(u), 1.0 - frac(u)) * 512.0 / k);
        float3 field = (0.6 + 0.8 * f.x) * (1.0 + (f.z - 0.5) * float3(0.2, 0.0, -0.2));
        field = lerp(field, 0.6, saturate(1.0 - edgeM / max(m.PixelSize, 3.0)) * 0.6);
        float fields = dot(bw, step(abs(classes - 3.0), 1.0));   // shrub, grass, crop
        albedo = lerp(albedo, imagery * field, coarse * fields);
        float inAirport = 1.0 - smoothstep(-15.0, 15.0, m.AirportMap.y);
        // AirportGrass's colours and yellowed patches, without its mowing stripes (constant registers).
        float3 mown = lerp(Palette(5.0), Palette(6.0), saturate(nz.z * 1.4 - 0.5) * 0.7);
        albedo = lerp(albedo, mown, coarse * inAirport);
    }
    // Photo detail by land class in two octaves: 3.2 m (relief, AO) within ~400 m, ~40 m (brightness only)
    // from ~100 m to ~3 km, where the 10 m imagery alone would look soft.
    float near = 1.0 - smoothstep(150.0, 450.0, dist);
    float mid = smoothstep(40.0, 160.0, dist) * (1.0 - smoothstep(1800.0, 3500.0, dist));
    [branch]
    if ((near > 0.0 || mid > 0.0) && water < 1.0)
    {
        float strength = material.z;
        float3 none = ng;
        float noAo = 1.0;
        [branch]
        if (grassWeight > 0.0)
        {
            albedo *= DetailRatio(DetailGrassSampler, t, n, ao, ng, strength * grassWeight * near);
            albedo *= DetailRatio(DetailGrassSampler, tm, none, noAo, ng, 0.8 * strength * grassWeight * mid);
        }
        [branch]
        if (soilWeight > 0.0)
        {
            albedo *= DetailRatio(DetailSoilSampler, t, n, ao, ng, strength * soilWeight * near);
            albedo *= DetailRatio(DetailSoilSampler, tm, none, noAo, ng, 0.8 * strength * soilWeight * mid);
        }
        [branch]
        if (canopyWeight > 0.0)
        {
            // Canopy: crowns of a few metres in light and shade.
            float crowns = 0.7 + 0.6 * Noise4(i.World.xy / 5.0).w;
            albedo *= lerp(1.0, crowns, canopyWeight * max(near, 0.5 * mid));
            ao = lerp(ao, 0.85, canopyWeight * near);
        }
    }
    float verge = 1.0 - smoothstep(0.0, 2.0 + 2.5 * Noise4(i.World.xy / 2.0).y, max(edge, 0.0));
    albedo = lerp(albedo, Palette(7.0), verge * 0.6);
    // Lying snow from the weather (WeatherSnowCover) on the less steep ground.
    float snowCover = WeatherSnowCover * saturate((ng.y - 0.6) * 5.0);
    albedo = lerp(albedo, Palette(10.0), snowCover);

    TerrainSurface s;
    s.Albedo = albedo;
    s.Roughness = material.x;
    s.Normal = n;
    s.Occlusion = ao;
    float alpha = SpecularAntiAliasedAlpha(n, max(s.Roughness * s.Roughness, 0.002));

    float3 radiance = 0;
    [branch]
    if (water < 1.0)
        radiance = ShadeTerrain(s, alpha, ng, v, rel, depth);

    // ---- Water ----
    [branch]
    if (water > 0.0)
    {
        // Slopes stored as unorm16: (t − ½) · 4 (OceanWaves.SlopeRange).
        float2 slopeA = tex2Dgrad(WaveSampler, waveUv, waveDx, waveDy).xy;
        float2 slopeB = tex2Dgrad(WaveSampler, waveUvB, waveDxB, waveDyB).zw;
        // Back from each cascade's frame to east/south.
        float2 waves = slopeA.x * float2(0.8, 0.6) + slopeA.y * float2(-0.6, 0.8)
                     + slopeB.x * float2(0.923077, 0.384615) + slopeB.y * float2(-0.384615, 0.923077);
        float4 foamNoise = Noise4(i.World.xy / 9.0 + p0.xy * (i.Frame.x * 0.15));
        WaterSurface w = EvaluateWater(m, waves, i.Frame.x, sea, max(shoreMetres, 0.0), imagery, foamNoise);
        // The aircraft's shadow on the water: shadow cascades within the focus range only.
        float visibility = 1.0;
        [branch]
        if (depth < 600.0)
        {
            float nl = dot(ng, ShadowLightDirection);
            visibility = nl > 0.0 ? LightVisibility(rel, ng, nl, depth, ScreenUv(rel) * LightScreenSize) : 0.0;
        }
        radiance = lerp(radiance, ShadeWater(w, ng, v, rel, visibility), water);
    }

    // ---- Night lights: radiance of the VIIRS composite on the built-up texels, as luminance ----
    [branch]
    if (p3.y > 0.0 && i.Info.w > 0.5)
    {
        float viirs = exp2(surface.a * 10.625) - 1.0;   // SurfaceTile.DecodeLight (255 / 24)
        // The light of a lit block comes from its streets: meandering lines ~16 m wide every ~90 m on a rotated
        // lattice (about a third of the area), lamps every ~30 m along them, normalised so the mean radiance is
        // the measured one; a pixel wider than a street sees that mean. (No road data yet: OSM roads later.)
        float4 meander = Noise4(i.World.xy / 300.0);
        float2 r = float2(4.0 * i.World.x + 3.0 * i.World.y, 4.0 * i.World.y - 3.0 * i.World.x) * 0.2 + (meander.xy - 0.5) * 60.0;
        float2 f = abs(frac(r / 90.0) - 0.5) * 90.0;   // distance to the nearest streets, m
        float street = saturate(1.0 - min(f.x, f.y) / 5.0);
        street *= street;
        float lamps = Noise4(r / 9.0).z;
        float pattern = lerp(street * lamps * lamps * 18.0, 1.0, saturate(m.PixelSize / 20.0));
        float3 colour = lerp(float3(1.30, 0.93, 0.48), float3(1.0, 1.0, 0.97), meander.w * meander.w * 0.6);   // mostly sodium, some LED; unit luminance
        radiance += colour * (viirs * p3.x * PreExposure * pattern * (1.0 - water));
    }

    // Debug views (TerrainLayerTextures.DebugView): 1 water, sea, surface layer; 2 land class; 3 shore distance;
    // 4 imagery albedo; 5 wave slopes; 6 wave pattern uv and footprint.
    float3 shown = ApplyAtmosphereCurved(DebugAerialPerspectiveInput(radiance), rel);
    [branch]
    if (p3.z > 0.5)
    {
        float3 debug = p3.z < 1.5 ? float3(water, sea, hasSurface)
                     : p3.z < 2.5 ? float3(landClass / 11.0, frac(landClass * 0.37), material.x)
                     : p3.z < 3.5 ? float3(saturate(shoreMetres / 200.0), saturate(-shoreMetres / 200.0), i.Info.y / 100.0)
                     : p3.z < 4.5 ? imagery * 4.0
                     : p3.z < 5.5 ? saturate(tex2Dgrad(WaveSampler, waveUv, waveDx, waveDy).xyx * 4.0 + 0.5)
                     : float3(frac(waveUv), saturate(footprint.x * p2.x * 128.0));
        shown = debug * SkyAmbient.g * 3.0;
    }
    PSOut o;
    o.Color = float4(shown, 1.0);
    o.LinearDepth = float4(depth, 0, 0, 1);
    // Inside the pavement outline the terrain loses the depth test to the pavement (W3, as in PS_Globe).
    o.Depth = LogDepth(depth * (1.0 + saturate(-edge) * 0.01));
    return o;
}

technique GlobeTerrainLayered
{
    pass P0
    {
        VertexShader = compile VS_SHADERMODEL VS_GlobeLayered();
        PixelShader = compile PS_SHADERMODEL PS_GlobeLayered();
    }
}
// ---- end W2 --------------------------------------------------------------------------------------------------
