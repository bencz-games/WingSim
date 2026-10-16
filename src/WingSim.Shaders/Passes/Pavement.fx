// Airport pavements (Engine/Graphics/Airport/PavementRenderer.cs): asphalt and concrete photoscans (CC0) with stochastic
// tiling and parallax occlusion near the camera, paving lanes, sealed cracks, patches, concrete slab joints, wheel paths,
// rubber deposits, wet surfaces, and ICAO Annex 14 markings painted into the material (runway markings from a
// signed-distance atlas, taxiway and apron lines analytic; anti-aliased with the pixel footprint, so they stay crisp
// from the cockpit to 10 NM). Writes pre-exposed HDR radiance and the view depth (m), like the other ground passes.
//
// Two passes (PavementRenderer): the layer pre-pass writes every piece's log depth (with its layer bias) and its layer
// into the stencil, so each pixel holds the layer of the piece visible there; the shading pass then draws each layer
// with the stencil test "= its layer", depth test and write off, and without a depth output, so the stencil rejects the
// hidden fragments before the shader runs (stacked layers: taxiway over apron, fillets, shoulders).
//
// Variants by compile-time arguments: the material (asphalt or concrete), runway or other markings, and whether the
// local-light shadow maps exist this frame (by day, or with no lamp or floodlight near, their code only costs registers).
#define LOCAL_LIGHT_SHADOWS   // the aircraft's shadow under the floodlights and in its own lamps' beams
#include "../Core/Common.hlsli"
#include "../Core/Frame.hlsli"
#include "../Atmosphere/SkyDecl.hlsli"
#include "../Atmosphere/CloudShadowDecl.hlsli"
#include "../Lighting/LightingDecl.hlsli"
#include "../Ground/GroundDecl.hlsli"

cbuffer PavementVertexConstants : register(b0)
{
    float4x4 ViewProj;               // camera-relative render space → clip
    float4x4 PlanToRender;           // the airport's plan axes → camera-relative render space
};

cbuffer PavementPixelConstants : register(b0)
{
    FRAME_CONSTANTS
    SKY_CONSTANTS
    CLOUD_SHADOW_CONSTANTS
    LIGHTING_CONSTANTS
    LOCAL_SHADOW_CONSTANTS
    GROUND_CONSTANTS
    float3 PavementFloodlight;       // floodlight radiance per lux of illuminance (colour · on · PreExposure / π)
    float PavementWetness;           // 0 dry … 1 standing water
    float PavementLocalLights;       // local lights the pavement evaluates (the floodlights, listed last, are lit per vertex)
    float MarkingAtlasBlocks;        // runway marking atlas blocks (2 per runway)
};

// Textures: the material's three maps at 0–2 (asphalt or concrete: each pixel shader reads one material), the marking
// atlas 3, noise 4, lighting 5–9, local shadows 10, cloud shadow 11, sky tables 12–13.
GROUND_TEXTURE(AsphaltAlbedo, 0)
GROUND_TEXTURE(AsphaltNormal, 1)
GROUND_TEXTURE(AsphaltOrh, 2)      // occlusion, roughness, height
GROUND_TEXTURE(ConcreteAlbedo, 0)
GROUND_TEXTURE(ConcreteNormal, 1)
GROUND_TEXTURE(ConcreteOrh, 2)
GROUND_TEXTURE(MarkingAtlas, 3)    // RunwayMarkingAtlas: signed distance (R), sampled with the ground's anisotropic state
GROUND_NOISE_RESOURCES(4)
LIGHTING_RESOURCES(5, 6, 7, 8, 9, 13)
LOCAL_SHADOW_RESOURCES(10)
CLOUD_SHADOW_RESOURCES(11)
SKY_RESOURCES(12)

#include "../Atmosphere/CloudShadow.hlsli"
#include "../Atmosphere/AerialPerspective.hlsli"
#include "../Lighting/Shading.hlsli"
#include "../Ground/GroundCommon.hlsli"
#include "../Materials/Parallax.hlsli"

// Piece kinds (PavementMesh).
static const uint KindRunwayShoulder = 0;
static const uint KindTaxiwayShoulder = 1;
static const uint KindBlastPad = 2;
static const uint KindApron = 3;
static const uint KindTaxiway = 4;
static const uint KindRunway = 5;
static const uint KindPlain = 6;      // OSM aprons and fillets: no markings

// Overlapping strips (connector over taxiway, runway over shoulder): higher layers win through a log-depth bias of 2e-6
// per layer (≈ 2.4e-5 of the distance: 1 mm at 40 m, 0.4 m at 18 km), on top of their 4 mm geometric step.
static const float LayerDepthBias = 2e-6;

struct PavementVSIn
{
    float4 Position : POSITION0;   // position in the airport's plan axes (curved, on its height field), w depth layer
    float4 Coords : TEXCOORD0;     // xy element (along, across), zw plan render xz (texture space), m
    float4 Info : TEXCOORD1;       // kind, element length, half width, kind parameter
    float4 Info2 : TEXCOORD2;      // runway index, apron floodlight illuminance (lux), element heading (rad), flags
};

struct PavementVSOut
{
    float4 Position : SV_Position;
    float3 Rel : TEXCOORD0;
    float4 Coords : TEXCOORD1;
    float4 Info : TEXCOORD2;
    float4 Info2 : TEXCOORD3;      // .y the floodlight illuminance, interpolated per vertex
    float2 Depth : TEXCOORD4;      // x view depth, y depth layer
};

PavementVSOut VS_Pavement(PavementVSIn i)
{
    PavementVSOut o;
    float3 rel = mul(float4(i.Position.xyz, 1.0), PlanToRender).xyz;
    o.Position = mul(float4(rel, 1.0), ViewProj);
    o.Rel = rel;
    o.Coords = i.Coords;
    o.Info = i.Info;
    o.Info2 = i.Info2;
    o.Depth = float2(o.Position.w, i.Position.w);
    return o;
}

// ---- Markings -----------------------------------------------------------------------------------------------------
// Runway markings (ICAO Annex 14: threshold, designation, aiming point, touchdown zone, centre line, side stripes) from
// the signed-distance atlas built on the CPU (RunwayMarkingAtlas.cs from WingSim.World's RunwayMarkings geometry).
// Block 2·r: runway r seen from its primary end, 2·r + 1 from the reciprocal end; each covers its end's half, s from
// that threshold, t to the right of that approach.
static const float MarkingRange = 1.5;   // RunwayMarkingAtlas.Range, m

float MarkingDistance(float2 uv, float2 duv)
{
    return (0.5 - MarkingAtlasTexture.SampleGrad(MarkingAtlasSampler, uv, float2(duv.x, 0.0), float2(0.0, duv.y)).r) * (2.0 * MarkingRange);
}

// runway: index in the layout; fw: pixel footprint along (s) and across (t), m.
float RunwayMarkings(float s, float t, float L, float hw, uint runway, float2 fw)
{
    bool far = s > L * 0.5;
    float sm = far ? L - s : s;
    float tm = far ? -t : t;
    float extent = L * 0.5 + 2.0;            // RunwayMarkingAtlas.AlongExtent
    float across = 2.0 * (hw + 1.0);         // 2 · RunwayMarkingAtlas.HalfAcross
    float block = runway * 2.0 + (far ? 1.0 : 0.0);
    float2 uv = float2(sm / extent, (block + (tm + hw + 1.0) / across) / MarkingAtlasBlocks);
    float2 duv = float2(fw.x / extent, fw.y / (across * MarkingAtlasBlocks));
    float d = MarkingDistance(uv, duv);
    float coverage = 0.0;
    // Away from every marking (the distance saturates at the atlas range) the answer is 0.
    [branch] if (d < MarkingRange * 0.95)
    {
        // Footprint across the edge: the distance gradient (two extra taps) weighs the along/across footprints.
        float2 e = float2(0.25 / extent, 0.25 / (across * MarkingAtlasBlocks));
        float2 g = float2(MarkingDistance(uv + float2(e.x, 0.0), duv), MarkingDistance(uv + float2(0.0, e.y), duv)) - d;
        g /= max(length(g), 1e-4);
        float footprint = abs(g.x) * fw.x + abs(g.y) * fw.y;
        coverage = saturate(0.5 - d / max(footprint, 1e-3));
    }
    return coverage;
}

// Pre-threshold area (blast pad, 7.4): yellow chevrons pointing to the runway, 0.9 m wide, 15 m apart.
float BlastPadMarkings(float s, float t, float L, float hw, float2 fw)
{
    float sb = s < 0.0 ? -s : s - L;
    float x = (sb - abs(t)) / 15.0;
    float stripe = Stripes(x, (fw.x + fw.y) / 15.0, 0.9 / 15.0);
    return stripe * Box(float2(sb, abs(t)), float2(1.0, -1.0), float2(1e4, hw - 1.0), fw);
}

// Taxiway: 0.15 m yellow centre line; runway-holding position pattern A (5.2.10: two solid lines on the holding side,
// two dashed towards the runway, 0.15 m lines and gaps, 1 m dashes); a cross line where a segment starts or ends on
// another taxiway's centre line (flags bit 0 = start, bit 1 = end).
float TaxiwayMarkings(float s, float t, float L, float hw, float hold, uint flags, float2 fw)
{
    float paint = Box(float2(s, t), float2(0.0, -0.075), float2(L, 0.075), fw);
    if (flags & 1u)
        paint = max(paint, Box(float2(s, t), float2(-0.075, -hw), float2(0.075, hw), fw));
    if (flags & 2u)
        paint = max(paint, Box(float2(s, t), float2(L - 0.075, -hw), float2(L + 0.075, hw), fw));
    [flatten] if (hold > 0.0)
    {
        float x = s - hold;
        float dashes = Stripes(t / 2.0, fw.y / 2.0, 0.5);
        float2 lo = float2(0.0, -hw + 0.5), hi = float2(0.15, hw - 0.5);
        float lines = Box(float2(x, t), lo, hi, fw) * dashes
                    + Box(float2(x - 0.30, t), lo, hi, fw) * dashes
                    + Box(float2(x - 0.60, t), lo, hi, fw)
                    + Box(float2(x - 0.90, t), lo, hi, fw);
        paint = max(paint, saturate(lines));
    }
    return paint;
}

// Apron: taxilane centre line along the length, stand lead-in lines perpendicular to it with a stop bar.
float ApronMarkings(float s, float t, float L, float halfDepth, float spacing, float2 fw)
{
    float taxilane = -halfDepth + 25.0;
    float paint = Box(float2(s, t), float2(0.0, taxilane - 0.075), float2(L, taxilane + 0.075), fw);
    spacing = max(spacing, 1.0);
    float centre = (floor(s / spacing) + 0.5) * spacing;
    float stop = halfDepth - 14.0;
    paint = max(paint, Box(float2(s, t), float2(centre - 0.075, taxilane), float2(centre + 0.075, stop), fw));
    paint = max(paint, Box(float2(s, t), float2(centre - 2.0, stop), float2(centre + 2.0, stop + 0.3), fw));
    return paint;
}

// ---- Materials ----------------------------------------------------------------------------------------------------
struct PavementSurface
{
    float3 Albedo;
    float Roughness;
    float3 NormalTs;
    float Height;
    float Ao;
};

// Parallax occlusion near the camera on the stochastic tile's first read; the second read follows with the same
// displacement. Texture u runs east (+X), v south (+Z), so the view vector in (dP/du, dP/dv, N) is (v.x, v.z, v.y).
// Relief depth in UV units; fades out by 20 m.
void PavementParallax(Texture2D<float4> heightMap, SamplerState heightSampler, inout NoTile nt, float3 v, float depth, float dist)
{
    float fade = 1.0 - smoothstep(6.0, 20.0, dist);
    [branch] if (fade > 0.0)
    {
        float lod = TextureLod(nt.Dx, nt.Dy, float2(1024.0, 1024.0));
        float2 maxOffset = ParallaxMaxOffset(float3(v.x, v.z, v.y), depth, lod, 4.0) * fade;
        float2 displaced = ParallaxOcclusionUv(heightMap, heightSampler, nt.UvA, maxOffset, v.y, 4.0, max(lod, 0.0), float4(0.0, 0.0, 1.0, 0.0));
        float2 offset = displaced - nt.UvA;
        nt.UvA += offset;
        nt.UvB += offset;
    }
}

// Asphalt: aggregate photoscan (stochastic tiling, parallax near the camera) and a far-scale read, paving lanes with
// sealed joints, sealed cracks, patches; modulated by low-frequency world noise.
PavementSurface Asphalt(float2 plan, float2 dPlanX, float2 dPlanY, float2 fwst, float s, float t, float hw, float dist, float3 v, float isShoulder)
{
    PavementSurface o;
    float4 n4 = Noise4(plan / 19.0);
    NoTile nt = MakeNoTile(plan / 2.4, n4.x, dPlanX / 2.4, dPlanY / 2.4);
    PavementParallax(AsphaltOrhTexture, AsphaltOrhSampler, nt, v, 0.006 / 2.4, dist);
    float3 a = SrgbToLinearFast(SampleA(AsphaltAlbedoTexture, AsphaltAlbedoSampler, nt).rgb);
    float3 b = SrgbToLinearFast(SampleB(AsphaltAlbedoTexture, AsphaltAlbedoSampler, nt).rgb);
    float w = NoTileWeight(nt, a, b);
    float3 albedo = lerp(a, b, w);
    float4 orm = SampleA(AsphaltOrhTexture, AsphaltOrhSampler, nt);   // one read: AO and height (paint, rubber)
    o.NormalTs = UnpackNormal(lerp(SampleA(AsphaltNormalTexture, AsphaltNormalSampler, nt).rgb,
                                   SampleB(AsphaltNormalTexture, AsphaltNormalSampler, nt).rgb, w));
    o.Height = orm.b;
    o.Ao = orm.r;
    float roughness = 0.6 + 0.35 * orm.g;

    // Far scale: the same scan at 13 m breaks the residual mottling repetition at mid distance.
    float far = smoothstep(25.0, 140.0, dist);
    [branch] if (far > 0.0)
    {
        float3 big = SrgbToLinearFast(AsphaltAlbedoTexture.SampleGrad(AsphaltAlbedoSampler, plan / 13.1 + 0.37, dPlanX / 13.1, dPlanY / 13.1).rgb);
        albedo = lerp(albedo, albedo * big / 0.12, far * 0.5);
    }

    // Macro tone: weathering and binder variations over tens to hundreds of metres.
    float4 m4 = Noise4(plan / 160.0);
    float macro = n4.y * 0.4 + m4.x * 0.35 + Noise4(plan / 600.0).x * 0.25;
    albedo *= lerp(0.86, 1.14, macro);

    // Paving lanes (~6 m wide, laid along the axis), slightly different ages (±2.5 %), sealed longitudinal joints.
    // Per-lane tones are random per 6 m, so they fade to their mean as the footprint across reaches the lane width.
    float lane = floor((t + hw) / 6.0);
    float laneTone = Hash12(float2(lane, floor(s / 400.0) + isShoulder * 13.0));
    albedo *= lerp(lerp(0.975, 1.025, laneTone), 1.0, saturate(fwst.y / 6.0));
    float joint = Stripes((t + hw) / 6.0 + 0.004, fwst.y / 6.0, 0.008);
    albedo *= 1.0 - 0.45 * joint * smoothstep(0.25, 0.55, n4.z);

    // Sealed cracks (tar: dark and smoother), in patches; more of them on the older shoulders (crack mask in B).
    float density = smoothstep(0.45, 0.85, m4.y) * 0.7 + isShoulder * 0.5;
    float crack = 0.0;
    [branch] if (density > 0.0)
        crack = saturate(AsphaltNormalTexture.SampleGrad(AsphaltNormalSampler, plan / 23.0, dPlanX / 23.0, dPlanY / 23.0).b * density);
    albedo *= 1.0 - 0.45 * crack;
    roughness = lerp(roughness, 0.4, crack);

    // Repair patches: rectangles of newer asphalt in 4 % of the 40 m × 9 m cells, 14 % darker.
    float2 cellP = float2(s / 40.0, t / 9.0);
    float2 cell = floor(cellP);
    [flatten] if (Hash12(cell + 9.7) < 0.04)
    {
        float2 lo = Hash22(cell + 3.1) * 0.4;
        float2 hi = lo + 0.25 + 0.3 * Hash22(cell + 5.3);
        float inside = Box(cellP - cell, lo, hi, fwst / float2(40.0, 9.0));
        albedo *= lerp(1.0, 0.86, inside);
        roughness = lerp(roughness, 0.75, inside);
    }

    // Shoulders: older, lighter, dustier.
    albedo *= lerp(1.0, 1.22, isShoulder);
    o.Albedo = albedo;
    o.Roughness = roughness;
    return o;
}

// Concrete slabs (5 m × 5 m in element axes) with sealed joints and a slight per-slab tone.
PavementSurface Concrete(float2 plan, float2 dPlanX, float2 dPlanY, float2 fwst, float s, float t, float dist, float3 v)
{
    PavementSurface o;
    float4 n4 = Noise4(plan / 23.0 + 7.0);
    NoTile nt = MakeNoTile(plan / 3.5, n4.x, dPlanX / 3.5, dPlanY / 3.5);
    PavementParallax(ConcreteOrhTexture, ConcreteOrhSampler, nt, v, 0.004 / 3.5, dist);
    float3 a = SrgbToLinearFast(SampleA(ConcreteAlbedoTexture, ConcreteAlbedoSampler, nt).rgb);
    float3 b = SrgbToLinearFast(SampleB(ConcreteAlbedoTexture, ConcreteAlbedoSampler, nt).rgb);
    float w = NoTileWeight(nt, a, b);
    float3 albedo = lerp(a, b, w);
    float4 orm = SampleA(ConcreteOrhTexture, ConcreteOrhSampler, nt);
    o.NormalTs = UnpackNormal(lerp(SampleA(ConcreteNormalTexture, ConcreteNormalSampler, nt).rgb,
                                   SampleB(ConcreteNormalTexture, ConcreteNormalSampler, nt).rgb, w));
    o.Height = orm.b;
    o.Ao = orm.r;

    // Per-slab tone (a replaced or stained slab now and then), faded to the mean once a pixel spans slabs.
    float tone = Hash12(floor(float2(s, t) / 5.0) + 0.5);
    float slabTone = lerp(0.96, 1.04, tone) * (tone > 0.96 ? 0.88 : 1.0);
    albedo *= lerp(slabTone, 0.995, saturate(max(fwst.x, fwst.y) / 5.0));
    float2 fwj = fwst / 5.0;
    float2 f = float2(s, t) / 5.0 + 0.002;
    float joint = 1.0 - Stripes(f.x, fwj.x, 0.996) * Stripes(f.y, fwj.y, 0.996);
    albedo *= 1.0 - 0.5 * joint;

    float macro = n4.y * 0.5 + Noise4(plan / 210.0).x * 0.5;
    albedo *= lerp(0.9, 1.08, macro);
    o.Albedo = albedo;
    o.Roughness = lerp(0.65, 0.95, orm.g);
    return o;
}

// Wetness: puddles in the low spots when flooded (0..1). Three octaves of value noise on rotated lattices (one octave on
// the plan's own lattice drew square, grid-aligned patches), rescaled to the single octave's spread so the flooded share
// is unchanged, with a soft shore.
float Puddle(float2 plan, float height)
{
    float2 a = float2(plan.x * 0.799 - plan.y * 0.602, plan.x * 0.602 + plan.y * 0.799);   // 37°
    float2 b = float2(plan.x * 0.276 - plan.y * 0.961, plan.x * 0.961 + plan.y * 0.276);   // 74°
    float n = 0.55 * Noise4(a / 7.0).x + 0.3 * Noise4(b / 2.9 + 17.0).y + 0.15 * Noise4(plan / 1.3 + 41.0).z;
    n = 0.5 + (n - 0.5) * 1.54;
    return saturate((PavementWetness - 0.6) * 2.5) * smoothstep(0.55, 0.75, n + (0.5 - height) * 0.3);
}

// What the lighting needs (normal, roughness, occlusion) at minimum cost: the dominant read of the stochastic tiling,
// no parallax (its offset is millimetres; it matters for the albedo), wetness. Paint and rubber change only the albedo.
PavementSurface PavementShape(float2 plan, bool concrete, float dist)
{
    PavementSurface o;
    float2 dx = ddx(plan), dy = ddy(plan);
    float scale = concrete ? 1.0 / 3.5 : 1.0 / 2.4;
    float index = concrete ? Noise4(plan / 23.0 + 7.0).x : Noise4(plan / 19.0).x;
    NoTile nt = MakeNoTile(plan * scale, index, dx * scale, dy * scale);
    bool useB = smoothstep(0.2, 0.8, nt.Blend) > 0.5;
    float4 orh;
    float3 n;
    if (concrete)
    {
        orh = useB ? SampleB(ConcreteOrhTexture, ConcreteOrhSampler, nt) : SampleA(ConcreteOrhTexture, ConcreteOrhSampler, nt);
        n = useB ? SampleB(ConcreteNormalTexture, ConcreteNormalSampler, nt).rgb : SampleA(ConcreteNormalTexture, ConcreteNormalSampler, nt).rgb;
        o.Roughness = lerp(0.65, 0.95, orh.g);
    }
    else
    {
        orh = useB ? SampleB(AsphaltOrhTexture, AsphaltOrhSampler, nt) : SampleA(AsphaltOrhTexture, AsphaltOrhSampler, nt);
        n = useB ? SampleB(AsphaltNormalTexture, AsphaltNormalSampler, nt).rgb : SampleA(AsphaltNormalTexture, AsphaltNormalSampler, nt).rgb;
        o.Roughness = 0.6 + 0.35 * orh.g;
    }
    o.NormalTs = UnpackNormal(n);
    o.Height = orh.b;
    o.Albedo = 0.0;
    float detailFade = 1.0 - smoothstep(60.0, 400.0, dist);
    float puddle = Puddle(plan, o.Height);
    o.Roughness = lerp(lerp(o.Roughness, 0.12, saturate(PavementWetness * 1.2)), 0.02, puddle);
    o.NormalTs = normalize(lerp(float3(0.0, 0.0, 1.0), lerp(o.NormalTs, float3(0.0, 0.0, 1.0), saturate(PavementWetness * 0.6 + puddle)), detailFade));
    o.Ao = lerp(1.0, orh.r, detailFade);
    return o;
}

// The pavement's albedo at one pixel: material scan, wear, paint, rubber, verge dust, wetness.
PavementSurface PavementLayer(PavementVSOut i, bool concrete, bool runway, float2 fw, float dist, float3 v)
{
    float s = i.Coords.x, t = i.Coords.y;
    float2 plan = i.Coords.zw;
    // Integer codes rounded: constant per piece, but perspective-correct interpolation returns them a few ulps off on
    // scattered pixels, and an exact comparison then failed there (blast-pad chevrons masked in moving holes).
    uint kind = (uint)round(i.Info.x);
    float L = i.Info.y, hw = i.Info.z, param = i.Info.w;
    uint runwayIndex = (uint)round(i.Info2.x), flags = (uint)round(i.Info2.w);
    float isShoulder = (kind == KindRunwayShoulder || kind == KindTaxiwayShoulder) ? 1.0 : 0.0;

    float2 dPlanX = ddx(plan), dPlanY = ddy(plan);
    PavementSurface surf;
    if (concrete)
        surf = Concrete(plan, dPlanX, dPlanY, fw, s, t, dist, v);
    else
        surf = Asphalt(plan, dPlanX, dPlanY, fw, s, t, hw, dist, v, isShoulder);
    float detailFade = 1.0 - smoothstep(60.0, 400.0, dist);   // normal map and height details

    // Wear: wheel paths along the centre line (oil and rubber traces) and rubber deposits in the touchdown zones,
    // streaky, densest on the main-gear tracks, filling the texture valleys first. Touchdown rubber is burnt off by
    // the main wheels spinning up (tracks ±2.9 m for a 737, ±5–6 m for wide bodies); the nose wheel lands later and
    // lighter, so the centre line keeps its paint, greyed.
    float at = abs(t);
    float wheelPaths = (kind == KindRunway || kind == KindTaxiway)
        ? 0.06 * exp(-at * at / 18.0) + 0.05 * exp(-(at - 3.0) * (at - 3.0) / 3.0) : 0.0;
    float rubber = 0.0;
    if (runway)
    {
        float sm = min(s, L - s);
        float alongProfile = smoothstep(200.0, 420.0, sm) * (1.0 - smoothstep(650.0, 1250.0, sm));
        float lateral = exp(-pow((at - 3.0) / 2.6, 2.0)) + 0.6 * exp(-pow((at - 6.0) / 2.2, 2.0)) + 0.1 * exp(-at * at / 4.0);
        float fine = Noise(float2(s / 30.0, t / 0.35));
        float coarse = Noise(float2(s / 110.0, t / 1.6) + 17.0);
        float fadeFine = saturate(1.5 - fw.y / 0.25);        // streaks average out once sub-pixel
        float streaks = lerp(0.5, fine, fadeFine) * 0.55 + coarse * 0.45;
        float coverage = alongProfile * saturate(lateral) * (0.25 + 1.2 * streaks);
        rubber = 0.92 * saturate((coverage - 0.12 + (0.5 - surf.Height) * 0.3 * detailFade) / 0.35) * saturate(coverage * 5.0);
    }
    surf.Albedo *= 1.0 - wheelPaths;

    // Markings, only those of this piece's kind (one kind per piece, so the branches are coherent).
    float white = 0.0, yellow = 0.0;
    if (runway)
        white = RunwayMarkings(s, t, L, hw, runwayIndex, fw);
    else
    {
        [branch] if (kind == KindBlastPad)
            yellow = BlastPadMarkings(s, t, L, hw, fw);
        else [branch] if (kind == KindTaxiway)
            yellow = TaxiwayMarkings(s, t, L, hw, param, flags, fw);
        else [branch] if (kind == KindApron)
            yellow = ApronMarkings(s, t, L, hw, param, fw);
    }

    // Paint: retro-reflective (glass beads: smoother), worn in patches and in the wheel paths; the aggregate's cavities
    // still show through the film near the camera. White ρ ≈ 0.65 (measured 0.6–0.7), yellow keeps its hue.
    float paint = max(white, yellow) * saturate(1.25 - 0.3 * Noise(plan / 40.0 + 3.0) - 1.0 * wheelPaths);
    float3 paintColour = white >= yellow ? float3(0.66, 0.66, 0.635) : float3(0.62, 0.42, 0.05);
    surf.Albedo = lerp(surf.Albedo, paintColour * lerp(1.0, surf.Ao, 0.2 * detailFade), paint);
    surf.Roughness = lerp(surf.Roughness, 0.5, paint);
    surf.NormalTs = lerp(surf.NormalTs, float3(0.0, 0.0, 1.0), paint);

    // Rubber over everything (paint in the touchdown zone goes grey-black).
    surf.Albedo = lerp(surf.Albedo, float3(0.035, 0.035, 0.036), rubber);
    surf.Roughness = lerp(surf.Roughness, 0.45, rubber);

    // Outer edge of the shoulders: dust, sand and grass creeping in. The ragged edge varies over 1.7 m (its mean once
    // the footprint is larger); the band's edge is widened by the footprint across (a box filter of the ramp).
    float ragged = lerp(Noise(plan / 1.7), 0.5, saturate(max(fw.x, fw.y) / 1.7 - 0.5));
    float dirt = isShoulder * (1.0 - smoothstep(-0.5 * fw.y, 0.6 + 1.4 * ragged + 0.5 * fw.y, hw - at));
    surf.Albedo = lerp(surf.Albedo, float3(0.11, 0.095, 0.06), dirt * 0.8);

    // Wet surface: darker (water fills the pores) and smoother; puddles in the low spots when flooded.
    float puddle = Puddle(plan, surf.Height);
    surf.Albedo *= lerp(1.0, 0.55, saturate(PavementWetness * 1.5));
    surf.Roughness = lerp(lerp(surf.Roughness, 0.12, saturate(PavementWetness * 1.2)), 0.02, puddle);
    surf.NormalTs = lerp(surf.NormalTs, float3(0.0, 0.0, 1.0), saturate(PavementWetness * 0.6 + puddle));
    surf.Ao = lerp(1.0, surf.Ao, detailFade);
    surf.NormalTs = normalize(lerp(float3(0.0, 0.0, 1.0), surf.NormalTs, detailFade));
    return surf;
}

// ---- Pixel shaders ------------------------------------------------------------------------------------------------
// The shading pass writes colour and linear depth; its depth comes from the layer pre-pass (stencil-tested).
struct ShadedOutput
{
    float4 Color : SV_Target0;
    float4 LinearDepth : SV_Target1;
};

ShadedOutput Shaded(float3 radiance, float3 rel, float viewDepth)
{
    ShadedOutput o;
    o.Color = float4(ApplyAtmosphere(DebugAerialPerspectiveInput(radiance), rel), 1.0);
    o.LinearDepth = float4(viewDepth, 0.0, 0.0, 1.0);
    return o;
}

// The surface in two parts around the lighting: first what the lighting needs (PavementShape), then the albedo
// (PavementLayer), which multiplies the unit-albedo diffuse light (dielectric: the specular does not depend on it).
ShadedOutput Pavement(PavementVSOut i, bool concrete, bool runway, bool maps)
{
    float3 rel = i.Rel;
    float dist = length(rel);
    float3 v = rel / -dist;
    float heading = i.Info2.z;
    float2 axisS = float2(sin(heading), -cos(heading));   // along the element, render xz
    float2 axisT = float2(cos(heading), sin(heading));    // across (right of the heading)
    float2 plan = i.Coords.zw;
    float2 fw = PlanFootprint(ddx(plan), ddy(plan), axisS, axisT);

    PavementSurface shape = PavementShape(plan, concrete, dist);
    // Only the local lights before the apron floodlights (those are lit per vertex here); the aircraft's soft shadow
    // with 8 PCSS taps (cost-bound pass).
    SurfaceLighting lighting = MakeSurfaceLighting(rel, float3(0.0, 1.0, 0.0), i.Depth.x);
    lighting.Occlusion = shape.Ao;
    lighting.LocalLights = PavementLocalLights;
    lighting.LocalShadowMaps = maps;
    lighting.FocusTaps = 8;
    ShadingResult light = ShadeSurface(float3(1.0, 1.0, 1.0), 0.0, shape.Roughness, TangentToWorld(shape.NormalTs, 1.0), v, lighting);

    PavementSurface colour = PavementLayer(i, concrete, runway, fw, dist, v);
    // Apron floodlights (ApronFloodlighting): Lambertian albedo · E / π, the illuminance interpolated per vertex, less
    // what the aircraft shadows of the masts that have a shadow map.
    float flood = maps ? max(i.Info2.y - FloodlightShadowLoss(rel), 0.0) : i.Info2.y;
    float3 radiance = colour.Albedo * (light.Diffuse + flood * PavementFloodlight) + light.Specular;
    return Shaded(radiance, rel, i.Depth.x);
}

// Skirts (PavementMesh.AddSkirts): the vertical strips that close the open edges of the pavement, a few pixels tall at
// most, shaded like a flat patch of their material's mean albedo (asphalt 0.14, concrete 0.32) under the sun, the sky
// and the floodlights, with no textures, markings, wetness or shadows.
ShadedOutput Skirt(PavementVSOut i, float albedo)
{
    float3 irradiance = SunColor * saturate(SunDirection.y) + SkyIrradiance(float3(0.0, 1.0, 0.0));
    return Shaded(albedo * (irradiance / PI + i.Info2.y * PavementFloodlight), i.Rel, i.Depth.x);
}

// The layer pre-pass: the log depth with the layer bias (and the stencil layer, set by the renderer).
struct LayerDepthOutput
{
    float4 Color : SV_Target0;
    float Depth : SV_Depth;
};

LayerDepthOutput PS_LayerDepth(PavementVSOut i)
{
    LayerDepthOutput o;
    o.Color = 0.0;
    o.Depth = LogDepth(i.Depth.x) - i.Depth.y * LayerDepthBias;
    return o;
}

// Depth/normal pre-pass for GTAO (half resolution), with the same layer bias.
PrepassOutput PS_PavementPrepass(PavementVSOut i)
{
    PrepassOutput o = MakePrepassOutput(i.Depth.x, float3(0.0, 1.0, 0.0));
    o.Z -= i.Depth.y * LayerDepthBias;
    return o;
}

ShadedOutput PS_RunwayAsphalt(PavementVSOut i) { return Pavement(i, false, true, true); }
ShadedOutput PS_RunwayConcrete(PavementVSOut i) { return Pavement(i, true, true, true); }
ShadedOutput PS_OtherAsphalt(PavementVSOut i) { return Pavement(i, false, false, true); }
ShadedOutput PS_OtherConcrete(PavementVSOut i) { return Pavement(i, true, false, true); }
ShadedOutput PS_RunwayAsphaltNoMaps(PavementVSOut i) { return Pavement(i, false, true, false); }
ShadedOutput PS_RunwayConcreteNoMaps(PavementVSOut i) { return Pavement(i, true, true, false); }
ShadedOutput PS_OtherAsphaltNoMaps(PavementVSOut i) { return Pavement(i, false, false, false); }
ShadedOutput PS_OtherConcreteNoMaps(PavementVSOut i) { return Pavement(i, true, false, false); }
ShadedOutput PS_SkirtAsphalt(PavementVSOut i) { return Skirt(i, 0.14); }
ShadedOutput PS_SkirtConcrete(PavementVSOut i) { return Skirt(i, 0.32); }

#define PAVEMENT_TECHNIQUE(name, ps) technique name { pass P0 { VertexShader = compile vs_6_0 VS_Pavement(); PixelShader = compile ps_6_0 ps(); } }
PAVEMENT_TECHNIQUE(LayerDepth, PS_LayerDepth)
PAVEMENT_TECHNIQUE(SkirtAsphalt, PS_SkirtAsphalt)
PAVEMENT_TECHNIQUE(SkirtConcrete, PS_SkirtConcrete)
PAVEMENT_TECHNIQUE(RunwayAsphalt, PS_RunwayAsphalt)
PAVEMENT_TECHNIQUE(RunwayConcrete, PS_RunwayConcrete)
PAVEMENT_TECHNIQUE(OtherAsphalt, PS_OtherAsphalt)
PAVEMENT_TECHNIQUE(OtherConcrete, PS_OtherConcrete)
PAVEMENT_TECHNIQUE(RunwayAsphaltNoMaps, PS_RunwayAsphaltNoMaps)
PAVEMENT_TECHNIQUE(RunwayConcreteNoMaps, PS_RunwayConcreteNoMaps)
PAVEMENT_TECHNIQUE(OtherAsphaltNoMaps, PS_OtherAsphaltNoMaps)
PAVEMENT_TECHNIQUE(OtherConcreteNoMaps, PS_OtherConcreteNoMaps)
PAVEMENT_TECHNIQUE(Prepass, PS_PavementPrepass)
