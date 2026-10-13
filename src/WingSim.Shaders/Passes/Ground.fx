// Flat-world ground (Engine/Graphics/Terrain/TerrainRenderer.cs): the curved-earth ground around the camera out to
// 190 km. Procedural land cover at macro scale (Ground/LandCover: airport grounds with mowing stripes and worn verges,
// farmland), photoscan detail near the camera (Ground/GrassDetail), lit by Lighting/Shading, aerial perspective.
// Writes pre-exposed HDR radiance to SV_Target0 and the view depth (m) to SV_Target1.
//
// World-anchored patterns use coordinates the CPU wraps in double precision (TerrainDetailOrigin, TerrainMacroOrigin),
// so float precision stays sub-millimetre near the camera anywhere on the planet; every pattern is periodic over its wrap.
#define GROUND_AIRPORT_MAP
#include "../Core/Common.hlsli"
#include "../Core/Frame.hlsli"
#include "../Atmosphere/SkyDecl.hlsli"
#include "../Atmosphere/CloudShadowDecl.hlsli"
#include "../Lighting/LightingDecl.hlsli"
#include "../Ground/GroundDecl.hlsli"

cbuffer GroundVertexConstants : register(b0)
{
    float4x4 ViewProj;              // camera-relative render space → clip
    float3 CameraAnchor;            // camera position relative to the curvature origin (render axes), m
    float2 CurvatureInvRadius;      // 1/N (east), 1/M (north)
    float2 TerrainDetailOrigin;     // camera xz wrapped to 16 384 m
    float2 TerrainMacroOrigin;      // camera xz wrapped to 262 144 m
};

cbuffer GroundPixelConstants : register(b0)
{
    FRAME_CONSTANTS
    SKY_CONSTANTS
    CLOUD_SHADOW_CONSTANTS
    LIGHTING_CONSTANTS
    GROUND_CONSTANTS
    AIRPORT_MAP_CONSTANTS
    float4 LandPalette[16];         // TerrainRenderer.Palette (Ground/LandCover)
    float3 GrassMean;               // mean linear colour of the grass photoscan
    float3 GrassDirtMean;           // and of the grass/soil one
};

// Textures: grass detail 0–4, noise 5, airport map 6, lighting 7–11, cloud shadow 12, sky tables 13–14.
GROUND_TEXTURE(GrassAlbedo, 0)
GROUND_TEXTURE(GrassNormal, 1)
GROUND_TEXTURE(GrassOrh, 2)
GROUND_TEXTURE(GrassDirtAlbedo, 3)
GROUND_TEXTURE(GrassDirtOrh, 4)
GROUND_NOISE_RESOURCES(5)
AIRPORT_MAP_RESOURCES(6)
LIGHTING_RESOURCES(7, 8, 9, 10, 11)
CLOUD_SHADOW_RESOURCES(12)
SKY_RESOURCES(13, 14)

#include "../Atmosphere/CloudShadow.hlsli"
#include "../Atmosphere/AerialPerspective.hlsli"
#include "../Lighting/Shading.hlsli"
#include "../Ground/GroundCommon.hlsli"
#include "../Ground/LandCover.hlsli"
#include "../Ground/GrassDetail.hlsli"

struct GroundVSIn
{
    // xz: offset from the camera, m; y: height of the flattened airport ground above the curvature origin's height
    // (written per frame on the CPU).
    float4 Position : POSITION0;
};

struct GroundVSOut
{
    float4 Position : SV_Position;
    float3 Rel : TEXCOORD0;
    float4 World : TEXCOORD1;   // xy detail coordinates (wrapped), zw macro coordinates (wrapped)
    float Depth : TEXCOORD2;
};

GroundVSOut VS_Ground(GroundVSIn i)
{
    GroundVSOut o;
    float2 rel = i.Position.xz;
    // Drop below the anchor's tangent plane: ½(e²/N + n²/M), with east = x and north = −z.
    float2 w = CameraAnchor.xz + rel;
    float drop = 0.5 * (w.x * w.x * CurvatureInvRadius.x + w.y * w.y * CurvatureInvRadius.y);
    float3 p = float3(rel.x, i.Position.y - drop - CameraAnchor.y, rel.y);
    o.Position = mul(float4(p, 1.0), ViewProj);
    o.Rel = p;
    o.World = float4(rel + TerrainDetailOrigin, rel + TerrainMacroOrigin);
    o.Depth = o.Position.w;
    return o;
}

GroundOutput PS_Ground(GroundVSOut i)
{
    float3 rel = i.Rel;
    float dist = length(rel);
    float3 v = rel / -dist;
    float2 p = i.World.xy;
    float2 q = i.World.zw;
    float pixelSize = dist * PixelAngleGround / max(abs(v.y), 0.05);
    float4 airport = AirportDistances(rel.xz);   // pavement edge, boundary, runway strip, unpaved runway (m)
    float edge = airport.x;

    // Under the pavement (drawn first): skip the shading. The depth this shader writes defeats early rejection, so
    // the hidden ground under the runway would otherwise cost as much as the visible grass.
    [branch] if (edge < -3.0)
        return FinishGround(float3(0.0, 0.0, 0.0), rel, i.Depth);

    float inAirport;
    LandCover cover = BlendedCover(rel.xz, rel.y, p, q, pixelSize, airport.y, airport.z, inAirport);

    // Worn verges along the pavement edges: bare soil and sand where jet blast and mowers reach.
    float verge = 1.0 - smoothstep(0.0, 2.0 + 2.5 * Noise4(p / 2.0).y, max(edge, 0.0));
    cover.Weights = lerp(cover.Weights, float2(0.2, 1.0), verge);
    cover.Albedo = lerp(cover.Albedo, Palette(7), verge * 0.6);

    // Unpaved runways: closely mown, paler grass, or bare gravel and dirt.
    float onUnpaved = 1.0 - smoothstep(-2.0, 2.0, airport.w);
    [flatten] if (onUnpaved > 0.0)
    {
        bool bare = AirportMapPlacement.w > 7.0;   // palette index of the unpaved surface: 6 grass, 8 dirt
        cover.Albedo = lerp(cover.Albedo, bare ? Palette(8) : Palette(5) * float3(1.2, 1.15, 1.0), onUnpaved * 0.8);
        cover.Weights = lerp(cover.Weights, bare ? float2(0.1, 1.0) : float2(1.0, 0.25), onUnpaved);
    }

    // Photoscan detail near the camera; gradients taken here, in uniform control flow.
    float near = (1.0 - smoothstep(100.0, 250.0, dist)) * (1.0 - cover.Canopy);
    float2 uv = p / 3.2;
    NoTile t = MakeNoTile(uv, Noise4(p / 32.0).z, ddx(uv), ddy(uv));
    float3 detail = float3(1.0, 1.0, 1.0);
    float3 n = float3(0.0, 1.0, 0.0);
    float ao = 1.0;
    [branch] if (near > 0.0)
    {
        GrassDetail d = SampleGrassDetail(t, cover, near, GrassMean, GrassDirtMean);
        detail = d.Ratio;
        n = TangentToWorld(d.TangentNormal, 0.6 * near);
        ao = d.Occlusion;
    }

    // Mid-distance breakup: a large-scale read of the mix keeps fields and verges from looking flat.
    float mid = smoothstep(150.0, 600.0, dist) * (1.0 - smoothstep(4000.0, 9000.0, dist));
    float3 macroDetail = SrgbToLinearFast(GrassDirtAlbedoTexture.SampleGrad(GrassDirtAlbedoSampler, p / 64.0,
                                                                            t.Dx * (3.2 / 64.0), t.Dy * (3.2 / 64.0)).rgb) / GrassDirtMean;
    detail *= lerp(float3(1.0, 1.0, 1.0), macroDetail, 0.4 * mid * (1.0 - cover.Canopy));

    float3 radiance = ShadeGround(cover.Albedo * detail, 0.95, n, v, ao, rel, i.Depth);
    return FinishGround(radiance, rel, i.Depth);
}

// Depth/normal pre-pass for GTAO (half resolution): level ground, normal up.
PrepassOutput PS_GroundPrepass(GroundVSOut i)
{
    return MakePrepassOutput(i.Depth, float3(0.0, 1.0, 0.0));
}

technique Terrain { pass P0 { VertexShader = compile vs_6_0 VS_Ground(); PixelShader = compile ps_6_0 PS_Ground(); } }
technique TerrainPrepass { pass P0 { VertexShader = compile vs_6_0 VS_Ground(); PixelShader = compile ps_6_0 PS_GroundPrepass(); } }
