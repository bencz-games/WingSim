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

// Land-cover albedos (linear, point-sampled float texture; TerrainRenderer.Palette lists them): data,
// not shader literals, which would not fit the constant registers next to the lighting.
texture PaletteTexture;
sampler PaletteSampler = sampler_state
{
    Texture = <PaletteTexture>;
    MinFilter = Point; MagFilter = Point; MipFilter = None;
    AddressU = Clamp; AddressV = Clamp;
};

float3 Palette(float index)
{
    return tex2Dlod(PaletteSampler, float4((index + 0.5) / 16.0, 0.5, 0, 0)).rgb;
}

// ---- Land cover ---------------------------------------------------------------------------------
// Noise cell sizes divide the wraps into multiples of 256 lattice cells (the noise texture's period):
// detail coordinates use 64/k m cells, macro coordinates 1024/k m cells.

struct LandCover
{
    float3 Albedo;      // linear albedo at macro scale
    float2 Weights;     // detail texture weights: grass, grass/soil mix
    float Canopy;       // 0..1 forest canopy (no ground detail texture)
};

// Farmland of south-east Brazil seen from the air: rectangular parcels (blocks of 512 m split into one to
// three strips, edges warped by noise) of pasture, sugar cane, harvested straw and bare red soil, with
// eucalyptus woods, hedgerows and dirt tracks on the boundaries, scattered trees, streaks along the rows.
LandCover RuralCover(float2 q, float pixelSize)
{
    LandCover c;
    float4 large = Noise4(q / 1024.0);
    float2 qw = q + (Noise4(q / 256.0).xy - 0.5) * 140.0;
    float2 cell = floor(qw / 512.0);
    float2 local = qw / 512.0 - cell;
    float4 r = Cell4(cell);

    // Split the block into strips along a random axis.
    float alongX = r.x < 0.5 ? 1.0 : 0.0;
    float k = 1.0 + floor(r.y * 3.0);
    float u = lerp(local.y, local.x, alongX) * k;
    float strip = floor(u);
    float4 f = Cell4(cell * 3.0 + float2(strip * 61.0, strip * 17.0) + 101.0);
    float2 edges = min(local, 1.0 - local) * 512.0;
    float stripEdge = min(frac(u), 1.0 - frac(u)) * 512.0 / k;
    float edgeM = min(min(edges.x, edges.y), stripEdge);

    // Land use (forest more likely in some regions).
    float forestBias = smoothstep(0.5, 0.75, large.x) * 0.35;
    float h = f.x;
    float3 pasture = Palette(0.0);
    float3 cane = Palette(1.0);
    float3 straw = Palette(2.0);
    float3 redSoil = Palette(3.0);
    float3 forest = Palette(4.0);
    float3 albedo = pasture;
    float2 weights = float2(1.0, 0.4);
    float canopy = 0.0;
    if (h < 0.32 - forestBias)      { albedo = pasture; weights = float2(1.0, 0.5); }
    else if (h < 0.58 - forestBias) { albedo = cane; weights = float2(1.0, 0.1); }
    else if (h < 0.70 - forestBias) { albedo = straw; weights = float2(0.4, 1.0); }
    else if (h < 0.80 - forestBias) { albedo = redSoil; weights = float2(0.0, 1.0); }
    else                            { albedo = forest; weights = float2(1.0, 0.0); canopy = 1.0; }

    // Within-field variation: growth and moisture, a per-field brightness and hue, and streaks along the
    // working direction (rows, wheel tracks, uneven growth).
    float4 m = Noise4(q / 64.0);
    float4 m16 = Noise4(q / 16.0);
    float2 rowAxes = alongX > 0.5 ? qw.xy : qw.yx;   // (across the rows, along the rows)
    float streak = Noise4(float2(rowAxes.x / 4.0, rowAxes.y / 64.0) + f.zw * 50.0).w;
    float streakFade = saturate(1.5 - pixelSize / 6.0);
    float growth = m.x * 0.5 + m16.x * 0.3 + lerp(0.5, streak, streakFade * (1.0 - canopy)) * 0.2;
    albedo *= lerp(0.8, 1.2, growth) * lerp(0.88, 1.12, f.y);
    albedo *= 1.0 + (f.z - 0.5) * float3(0.08, 0.0, -0.12);   // per-field hue

    // Forest canopy: crowns ~8–16 m (bright tops, dark gaps), averaged out from altitude.
    float4 crown = Noise4(q / 8.0);
    float crownFade = saturate(1.5 - pixelSize / 8.0);
    albedo *= lerp(1.0, lerp(0.6, 1.3, crown.x * 0.7 + crown.y * 0.3), canopy * crownFade);

    // Scattered trees in pastures and along tracks (one per ~32 m cell at most).
    float2 tc = floor(q / 32.0);
    float4 tr = Cell4(tc + 13.0);
    float2 tp = (tc + 0.2 + 0.6 * tr.xy) * 32.0;
    float treeR = 3.0 + 3.0 * tr.z;
    float treeD = length(q - tp) - treeR;
    float treeChance = (h < 0.32 - forestBias ? 0.12 : 0.02);
    float tree = (tr.w < treeChance ? 1.0 : 0.0) * saturate(0.5 - treeD / max(pixelSize, 1.0));
    albedo = lerp(albedo, forest * 1.1, tree * (1.0 - canopy));

    // Field boundaries: hedgerows / tree lines (dark) or dirt tracks (light), with gaps.
    float lineW = max(pixelSize * 0.8, 3.0);
    float edgeLine = 1.0 - smoothstep(lineW * 0.5, lineW, edgeM);
    float gaps = smoothstep(0.35, 0.5, m.y);
    bool hedge = f.w < 0.45;
    float3 edgeColour = hedge ? forest * 1.2 : Palette(8.0);
    albedo = lerp(albedo, edgeColour, edgeLine * gaps * (1.0 - canopy) * (hedge ? 0.7 : 0.5));

    c.Albedo = albedo;
    c.Weights = weights;
    c.Canopy = canopy;
    return c;
}

// Mown airport grass, yellowed in patches, with mowing stripes along the runway inside the strip.
LandCover AirportGrass(float2 rel, float RelHeight, float2 p, float strip)
{
    LandCover c;
    float4 n = Noise4(p / 32.0);
    float patches = n.x * 0.65 + Noise4(p / 8.0).x * 0.35;
    float3 green = Palette(5.0);
    float3 dry = Palette(6.0);
    c.Albedo = lerp(green, dry, smoothstep(0.45, 0.85, patches) * 0.7);
    float2 perp = float2(-RunwayAxis.w, RunwayAxis.z);
    float across = dot(rel - RunwayAxis.xy, perp);
    float fw = max(GroundFootprint(float3(rel.x, RelHeight, rel.y), length(float3(rel.x, RelHeight, rel.y)), perp, perp).x, 1e-3) / 12.0;
    float stripe = Stripes(across / 12.0, fw, 0.5);
    float inStrip = 1.0 - smoothstep(-10.0, 0.0, strip);
    c.Albedo *= 1.0 + inStrip * (stripe - 0.5) * 0.10;
    c.Weights = float2(1.0, smoothstep(0.5, 0.9, patches));
    c.Canopy = 0.0;
    return c;
}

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
        bool bare = AirportMapPlacement.w > 0.5;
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
