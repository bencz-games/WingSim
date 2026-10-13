// Procedural land cover (south-east Brazilian farmland, forest, mown airport grass), shared by the flat-world ground
// (Passes/Ground) and the globe terrain's procedural material (Terrain/TerrainMaterial). Colours are linear albedos from
// the LandPalette constant array (TerrainRenderer.Palette, GlobeTerrainRenderer.ExtraPalette):
//   0 pasture, 1 sugar cane, 2 straw, 3 red soil, 4 forest, 5 mown grass, 6 dry grass, 7 verge, 8 dirt track,
//   9 rock, 10 snow, 11–12 water (shallow, deep), 13–14 the detail textures' mean colours.
// Requires: Ground/GroundCommon.hlsli, `float4 LandPalette[16]` and RunwayAxis in the cbuffer, SunDirection.
//
// Noise cell sizes divide the CPU wraps into multiples of 256 lattice cells (the noise texture's period): detail
// coordinates use 64/k m cells, macro coordinates 1024/k m cells.
#ifndef WINGSIM_GROUND_LANDCOVER
#define WINGSIM_GROUND_LANDCOVER

float3 Palette(uint index)
{
    return LandPalette[index].rgb;
}

struct LandCover
{
    float3 Albedo;      // linear albedo at macro scale
    float2 Weights;     // detail texture weights: grass, grass/soil mix
    float Canopy;       // 0..1 forest canopy (no ground detail texture)
};

// Farmland seen from the air: rectangular parcels (blocks of 512 m split into one to three strips, edges warped by
// noise) of pasture, sugar cane, harvested straw and bare red soil, with eucalyptus woods, hedgerows and dirt tracks on
// the boundaries, scattered trees, and streaks along the rows.
LandCover RuralCover(float2 q, float pixelSize)
{
    LandCover c;
    float4 large = Noise4(q / 1024.0);
    float2 qw = q + (Noise4(q / 256.0).xy - 0.5) * 140.0;
    float2 cell = floor(qw / 512.0);
    float2 local = qw / 512.0 - cell;
    float4 r = Cell4(cell);

    // Split the block into strips along a random axis.
    bool alongX = r.x < 0.5;
    float k = 1.0 + floor(r.y * 3.0);
    float u = (alongX ? local.x : local.y) * k;
    float strip = floor(u);
    float4 f = Cell4(cell * 3.0 + float2(strip * 61.0, strip * 17.0) + 101.0);
    float2 edges = min(local, 1.0 - local) * 512.0;
    float stripEdge = min(frac(u), 1.0 - frac(u)) * 512.0 / k;
    float edgeM = min(min(edges.x, edges.y), stripEdge);

    // Land use, with more forest in some regions.
    float forestBias = smoothstep(0.5, 0.75, large.x) * 0.35;
    float h = f.x;
    float3 forest = Palette(4);
    float3 albedo;
    float2 weights;
    float canopy = 0.0;
    if (h < 0.32 - forestBias)      { albedo = Palette(0); weights = float2(1.0, 0.5); }
    else if (h < 0.58 - forestBias) { albedo = Palette(1); weights = float2(1.0, 0.1); }
    else if (h < 0.70 - forestBias) { albedo = Palette(2); weights = float2(0.4, 1.0); }
    else if (h < 0.80 - forestBias) { albedo = Palette(3); weights = float2(0.0, 1.0); }
    else                            { albedo = forest; weights = float2(1.0, 0.0); canopy = 1.0; }

    // Within-field variation: growth and moisture, a per-field brightness and hue, and streaks along the working
    // direction (rows, wheel tracks, uneven growth).
    float4 m = Noise4(q / 64.0);
    float4 m16 = Noise4(q / 16.0);
    float2 rowAxes = alongX ? qw.xy : qw.yx;   // (across the rows, along the rows)
    float streak = Noise4(float2(rowAxes.x / 4.0, rowAxes.y / 64.0) + f.zw * 50.0).w;
    float streakFade = saturate(1.5 - pixelSize / 6.0);
    float growth = m.x * 0.5 + m16.x * 0.3 + lerp(0.5, streak, streakFade * (1.0 - canopy)) * 0.2;
    albedo *= lerp(0.8, 1.2, growth) * lerp(0.88, 1.12, f.y);
    albedo *= 1.0 + (f.z - 0.5) * float3(0.08, 0.0, -0.12);   // per-field hue

    // Forest canopy: crowns of ~8–16 m (bright tops, dark gaps), averaged out from altitude.
    float4 crown = Noise4(q / 8.0);
    float crownFade = saturate(1.5 - pixelSize / 8.0);
    albedo *= lerp(1.0, lerp(0.6, 1.3, crown.x * 0.7 + crown.y * 0.3), canopy * crownFade);

    // Scattered trees in pastures and along tracks (one per 32 m cell at most).
    float2 tc = floor(q / 32.0);
    float4 tr = Cell4(tc + 13.0);
    float2 tp = (tc + 0.2 + 0.6 * tr.xy) * 32.0;
    float treeD = length(q - tp) - (3.0 + 3.0 * tr.z);
    float treeChance = h < 0.32 - forestBias ? 0.12 : 0.02;
    float tree = (tr.w < treeChance ? 1.0 : 0.0) * saturate(0.5 - treeD / max(pixelSize, 1.0));
    albedo = lerp(albedo, forest * 1.1, tree * (1.0 - canopy));

    // Field boundaries: hedgerows and tree lines (dark) or dirt tracks (light), with gaps.
    float lineW = max(pixelSize * 0.8, 3.0);
    float edgeLine = 1.0 - smoothstep(lineW * 0.5, lineW, edgeM);
    float gaps = smoothstep(0.35, 0.5, m.y);
    bool hedge = f.w < 0.45;
    float3 edgeColour = hedge ? forest * 1.2 : Palette(8);
    albedo = lerp(albedo, edgeColour, edgeLine * gaps * (1.0 - canopy) * (hedge ? 0.7 : 0.5));

    c.Albedo = albedo;
    c.Weights = weights;
    c.Canopy = canopy;
    return c;
}

// Mown airport grass, yellowed in patches, with mowing stripes along the runway inside the strip. The cut blades lean
// with the mower (5 m passes laid alternately up and down the strip), so a pass looks lighter seen along its lean and
// darker against it: a sheen of a few per cent that swaps sign with the view direction along the runway, vanishes
// looking across it, and is clearest looking down-sun. rel: camera-relative xz; relHeight: its y; p: detail
// coordinates; strip: signed distance to the runway strip (m).
LandCover AirportGrass(float2 rel, float relHeight, float2 p, float strip)
{
    LandCover c;
    float patches = Noise4(p / 32.0).x * 0.65 + Noise4(p / 8.0).x * 0.35;
    c.Albedo = lerp(Palette(5), Palette(6), smoothstep(0.45, 0.85, patches) * 0.7);
    float2 perp = float2(-RunwayAxis.w, RunwayAxis.z);
    float across = dot(rel - RunwayAxis.xy, perp);
    float3 rel3 = float3(rel.x, relHeight, rel.y);
    float fw = max(GroundFootprint(rel3, length(rel3), perp, perp).x, 1e-3) / 10.0;
    float stripe = Stripes(across / 10.0, fw, 0.5);
    float inStrip = 1.0 - smoothstep(-10.0, 0.0, strip);
    float2 view = rel / max(length(rel), 1e-3);
    float sheen = dot(view, RunwayAxis.zw) * saturate(-dot(view, SunDirection.xz));
    c.Albedo *= 1.0 + inStrip * (stripe - 0.5) * 0.06 * sheen;
    c.Weights = float2(1.0, smoothstep(0.5, 0.9, patches));
    c.Canopy = 0.0;
    return c;
}

// Airport grass inside the boundary, farmland outside, blended across the fence (boundary: signed distance, m).
LandCover BlendedCover(float2 rel, float relHeight, float2 p, float2 q, float pixelSize, float boundary, float strip,
                       out float inAirport)
{
    inAirport = 1.0 - smoothstep(-15.0, 15.0, boundary);
    LandCover cover = AirportGrass(rel, relHeight, p, strip);
    [branch] if (inAirport < 1.0)
    {
        LandCover rural = RuralCover(q, pixelSize);
        cover.Albedo = lerp(rural.Albedo, cover.Albedo, inAirport);
        cover.Weights = lerp(rural.Weights, cover.Weights, inAirport);
        cover.Canopy = rural.Canopy * (1.0 - inAirport);
    }
    return cover;
}

#endif
