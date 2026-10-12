// Procedural land cover of workstream R3 (south-east Brazilian farmland, forest, mown airport grass),
// shared by the flat-world ground (Ground.fx) and the globe terrain (Terrain.fx, TerrainMaterial.fxh).
// Requires before inclusion: GroundCommon.fxh (noise, footprint), and the RunwayAxis uniform.
#ifndef GROUND_COVER_FXH
#define GROUND_COVER_FXH

// Land-cover albedos (linear, point-sampled float texture; TerrainRenderer.Palette lists them): data,
// not shader literals, which would not fit the constant registers next to the lighting.
texture PaletteTexture;
sampler PaletteSampler = sampler_state
{
    Texture = <PaletteTexture>;
    MinFilter = Point; MagFilter = Point; MipFilter = None;
    AddressU = Clamp; AddressV = Clamp;
};

// Texels of the palette texture: 16 colours; the globe terrain's is wider (Terrain.fx defines 64: per-frame
// parameters of the W2 layers follow the colours, ITerrainMaterialLayers.FirstParameter).
#ifndef PALETTE_TEXELS
#define PALETTE_TEXELS 16.0
#endif

float3 Palette(float index)
{
    return tex2Dlod(PaletteSampler, float4((index + 0.5) / PALETTE_TEXELS, 0.5, 0, 0)).rgb;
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
    // Mowing stripes in the runway strip: 5 m mower passes laid alternately up and down the strip. The cut blades
    // lean with the mower, so a pass looks lighter seen along its lean (blade sides catch the light) and darker
    // against it: a sheen of a few per cent that swaps sign with the view direction along the runway, vanishes
    // looking across it, and is clearest looking down-sun (the sun behind the viewer).
    float2 perp = float2(-RunwayAxis.w, RunwayAxis.z);
    float across = dot(rel - RunwayAxis.xy, perp);
    float fw = max(GroundFootprint(float3(rel.x, RelHeight, rel.y), length(float3(rel.x, RelHeight, rel.y)), perp, perp).x, 1e-3) / 10.0;
    float stripe = Stripes(across / 10.0, fw, 0.5);
    float inStrip = 1.0 - smoothstep(-10.0, 0.0, strip);
    float2 view = rel / max(length(rel), 1e-3);
    float sheen = dot(view, RunwayAxis.zw) * saturate(-dot(view, SunDirection.xz));
    c.Albedo *= 1.0 + inStrip * (stripe - 0.5) * 0.06 * sheen;
    c.Weights = float2(1.0, smoothstep(0.5, 0.9, patches));
    c.Canopy = 0.0;
    return c;
}

#endif
