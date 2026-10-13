// Airport pavements: asphalt / concrete photoscans (CC0) with stochastic tiling and parallax occlusion
// near the camera, paving lanes, sealed cracks, patches, concrete slab joints, wheel paths, rubber
// deposits, wet surfaces, and ICAO Annex 14 markings painted into the material (runway markings from a
// signed-distance atlas, taxiway and apron lines analytic; anti-aliased with the pixel footprint, so
// they stay crisp from the cockpit to 10 NM). Writes colour + linear depth like Ground.fx.
#define LOCAL_LIGHT_SHADOWS    // the aircraft's shadow under the floodlights and in its own lamps' beams (Lighting.fxh)
#define MAX_LOCAL_LIGHTS 10    // the lamps before the floodlights (lit per vertex here); the two registers saved per array pay for the shadow slots
#define FOCUS_FILTER_8         // the aircraft's soft shadow on the pavement with 8 PCSS filter taps, not 16 (Lighting.fxh)
#define MATERIAL_NO_SAMPLERS   // only Material.fxh's parallax helpers: its six pinned samplers would not fit
#include "Material.fxh"        // ParallaxOcclusionUv, ParallaxMaxOffset, TextureLod
#include "GroundCommon.fxh"

GROUND_SAMPLER(AsphaltAlbedo)
GROUND_SAMPLER(AsphaltNormal)
GROUND_SAMPLER(AsphaltOrh)        // occlusion, roughness, height
GROUND_SAMPLER(ConcreteAlbedo)
GROUND_SAMPLER(ConcreteNormal)
GROUND_SAMPLER(ConcreteOrh)

// Airport plan axes → camera-relative render space (rotation + plan origin): render axis k =
// dot(float4(p, 1), PlanToRender{X,Y,Z}), the columns of the row-vector matrix. Not a float4x4: the shader
// reads three of its registers and MonoGame uploads four, the fourth onto the next uniform.
float4 PlanToRenderX;
float4 PlanToRenderY;
float4 PlanToRenderZ;

float3 PlanToRenderPoint(float3 p)
{
    float4 p4 = float4(p, 1.0);
    return float3(dot(p4, PlanToRenderX), dot(p4, PlanToRenderY), dot(p4, PlanToRenderZ));
}
float4 PavementLighting;      // rgb: floodlight radiance per lux (colour · on · PreExposure / π), a: wetness (0 dry … 1 standing water) + 2 × local lights to shade
#define PavementLocalLights floor(PavementLighting.a * 0.5)
#define Wetness (PavementLighting.a - 2.0 * PavementLocalLights)

static const float KindRunwayShoulder = 0.0;
static const float KindTaxiwayShoulder = 1.0;
static const float KindBlastPad = 2.0;
static const float KindApron = 3.0;
static const float KindTaxiway = 4.0;
static const float KindRunway = 5.0;
static const float KindPlain = 6.0;      // OSM aprons and fillets: no markings (no marking test matches it)

struct PavementVSIn
{
    float4 Position : POSITION0;   // position in the airport's plan axes (curved, on its height field, layered), m
    float4 Coords   : TEXCOORD0;   // xy: element (along, across), zw: plan render xz (texture space), m
    float4 Info     : TEXCOORD1;   // kind, element length, half width, kind parameter
    float4 Info2    : TEXCOORD2;   // runway index, apron floodlight illuminance (lux), element heading (rad), flags
};

struct PavementVSOut
{
    float4 Position : POSITION0;
    float3 Rel      : TEXCOORD0;
    float4 Coords   : TEXCOORD1;
    float4 Info     : TEXCOORD2;
    float4 Info2    : TEXCOORD3;
    float2 Depth    : TEXCOORD4;   // x: view depth, y: depth layer
};

PavementVSOut VS_Pavement(PavementVSIn i)
{
    PavementVSOut o;
    float3 rel = PlanToRenderPoint(i.Position.xyz);
    o.Position = mul(float4(rel, 1.0), ViewProj);
    o.Rel = rel;
    o.Coords = i.Coords;
    o.Info = i.Info;
    o.Info2 = i.Info2;
    o.Depth = float2(o.Position.w, i.Position.w);
    return o;
}

// Runway markings (ICAO Annex 14: threshold, designation, aiming point, touchdown zone, centre line,
// side stripes) from the signed-distance atlas built on the CPU (RunwayMarkingAtlas.cs from
// WingSim.World's RunwayMarkings geometry). Block 2·r: runway r seen from its primary end, 2·r + 1 from
// the reciprocal end; each covers its end's half, s from that threshold, t to the right of that approach.
texture MarkingAtlasTexture;
sampler MarkingAtlasSampler = sampler_state { Texture = <MarkingAtlasTexture>; };
float MarkingAtlasBlocks;     // number of blocks (2 per runway)
static const float MarkingRange = 1.5;   // RunwayMarkingAtlas.Range, m

float MarkingDistance(float2 uv, float2 duv)
{
    return (0.5 - tex2Dgrad(MarkingAtlasSampler, uv, float2(duv.x, 0), float2(0, duv.y)).r) * (2.0 * MarkingRange);
}

// runway: index in the layout; fw: pixel footprint along (s) and across (t), m.
float RunwayMarkings(float s, float t, float L, float hw, float runway, float2 fw)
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
    // Away from every marking (the distance saturates at the atlas range) the answer is 0: skip the rest.
    [branch]
    if (d < MarkingRange * 0.95)
    {
        // Footprint across the edge: the distance gradient (two extra taps) weighs the along/across footprints.
        float2 e = float2(0.25 / extent, 0.25 / (across * MarkingAtlasBlocks));
        float2 g = float2(MarkingDistance(uv + float2(e.x, 0), duv), MarkingDistance(uv + float2(0, e.y), duv)) - d;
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

// Taxiway: 0.15 m yellow centre line; runway-holding position pattern A (5.2.10: two solid lines on the
// holding side, two dashed towards the runway, 0.15 m lines and gaps, 1 m dashes); a cross line where a
// segment starts or ends on another taxiway's centre line (flags bit 0 = start, bit 1 = end).
float TaxiwayMarkings(float s, float t, float L, float hw, float hold, float flags, float2 fw)
{
    float paint = Box(float2(s, t), float2(0.0, -0.075), float2(L, 0.075), fw);
    float startFlag = fmod(flags, 2.0);
    float endFlag = fmod(floor(flags / 2.0), 2.0);
    paint = max(paint, startFlag * Box(float2(s, t), float2(-0.075, -hw), float2(0.075, hw), fw));
    paint = max(paint, endFlag * Box(float2(s, t), float2(L - 0.075, -hw), float2(L + 0.075, hw), fw));
    [flatten]
    if (hold > 0.0)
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
    spacing = max(spacing, 1.0);   // also evaluated (masked) on other kinds, where the parameter is 0
    float k = floor(s / spacing);
    float centre = (k + 0.5) * spacing;
    float stop = halfDepth - 14.0;
    paint = max(paint, Box(float2(s, t), float2(centre - 0.075, taxilane), float2(centre + 0.075, stop), fw));
    paint = max(paint, Box(float2(s, t), float2(centre - 2.0, stop), float2(centre + 2.0, stop + 0.3), fw));
    return paint;
}

struct PavementSurface
{
    float3 Albedo;
    float Roughness;
    float3 NormalTs;
    float Height;
    float Ao;
};

// Parallax occlusion mapping near the camera (Material.fxh), on the stochastic tile's first read; the
// second read follows with the same displacement. Texture u runs east (+X), v south (+Z), so the view
// vector in (dP/du, dP/dv, N) is (v.x, v.z, v.y). Relief depth in UV units; fades out by 20 m.
void PavementParallax(sampler2D heightMap, inout NoTile nt, float3 v, float depth, float dist)
{
    float fade = 1.0 - smoothstep(6.0, 20.0, dist);
    if (fade <= 0.0)
        return;
    float lod = TextureLod(nt.Dx, nt.Dy, float2(1024.0, 1024.0));
    float2 maxOffset = ParallaxMaxOffset(float3(v.x, v.z, v.y), depth, lod, 4.0) * fade;
    float2 displaced = ParallaxOcclusionUvChannel(heightMap, nt.UvA, maxOffset, v.y, 4.0, max(lod, 0.0), float4(0, 0, 1, 0));
    float2 offset = displaced - nt.UvA;
    nt.UvA += offset;
    nt.UvB += offset;
}

// Asphalt: aggregate photoscan (stochastic tiling, parallax near the camera) + a far-scale read, paving
// lanes with sealed joints, sealed cracks, patches; modulated by low-frequency world noise.
PavementSurface Asphalt(float2 plan, float2 dPlanX, float2 dPlanY, float2 fwst, float s, float t, float hw, float dist, float3 v, float isShoulder)
{
    PavementSurface o;
    float4 n4 = Noise4(plan / 19.0);
    NoTile nt = MakeNoTile(plan / 2.4, n4.x, dPlanX / 2.4, dPlanY / 2.4);
    PavementParallax(AsphaltOrhSampler, nt, v, 0.006 / 2.4, dist);
    float3 a = SrgbToLinearFast(SampleA(AsphaltAlbedoSampler, nt).rgb);
    float3 b = SrgbToLinearFast(SampleB(AsphaltAlbedoSampler, nt).rgb);
    float w = NoTileWeight(nt, a, b);
    float3 albedo = lerp(a, b, w);
    float4 orm = SampleA(AsphaltOrhSampler, nt);   // one read: only AO and height (paint, rubber) use it here
    o.NormalTs = UnpackNormal(lerp(SampleA(AsphaltNormalSampler, nt).rgb, SampleB(AsphaltNormalSampler, nt).rgb, w));
    o.Height = orm.b;
    o.Ao = orm.r;
    float roughness = 0.6 + 0.35 * orm.g;

    // Far scale: the same scan at 13 m breaks the residual mottling repetition at mid distance.
    float far = smoothstep(25.0, 140.0, dist);
    [branch]
    if (far > 0.0)
    {
        float3 big = SrgbToLinearFast(tex2Dgrad(AsphaltAlbedoSampler, plan / 13.1 + 0.37, dPlanX / 13.1, dPlanY / 13.1).rgb);
        albedo = lerp(albedo, albedo * big / 0.12, far * 0.5);
    }

    // Macro tone: weathering and binder variations over tens to hundreds of metres.
    float4 m4 = Noise4(plan / 160.0);
    float macro = n4.y * 0.4 + m4.x * 0.35 + Noise4(plan / 600.0).x * 0.25;
    albedo *= lerp(0.86, 1.14, macro);

    // Paving lanes (~6 m wide, laid along the axis), slightly different ages, sealed longitudinal joints. ±2.5 %:
    // every piece has its own (s, t), so a holding-position patch or a connector shows its lanes against the
    // taxiway's, and at ±5 % they read as dark rectangles.
    float lane = floor((t + hw) / 6.0);
    float laneTone = Hash12(float2(lane, floor(s / 400.0) + isShoulder * 13.0));
    // Per-lane tones are a random value per 6 m: once a pixel spans lanes it would pick one at random each
    // jitter frame, so they fade to their mean as the footprint across reaches the lane width.
    albedo *= lerp(lerp(0.975, 1.025, laneTone), 1.0, saturate(fwst.y / 6.0));
    float joint = Stripes((t + hw) / 6.0 + 0.004, fwst.y / 6.0, 0.008);
    albedo *= 1.0 - 0.45 * joint * smoothstep(0.25, 0.55, n4.z);

    // Sealed cracks (tar: dark and smoother), in patches; more of them on the older shoulders.
    float density = smoothstep(0.45, 0.85, m4.y) * 0.7 + isShoulder * 0.5;
    float crack = 0.0;
    [branch]
    if (density > 0.0)
        crack = saturate(tex2Dgrad(AsphaltNormalSampler, plan / 23.0, dPlanX / 23.0, dPlanY / 23.0).b * density);   // crack mask in B
    albedo *= 1.0 - 0.45 * crack;
    roughness = lerp(roughness, 0.4, crack);

    // Repair patches: rectangles of newer asphalt in 4 % of the 40 m × 9 m cells, 14 % darker (fresh binder
    // weathers to the surrounding grey within a few years; 28 % read as holes in the runway from the air).
    float2 cellP = float2(s / 40.0, t / 9.0);
    float2 cell = floor(cellP);
    [flatten]
    if (Hash12(cell + 9.7) < 0.04)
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
    PavementParallax(ConcreteOrhSampler, nt, v, 0.004 / 3.5, dist);
    float3 a = SrgbToLinearFast(SampleA(ConcreteAlbedoSampler, nt).rgb);
    float3 b = SrgbToLinearFast(SampleB(ConcreteAlbedoSampler, nt).rgb);
    float w = NoTileWeight(nt, a, b);
    float3 albedo = lerp(a, b, w);
    float4 orm = SampleA(ConcreteOrhSampler, nt);   // one read: only AO and height (paint, rubber) use it here
    o.NormalTs = UnpackNormal(lerp(SampleA(ConcreteNormalSampler, nt).rgb, SampleB(ConcreteNormalSampler, nt).rgb, w));
    o.Height = orm.b;
    o.Ao = orm.r;

    float2 slab = floor(float2(s, t) / 5.0);
    float tone = Hash12(slab + 0.5);
    // Random per 5 m slab: faded to the mean (0.995) once a pixel spans slabs, or distant aprons sparkle.
    float slabTone = lerp(0.96, 1.04, tone) * (tone > 0.96 ? 0.88 : 1.0);   // replaced or stained slab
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

// The complete pavement surface at one pixel: material scan, wear, paint, rubber, verge dust, wetness.
// `unity` is the Unity uniform (always 1) or the literal 1: see Pavement() for why it is evaluated twice.
PavementSurface PavementLayer(PavementVSOut i, bool concrete, bool runway, float unity, float2 fw, float dist, float3 v)
{
    float s = i.Coords.x * unity, t = i.Coords.y * unity;
    float2 plan = i.Coords.zw * unity;
    // Integer parameters (kind, runway index, flags) rounded: constant per piece, but perspective-correct
    // interpolation returns them a few ulps off on scattered pixels, and an exact comparison then failed there (the
    // blast-pad chevrons masked off in a maze of holes that moved with every TAA jitter offset).
    float kind = floor(i.Info.x + 0.5), L = i.Info.y, hw = i.Info.z, param = i.Info.w;
    float runwayIndex = floor(i.Info2.x + 0.5), flags = floor(i.Info2.w + 0.5);
    float isShoulder = (kind == KindRunwayShoulder || kind == KindTaxiwayShoulder) ? 1.0 : 0.0;

    PavementSurface surf;
    float2 dPlanX = ddx(plan), dPlanY = ddy(plan);
    if (concrete)
        surf = Concrete(plan, dPlanX, dPlanY, fw, s, t, dist, v);
    else
        surf = Asphalt(plan, dPlanX, dPlanY, fw, s, t, hw, dist, v, isShoulder);
    float detailFade = 1.0 - smoothstep(60.0, 400.0, dist);   // normal map and height details

    // Wear: wheel paths along the centre line (slightly darker: oil and rubber traces) and rubber deposits
    // in the touchdown zones: streaky, densest on the main-gear tracks, filling the texture valleys first.
    // Touchdown rubber is burnt off by the main wheels spinning up (tracks ±2.9 m for a 737, ±5–6 m for wide
    // bodies); the nose wheel lands later and lighter, so the centre line keeps its paint, greyed, not wiped out.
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
        // Height-based: at partial coverage the deposits sit in the aggregate's valleys first.
        rubber = 0.92 * saturate((coverage - 0.12 + (0.5 - surf.Height) * 0.3 * detailFade) / 0.35) * saturate(coverage * 5.0);
    }
    surf.Albedo *= 1.0 - wheelPaths;

    // Markings (analytic, anti-aliased with the footprint fw), only those of this piece's kind.
    float white = 0.0, yellow = 0.0;
    if (runway)
        white = RunwayMarkings(s, t, L, hw, runwayIndex, fw);
    else
    {
        // One kind per piece, so the branch is coherent: only that kind's markings are evaluated.
        [branch] if (kind == KindBlastPad)
            yellow = BlastPadMarkings(s, t, L, hw, fw);
        else [branch] if (kind == KindTaxiway)
            yellow = TaxiwayMarkings(s, t, L, hw, param, flags, fw);
        else [branch] if (kind == KindApron)
            yellow = ApronMarkings(s, t, L, hw, param, fw);
    }

    // Paint: retro-reflective (glass beads: smoother), worn in patches and in the wheel paths; the
    // aggregate's cavities (AO) still show through the film near the camera.
    float paint = max(white, yellow) * saturate(1.25 - 0.3 * Noise(plan / 40.0 + 3.0) - 1.0 * wheelPaths);
    // Glass-bead marking paint: white ρ ≈ 0.65 (measured 0.6–0.7; was 0.72), yellow keeps its hue.
    float3 paintColour = white >= yellow ? float3(0.66, 0.66, 0.635) : float3(0.62, 0.42, 0.05);
    surf.Albedo = lerp(surf.Albedo, paintColour * lerp(1.0, surf.Ao, 0.2 * detailFade), paint);
    surf.Roughness = lerp(surf.Roughness, 0.5, paint);
    surf.NormalTs = lerp(surf.NormalTs, float3(0, 0, 1), paint);

    // Rubber over everything (paint in the touchdown zone goes grey-black).
    surf.Albedo = lerp(surf.Albedo, float3(0.035, 0.035, 0.036), rubber);
    surf.Roughness = lerp(surf.Roughness, 0.45, rubber);

    // Outer edge of the shoulders: dust, sand and grass creeping in.
    // The ragged edge varies over 1.7 m: at its mean once the footprint is larger; the band's edge is widened by
    // the footprint across (a box filter of the ramp).
    float ragged = lerp(Noise(plan / 1.7), 0.5, saturate(max(fw.x, fw.y) / 1.7 - 0.5));
    float dirt = isShoulder * (1.0 - smoothstep(-0.5 * fw.y, 0.6 + 1.4 * ragged + 0.5 * fw.y, hw - at));
    surf.Albedo = lerp(surf.Albedo, float3(0.11, 0.095, 0.06), dirt * 0.8);

    // Wet surface: darker (water fills the pores) and smoother; puddles in the low spots when flooded.
    float puddle = saturate((Wetness - 0.6) * 2.5) * smoothstep(0.55, 0.7, Noise(plan / 6.0) + (0.5 - surf.Height) * 0.3);
    surf.Albedo *= lerp(1.0, 0.55, saturate(Wetness * 1.5));
    surf.Roughness = lerp(lerp(surf.Roughness, 0.12, saturate(Wetness * 1.2)), 0.02, puddle);
    surf.NormalTs = lerp(surf.NormalTs, float3(0, 0, 1), saturate(Wetness * 0.6 + puddle));
    surf.Ao = lerp(1.0, surf.Ao, detailFade);
    surf.NormalTs = normalize(lerp(float3(0, 0, 1), surf.NormalTs, detailFade));
    return surf;
}

// What the lighting needs (normal, roughness, occlusion) at minimum cost: the dominant read of the
// stochastic tiling only, no parallax (the relief offset is millimetres; it matters for the albedo,
// where PavementLayer applies it), wetness; paint and rubber change only the albedo.
PavementSurface PavementShape(PavementVSOut i, bool concrete, float dist, float3 v)
{
    PavementSurface o;
    float2 plan = i.Coords.zw;
    float2 dx = ddx(plan), dy = ddy(plan);
    float scale = concrete ? 1.0 / 3.5 : 1.0 / 2.4;
    float index = concrete ? Noise4(plan / 23.0 + 7.0).x : Noise4(plan / 19.0).x;
    NoTile nt = MakeNoTile(plan * scale, index, dx * scale, dy * scale);
    bool useB = smoothstep(0.2, 0.8, nt.Blend) > 0.5;
    float4 orh;
    float3 n;
    if (concrete)
    {
        orh = useB ? SampleB(ConcreteOrhSampler, nt) : SampleA(ConcreteOrhSampler, nt);
        n = useB ? SampleB(ConcreteNormalSampler, nt).rgb : SampleA(ConcreteNormalSampler, nt).rgb;
        o.Roughness = lerp(0.65, 0.95, orh.g);
    }
    else
    {
        orh = useB ? SampleB(AsphaltOrhSampler, nt) : SampleA(AsphaltOrhSampler, nt);
        n = useB ? SampleB(AsphaltNormalSampler, nt).rgb : SampleA(AsphaltNormalSampler, nt).rgb;
        o.Roughness = 0.6 + 0.35 * orh.g;
    }
    o.NormalTs = UnpackNormal(n);
    o.Height = orh.b;
    o.Albedo = float3(0, 0, 0);
    float detailFade = 1.0 - smoothstep(60.0, 400.0, dist);
    float puddle = saturate((Wetness - 0.6) * 2.5) * smoothstep(0.55, 0.7, Noise(plan / 6.0) + (0.5 - o.Height) * 0.3);
    o.Roughness = lerp(lerp(o.Roughness, 0.12, saturate(Wetness * 1.2)), 0.02, puddle);
    o.NormalTs = normalize(lerp(float3(0, 0, 1), lerp(o.NormalTs, float3(0, 0, 1), saturate(Wetness * 0.6 + puddle)), detailFade));
    o.Ao = lerp(1.0, orh.r, detailFade);
    return o;
}

// concrete: compile-time material (two techniques), so no texture read sits in a dynamic branch.
//
// The surface is evaluated in two parts around the lighting: first what the lighting needs (normal,
// roughness, occlusion: PavementShape), then after it the albedo (PavementLayer), which multiplies the
// unit-albedo diffuse light. A value computed before Lighting.fxh's ShadeSurface and read after it came back corrupted on
// some pixels (speckled markings next to the aircraft, run-to-run varying): through MojoShader's GLSL a
// register live across the shadow code's early-out branches is not preserved. The Unity uniform (= 1)
// keeps the compiler from merging shared terms of the two parts back into one long-lived value.
float Unity;

// maps: compile-time; false for the variants PavementRenderer draws in frames without a local shadow map (by day,
// or no lamp or floodlight near), where the shadow-map code would only cost registers (0.17 ms of 2.3 by day).
PSOut Pavement(PavementVSOut i, bool concrete, bool runway, bool maps)
{
    float3 rel = i.Rel;
    float dist = length(rel);
    float3 v = rel / -dist;
    float heading = i.Info2.z;
    float2 axisS = float2(sin(heading), -cos(heading));   // along the element, render xz
    float2 axisT = float2(cos(heading), sin(heading));    // across (right of the heading)

    PavementSurface shape = PavementShape(i, concrete, dist, v);
    float3 diffuseUnit, specular;
    {
        // ShadeGroundSplit, evaluating only the local lights before the apron floodlights (lit per vertex here).
        SurfaceLighting lighting = MakeSurfaceLighting(rel, float3(0, 1, 0), i.Depth.x);
        lighting.Occlusion = shape.Ao;
        lighting.LocalLights = PavementLocalLights;
        lighting.LocalShadowMaps = maps ? 1.0 : 0.0;
        float3 envFresnel;
        ShadeSurface(float3(1, 1, 1), 0.0, shape.Roughness, TangentToWorld(shape.NormalTs, 1.0), v, lighting, diffuseUnit, specular, envFresnel);
    }

    float3 rel2 = i.Rel * Unity;
    float dist2 = length(rel2);
    float3 v2 = rel2 / -dist2;
    float2 plan2 = i.Coords.zw * Unity;
    float2 fw2 = PlanFootprint(ddx(plan2), ddy(plan2), axisS, axisT);
    PavementSurface colour = PavementLayer(i, concrete, runway, Unity, fw2, dist2, v2);
    // Apron floodlights (ApronFloodlighting): Lambertian albedo · E / π, the illuminance interpolated per vertex, less
    // what the aircraft shadows of the masts that have a shadow map (computed after ShadeSurface, see Unity).
    float flood = maps ? max(i.Info2.y - FloodlightShadowLoss(rel2), 0.0) : i.Info2.y;
    float3 radiance = colour.Albedo * (diffuseUnit + flood * PavementLighting.rgb) + specular;
    PSOut o = Finish(radiance, rel2, i.Depth.x);
    // Overlapping strips (connector over taxiway, runway over shoulder): higher layers also win through a
    // log-depth bias of 2e-6 per layer (≈ 2.4e-5 of the distance: 1 mm at 40 m, 0.4 m at 18 km), on top
    // of their 4 mm geometric step (PavementMesh).
    o.Depth -= i.Depth.y * 2e-6;
    return o;
}

// Two passes (PavementRenderer): the layer pre-pass writes every piece's log depth (with its layer bias) and its
// layer into the stencil, so each pixel ends up holding the layer of the piece that is visible there; the shading
// pass then draws each layer with the stencil test "= its layer", depth test and write off. Writing depth from the
// pixel shader disables early depth rejection, so with one pass every stacked layer (taxiway over apron, line over
// taxiway, fillets, shoulders) was shaded in full and hidden; without a depth output the stencil test rejects the
// hidden fragments before the shader runs.
struct PSShade
{
    float4 Color       : COLOR0;
    float4 LinearDepth : COLOR1;
};

PSShade Shaded(PSOut o)
{
    PSShade s;
    s.Color = o.Color;
    s.LinearDepth = o.LinearDepth;
    return s;
}

struct PSLayerDepth
{
    float4 Color : COLOR0;
    float  Depth : DEPTH0;
};

// The layer pre-pass: Finish's depth (log depth of the view depth) with the shading pass's layer bias.
PSLayerDepth PS_LayerDepth(PavementVSOut i)
{
    PSLayerDepth o;
    o.Color = float4(0, 0, 0, 0);
    o.Depth = LogDepth(i.Depth.x) - i.Depth.y * 2e-6;
    return o;
}

PSShade PS_RunwayAsphalt(PavementVSOut i) { return Shaded(Pavement(i, false, true, true)); }
PSShade PS_RunwayConcrete(PavementVSOut i) { return Shaded(Pavement(i, true, true, true)); }
PSShade PS_OtherAsphalt(PavementVSOut i) { return Shaded(Pavement(i, false, false, true)); }
PSShade PS_OtherConcrete(PavementVSOut i) { return Shaded(Pavement(i, true, false, true)); }
PSShade PS_RunwayAsphaltNoMaps(PavementVSOut i) { return Shaded(Pavement(i, false, true, false)); }
PSShade PS_RunwayConcreteNoMaps(PavementVSOut i) { return Shaded(Pavement(i, true, true, false)); }
PSShade PS_OtherAsphaltNoMaps(PavementVSOut i) { return Shaded(Pavement(i, false, false, false)); }
PSShade PS_OtherConcreteNoMaps(PavementVSOut i) { return Shaded(Pavement(i, true, false, false)); }

// Depth/normal pre-pass for GTAO (half resolution), with the same layer bias as the shaded pass.
PrepassOutput PS_PavementPrepass(PavementVSOut i)
{
    PrepassOutput o = MakePrepassOutput(i.Depth.x, float3(0, 1, 0));
    o.Z -= i.Depth.y * 2e-6;
    return o;
}

// Skirts (PavementMesh.AddSkirts): the vertical strips that close the open edges of the pavement, a few pixels tall
// at most. They shade like a flat patch of their material's mean albedo (asphalt 0.14, concrete 0.32) under the sun
// and sky and the floodlights, with no textures, markings, wetness or shadows: through the full surface shader their
// tens of thousands of thin triangles cost more than the surfaces they close.
PSOut Skirt(PavementVSOut i, float albedo)
{
    float3 up = float3(0, 1, 0);
    float3 irradiance = SunColor * saturate(SunDirection.y) + SkyIrradiance(up);
    float3 radiance = albedo * (irradiance / 3.14159265 + i.Info2.y * PavementLighting.rgb);
    PSOut o = Finish(radiance, i.Rel, i.Depth.x);
    o.Depth -= i.Depth.y * 2e-6;
    return o;
}

PSShade PS_SkirtAsphalt(PavementVSOut i) { return Shaded(Skirt(i, 0.14)); }
PSShade PS_SkirtConcrete(PavementVSOut i) { return Shaded(Skirt(i, 0.32)); }

technique LayerDepth
{
    pass P0
    {
        VertexShader = compile VS_SHADERMODEL VS_Pavement();
        PixelShader = compile PS_SHADERMODEL PS_LayerDepth();
    }
}

technique SkirtAsphalt
{
    pass P0
    {
        VertexShader = compile VS_SHADERMODEL VS_Pavement();
        PixelShader = compile PS_SHADERMODEL PS_SkirtAsphalt();
    }
}

technique SkirtConcrete
{
    pass P0
    {
        VertexShader = compile VS_SHADERMODEL VS_Pavement();
        PixelShader = compile PS_SHADERMODEL PS_SkirtConcrete();
    }
}

technique RunwayAsphalt
{
    pass P0
    {
        VertexShader = compile VS_SHADERMODEL VS_Pavement();
        PixelShader = compile PS_SHADERMODEL PS_RunwayAsphalt();
    }
}

technique RunwayConcrete
{
    pass P0
    {
        VertexShader = compile VS_SHADERMODEL VS_Pavement();
        PixelShader = compile PS_SHADERMODEL PS_RunwayConcrete();
    }
}

technique OtherAsphalt
{
    pass P0
    {
        VertexShader = compile VS_SHADERMODEL VS_Pavement();
        PixelShader = compile PS_SHADERMODEL PS_OtherAsphalt();
    }
}

technique OtherConcrete
{
    pass P0
    {
        VertexShader = compile VS_SHADERMODEL VS_Pavement();
        PixelShader = compile PS_SHADERMODEL PS_OtherConcrete();
    }
}

technique RunwayAsphaltNoMaps
{
    pass P0
    {
        VertexShader = compile VS_SHADERMODEL VS_Pavement();
        PixelShader = compile PS_SHADERMODEL PS_RunwayAsphaltNoMaps();
    }
}

technique RunwayConcreteNoMaps
{
    pass P0
    {
        VertexShader = compile VS_SHADERMODEL VS_Pavement();
        PixelShader = compile PS_SHADERMODEL PS_RunwayConcreteNoMaps();
    }
}

technique OtherAsphaltNoMaps
{
    pass P0
    {
        VertexShader = compile VS_SHADERMODEL VS_Pavement();
        PixelShader = compile PS_SHADERMODEL PS_OtherAsphaltNoMaps();
    }
}

technique OtherConcreteNoMaps
{
    pass P0
    {
        VertexShader = compile VS_SHADERMODEL VS_Pavement();
        PixelShader = compile PS_SHADERMODEL PS_OtherConcreteNoMaps();
    }
}

technique Prepass
{
    pass P0
    {
        VertexShader = compile VS_SHADERMODEL VS_Pavement();
        PixelShader = compile PS_SHADERMODEL PS_PavementPrepass();
    }
}
