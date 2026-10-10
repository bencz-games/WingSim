// Airport pavements for Ground.fx (included at its end; uses its hashing, texture and lighting helpers).
// Asphalt / concrete photoscans with stochastic tiling and parallax, paving lanes, sealed cracks, patches,
// concrete slab joints, wheel paths, rubber deposits, wet surfaces, and ICAO Annex 14 markings painted
// into the material (anti-aliased analytically, so they stay crisp from the cockpit to 10 NM).

float3 AnchorOffset;          // camera-relative position of the airport plan origin
float Wetness;                // 0 dry … 1 standing water (runway condition)
float GroundDebug;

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
    float4 Info2    : TEXCOORD2;   // designator A, designator B, concrete end length, flags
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

// ---- Anti-aliased marking primitives --------------------------------------------------------------
// Box-filtered rectangle: coverage of [lo, hi] (per axis) over a pixel footprint fw (per axis).
float Box(float2 p, float2 lo, float2 hi, float2 fw)
{
    float2 w = max(fw, 1e-4);
    float2 a = saturate((p - lo) / w + 0.5);
    float2 b = saturate((hi - p) / w + 0.5);
    return a.x * a.y * b.x * b.y;
}

// Integral of a unit square wave (on for the first `duty` of each period): box-filtered stripes.
float StripeIntegral(float x, float duty)
{
    return floor(x) * duty + min(frac(x), duty);
}

float Stripes(float x, float fw, float duty)
{
    float h = max(fw * 0.5, 1e-4);
    return (StripeIntegral(x + h, duty) - StripeIntegral(x - h, duty)) / (2.0 * h);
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
    if (sm > 5.0 && sm < 37.0)
    {
        float u = at / w - 1.0;              // stripes start one width off the centre line
        float fwu = fw.y / w;
        float across = Stripes(u * 0.5, fwu * 0.5, 0.5) * Box(float2(u, 0), float2(0, -1), float2(count - 1.0, 1), float2(fwu, 1e-4));
        paint = max(paint, across * Box(float2(sm, 0), float2(6.0, -1), float2(36.0, 1), float2(fw.x, 1e-4)));
    }

    // Designation, 12 m beyond the threshold stripes.
    float designation;
    float designationEnd = Designation(sm, tm, code, max(fw.x, fw.y), 48.0, designation);
    paint = max(paint, designation);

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
    float k = floor(s / spacing);
    float centre = (k + 0.5) * spacing;
    float stop = halfDepth - 14.0;
    paint = max(paint, Box(float2(s, t), float2(centre - 0.075, taxilane), float2(centre + 0.075, stop), fw));
    paint = max(paint, Box(float2(s, t), float2(centre - 2.0, stop), float2(centre + 2.0, stop + 0.3), fw));
    return paint;
}

struct Surface
{
    float3 Albedo;
    float Roughness;
    float3 NormalTs;
    float Height;
    float Ao;
};

// View vector in the texture's tangent axes (u east, v south, up) for parallax.
float3 ViewTangent(float3 v)
{
    return float3(v.x, v.z, v.y);
}

// Asphalt: aggregate photoscan (stochastic, parallax near the camera) + far-scale read, paving lanes,
// sealed cracks, patches; everything modulated by low-frequency world noise.
Surface Asphalt(float2 plan, float2 dPlanX, float2 dPlanY, float2 fwst, float s, float t, float hw, float dist, float3 v, float isShoulder)
{
    Surface o;
    NoTile nt = MakeNoTile(plan / 2.4, Noise(plan / 19.0, 1e6), dPlanX / 2.4, dPlanY / 2.4);
    float pomFade = 0.0 * (1.0 - smoothstep(8.0, 30.0, dist));
    float2 offset = ParallaxOffset(AsphaltHeightSampler, nt.UvA, nt.Dx, nt.Dy, ViewTangent(v), 0.006 / 2.4, pomFade);
    nt.UvA += offset;
    nt.UvB += offset;
    float3 a = SrgbToLinear(SampleA(AsphaltAlbedoSampler, nt).rgb);
    float3 b = SrgbToLinear(SampleB(AsphaltAlbedoSampler, nt).rgb);
    float w = NoTileWeight(nt, a, b);
    float3 albedo = lerp(a, b, w);

    // Far scale: the same scan at 13 m breaks the residual mottling repetition at mid distance.
    float far = smoothstep(25.0, 140.0, dist);
    float3 big = SrgbToLinear(tex2Dgrad(AsphaltAlbedoSampler, plan / 13.1 + 0.37, dPlanX / 13.1, dPlanY / 13.1).rgb);
    albedo = lerp(albedo, albedo * big / 0.12, far * 0.5);

    float4 orm = lerp(SampleA(AsphaltOrmSampler, nt), SampleB(AsphaltOrmSampler, nt), w);
    o.NormalTs = UnpackNormal(lerp(SampleA(AsphaltNormalSampler, nt).rgb, SampleB(AsphaltNormalSampler, nt).rgb, w));
    o.Height = lerp(SampleA(AsphaltHeightSampler, nt).r, SampleB(AsphaltHeightSampler, nt).r, w);
    o.Ao = orm.r;
    float roughness = 0.6 + 0.35 * orm.g;

    // Macro tone: weathering and binder variations over tens to hundreds of metres.
    float macro = Noise(plan / 37.0, 1e6) * 0.5 + Noise(plan / 160.0, 1e6) * 0.3 + Noise(plan / 600.0, 1e6) * 0.2;
    albedo *= lerp(0.84, 1.16, macro);

    // Paving lanes (~6 m wide, laid along the axis), slightly different ages, sealed longitudinal joints.
    float lane = floor((t + hw) / 6.0);
    float laneTone = Hash12(float2(lane, floor(s / 400.0) + isShoulder * 13.0));
    albedo *= lerp(0.94, 1.06, laneTone);
    float joint = Stripes((t + hw) / 6.0 + 0.006, fwst.y / 6.0, 0.012);
    float jointWiggle = Noise(float2(s / 3.0, lane * 7.0), 1e6);
    albedo *= 1.0 - 0.55 * joint * smoothstep(0.2, 0.5, jointWiggle);

    // Sealed cracks: crack scan at 9 m, density varying over the surface, more on the shoulders.
    NoTile ct = MakeNoTile(plan / 9.0, Noise(plan / 70.0 + 5.0, 1e6), dPlanX / 9.0, dPlanY / 9.0);
    float crack = max(SampleA(AsphaltCracksSampler, ct).r, SampleB(AsphaltCracksSampler, ct).r);
    float density = smoothstep(0.35, 0.8, Noise(plan / 120.0 + 11.0, 1e6)) * 0.8 + isShoulder * 0.6;
    crack = saturate(crack * density * 1.5);
    albedo *= 1.0 - 0.6 * crack;
    roughness = lerp(roughness, 0.35, crack);

    // Patches: rectangles of newer, darker asphalt (cells 40 m × 9 m).
    float2 cellP = float2(s / 40.0, t / 9.0);
    float2 cell = floor(cellP);
    if (Hash12(cell + 9.7) < 0.10)
    {
        float2 lo = Hash22(cell + 3.1) * 0.4;
        float2 hi = lo + 0.25 + 0.3 * Hash22(cell + 5.3);
        float inside = Box(cellP - cell, lo, hi, fwst / float2(40.0, 9.0));
        albedo *= lerp(1.0, 0.7, inside);
        roughness = lerp(roughness, 0.75, inside);
    }

    // Shoulders: older, lighter, dustier.
    albedo *= lerp(1.0, 1.25, isShoulder);
    o.Albedo = albedo;
    o.Roughness = roughness;
    return o;
}

// Concrete slabs (5 m × 5 m in element axes) with sealed joints and per-slab tone.
Surface Concrete(float2 plan, float2 dPlanX, float2 dPlanY, float2 fwst, float s, float t, float dist, float3 v)
{
    Surface o;
    NoTile nt = MakeNoTile(plan / 3.5, Noise(plan / 23.0 + 7.0, 1e6), dPlanX / 3.5, dPlanY / 3.5);
    float pomFade = 0.0 * (1.0 - smoothstep(8.0, 30.0, dist));
    float2 offset = ParallaxOffset(ConcreteHeightSampler, nt.UvA, nt.Dx, nt.Dy, ViewTangent(v), 0.004 / 3.5, pomFade);
    nt.UvA += offset;
    nt.UvB += offset;
    float3 a = SrgbToLinear(SampleA(ConcreteAlbedoSampler, nt).rgb);
    float3 b = SrgbToLinear(SampleB(ConcreteAlbedoSampler, nt).rgb);
    float w = NoTileWeight(nt, a, b);
    float3 albedo = lerp(a, b, w);
    float4 orm = lerp(SampleA(ConcreteOrmSampler, nt), SampleB(ConcreteOrmSampler, nt), w);
    o.NormalTs = UnpackNormal(lerp(SampleA(ConcreteNormalSampler, nt).rgb, SampleB(ConcreteNormalSampler, nt).rgb, w));
    o.Height = lerp(SampleA(ConcreteHeightSampler, nt).r, SampleB(ConcreteHeightSampler, nt).r, w);
    o.Ao = orm.r;

    float2 slab = floor(float2(s, t) / 5.0);
    float tone = Hash12(slab + 0.5);
    albedo *= lerp(0.9, 1.08, tone);
    albedo *= tone > 0.94 ? 0.8 : 1.0;          // replaced or stained slab
    float2 fwj = fwst / 5.0;
    float2 f = float2(s, t) / 5.0 + 0.002;
    float joint = 1.0 - Stripes(f.x, fwj.x, 0.996) * Stripes(f.y, fwj.y, 0.996);
    albedo *= GroundDebug > 12.5 ? 1.0 : 1.0 - 0.6 * joint;
    if (GroundDebug > 13.5) albedo = lerp(a, b, w);

    float macro = Noise(plan / 45.0, 1e6) * 0.6 + Noise(plan / 210.0, 1e6) * 0.4;
    albedo *= lerp(0.88, 1.1, macro);
    o.Albedo = albedo;
    o.Roughness = lerp(0.65, 0.95, orm.g);
    return o;
}

float3 DebugNoTile(float2 plan, float2 dx, float2 dy)
{
    NoTile nt = MakeNoTile(plan / 3.5, Noise(plan / 23.0 + 7.0, 1e6), dx / 3.5, dy / 3.5);
    float3 a = SrgbToLinear(SampleA(ConcreteAlbedoSampler, nt).rgb);
    float3 b = SrgbToLinear(SampleB(ConcreteAlbedoSampler, nt).rgb);
    return GroundDebug > 8.5 ? a : lerp(a, b, NoTileWeight(nt, a, b));
}

PSOut PS_Pavement(PavementVSOut i)
{
    float3 rel = i.Rel;
    float dist = length(rel);
    float3 v = rel / -dist;
    float s = i.Coords.x, t = i.Coords.y;
    float2 plan = i.Coords.zw;
    float kind = i.Info.x, L = i.Info.y, hw = i.Info.z, param = i.Info.w;
    float2 fw = float2(fwidth(s), fwidth(t));

    float concreteEnd = i.Info2.z;
    bool concrete = kind == KindApron || (kind == KindRunway && (s < concreteEnd || s > L - concreteEnd));
    float isShoulder = (kind == KindRunwayShoulder || kind == KindTaxiwayShoulder) ? 1.0 : 0.0;

    Surface surf;
    float2 dPlanX = ddx(plan), dPlanY = ddy(plan);
    if (concrete)
        surf = Concrete(plan, dPlanX, dPlanY, fw, s, t, dist, v);
    else
        surf = Asphalt(plan, dPlanX, dPlanY, fw, s, t, hw, dist, v, isShoulder);
    float3 albedo = surf.Albedo;
    float3 debugAlbedo = albedo;
    float roughness = surf.Roughness;
    float normalStrength = 1.0 - smoothstep(60.0, 400.0, dist);

    // Wear: wheel paths along the centre line (slightly darker: oil and rubber traces) and rubber deposits
    // in the touchdown zones: streaky, densest on the main-gear tracks, filling the texture valleys first.
    float at = abs(t);
    float wheelPaths = (kind == KindRunway || kind == KindTaxiway)
        ? 0.06 * exp(-at * at / 18.0) + 0.05 * exp(-(at - 3.0) * (at - 3.0) / 3.0) : 0.0;
    float rubber = 0.0;
    if (kind == KindRunway)
    {
        float sm = min(s, L - s);
        float alongProfile = smoothstep(180.0, 380.0, sm) * (1.0 - smoothstep(700.0, 1300.0, sm));
        float lateral = exp(-pow((at - 3.0) / 2.6, 2.0)) + 0.6 * exp(-pow((at - 6.0) / 2.2, 2.0)) + 0.5 * exp(-at * at / 4.0);
        float streaks = Noise(float2(s / 30.0, t / 0.35), 1e6) * 0.6 + Noise(float2(s / 110.0, t / 1.6), 1e6) * 0.4;
        float fadeStreaks = saturate(1.2 - fw.y / 0.3);   // streaks average out once they are sub-pixel
        float coverage = alongProfile * saturate(lateral) * lerp(0.75, 0.3 + 1.2 * streaks, fadeStreaks);
        // Rubber settles in the valleys of the aggregate first (height-based blend).
        rubber = 0.95 * saturate((coverage * 1.5 - surf.Height * 0.6 * normalStrength) / 0.45);
    }
    albedo *= 1.0 - wheelPaths;

    // Markings painted into the material: retro-reflective paint (glass beads: smoother), worn on the
    // aggregate peaks and in the wheel paths.
    float white = 0.0, yellow = 0.0;
    if (kind == KindRunway)
        white = RunwayMarkings(s, t, L, hw, i.Info2.x, i.Info2.y, fw);
    else if (kind == KindBlastPad)
        yellow = BlastPadMarkings(s, t, L, hw, fw);
    else if (kind == KindTaxiway)
        yellow = TaxiwayMarkings(s, t, L, hw, param, i.Info2.w, fw);
    else if (kind == KindApron)
        yellow = ApronMarkings(s, t, L, hw, param, fw);
    float paint = max(white, yellow);
    if (paint > 0.0)
    {
        float wear = Noise(float2(s / 1.3, t / 0.6), 1e6) * 0.5 + Noise(plan / 7.0, 1e6) * 0.5;
        float peaks = smoothstep(0.62, 0.8, surf.Height) * normalStrength;
        paint *= saturate(1.15 - 0.4 * wear - 0.6 * peaks - 2.0 * wheelPaths);
        float3 paintColour = white >= yellow ? float3(0.70, 0.70, 0.67) : float3(0.60, 0.40, 0.045);
        albedo = lerp(albedo, paintColour * lerp(0.9, 1.0, surf.Ao), paint);
        roughness = lerp(roughness, 0.5, paint);
        surf.NormalTs = lerp(surf.NormalTs, float3(0, 0, 1), paint * 0.5);
    }

    // Rubber over everything (paint in the touchdown zone goes grey-black).
    albedo = lerp(albedo, float3(0.032, 0.032, 0.033), rubber);
    roughness = lerp(roughness, 0.45, rubber);

    // Outer edge of the shoulders: dust, sand and grass creeping in.
    if (isShoulder > 0.5)
    {
        float edge = hw - at;
        float ragged = Noise(plan / 1.7, 1e6);
        float dirt = 1.0 - smoothstep(0.0, 0.6 + 1.4 * ragged, edge);
        albedo = lerp(albedo, float3(0.11, 0.095, 0.06), dirt * 0.8);
    }

    // Wet surface: darker (water fills the pores) and smoother; puddles in the low spots when flooded.
    if (Wetness > 0.0)
    {
        float puddle = saturate((Wetness - 0.6) * 2.5) * smoothstep(0.55, 0.7, Noise(plan / 6.0, 1e6) + (0.5 - surf.Height) * 0.3);
        albedo *= lerp(1.0, 0.55, saturate(Wetness * 1.5));
        roughness = lerp(roughness, 0.12, saturate(Wetness * 1.2));
        roughness = lerp(roughness, 0.02, puddle);
        surf.NormalTs = lerp(surf.NormalTs, float3(0, 0, 1), saturate(Wetness * 0.6 + puddle));
    }

    float3 n = TangentToWorld(surf.NormalTs, normalStrength);
    float3 radiance = ShadeGround(albedo, roughness, n, v, lerp(1.0, surf.Ao, normalStrength), rel);
    if (GroundDebug > 9.5) albedo = GroundDebug < 10.5 || GroundDebug > 11.5 ? debugAlbedo : surf.Height.xxx;
    else if (GroundDebug > 3.5) albedo = GroundDebug < 4.5 ? SrgbToLinear(tex2D(ConcreteAlbedoSampler, plan / 3.5).rgb) : GroundDebug > 7.5 ? DebugNoTile(plan, dPlanX, dPlanY) : GroundDebug > 6.5 ? SrgbToLinear(tex2Dgrad(ConcreteAlbedoSampler, plan / 3.5, dPlanX / 3.5, dPlanY / 3.5).rgb) : GroundDebug < 5.5 ? frac(plan.xyx / 3.5) : float3(frac(s / 10.0), frac(t / 10.0), 0);
    if (GroundDebug > 0.5) radiance = (GroundDebug < 1.5 || GroundDebug > 3.5 ? albedo : GroundDebug < 2.5 ? n * 0.5 + 0.5 : roughness.xxx) * SkyAmbient * 3.0;
    PSOut o = Finish(radiance, rel, i.Depth.x);
    // Overlapping strips (connector over taxiway, runway over shoulder): later layers win through a
    // log-depth bias of 4e-7 per layer (≈ 5e-6 of the distance: 0.1 mm at 20 m, 9 cm at 18 km).
    o.Depth -= i.Depth.y * 4e-7;
    return o;
}

technique Pavement
{
    pass P0
    {
        VertexShader = compile VS_SHADERMODEL VS_Pavement();
        PixelShader = compile PS_SHADERMODEL PS_Pavement();
    }
}
