// Airport pavements: asphalt / concrete photoscans (CC0) with stochastic tiling and parallax occlusion
// near the camera, paving lanes, sealed cracks, patches, concrete slab joints, wheel paths, rubber
// deposits, wet surfaces, and ICAO Annex 14 markings painted into the material (anti-aliased
// analytically, so they stay crisp from the cockpit to 10 NM). Writes colour + linear depth like Ground.fx.
#define MATERIAL_NO_SAMPLERS   // only Material.fxh's parallax helpers: its six pinned samplers would not fit
#include "Material.fxh"        // ParallaxOcclusionUv, ParallaxMaxOffset, TextureLod
#include "GroundCommon.fxh"

GROUND_SAMPLER(AsphaltAlbedo)
GROUND_SAMPLER(AsphaltNormal)
GROUND_SAMPLER(AsphaltOrh)        // occlusion, roughness, height
GROUND_SAMPLER(AsphaltCracks)
GROUND_SAMPLER(ConcreteAlbedo)
GROUND_SAMPLER(ConcreteNormal)
GROUND_SAMPLER(ConcreteOrh)

float3 AnchorOffset;          // camera-relative position of the airport plan origin
float Wetness;                // 0 dry … 1 standing water (runway condition)

static const float KindRunwayShoulder = 0.0;
static const float KindTaxiwayShoulder = 1.0;
static const float KindBlastPad = 2.0;
static const float KindApron = 3.0;
static const float KindTaxiway = 4.0;
static const float KindRunway = 5.0;

struct PavementVSIn
{
    float4 Position : POSITION0;   // plan-anchored render position (curved, layered), m
    float4 Coords   : TEXCOORD0;   // xy: element (along, across), zw: plan render xz (texture space), m
    float4 Info     : TEXCOORD1;   // kind, element length, half width, kind parameter
    float4 Info2    : TEXCOORD2;   // designator A, designator B, element heading (rad), flags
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
    float3 rel = i.Position.xyz + AnchorOffset;
    o.Position = mul(float4(rel, 1.0), ViewProj);
    o.Rel = rel;
    o.Coords = i.Coords;
    o.Info = i.Info;
    o.Info2 = i.Info2;
    o.Depth = float2(o.Position.w, i.Position.w);
    return o;
}

float SegmentDistance(float2 p, float2 a, float2 b)
{
    float2 pa = p - a, ba = b - a;
    float h = saturate(dot(pa, ba) / dot(ba, ba));
    return length(pa - ba * h);
}

// Runway designation glyphs (ICAO Annex 14 Figure 5-3 proportions: 9 m × 3 m, blocky strokes): ten
// stroke slots in a 3 × 9 m box; each glyph is a bit mask of slots.
// Slots: 0 top, 1 upper right, 2 lower right, 3 bottom, 4 lower left, 5 upper left, 6 middle,
//        7 centre vertical, 8 diagonal leg (R), 9 flag of the 1.
static const float4 GlyphSlots[10] =
{
    float4(0.45, 8.55, 2.55, 8.55), float4(2.55, 4.5, 2.55, 8.55), float4(2.55, 0.45, 2.55, 4.5),
    float4(0.45, 0.45, 2.55, 0.45), float4(0.45, 0.45, 0.45, 4.5), float4(0.45, 4.5, 0.45, 8.55),
    float4(0.45, 4.5, 2.55, 4.5), float4(1.6, 0.45, 1.6, 8.55), float4(1.2, 4.5, 2.55, 0.45),
    float4(0.5, 7.2, 1.6, 8.55),
};

float GlyphMask(float g)
{
    // 0–9, L, R, C
    return g < 0.5 ? 63.0 : g < 1.5 ? 640.0 : g < 2.5 ? 91.0 : g < 3.5 ? 79.0 : g < 4.5 ? 102.0
         : g < 5.5 ? 109.0 : g < 6.5 ? 125.0 : g < 7.5 ? 7.0 : g < 8.5 ? 127.0 : g < 9.5 ? 111.0
         : g < 10.5 ? 56.0 : g < 11.5 ? 371.0 : 57.0;
}

// Signed distance to a glyph's strokes (m); p in the glyph box (0..3, 0..9).
float GlyphDistance(float2 p, float glyph)
{
    float mask = GlyphMask(glyph);
    float d = 100.0;
    [unroll]
    for (int k = 0; k < 10; k++)
    {
        float bit = fmod(floor(mask / exp2((float)k)), 2.0);
        float dk = SegmentDistance(p, GlyphSlots[k].xy, GlyphSlots[k].zw);
        d = bit > 0.5 ? min(d, dk) : d;
    }
    return d - 0.45;   // strokes 0.9 m wide
}

float GlyphCoverage(float2 p, float glyph, float fw)
{
    if (p.x < -1.0 || p.y < -1.0 || p.x > 4.0 || p.y > 10.0)
        return 0.0;
    return saturate(0.5 - GlyphDistance(p, glyph) / max(fw, 1e-4));
}

// Designation (number 1–36 + 100 × letter: 1 L, 2 R, 3 C) painted from sm = start, centred on tm = 0.
// The letter (if any) is nearest the threshold. Returns the along-distance where the designation ends.
float Designation(float sm, float tm, float code, float fw, float start, out float coverage)
{
    float letter = floor(code / 100.0);
    float number = code - letter * 100.0;
    coverage = 0.0;
    float y = start;
    if (letter > 0.5)
    {
        coverage = max(coverage, GlyphCoverage(float2(tm + 1.5, sm - y), 9.0 + letter, fw));
        y += 12.0;
    }
    float tens = floor(number / 10.0);
    float ones = number - tens * 10.0;
    coverage = max(coverage, GlyphCoverage(float2(tm + 3.75, sm - y), tens, fw));
    coverage = max(coverage, GlyphCoverage(float2(tm - 0.75, sm - y), ones, fw));
    return y + 9.0;
}

// ICAO Annex 14 runway markings (precision approach runway, code 4). sm/tm: along/across measured from
// the threshold of the nearer end (mirrored for the far end, so text and stripes face that approach).
float RunwayMarkings(float s, float t, float L, float hw, float codeA, float codeB, float2 fw)
{
    bool far = s > L * 0.5;
    float sm = far ? L - s : s;
    float tm = far ? -t : t;
    float code = far ? codeB : codeA;
    float paint = 0.0;
    float at = abs(tm);

    // Threshold (5.2.4): stripes 30 m long from 6 m; the count follows the width (18 m → 4, 23 m → 6,
    // 30 m → 8, 45 m → 12, 60 m → 16), ~1.8 m wide and apart, filling to 3 m from the edges (or 27 m
    // from the centre line) with a doubled central gap.
    float width = hw * 2.0;
    float count = width < 20.0 ? 4.0 : width < 26.0 ? 6.0 : width < 37.0 ? 8.0 : width < 52.0 ? 12.0 : 16.0;
    float w = min(1.8, min(hw - 3.0, 27.0) / count);
    [flatten]
    if (sm > 5.0 && sm < 37.0)
    {
        float u = at / w - 1.0;              // stripes start one width off the centre line
        float fwu = fw.y / w;
        float across = Stripes(u * 0.5, fwu * 0.5, 0.5) * Box(float2(u, 0), float2(0, -1), float2(count - 1.0, 1), float2(fwu, 1e-4));
        paint = max(paint, across * Box(float2(sm, 0), float2(6.0, -1), float2(36.0, 1), float2(fw.x, 1e-4)));
    }

    // Designation, 12 m beyond the threshold stripes (glyph distances only evaluated in its box).
    float designationEnd = code >= 100.0 ? 48.0 + 21.0 : 48.0 + 9.0;
    [flatten]
    if (sm > 46.0 && sm < designationEnd + 2.0 && at < 6.0)
    {
        float designation;
        Designation(sm, tm, code, max(fw.x, fw.y), 48.0, designation);
        paint = max(paint, designation);
    }

    // Aiming point (5.2.5, LDA ≥ 2 400 m): from 400 m, 60 m × 9 m, inner edges 18 m apart.
    paint = max(paint, Box(float2(sm, at), float2(400.0, 9.0), float2(460.0, 18.0), fw));

    // Touchdown zone (5.2.6, pattern A): pairs at 150 m spacing, those within 50 m of the aiming point
    // omitted; 3,3,2,2,1,1 stripes of 22.5 m × 1.8 m with 1.5 m gaps, inner edges in line with the aiming point.
    float pairs = L >= 2400.0 ? 6.0 : L >= 1500.0 ? 4.0 : L >= 1200.0 ? 3.0 : L >= 900.0 ? 2.0 : 1.0;
    float local = (at - 9.0) / 3.3;          // 1.8 m stripe + 1.5 m gap
    float fwl = fw.y / 3.3;
    [unroll]
    for (int k = 0; k < 6; k++)
    {
        float start = k < 2 ? 150.0 * (k + 1) : 150.0 * (k + 2);
        float bars = k < 2 ? 3.0 : (k < 4 ? 2.0 : 1.0);
        float stripe = Stripes(local, fwl, 1.8 / 3.3) * Box(float2(local, 0), float2(0, -1), float2(bars - 1.5 / 3.3, 1), float2(fwl, 1e-4));
        float on = k < pairs ? 1.0 : 0.0;
        paint = max(paint, on * stripe * Box(float2(sm, 0), float2(start, -1), float2(start + 22.5, 1), float2(fw.x, 1e-4)));
    }

    // Centre line (5.2.7): 30 m stripes, 20 m gaps (fitted evenly), 0.9 m wide (Cat II/III).
    float c0 = designationEnd + 12.0;
    float span = L - 2.0 * c0 + 20.0;
    float n = max(floor(span / 50.0), 1.0);
    float period = span / n;
    float cl = Stripes((s - c0) / period, fw.x / period, 30.0 / period) * Box(float2(s, abs(t)), float2(c0, -1), float2(L - c0, 0.45), fw);
    paint = max(paint, cl);

    // Side stripes (5.2.8): 0.9 m at the edges, full length.
    paint = max(paint, Box(float2(s, at), float2(0.0, hw - 0.9), float2(L, hw + 1.0), fw));
    return paint;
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
// vector in (dP/du, dP/dv, N) is (v.x, v.z, v.y). Relief depth in UV units; fades out by 30 m.
void PavementParallax(sampler2D heightMap, inout NoTile nt, float3 v, float depth, float dist)
{
    float fade = 1.0 - smoothstep(8.0, 30.0, dist);
    if (fade <= 0.0)
        return;
    float lod = TextureLod(nt.Dx, nt.Dy, float2(1024.0, 1024.0));
    float2 maxOffset = ParallaxMaxOffset(float3(v.x, v.z, v.y), depth, lod, 4.0) * fade;
    float2 displaced = ParallaxOcclusionUvChannel(heightMap, nt.UvA, maxOffset, v.y, 8.0, max(lod, 0.0), float4(0, 0, 1, 0));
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
    float4 orm = lerp(SampleA(AsphaltOrhSampler, nt), SampleB(AsphaltOrhSampler, nt), w);
    o.NormalTs = UnpackNormal(lerp(SampleA(AsphaltNormalSampler, nt).rgb, SampleB(AsphaltNormalSampler, nt).rgb, w));
    o.Height = orm.b;
    o.Ao = orm.r;
    float roughness = 0.6 + 0.35 * orm.g;

    // Far scale: the same scan at 13 m breaks the residual mottling repetition at mid distance.
    float far = smoothstep(25.0, 140.0, dist);
    float3 big = SrgbToLinearFast(tex2Dgrad(AsphaltAlbedoSampler, plan / 13.1 + 0.37, dPlanX / 13.1, dPlanY / 13.1).rgb);
    albedo = lerp(albedo, albedo * big / 0.12, far * 0.5);

    // Macro tone: weathering and binder variations over tens to hundreds of metres.
    float4 m4 = Noise4(plan / 160.0);
    float macro = n4.y * 0.4 + m4.x * 0.35 + Noise4(plan / 600.0).x * 0.25;
    albedo *= lerp(0.86, 1.14, macro);

    // Paving lanes (~6 m wide, laid along the axis), slightly different ages, sealed longitudinal joints.
    float lane = floor((t + hw) / 6.0);
    float laneTone = Hash12(float2(lane, floor(s / 400.0) + isShoulder * 13.0));
    albedo *= lerp(0.95, 1.05, laneTone);
    float joint = Stripes((t + hw) / 6.0 + 0.004, fwst.y / 6.0, 0.008);
    albedo *= 1.0 - 0.45 * joint * smoothstep(0.25, 0.55, n4.z);

    // Sealed cracks (tar: dark and smoother), in patches; more of them on the older shoulders.
    float crack = tex2Dgrad(AsphaltCracksSampler, plan / 23.0, dPlanX / 23.0, dPlanY / 23.0).r;
    float density = smoothstep(0.45, 0.85, m4.y) * 0.7 + isShoulder * 0.5;
    crack = saturate(crack * density);
    albedo *= 1.0 - 0.45 * crack;
    roughness = lerp(roughness, 0.4, crack);

    // Patches: rectangles of newer, darker asphalt (cells 40 m × 9 m).
    float2 cellP = float2(s / 40.0, t / 9.0);
    float2 cell = floor(cellP);
    [flatten]
    if (Hash12(cell + 9.7) < 0.08)
    {
        float2 lo = Hash22(cell + 3.1) * 0.4;
        float2 hi = lo + 0.25 + 0.3 * Hash22(cell + 5.3);
        float inside = Box(cellP - cell, lo, hi, fwst / float2(40.0, 9.0));
        albedo *= lerp(1.0, 0.72, inside);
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
    float4 orm = lerp(SampleA(ConcreteOrhSampler, nt), SampleB(ConcreteOrhSampler, nt), w);
    o.NormalTs = UnpackNormal(lerp(SampleA(ConcreteNormalSampler, nt).rgb, SampleB(ConcreteNormalSampler, nt).rgb, w));
    o.Height = orm.b;
    o.Ao = orm.r;

    float2 slab = floor(float2(s, t) / 5.0);
    float tone = Hash12(slab + 0.5);
    albedo *= lerp(0.96, 1.04, tone);
    albedo *= tone > 0.96 ? 0.88 : 1.0;          // replaced or stained slab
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
PavementSurface PavementLayer(PavementVSOut i, bool concrete, float unity, float2 fw, float dist, float3 v)
{
    float s = i.Coords.x * unity, t = i.Coords.y * unity;
    float2 plan = i.Coords.zw * unity;
    float kind = i.Info.x, L = i.Info.y, hw = i.Info.z, param = i.Info.w;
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
    float at = abs(t);
    float wheelPaths = (kind == KindRunway || kind == KindTaxiway)
        ? 0.06 * exp(-at * at / 18.0) + 0.05 * exp(-(at - 3.0) * (at - 3.0) / 3.0) : 0.0;
    float sm = min(s, L - s);
    float alongProfile = smoothstep(200.0, 420.0, sm) * (1.0 - smoothstep(650.0, 1250.0, sm));
    float lateral = exp(-pow((at - 3.0) / 2.6, 2.0)) + 0.6 * exp(-pow((at - 6.0) / 2.2, 2.0)) + 0.5 * exp(-at * at / 4.0);
    float fine = Noise(float2(s / 30.0, t / 0.35));
    float coarse = Noise(float2(s / 110.0, t / 1.6) + 17.0);
    float fadeFine = saturate(1.5 - fw.y / 0.25);        // streaks average out once sub-pixel
    float streaks = lerp(0.5, fine, fadeFine) * 0.55 + coarse * 0.45;
    float coverage = alongProfile * saturate(lateral) * (0.25 + 1.2 * streaks) * (kind == KindRunway ? 1.0 : 0.0);
    // Height-based: at partial coverage the deposits sit in the aggregate's valleys first.
    float rubber = 0.92 * saturate((coverage - 0.12 + (0.5 - surf.Height) * 0.3 * detailFade) / 0.35) * saturate(coverage * 5.0);
    surf.Albedo *= 1.0 - wheelPaths;

    // Markings (analytic, anti-aliased with the footprint fw), evaluated for every kind and masked: every
    // marking function must stay finite for any kind's parameters (NaN × 0 is still NaN).
    float white = RunwayMarkings(s, t, L, hw, i.Info2.x, i.Info2.y, fw) * (kind == KindRunway ? 1.0 : 0.0);
    float yellow = BlastPadMarkings(s, t, L, hw, fw) * (kind == KindBlastPad ? 1.0 : 0.0)
                 + TaxiwayMarkings(s, t, L, hw, param, i.Info2.w, fw) * (kind == KindTaxiway ? 1.0 : 0.0)
                 + ApronMarkings(s, t, L, hw, param, fw) * (kind == KindApron ? 1.0 : 0.0);

    // Paint: retro-reflective (glass beads: smoother), worn in patches and in the wheel paths; the
    // aggregate's cavities (AO) still show through the film near the camera.
    float paint = max(white, yellow) * saturate(1.25 - 0.3 * Noise(plan / 40.0 + 3.0) - 2.5 * wheelPaths);
    float3 paintColour = white >= yellow ? float3(0.72, 0.72, 0.69) : float3(0.62, 0.42, 0.05);
    surf.Albedo = lerp(surf.Albedo, paintColour * lerp(1.0, surf.Ao, 0.2 * detailFade), paint);
    surf.Roughness = lerp(surf.Roughness, 0.5, paint);
    surf.NormalTs = lerp(surf.NormalTs, float3(0, 0, 1), paint);

    // Rubber over everything (paint in the touchdown zone goes grey-black).
    surf.Albedo = lerp(surf.Albedo, float3(0.035, 0.035, 0.036), rubber);
    surf.Roughness = lerp(surf.Roughness, 0.45, rubber);

    // Outer edge of the shoulders: dust, sand and grass creeping in.
    float ragged = Noise(plan / 1.7);
    float dirt = isShoulder * (1.0 - smoothstep(0.0, 0.6 + 1.4 * ragged, hw - at));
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
// stochastic tiling only, wetness; paint and rubber change only the albedo (evaluated after the lighting).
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
        PavementParallax(ConcreteOrhSampler, nt, v, 0.004 / 3.5, dist);
        orh = useB ? SampleB(ConcreteOrhSampler, nt) : SampleA(ConcreteOrhSampler, nt);
        n = useB ? SampleB(ConcreteNormalSampler, nt).rgb : SampleA(ConcreteNormalSampler, nt).rgb;
        o.Roughness = lerp(0.65, 0.95, orh.g);
    }
    else
    {
        PavementParallax(AsphaltOrhSampler, nt, v, 0.006 / 2.4, dist);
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

PSOut Pavement(PavementVSOut i, bool concrete)
{
    float3 rel = i.Rel;
    float dist = length(rel);
    float3 v = rel / -dist;
    float heading = i.Info2.z;
    float2 axisS = float2(sin(heading), -cos(heading));   // along the element, render xz
    float2 axisT = float2(cos(heading), sin(heading));    // across (right of the heading)
    float2 fw = GroundFootprint(rel, dist, axisS, axisT);

    PavementSurface shape = PavementShape(i, concrete, dist, v);
    float3 diffuseUnit, specular;
    ShadeGroundSplit(shape.Roughness, TangentToWorld(shape.NormalTs, 1.0), v, shape.Ao, rel, i.Depth.x, diffuseUnit, specular);

    float3 rel2 = i.Rel * Unity;
    float dist2 = length(rel2);
    float3 v2 = rel2 / -dist2;
    float2 fw2 = GroundFootprint(rel2, dist2, axisS, axisT);
    PavementSurface colour = PavementLayer(i, concrete, Unity, fw2, dist2, v2);
    float3 radiance = colour.Albedo * diffuseUnit + specular;
    PSOut o = Finish(radiance, rel2, i.Depth.x);
    // Overlapping strips (connector over taxiway, runway over shoulder): higher layers also win through a
    // log-depth bias of 2e-6 per layer (≈ 2.4e-5 of the distance: 1 mm at 40 m, 0.4 m at 18 km), on top
    // of their 4 mm geometric step (PavementMesh).
    o.Depth -= i.Depth.y * 2e-6;
    return o;
}

PSOut PS_Asphalt(PavementVSOut i) { return Pavement(i, false); }
PSOut PS_Concrete(PavementVSOut i) { return Pavement(i, true); }

// Depth/normal pre-pass for GTAO (half resolution), with the same layer bias as the shaded pass.
PrepassOutput PS_PavementPrepass(PavementVSOut i)
{
    PrepassOutput o = MakePrepassOutput(i.Depth.x, float3(0, 1, 0));
    o.Z -= i.Depth.y * 2e-6;
    return o;
}

technique Asphalt
{
    pass P0
    {
        VertexShader = compile VS_SHADERMODEL VS_Pavement();
        PixelShader = compile PS_SHADERMODEL PS_Asphalt();
    }
}

technique Concrete
{
    pass P0
    {
        VertexShader = compile VS_SHADERMODEL VS_Pavement();
        PixelShader = compile PS_SHADERMODEL PS_Concrete();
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
