// Terrain: the curved-earth ground around the camera out to 190 km. Procedural land cover (airport
// grounds with mowing stripes and worn verges, farmland fields with hedgerows, tracks and forest) at
// macro scale, CC0 photoscan detail (grass, grass/soil, soil; stochastic tiling, height-based blending)
// near the camera, aerial perspective from Common.fxh. Writes HDR radiance (pre-exposed) to COLOR0 and
// the view depth in metres to COLOR1, like the opaque techniques of Model.fx.
//
// World-anchored patterns use coordinates that the CPU wraps in double precision (TerrainDetailOrigin,
// TerrainMacroOrigin), so float precision stays sub-millimetre near the camera anywhere on the planet;
// every procedural pattern is periodic over its wrap.
#include "GroundCommon.fxh"

GROUND_SAMPLER(GrassAlbedo)
GROUND_SAMPLER(GrassNormal)
GROUND_SAMPLER(GrassOrh)        // occlusion, roughness, height
GROUND_SAMPLER(GrassDirtAlbedo)
GROUND_SAMPLER(GrassDirtOrh)

// Airport map (CPU-built, see AirportGroundMap.cs), a square aligned with the airport's plan axes: R = (signed
// distance to the nearest pavement edge + 8 m) / 40 m, G = (signed distance to the airport boundary + 64 m) / 128 m,
// B = same for the runway strips, A = same for unpaved runways. Bilinear filtering of a distance field is exact
// for straight edges.
texture AirportMapTexture;
sampler AirportMapSampler = sampler_state
{
    Texture = <AirportMapTexture>;
    MinFilter = Linear; MagFilter = Linear; MipFilter = None;
    AddressU = Clamp; AddressV = Clamp;
};

// =================================================================================================
// Terrain
// =================================================================================================
float3 CameraAnchor;          // camera position relative to the curvature origin (render axes), m
float2 CurvatureInvRadius;    // 1/N (east), 1/M (north)
float2 TerrainDetailOrigin;   // camera xz wrapped to DetailWrap, m
float2 TerrainMacroOrigin;    // camera xz wrapped to MacroWrap, m
static const float DetailWrap = 16384.0;
static const float MacroWrap = 262144.0;

// Airport map placement: xy = camera-relative xz of the map centre, z = 1 / its size (m), w = unpaved runway
// surface (0 grass, 1 gravel/dirt); axes: render xz of the map's +u (plan east) and +v (plan south) axes (the
// airport's plan is rotated against the render anchor's frame by the curvature between them).
float4 AirportMapPlacement;
float4 AirportMapAxes;

float2 AirportMapUv(float2 relXz)
{
    float2 d = relXz - AirportMapPlacement.xy;
    return float2(dot(d, AirportMapAxes.xy), dot(d, AirportMapAxes.zw)) * AirportMapPlacement.z + 0.5;
}
float4 RunwayAxis;            // camera-relative xz of a point on the main runway's centre line, its axis (unit) xz

// Mean linear colour of each terrain texture (detail ratios are taken against it).
float3 GrassMean;
float3 GrassDirtMean;

struct TerrainVSIn
{
    float4 Position : POSITION0;  // xz: offset from the camera, m; y: height of the flattened airport ground above the
                                  // curvature origin's height (written per frame on the CPU: no vertex textures in MojoShader)
};

struct TerrainVSOut
{
    float4 Position : POSITION0;
    float3 Rel      : TEXCOORD0;
    float4 World    : TEXCOORD1;  // xy: detail coordinates (wrapped), zw: macro coordinates (wrapped)
    float  Depth    : TEXCOORD2;
};

TerrainVSOut VS_Terrain(TerrainVSIn i)
{
    TerrainVSOut o;
    float2 rel = i.Position.xz;
    // Drop below the anchor's tangent plane: ½(e²/N + n²/M), with east = x and north = −z.
    float2 w = CameraAnchor.xz + rel;
    float drop = 0.5 * (w.x * w.x * CurvatureInvRadius.x + w.y * w.y * CurvatureInvRadius.y);
    float height = i.Position.y;
    float3 p = float3(rel.x, height - drop - CameraAnchor.y, rel.y);
    o.Position = mul(float4(p, 1.0), ViewProj);
    o.Rel = p;
    o.World = float4(rel + TerrainDetailOrigin, rel + TerrainMacroOrigin);
    o.Depth = o.Position.w;
    return o;
}

#include "GroundCover.fxh"

PSOut PS_Terrain(TerrainVSOut i)
{
    float3 rel = i.Rel;
    float dist = length(rel);
    float3 v = rel / -dist;
    float2 p = i.World.xy;   // detail coordinates (wrapped)
    float2 q = i.World.zw;   // macro coordinates (wrapped)
    float pixelSize = dist * PixelAngleGround / max(abs(v.y), 0.05);

    // Airport map: distance to pavement, airport boundary and runway strip (signed, m).
    float4 map = tex2Dlod(AirportMapSampler, float4(AirportMapUv(rel.xz), 0, 0));
    float edge = map.r * 40.0 - 8.0;

    // Under the pavement (drawn first, it masks these pixels in the stencil): skip the shading. The depth
    // written by the shader defeats early stencil rejection, so without this the hidden terrain under the
    // runway would cost as much as the visible grass.
    [branch]
    if (edge < -3.0)
        return Finish(float3(0, 0, 0), rel, i.Depth);
    float boundary = map.g * 128.0 - 64.0;
    float strip = map.b * 128.0 - 64.0;

    // Land cover: airport grounds inside the boundary, farmland outside, blended across the fence.
    float inAirport = 1.0 - smoothstep(-15.0, 15.0, boundary);
    LandCover cover = AirportGrass(rel.xz, rel.y, p, strip);
    if (inAirport < 1.0)
    {
        LandCover rural = RuralCover(q, pixelSize);
        cover.Albedo = lerp(rural.Albedo, cover.Albedo, inAirport);
        cover.Weights = lerp(rural.Weights, cover.Weights, inAirport);
        cover.Canopy = rural.Canopy * (1.0 - inAirport);
    }

    // Worn verges along the pavement edges: bare soil and sand where jet blast and mowers reach.
    float ragged = Noise4(p / 2.0).y;
    float verge = 1.0 - smoothstep(0.0, 2.0 + 2.5 * ragged, max(edge, 0.0));
    cover.Weights = lerp(cover.Weights, float2(0.2, 1.0), verge);
    cover.Albedo = lerp(cover.Albedo, Palette(7.0), verge * 0.6);

    // Unpaved runways: closely mown, paler grass, or bare gravel and dirt.
    float onUnpaved = 1.0 - smoothstep(-2.0, 2.0, map.a * 128.0 - 64.0);
    [flatten]
    if (onUnpaved > 0.0)
    {
        bool bare = AirportMapPlacement.w > 7.0; // palette index of the unpaved surface: 6 grass, 8 dirt
        cover.Albedo = lerp(cover.Albedo, bare ? Palette(8.0) : Palette(5.0) * float3(1.2, 1.15, 1.0), onUnpaved * 0.8);
        cover.Weights = lerp(cover.Weights, bare ? float2(0.1, 1.0) : float2(1.0, 0.25), onUnpaved);
    }

    // Detail textures (grass, grass/soil photoscans; stochastic tiling) near the camera, as ratios to their
    // mean colour so near and far agree; the soil shows through the grass by height. Gradients are taken
    // before the branch (explicit-gradient reads are safe inside it); beyond 250 m only the macro read runs.
    float near = (1.0 - smoothstep(100.0, 250.0, dist)) * (1.0 - cover.Canopy);
    float2 uv = p / 3.2;
    NoTile t = MakeNoTile(uv, Noise4(p / 32.0).z, ddx(uv), ddy(uv));
    float3 detail = float3(1, 1, 1);
    float3 n = float3(0, 1, 0);
    float ao = 1.0;
    [branch]
    if (near > 0.0)
    {
        float3 gA = SrgbToLinearFast(SampleA(GrassAlbedoSampler, t).rgb);
        float3 gB = SrgbToLinearFast(SampleB(GrassAlbedoSampler, t).rgb);
        float wg = NoTileWeight(t, gA, gB);
        float3 grass = lerp(gA, gB, wg) / GrassMean;
        float3 mixed = SrgbToLinearFast(lerp(SampleA(GrassDirtAlbedoSampler, t).rgb, SampleB(GrassDirtAlbedoSampler, t).rgb, wg)) / GrassDirtMean;
        // Normal and ORH from the dominant read only (a blended normal map adds little on grass).
        bool useB = wg > 0.5;
        float3 orhGrass = useB ? SampleB(GrassOrhSampler, t).rgb : SampleA(GrassOrhSampler, t).rgb;
        float hMix = useB ? SampleB(GrassDirtOrhSampler, t).b : SampleA(GrassDirtOrhSampler, t).b;
        // Height-based blend: the soil of the mix shows where it lies higher than the grass canopy, weighted
        // by the land cover (more soil on worn verges and bare fields).
        float wMix = saturate((cover.Weights.y * 1.2 - cover.Weights.x * 0.6 + (hMix - orhGrass.b) * 0.8 + 0.2) / 0.3);
        detail = lerp(float3(1, 1, 1), lerp(grass, mixed, wMix), near);
        float3 nTs = UnpackNormal(useB ? SampleB(GrassNormalSampler, t).rgb : SampleA(GrassNormalSampler, t).rgb);
        n = TangentToWorld(nTs, 0.6 * near);
        ao = lerp(1.0, lerp(orhGrass.r, saturate(0.6 + hMix * 0.8), wMix), near);
    }

    // Mid-distance breakup: a large-scale read of the mix keeps fields and verges from looking flat.
    float mid = smoothstep(150.0, 600.0, dist) * (1.0 - smoothstep(4000.0, 9000.0, dist));
    float3 macroDetail = SrgbToLinearFast(tex2Dgrad(GrassDirtAlbedoSampler, p / 64.0, t.Dx * (3.2 / 64.0), t.Dy * (3.2 / 64.0)).rgb) / GrassDirtMean;
    detail *= lerp(float3(1, 1, 1), macroDetail, 0.4 * mid * (1.0 - cover.Canopy));

    float3 albedo = cover.Albedo * detail;
    float3 radiance = ShadeGround(albedo, 0.95, n, v, ao, rel, i.Depth);
    return Finish(radiance, rel, i.Depth);
}

technique Terrain
{
    pass P0
    {
        VertexShader = compile VS_SHADERMODEL VS_Terrain();
        PixelShader = compile PS_SHADERMODEL PS_Terrain();
    }
}

// Depth/normal pre-pass for GTAO (half resolution): flat ground, normal up.
PrepassOutput PS_TerrainPrepass(TerrainVSOut i)
{
    return MakePrepassOutput(i.Depth, float3(0, 1, 0));
}

technique TerrainPrepass
{
    pass P0
    {
        VertexShader = compile VS_SHADERMODEL VS_Terrain();
        PixelShader = compile PS_SHADERMODEL PS_TerrainPrepass();
    }
}
