// Globe terrain (Engine/Graphics/Terrain/GlobeTerrainRenderer.cs): streamed tiles of real elevation, CDLOD-morphed in
// the vertex shader, shaded through Lighting/Shading with the aerial perspective along the curved Earth. Writes
// pre-exposed HDR radiance to SV_Target0 and the view depth (m) to SV_Target1; the pre-pass technique feeds GTAO.
//  - GlobeTerrain: the procedural material (Terrain/TerrainMaterial), for tiles without data layers.
//  - GlobeTerrainLayered*: imagery, land class, water and night lights (Terrain/TerrainLayers), in variants that keep
//    each pixel shader to the work its nodes need (GlobeTerrainRenderer picks them per node): the full material, near
//    nodes out of every lamp's reach (Unlit), mid nodes (Mid: no magnified tint or 3.2 m detail, zero there), far nodes
//    (Far: no photo detail, the distant lighting model), night (with the street lights) and the debug views.
//
// Vertices are floats in their tile's own frame (east, up, south about the tile centre); TileToCamera, composed on the
// CPU in double, takes them to camera-relative render space. Each vertex carries its position on the parent tile's
// surface (Morph): the CDLOD morph factor blends towards it with distance, so a node becomes its parent exactly before
// the selection switches level. Per-tile values stay in the vertex cbuffer and reach the pixel shader as
// nointerpolation varyings, so the large pixel cbuffer is uploaded once per frame, not once per tile.
#define GROUND_AIRPORT_MAP
#include "../Core/Common.hlsli"
#include "../Core/Frame.hlsli"
#include "../Atmosphere/SkyDecl.hlsli"
#include "../Atmosphere/CloudShadowDecl.hlsli"
#include "../Lighting/LightingDecl.hlsli"
#include "../Ground/GroundDecl.hlsli"

cbuffer TerrainVertexConstants : register(b0)
{
    float4x4 ViewProj;              // camera-relative render space → clip
    float4x4 TileToCamera;          // tile frame → camera-relative render space
    float2 MorphRange;              // morph start distance (m), 1 / morph length
    float4 PatternOrigin;           // pattern coordinates of the tile's north-west corner: detail xy, macro zw (wrapped)
    float2 PatternExtent;           // pattern metres across the tile (east, south)
    // Data layers (TerrainLayerTextures.BindTile):
    float4 ImageryTransform;        // imagery uv = tile uv · x + yz (an ancestor's texture until the tile's own streams in)
    float4 SurfaceTransform;        // the same for the surface layer; w its texels per side (512, or 1024 at level 11)
    float4 LayerInfo;               // imagery texel (m), surface texel (m; 1e4 = no surface layer), has water, has lights
    float4 LayerFrame;              // x animation time (s, modulo 3600)
};

cbuffer TerrainPixelConstants : register(b0)
{
    FRAME_CONSTANTS
    SKY_CONSTANTS
    CLOUD_SHADOW_CONSTANTS
    LIGHTING_CONSTANTS
    GROUND_CONSTANTS
    AIRPORT_MAP_CONSTANTS
    float4 LocalLightReach;         // sphere (camera-relative centre, radius) beyond which no aircraft lamp is perceptible
    float TerrainCameraAltitude;    // camera height above the ellipsoid, m
    float TerrainCurvature;         // curvature drop per squared horizontal distance, 1 / (2 R), 1/m
    float WeatherSnowCover;         // lying snow from the weather, 0..1 (AtmosphericMedium.SnowCover)
    float4 LandPalette[16];         // TerrainRenderer.Palette + GlobeTerrainRenderer.ExtraPalette (Ground/LandCover)
    float4 TerrainLayerParams[48];  // per-frame layer parameters (TerrainLayerTextures.WriteParameters)
};

// Textures. The procedural and the layered pixel shaders share registers 0–4: grass photoscans in one, the data layers
// in the other. Then noise 5, airport map 6, lighting 7–11, cloud shadow 12, sky tables 13–14.
GROUND_TEXTURE(GrassAlbedo, 0)
GROUND_TEXTURE(GrassNormal, 1)
GROUND_TEXTURE(GrassOrh, 2)
GROUND_TEXTURE(GrassDirtAlbedo, 3)
GROUND_TEXTURE(GrassDirtOrh, 4)
#include "../Terrain/TerrainLayersDecl.hlsli"
TERRAIN_LAYER_RESOURCES(0, 1, 2, 3, 4)
GROUND_NOISE_RESOURCES(5)
AIRPORT_MAP_RESOURCES(6)
LIGHTING_RESOURCES(7, 8, 9, 10, 11, 14)
CLOUD_SHADOW_RESOURCES(12)
SKY_RESOURCES(13)

#include "../Atmosphere/CloudShadow.hlsli"
#include "../Atmosphere/AerialPerspective.hlsli"
#include "../Lighting/Shading.hlsli"
#include "../Ground/GroundCommon.hlsli"
#include "../Ground/LandCover.hlsli"
#include "../Ground/GrassDetail.hlsli"
#include "../Terrain/TerrainShading.hlsli"
#include "../Terrain/TerrainMaterial.hlsli"
#include "../Terrain/TerrainLayers.hlsli"

// ---- Vertex stage -------------------------------------------------------------------------------------------------
struct GlobeVSIn
{
    float3 Position : POSITION0;
    float3 Morph : TEXCOORD0;
    float4 Normals : NORMAL0;     // fine x, z; coarse x, z (tile frame, y ≥ 0)
    float2 Water : TEXCOORD1;     // fine, coarse water depth (m)
    float2 Uv : TEXCOORD2;        // 0..1 across the tile
};

struct GlobeVSOut
{
    float4 Position : SV_Position;
    float4 RelDepth : TEXCOORD0;     // camera-relative position, view depth
    float4 World : TEXCOORD1;        // detail xy, macro zw pattern coordinates
    float4 NormalWater : TEXCOORD2;  // render-space normal, water depth
    float2 Uv : TEXCOORD3;
};

struct GlobeLayeredVSOut
{
    GlobeVSOut Base;
    float4 LayerUv : TEXCOORD4;                    // imagery uv, surface uv
    nointerpolation float4 Info : TEXCOORD5;       // LayerInfo
    nointerpolation float2 Frame : TEXCOORD6;      // animation time (s), surface texels per side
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

GlobeLayeredVSOut VS_GlobeLayered(GlobeVSIn i)
{
    GlobeLayeredVSOut o;
    o.Base = VS_Globe(i);
    o.LayerUv = float4(i.Uv * ImageryTransform.x + ImageryTransform.yz, i.Uv * SurfaceTransform.x + SurfaceTransform.yz);
    o.Info = LayerInfo;
    o.Frame = float2(LayerFrame.x, SurfaceTransform.w);
    return o;
}

// ---- Shared pixel setup -------------------------------------------------------------------------------------------
// The material input of a terrain fragment. Returns false when the fragment is hidden (behind the pre-pass depth, or
// under the pavement drawn before it); the caller discards it.
bool TerrainInput(GlobeVSOut i, out TerrainMaterialInput m)
{
    float3 rel = i.RelDepth.xyz;
    float depth = i.RelDepth.w;
    float dist = length(rel);
    m.Position = rel;
    m.Distance = dist;
    m.View = rel / -dist;
    m.Normal = normalize(i.NormalWater.xyz);
    m.WaterDepth = i.NormalWater.w;
    m.TileUv = i.Uv;
    m.World = i.World;
    m.PixelSize = dist * PixelAngleGround / max(abs(dot(m.View, m.Normal)), 0.05);
    m.Height = TerrainCameraAltitude + rel.y + dot(rel.xz, rel.xz) * TerrainCurvature;
    // Under the pavement: drop the fragment. Terrain in front of the pavement (a hill between the camera and the runway)
    // lies elsewhere on the map and still draws. The 3 m of tolerance keep narrow grass islands (thinner than the 5 m
    // map texels, where the bilinear distance turns negative) from opening holes; inside that band the fragment is
    // pushed back in depth (FinishTerrain), so the pavement wins where the coarser terrain mesh bridges above it.
    m.Airport = AirportDistances(rel.xz);
    return !HiddenByPrepass(rel, depth) && m.Airport.x + 3.0 >= 0.0;
}

// ---- Procedural material ------------------------------------------------------------------------------------------
GroundOutput PS_Globe(GlobeVSOut i)
{
    TerrainMaterialInput m;
    [branch] if (!TerrainInput(i, m))
        discard;
    // Gradients before the material's branches.
    float2 uv = i.World.xy / 3.2;
    NoTile t = MakeNoTile(uv, Noise4(i.World.xy / 32.0).z, ddx(uv), ddy(uv));
    TerrainSurface s = EvaluateTerrainMaterial(m, t);
    float alpha = SpecularAntiAliasedAlpha(s.Normal, max(s.Roughness * s.Roughness, 0.002));
    float3 radiance = ShadeTerrain(s, alpha, m.Normal, m.View, m.Position, i.RelDepth.w, LocalLightCount);
    return FinishTerrain(ApplyAtmosphereCurved(DebugAerialPerspectiveInput(radiance), m.Position), i.RelDepth.w, m.Airport.x);
}

PrepassOutput PS_GlobePrepass(GlobeVSOut i)
{
    return MakePrepassOutput(i.RelDepth.w, i.NormalWater.xyz);
}

// ---- Layered material ---------------------------------------------------------------------------------------------
// One function, specialised per technique by its literal arguments:
//  farLevel 0 every term (near nodes), 1 mid nodes (beyond ~1.4 km), 2 far nodes (beyond ~4 km);
//  night: the street lights (by day their code, even behind a branch daylight never takes, cost ~0.9 ms in registers);
//  debug: the layer debug views (TerrainLayerTextures.DebugView), without the land detail;
//  lamps: evaluate the aircraft's lamps (false for near nodes out of every lamp's reach).
GroundOutput LayeredTerrain(GlobeLayeredVSOut input, uint farLevel, bool night, bool debug, bool lamps)
{
    GlobeVSOut i = input.Base;
    TerrainMaterialInput m;
    [branch] if (!TerrainInput(i, m))
        discard;
    float3 rel = m.Position;
    float depth = i.RelDepth.w;
    float dist = m.Distance;
    float3 v = m.View;
    float3 ng = m.Normal;
    float edge = m.Airport.x;
    float time = input.Frame.x;
    float surfaceTexels = input.Frame.y;   // 512, or 1024 at level 11 (SurfaceTile.SizeFor)
    float imageryTexel = input.Info.x;
    float surfaceTexel = input.Info.y;

    // Every implicit-gradient read and derivative in uniform control flow, before the branches.
    float2 uvI = input.LayerUv.xy, uvS = input.LayerUv.zw;
    float2 fI = abs(ddx(uvI)) + abs(ddy(uvI));
    float2 fS = abs(ddx(uvS)) + abs(ddy(uvS));
    float2 uvImagery = ClampToTexture(uvI, fI, 1024.0);
    float3 imagery = SrgbToLinearFast(ImageryTexture.Sample(ImagerySampler, uvImagery).rgb);
    float4 p0 = TerrainLayerParams[0];
    float4 p2 = TerrainLayerParams[2];
    float4 p3 = TerrainLayerParams[3];    // cd/m² per nW cm⁻² sr⁻¹ × night × PreExposure, night, debug view, sec(latitude)
    float4 p6 = TerrainLayerParams[6];    // magnification fade (start, end), low-tint mip width
    float4 p7 = TerrainLayerParams[7];    // Rec.709 luminance weights, dryness offset
    float4 p24 = TerrainLayerParams[24];  // 1 / feather (1/m), mown-grass pixel sizes (m) full .y → none .z, pavement guard (m)
    // The same imagery 8 texels wide (mip 3: ~80 m at 10 m texels): the low-frequency tint near the camera.
    float3 imageryLow = SrgbToLinearFast(ImageryTexture.SampleGrad(ImagerySampler, uvImagery, float2(p6.w, 0.0), float2(0.0, p6.w)).rgb);
    float4 surface = SurfaceTexture.Sample(SurfaceSampler, ClampToTexture(uvS, fS, surfaceTexels));
    // Pattern gradients from the view geometry: footprint along east and south, in pattern units (Mercator metres:
    // ground metres × sec(latitude)).
    float2 footprint = GroundFootprint(rel, dist, float2(1.0, 0.0), float2(0.0, 1.0)) * p3.w;
    NoTile t = MakeNoTile(i.World.xy / 3.2, Noise4(i.World.xy / 32.0).z, float2(footprint.x / 3.2, 0.0), float2(0.0, footprint.y / 3.2));
    // The same photos at ~13× scale: texture between 100 m and 3 km.
    NoTile tm = MakeNoTile(i.World.xy / 41.0, Noise4(i.World.xy / 512.0).w, float2(footprint.x / 41.0, 0.0), float2(0.0, footprint.y / 41.0));
    // Wave cascades on rotated lattices (OceanWaves.PatternPeriodB): A = (4, 3)/5 at 1/2048, B = (12, 5)/13 at 1/1024.
    float2 waveUv = float2(4.0 * i.World.x + 3.0 * i.World.y, 4.0 * i.World.y - 3.0 * i.World.x) * p2.x;
    float2 waveDx = float2(4.0, -3.0) * (footprint.x * p2.x), waveDy = float2(3.0, 4.0) * (footprint.y * p2.x);
    float2 waveUvB = float2(12.0 * i.World.x + 5.0 * i.World.y, 12.0 * i.World.y - 5.0 * i.World.x) * p2.y;
    float2 waveDxB = float2(12.0, -5.0) * (footprint.x * p2.y), waveDyB = float2(5.0, 12.0) * (footprint.y * p2.y);

    // Land class of the four nearest surface texels; their materials blend bilinearly (a class read at one texel would
    // step the roughness and detail at every 19 m class boundary). G = class · 20, + 10 on sea texels
    // (SurfaceTile.EncodeClass): the class is G / 20 rounded down, the sea its half step.
    bool hasSurface = surfaceTexel < 5000.0;
    float2 st = saturate(uvS) * surfaceTexels - 0.5;
    float2 sf = frac(st);
    float texelUv = 1.0 / surfaceTexels;
    float2 s0 = (floor(st) + 0.5) * texelUv;
    float4 classCodes = float4(SurfaceTexture.SampleLevel(SurfaceSampler, s0, 0).g,
                               SurfaceTexture.SampleLevel(SurfaceSampler, s0 + float2(texelUv, 0.0), 0).g,
                               SurfaceTexture.SampleLevel(SurfaceSampler, s0 + float2(0.0, texelUv), 0).g,
                               SurfaceTexture.SampleLevel(SurfaceSampler, s0 + texelUv, 0).g) * 12.75;
    float4 classes = floor(classCodes + 0.02);
    uint4 classIndex = (uint4)classes;
    float4 bw = float4((1.0 - sf.x) * (1.0 - sf.y), sf.x * (1.0 - sf.y), (1.0 - sf.x) * sf.y, sf.x * sf.y);
    float4 m00 = TerrainLayerParams[8 + classIndex.x], m10 = TerrainLayerParams[8 + classIndex.y];
    float4 m01 = TerrainLayerParams[8 + classIndex.z], m11 = TerrainLayerParams[8 + classIndex.w];
    float4 material = m00 * bw.x + m10 * bw.y + m01 * bw.z + m11 * bw.w;   // roughness, (kind), detail strength, macro variation
    float4 kinds = float4(m00.y, m10.y, m01.y, m11.y);
    float grassWeight = dot(bw, step(kinds, 0.5));
    float soilWeight = dot(bw, step(abs(kinds - 1.0), 0.5));
    float canopyWeight = dot(bw, step(abs(kinds - 2.0), 0.5));

    // Imagery texels magnified on screen are a blur, never a foreground: within a few texels of the camera the
    // imagery's low-frequency colour tints the class's detail materials instead. Aerodrome grounds (the airport map's
    // mown grass, feathered over ~80 m): seen from a distance they are the satellite's own grass; only up close (pixels
    // under ~1 m) the mown-grass material, the imagery then a clamped dryness and brightness tint. Within ~30 m of
    // pavement the imagery's 10 m pixels mix in concrete, so there it keeps only its brightness on the grass's chroma.
    float magnified = 1.0 - smoothstep(p6.x * imageryTexel, p6.y * imageryTexel, dist);
    float grounds = saturate(0.5 - m.Airport.y * p24.x);
    float mownWeight = grounds * (1.0 - smoothstep(p24.y, p24.z, m.PixelSize));
    material = lerp(material, TerrainLayerParams[11], mownWeight);   // the grass class material (LandClass.Grass = 3)
    grassWeight = lerp(grassWeight, 1.0, mownWeight);
    soilWeight *= 1.0 - mownWeight;
    canopyWeight *= 1.0 - mownWeight;

    // Water: the shore from the signed distance (sub-texel), anti-aliased over the pixel footprint; without a surface
    // layer, the elevation tile's bathymetry. Never water on an aerodrome's grounds (a coarse surface tile can smear a
    // nearby river over it while finer tiles stream in).
    float shoreMetres = (surface.r * 255.0 - 128.0) / 16.0 * surfaceTexel;
    float water = hasSurface ? saturate(shoreMetres / max(m.PixelSize, 0.5) + 0.5) : saturate(m.WaterDepth - 0.5);
    float sea = hasSurface ? dot(bw, step(0.25, classCodes - classes)) : 1.0;
    water *= smoothstep(-15.0, 15.0, m.Airport.y);

    // ---- Land: imagery albedo; mid-range variation breaks the 10 m texels, photo detail up close ----
    float3 n = ng;
    float ao = 1.0;
    float4 nz = Noise4(i.World.xy / 24.0);
    float3 albedo = imagery * (1.0 + material.w * (nz.x + nz.y - 1.0) * (1.0 - smoothstep(1500.0, 4000.0, dist)));
    if (!debug)
    {
        // Pavement guard on the grounds: the imagery's brightness, within 0.7–1.4 of mown grass, on its chroma.
        float3 grassColour = Palette(5);
        float grassY = dot(grassColour, p7.rgb);
        float guard = grounds * (1.0 - smoothstep(p24.w * 0.5, p24.w, edge));
        albedo = lerp(albedo, grassColour * clamp(dot(albedo, p7.rgb) / grassY, 0.7, 1.4), guard);
        if (farLevel < 2)
        {
            if (farLevel < 1)
                albedo = lerp(albedo, imageryLow * albedo / max(imagery, 0.0015), magnified * (1.0 - mownWeight));
            [branch] if (mownWeight > 0.0)
            {
                // The mown grass's colours and yellowed patches. The imagery's dryness (red over green, ~0.6 for green
                // grass, ~1.1 for straw) yellows it at most half way, its brightness moves it ±10 %; neither within
                // ~30 m of pavement, whose grey would leak in.
                float dry = saturate(imageryLow.r / max(imageryLow.g, 0.0015) * 2.0 - p7.w) * 0.5;
                float tintWeight = smoothstep(15.0, 40.0, edge);
                float3 mown = lerp(Palette(5), Palette(6), saturate(saturate(nz.z * 1.4 - 0.5) * 0.7 + dry * tintWeight));
                float brightness = clamp(dot(imageryLow, p7.rgb) / dot(mown, p7.rgb), 0.9, 1.1);
                albedo = lerp(albedo, mown * lerp(1.0, brightness, tintWeight), mownWeight);
            }
            // Photo detail by land class in two octaves: 3.2 m (relief, AO) within ~400 m, ~40 m (brightness only)
            // from ~100 m to ~3 km, where the 10 m imagery alone would look soft.
            float mid = smoothstep(40.0, 160.0, dist) * (1.0 - smoothstep(1800.0, 3500.0, dist));
            float near = farLevel < 1 ? 1.0 - smoothstep(150.0, 450.0, dist) : 0.0;
            [branch] if ((near > 0.0 || mid > 0.0) && water < 1.0)
            {
                float strength = material.z;
                float3 none = ng;
                float noAo = 1.0;
                [branch] if (grassWeight > 0.0)
                {
                    if (farLevel < 1)
                        albedo *= DetailRatio(DetailGrassTexture, DetailGrassSampler, t, n, ao, strength * grassWeight * near);
                    albedo *= DetailRatio(DetailGrassTexture, DetailGrassSampler, tm, none, noAo, 0.8 * strength * grassWeight * mid);
                }
                [branch] if (soilWeight > 0.0)
                {
                    if (farLevel < 1)
                        albedo *= DetailRatio(DetailSoilTexture, DetailSoilSampler, t, n, ao, strength * soilWeight * near);
                    albedo *= DetailRatio(DetailSoilTexture, DetailSoilSampler, tm, none, noAo, 0.8 * strength * soilWeight * mid);
                }
                [branch] if (canopyWeight > 0.0)
                {
                    // Canopy: crowns of a few metres in light and shade.
                    float crowns = 0.7 + 0.6 * Noise4(i.World.xy / 5.0).w;
                    albedo *= lerp(1.0, crowns, canopyWeight * max(near, 0.5 * mid));
                    ao = lerp(ao, 0.85, canopyWeight * near);
                }
            }
        }
    }
    float verge = 1.0 - smoothstep(0.0, 2.0 + 2.5 * Noise4(i.World.xy / 2.0).y, max(edge, 0.0));
    albedo = lerp(albedo, Palette(7), verge * 0.6);
    // Lying snow from the weather on the less steep ground.
    albedo = lerp(albedo, Palette(10), WeatherSnowCover * saturate((ng.y - 0.6) * 5.0));

    TerrainSurface s;
    s.Albedo = albedo;
    s.Roughness = material.x;
    s.Normal = n;
    s.Occlusion = ao;
    float alpha = SpecularAntiAliasedAlpha(n, max(s.Roughness * s.Roughness, 0.002));

    float3 radiance = 0.0;
    [branch] if (water < 1.0)
    {
        // Far nodes: only the distant model (glossy wetland or snow have a sub-pixel full-lighting specular there).
        if (farLevel > 0)
            radiance = ShadeDistantGround(s, ng, v, rel);
        else
            radiance = ShadeTerrain(s, alpha, ng, v, rel, depth, lamps ? LocalLightCount : 0.0);
    }

    // ---- Water ----
    [branch] if (water > 0.0)
    {
        float2 slopeA = WaveTexture.SampleGrad(WaveSampler, waveUv, waveDx, waveDy).xy;
        float2 slopeB = WaveTexture.SampleGrad(WaveSampler, waveUvB, waveDxB, waveDyB).zw;
        // Back from each cascade's frame to east/south.
        float2 waves = slopeA.x * float2(0.8, 0.6) + slopeA.y * float2(-0.6, 0.8)
                     + slopeB.x * float2(0.923077, 0.384615) + slopeB.y * float2(-0.384615, 0.923077);
        float4 foamNoise = Noise4(i.World.xy / 9.0 + p0.xy * (time * 0.15));
        // The water colour from the imagery's low frequencies (ships, wakes and glint averaged out), trusted where the
        // imagery is Sentinel-2 (≤ 40 m texels), not the base map; capped so residual glint cannot whiten it.
        WaterSurface w = EvaluateWater(m, waves, time, sea, max(shoreMetres, 0.0), min(imageryLow, 0.04),
                                       1.0 - smoothstep(40.0, 160.0, imageryTexel), foamNoise);
        // The aircraft's shadow on the water: shadow cascades within the focus range only.
        float visibility = 1.0;
        [branch] if (depth < 600.0)
        {
            float nl = dot(ng, ShadowLightDirection);
            visibility = nl > 0.0 ? LightVisibility(rel, ng, nl, depth, ScreenUv(rel) * LightScreenSize, 16) : 0.0;
        }
        radiance = lerp(radiance, ShadeWater(w, ng, v, rel, visibility), water);
    }

    // ---- Night lights: radiance of the VIIRS composite on the built-up texels, as luminance ----
    if (night)
    {
        [branch] if (p3.y > 0.0 && input.Info.w > 0.5)
        {
            // Radiance (SurfaceTile.DecodeLight, 255 / 24): of the lit road surface where the tile has streets (level 0;
            // B: signed distance to the nearest road surface, 16 per texel around 128, 255 = none), the area mean
            // elsewhere and in every mip.
            float viirs = exp2(surface.a * 10.625) - 1.0;
            float streetCode = surface.b * 255.0;
            // Lamps: high-pressure sodium (~2000 K) or 4000 K LED by district, unit luminance in linear Rec.709.
            float4 lampSodium = TerrainLayerParams[20];   // sodium rgb, lamp cell (m)
            float4 lampLed = TerrainLayerParams[21];      // LED rgb, cell area (m²)
            float4 lampRange = TerrainLayerParams[22];    // pixel sizes (m): points from .x–.y, the mean from .z–.w
            float4 lampPool = TerrainLayerParams[23];     // LED share gain and offset, pool radius (m), pool area (m²)
            float ledShare = saturate(Noise4(i.World.xy / 512.0).w * lampPool.x - lampPool.y);
            float3 sodium = lampSodium.rgb, led = lampLed.rgb;
            // Near (pixels under ~3 m): the lit road surface itself, in pools under lamps ~30 m apart.
            float roadMetres = (streetCode - 128.0) / 16.0 * surfaceTexel;
            float pools = 0.5 + Noise4(i.World.xy / 9.0).z;
            float3 emitted = (streetCode < 254.5 ? viirs * saturate(0.5 - roadMetres / max(m.PixelSize, 1.0)) * pools : viirs)
                           * lerp(sodium, led, ledShare);
            // Farther: the light gathered into lamp points. The cell grows with the pixel in octaves of 25 m (a lamp per
            // ~2.5 pixels), the two nearest octaves blended; beyond ~150–300 m pixels the area mean takes over.
            float far = smoothstep(lampRange.z, lampRange.w, m.PixelSize);
            float mid = smoothstep(lampRange.x, lampRange.y, m.PixelSize) * (1.0 - far);
            [branch] if (mid > 0.0)
            {
                float octave = max(log2(m.PixelSize * 2.5 / lampSodium.w), 0.0);
                float cellA = lampSodium.w * exp2(floor(octave));
                float3 pointsA = LampPoints(i.World.xy, uvS, surfaceTexels, surfaceTexel, p3.w, m.PixelSize, cellA, ledShare, sodium, led, lampPool.z, lampPool.w);
                float3 pointsB = LampPoints(i.World.xy, uvS, surfaceTexels, surfaceTexel, p3.w, m.PixelSize, cellA * 2.0, ledShare, sodium, led, lampPool.z, lampPool.w);
                emitted = lerp(emitted, lerp(pointsA, pointsB, frac(octave)), mid);
            }
            emitted = lerp(emitted, viirs * lerp(sodium, led, ledShare), far);
            // Not inside a loaded airport's grounds: there the airport draws its own floodlights.
            float outsideAirport = smoothstep(-15.0, 15.0, m.Airport.y);
            radiance += emitted * (p3.x * PreExposure * (1.0 - water) * outsideAirport);
        }
    }

    float3 shown = ApplyAtmosphereCurved(DebugAerialPerspectiveInput(radiance), rel);
    // Debug views: 1 water, sea, surface layer; 2 land class; 3 shore distance; 4 imagery albedo; 5 wave slopes;
    // 6 wave pattern uv and footprint.
    if (debug)
    {
        [branch] if (p3.z > 0.5)
        {
            float landClass = classes.x;
            float3 view = p3.z < 1.5 ? float3(water, sea, hasSurface ? 1.0 : 0.0)
                        : p3.z < 2.5 ? float3(landClass / 11.0, frac(landClass * 0.37), material.x)
                        : p3.z < 3.5 ? float3(saturate(shoreMetres / 200.0), saturate(-shoreMetres / 200.0), surfaceTexel / 100.0)
                        : p3.z < 4.5 ? imagery * 4.0
                        : p3.z < 5.5 ? saturate(WaveTexture.SampleGrad(WaveSampler, waveUv, waveDx, waveDy).xyx * 4.0 + 0.5)
                        : float3(frac(waveUv), saturate(footprint.x * p2.x * 128.0));
            shown = view * SkyAmbient.g * 3.0;
        }
    }
    return FinishTerrain(shown, depth, edge);
}

GroundOutput PS_GlobeLayered(GlobeLayeredVSOut i) { return LayeredTerrain(i, 0, false, false, true); }
GroundOutput PS_GlobeLayeredUnlit(GlobeLayeredVSOut i) { return LayeredTerrain(i, 0, false, false, false); }
GroundOutput PS_GlobeLayeredMid(GlobeLayeredVSOut i) { return LayeredTerrain(i, 1, false, false, true); }
GroundOutput PS_GlobeLayeredFar(GlobeLayeredVSOut i) { return LayeredTerrain(i, 2, false, false, true); }
GroundOutput PS_GlobeLayeredNight(GlobeLayeredVSOut i) { return LayeredTerrain(i, 0, true, false, true); }
GroundOutput PS_GlobeLayeredDebug(GlobeLayeredVSOut i) { return LayeredTerrain(i, 0, false, true, true); }

#define TERRAIN_TECHNIQUE(name, vs, ps) technique name { pass P0 { VertexShader = compile vs_6_0 vs(); PixelShader = compile ps_6_0 ps(); } }
TERRAIN_TECHNIQUE(GlobeTerrain, VS_Globe, PS_Globe)
TERRAIN_TECHNIQUE(GlobeTerrainPrepass, VS_Globe, PS_GlobePrepass)
TERRAIN_TECHNIQUE(GlobeTerrainLayered, VS_GlobeLayered, PS_GlobeLayered)
TERRAIN_TECHNIQUE(GlobeTerrainLayeredUnlit, VS_GlobeLayered, PS_GlobeLayeredUnlit)
TERRAIN_TECHNIQUE(GlobeTerrainLayeredMid, VS_GlobeLayered, PS_GlobeLayeredMid)
TERRAIN_TECHNIQUE(GlobeTerrainLayeredFar, VS_GlobeLayered, PS_GlobeLayeredFar)
TERRAIN_TECHNIQUE(GlobeTerrainLayeredNight, VS_GlobeLayered, PS_GlobeLayeredNight)
TERRAIN_TECHNIQUE(GlobeTerrainLayeredDebug, VS_GlobeLayered, PS_GlobeLayeredDebug)
