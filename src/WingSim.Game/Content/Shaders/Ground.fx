// Ground surfaces: the curved-earth terrain (procedural land cover + CC0 photoscan detail) and the airport
// pavements (asphalt / concrete photoscans with stochastic tiling, parallax, wear, rubber deposits and
// ICAO Annex 14 markings painted in the material). Both write HDR radiance (pre-exposed) to COLOR0 and
// the view depth in metres to COLOR1, like the opaque techniques of Model.fx.
//
// Lighting goes through ONE entry point, ShadeGround() below, which today calls Common.fxh's
// ShadeSurface. Workstream R2 (shadow maps, IBL, GTAO in Lighting.fxh) only has to swap that function.
//
// Coordinates: render space is camera-relative (camera at the origin), Y up, X east, Z south. World
// anchored patterns use coordinates that the CPU wraps in double precision (TerrainDetailOrigin etc.),
// so float precision stays sub-millimetre near the camera anywhere on the planet; every procedural
// pattern of the terrain is periodic over that wrap.
#include "Common.fxh"

float4x4 ViewProj;
float PixelAngleGround;      // rad per pixel (screen centre), for pattern anti-aliasing

// ---- Hashing and noise ----------------------------------------------------------------------------
// "Hash without sine" (Hoskins 2014): stable for the moderate lattice coordinates used here.
float Hash12(float2 p)
{
    float3 p3 = frac(float3(p.xyx) * 0.1031);
    p3 += dot(p3, p3.yzx + 33.33);
    return frac((p3.x + p3.y) * p3.z);
}

float2 Hash22(float2 p)
{
    float3 p3 = frac(float3(p.xyx) * float3(0.1031, 0.1030, 0.0973));
    p3 += dot(p3, p3.yzx + 33.33);
    return frac((p3.xx + p3.yz) * p3.zy);
}

// Lattice coordinates wrapped to a period (in cells) so patterns tile seamlessly over the CPU wrap.
float2 WrapCell(float2 i, float period)
{
    return i - period * floor(i / period);
}

// Value noise in [0, 1] on a lattice of the given period (cells).
float Noise(float2 p, float period)
{
    float2 i = floor(p);
    float2 f = frac(p);
    float2 u = f * f * (3.0 - 2.0 * f);
    float a = Hash12(WrapCell(i, period));
    float b = Hash12(WrapCell(i + float2(1, 0), period));
    float c = Hash12(WrapCell(i + float2(0, 1), period));
    float d = Hash12(WrapCell(i + float2(1, 1), period));
    return lerp(lerp(a, b, u.x), lerp(c, d, u.x), u.y);
}

// ---- Material textures ----------------------------------------------------------------------------
// No sampler states here: the renderer sets anisotropic wrap sampling on the device (MonoGame applies
// an effect's sampler_state over the device state, so declaring one would disable anisotropy).
// Naming follows the material convention: _albedo (sRGB), _n (OpenGL normal), _orm (AO, roughness,
// metalness), _h (height, 0.5 = mean surface).
#define MATERIAL_SAMPLER(name) texture name##Texture; sampler name##Sampler = sampler_state { Texture = <name##Texture>; };
MATERIAL_SAMPLER(AsphaltAlbedo)
MATERIAL_SAMPLER(AsphaltNormal)
MATERIAL_SAMPLER(AsphaltOrm)
MATERIAL_SAMPLER(AsphaltHeight)
MATERIAL_SAMPLER(AsphaltCracks)
MATERIAL_SAMPLER(ConcreteAlbedo)
MATERIAL_SAMPLER(ConcreteNormal)
MATERIAL_SAMPLER(ConcreteOrm)
MATERIAL_SAMPLER(ConcreteHeight)
MATERIAL_SAMPLER(GrassAlbedo)
MATERIAL_SAMPLER(GrassNormal)
MATERIAL_SAMPLER(GrassDirtAlbedo)
MATERIAL_SAMPLER(GrassDirtNormal)
MATERIAL_SAMPLER(GrassDirtHeight)
MATERIAL_SAMPLER(SoilAlbedo)
MATERIAL_SAMPLER(GrassHeight)

float3 SrgbToLinear(float3 c)
{
    return c * (c * (c * 0.305306011 + 0.682171111) + 0.012522878); // Hoffmann's cubic fit, < 0.2 % error
}

float3 UnpackNormal(float3 t)
{
    float2 xy = t.xy * 2.0 - 1.0;
    return float3(xy, sqrt(saturate(1.0 - dot(xy, xy))));
}

// Tangent-space normal → render space. Texture u runs east (+X), v runs south (+Z), so the map's +Y
// ("image up", OpenGL convention) points north (−Z).
float3 TangentToWorld(float3 nTs, float strength)
{
    nTs.xy *= strength;
    return normalize(float3(nTs.x, nTs.z, -nTs.y));
}

// Stochastic tiling (Quilez 2017, "texture repetition", technique 3): a smooth noise picks a virtual
// tile index; the texture is read at two random offsets and blended, with the blend sharpened by the
// colour difference so no ghosting appears. Two reads per map instead of the three of hex-tiling
// (Mikkelsen 2022); explicit gradients avoid seams where the offsets change.
struct NoTile
{
    float2 UvA;
    float2 UvB;
    float2 Dx;
    float2 Dy;
    float Blend;   // raw fraction before the colour-aware sharpening
};

// uv: texture coordinates; index: smooth noise in [0, 1]; dx, dy: screen derivatives of uv, taken by the
// caller in uniform control flow (derivatives inside divergent branches are undefined).
NoTile MakeNoTile(float2 uv, float index, float2 dx, float2 dy)
{
    NoTile t;
    float l = index * 8.0;
    float ia = floor(l);
    t.Blend = l - ia;
    t.UvA = uv + Hash22(float2(ia, 17.0));
    t.UvB = uv + Hash22(float2(ia + 1.0, 17.0));
    t.Dx = dx;
    t.Dy = dy;
    return t;
}

float NoTileWeight(NoTile t, float3 a, float3 b)
{
    float diff = dot(a - b, float3(1, 1, 1));
    return smoothstep(0.2, 0.8, t.Blend - 0.1 * diff);
}

float4 SampleA(sampler s, NoTile t) { return tex2Dgrad(s, t.UvA, t.Dx, t.Dy); }
float4 SampleB(sampler s, NoTile t) { return tex2Dgrad(s, t.UvB, t.Dx, t.Dy); }

// Parallax occlusion mapping (linear search + secant refinement). NOTE for the integrator: workstream R1
// is adding a shared POM function to Material.fxh; this local copy exists because that header was not
// on main yet. Swap it when merging. viewTs = view vector in (u, v, up) tangent axes; depth in uv units.
float2 ParallaxOffset(sampler heightMap, float2 uv, float2 dx, float2 dy, float3 viewTs, float depth, float fade)
{
    if (fade <= 0.0)
        return float2(0, 0);
    const int Steps = 12;
    float2 delta = -viewTs.xy / max(viewTs.z, 0.15) * depth * fade / Steps;
    float layer = 1.0;
    float2 offset = float2(0, 0);
    float prevH = 1.0, prevLayer = 1.0;
    float h = tex2Dgrad(heightMap, uv, dx, dy).r;
    [loop]
    for (int i = 0; i < Steps; i++)
    {
        if (h >= layer)
            break;
        prevH = h;
        prevLayer = layer;
        layer -= 1.0 / Steps;
        offset += delta;
        h = tex2Dgrad(heightMap, uv + offset, dx, dy).r;
    }
    // Secant step between the last two layers.
    float a = prevLayer - prevH;
    float b = h - layer;
    float w = saturate(a / max(a + b, 1e-4));
    return offset - delta * (1.0 - w);
}

// ---- Lighting hook (R2) ---------------------------------------------------------------------------
// The only place ground surfaces are lit. ao multiplies the indirect light only.
float3 ShadeGround(float3 albedo, float roughness, float3 n, float3 v, float ao, float3 worldPos)
{
    float3 diffuse, specular, envFresnel;
    ShadeSurface(albedo, 0.0, roughness, n, v, diffuse, specular, envFresnel);
    // ShadeSurface has no separate ambient output yet: apply AO to the whole response, weighted by how
    // much of it is indirect (ambient share of the horizontal illuminance).
    float direct = max(dot(SunColor, float3(0.2126, 0.7152, 0.0722)) * saturate(dot(n, SunDirection)), 0.0);
    float indirect = dot(SkyAmbient, float3(0.2126, 0.7152, 0.0722)) * PI;
    float aoWeight = indirect / max(direct + indirect, 1e-6);
    return (diffuse + specular) * lerp(1.0, ao, aoWeight);
}

struct PSOut
{
    float4 Color       : COLOR0;
    float4 LinearDepth : COLOR1;
    float  Depth       : DEPTH0;
};

PSOut Finish(float3 radiance, float3 rel, float viewDepth)
{
    PSOut o;
    o.Color = float4(ApplyAtmosphere(radiance, rel), 1.0);
    o.LinearDepth = float4(viewDepth, 0, 0, 1);
    o.Depth = LogDepth(viewDepth);
    return o;
}

// =================================================================================================
// Terrain
// =================================================================================================
float3 CameraAnchor;          // camera position relative to the curvature origin (render axes), m
float2 CurvatureInvRadius;    // 1/N (east), 1/M (north)
float2 TerrainDetailOrigin;   // camera xz wrapped to DetailWrap, m
float2 TerrainMacroOrigin;    // camera xz wrapped to MacroWrap, m
static const float DetailWrap = 16384.0;
static const float MacroWrap = 262144.0;

// Airport: boundary (mown grass) and paved rectangles (worn edges), camera-relative.
float4 AirportBox;            // centre xz, axis (unit, along) xz
float2 AirportHalf;           // half length, half width, m
float4 RunwayStripBox;        // graded strip around the main runway (mowing pattern)
float2 RunwayStripHalf;
#define MAX_PAVED 24
float4 PavedBox[MAX_PAVED];   // centre xz, axis xz
float4 PavedHalf[MAX_PAVED];  // half length, half width
float PavedCount;

// Mean linear colour of each terrain texture (detail ratios are taken against it).
float3 GrassMean;
float3 GrassDirtMean;
float3 SoilMean;

struct TerrainVSIn
{
    float4 Position : POSITION0;  // xz: offset from the camera, m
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
    float3 p = float3(rel.x, -drop - CameraAnchor.y, rel.y);
    o.Position = mul(float4(p, 1.0), ViewProj);
    o.Rel = p;
    o.World = float4(rel + TerrainDetailOrigin, rel + TerrainMacroOrigin);
    o.Depth = o.Position.w;
    return o;
}

float BoxDistance(float2 p, float4 box, float2 half)
{
    float2 d = p - box.xy;
    float2 local = float2(dot(d, box.zw), dot(d, float2(-box.w, box.z)));
    float2 q = abs(local) - half;
    return length(max(q, 0.0)) + min(max(q.x, q.y), 0.0);
}

// Voronoi on a warped lattice: returns (edge distance in cells, cell hash, second hash).
float3 Fields(float2 p, float period)
{
    float2 cell = floor(p);
    float2 f = p - cell;
    float d1 = 8.0, d2 = 8.0;
    float2 best = float2(0, 0);
    [unroll]
    for (int y = -1; y <= 1; y++)
    {
        [unroll]
        for (int x = -1; x <= 1; x++)
        {
            float2 g = float2(x, y);
            float2 id = WrapCell(cell + g, period);
            float2 o = g + 0.15 + 0.7 * Hash22(id) - f;
            float d = dot(o, o);
            if (d < d1)
            {
                d2 = d1;
                d1 = d;
                best = id;
            }
            else if (d < d2)
            {
                d2 = d;
            }
        }
    }
    return float3(sqrt(d2) - sqrt(d1), Hash12(best), Hash12(best + 71.3));
}

struct LandCover
{
    float3 Albedo;      // linear albedo at macro scale
    float3 Weights;     // detail texture weights: grass, grass/dirt, soil
    float Roughness;
    float Canopy;       // 0..1 forest canopy (rough, bumpy at macro scale)
};

LandCover RuralCover(float2 q, float pixelSize)
{
    LandCover c;
    // Region: some areas are mostly forest, others farmland.
    float region = Noise(q / 8192.0, MacroWrap / 8192.0) * 0.6 + Noise(q / 2048.0, MacroWrap / 2048.0) * 0.4;
    float2 warp = float2(Noise(q / 512.0, MacroWrap / 512.0), Noise(q / 512.0 + 31.7, MacroWrap / 512.0)) - 0.5;
    float3 field = Fields((q + warp * 260.0) / 409.6, MacroWrap / 409.6);
    float edgeM = field.x * 409.6;

    // Land use per field (south-east Brazil: pasture, sugar cane, bare red soil, eucalyptus).
    float h = field.y;
    float forestBias = smoothstep(0.55, 0.75, region) * 0.45;
    float3 pasture = float3(0.060, 0.082, 0.032);
    float3 cane = float3(0.038, 0.080, 0.024);
    float3 straw = float3(0.150, 0.125, 0.070);
    float3 redSoil = float3(0.120, 0.060, 0.036);
    float3 forest = float3(0.022, 0.040, 0.018);
    float3 albedo;
    float3 weights;
    float canopy = 0.0;
    if (h < 0.30 - forestBias * 0.5)      { albedo = pasture; weights = float3(1, 0.3, 0); }
    else if (h < 0.55 - forestBias * 0.7) { albedo = cane; weights = float3(1, 0, 0); }
    else if (h < 0.67 - forestBias * 0.8) { albedo = straw; weights = float3(0.2, 1, 0); }
    else if (h < 0.78 - forestBias)       { albedo = redSoil; weights = float3(0, 0.15, 1); }
    else                                  { albedo = forest; weights = float3(1, 0, 0); canopy = 1.0; }

    // Within-field variation: moisture and growth (low frequency), slightly different per field.
    float v = Noise(q / 96.0 + field.z * 50.0, MacroWrap / 96.0) * 0.6 + Noise(q / 24.0, MacroWrap / 24.0) * 0.4;
    albedo *= lerp(0.82, 1.15, v) * lerp(0.9, 1.1, field.z);

    // Forest canopy: crowns ~6–10 m, faded out once sub-pixel (no shimmering from altitude).
    float crowns = Noise(q / 7.0, MacroWrap / 7.0) * 0.6 + Noise(q / 19.0, MacroWrap / 19.0) * 0.4;
    float crownFade = saturate(1.5 - pixelSize / 6.0);
    albedo *= lerp(1.0, lerp(0.55, 1.35, crowns), canopy * crownFade);

    // Field boundaries: hedgerows / tree lines on some edges, dirt tracks on others.
    float edgeKind = Hash12(floor(q / 409.6 * 2.0));
    float lineW = max(pixelSize * 0.7, 3.0);
    float edgeLine = 1.0 - smoothstep(lineW * 0.5, lineW, edgeM);
    float gaps = step(0.35, Noise(q / 60.0, MacroWrap / 60.0));
    float3 hedge = forest * 0.9;
    float3 track = float3(0.16, 0.10, 0.065);
    float3 edgeColour = edgeKind < 0.65 ? hedge : track;
    albedo = lerp(albedo, edgeColour, edgeLine * gaps * (canopy > 0.5 ? 0.0 : 0.85));

    c.Albedo = albedo;
    c.Weights = weights;
    c.Roughness = 0.95;
    c.Canopy = canopy;
    return c;
}

LandCover AirportGrass(float2 rel, float2 p)
{
    LandCover c;
    // Mown grass, slightly yellowed in patches; mowing stripes along the runway in the graded strip.
    float patches = Noise(p / 40.0, DetailWrap / 40.0) * 0.65 + Noise(p / 9.0, DetailWrap / 9.0) * 0.35;
    float3 green = float3(0.062, 0.088, 0.034);
    float3 dry = float3(0.105, 0.098, 0.052);
    c.Albedo = lerp(green, dry, smoothstep(0.45, 0.85, patches) * 0.7);
    float2 d = rel - RunwayStripBox.xy;
    float across = dot(d, float2(-RunwayStripBox.w, RunwayStripBox.z));
    float stripe = frac(across / 12.0) < 0.5 ? 1.0 : 0.0;
    float inStrip = 1.0 - smoothstep(-10.0, 0.0, BoxDistance(rel, RunwayStripBox, RunwayStripHalf));
    c.Albedo *= 1.0 + inStrip * (stripe - 0.5) * 0.12;
    c.Weights = float3(1.0, smoothstep(0.55, 0.9, patches), 0.0);
    c.Roughness = 0.95;
    c.Canopy = 0.0;
    return c;
}

PSOut PS_Terrain(TerrainVSOut i)
{
    float3 rel = i.Rel;
    float dist = length(rel);
    float3 v = rel / -dist;
    float2 p = i.World.xy;   // detail coordinates
    float2 q = i.World.zw;   // macro coordinates
    float pixelSize = dist * PixelAngleGround / max(abs(v.y), 0.05);

    // Land cover: airport grounds inside the boundary, farmland outside, blended across the fence.
    float boundary = BoxDistance(rel.xz, AirportBox, AirportHalf);
    float inAirport = 1.0 - smoothstep(-15.0, 15.0, boundary);
    LandCover cover = RuralCover(q, pixelSize);
    if (inAirport > 0.0)
    {
        LandCover grass = AirportGrass(rel.xz, p);
        cover.Albedo = lerp(cover.Albedo, grass.Albedo, inAirport);
        cover.Weights = lerp(cover.Weights, grass.Weights, inAirport);
        cover.Canopy *= 1.0 - inAirport;
    }

    // Worn verges along the pavement edges: bare soil and sand where jet blast and mowers reach.
    float edge = 1e4;
    if (boundary < 50.0)
    {
        [loop]
        for (int k = 0; k < MAX_PAVED; k++)
        {
            if (k >= PavedCount)
                break;
            edge = min(edge, BoxDistance(rel.xz, PavedBox[k], PavedHalf[k].xy));
        }
        float ragged = Noise(p / 3.0, DetailWrap / 3.0);
        float verge = 1.0 - smoothstep(0.0, 2.5 + 2.0 * ragged, edge);
        cover.Weights = lerp(cover.Weights, float3(0.15, 1.0, 0.25), verge);
        cover.Albedo = lerp(cover.Albedo, float3(0.10, 0.088, 0.055), verge * 0.7);
    }

    // Detail textures near the camera, as ratios against their mean colour (so near and far agree).
    float3 n = float3(0, 1, 0);
    float3 detail = float3(1, 1, 1);
    float ao = 1.0;
    float roughness = cover.Roughness;
    float near = 1.0 - smoothstep(600.0, 1500.0, dist);
    float2 uv = p / 3.0;
    NoTile t = MakeNoTile(uv, Noise(p / 24.0, DetailWrap / 24.0), ddx(uv), ddy(uv));
    if (near > 0.0)
    {
        float3 gA = SrgbToLinear(SampleA(GrassAlbedoSampler, t).rgb);
        float3 gB = SrgbToLinear(SampleB(GrassAlbedoSampler, t).rgb);
        float wg = NoTileWeight(t, gA, gB);
        float3 grass = lerp(gA, gB, wg) / GrassMean;
        float3 mA = SrgbToLinear(SampleA(GrassDirtAlbedoSampler, t).rgb);
        float3 mB = SrgbToLinear(SampleB(GrassDirtAlbedoSampler, t).rgb);
        float3 mixed = lerp(mA, mB, wg) / GrassDirtMean;
        float3 soil = SrgbToLinear(tex2Dgrad(SoilAlbedoSampler, t.UvA * 0.5, t.Dx * 0.5, t.Dy * 0.5).rgb) / SoilMean;

        // Height-based blend: grass (tall) grows over the soil in the mixed texture's low spots.
        float hGrass = lerp(SampleA(GrassHeightSampler, t).r, SampleB(GrassHeightSampler, t).r, wg);
        float hMix = lerp(SampleA(GrassDirtHeightSampler, t).r, SampleB(GrassDirtHeightSampler, t).r, wg);
        float3 w = cover.Weights + float3(hGrass, hMix, 0.5 - hMix * 0.5) * 0.6;
        float wmax = max(w.x, max(w.y, w.z));
        w = max(w - (wmax - 0.25), 0.0);
        w /= max(w.x + w.y + w.z, 1e-4);
        float3 d = grass * w.x + mixed * w.y + soil * w.z;
        detail = lerp(float3(1, 1, 1), d, near);

        float3 nG = UnpackNormal(lerp(SampleA(GrassNormalSampler, t).rgb, SampleB(GrassNormalSampler, t).rgb, wg));
        float3 nM = UnpackNormal(lerp(SampleA(GrassDirtNormalSampler, t).rgb, SampleB(GrassDirtNormalSampler, t).rgb, wg));
        n = TangentToWorld(normalize(nG * w.x + nM * (w.y + w.z)), 0.7 * near);
        ao = lerp(1.0, saturate(0.55 + (hGrass * w.x + hMix * (w.y + w.z)) * 0.9), near);
    }

    // Mid-distance breakup: a large-scale read of the mixed texture keeps the farmland from looking flat.
    float mid = smoothstep(200.0, 900.0, dist) * (1.0 - smoothstep(4000.0, 9000.0, dist));
    float3 macroDetail = SrgbToLinear(tex2Dgrad(GrassDirtAlbedoSampler, p / 61.0, t.Dx * (3.0 / 61.0), t.Dy * (3.0 / 61.0)).rgb) / GrassDirtMean;
    detail *= lerp(float3(1, 1, 1), lerp(float3(1, 1, 1), macroDetail, 0.45), mid * (1.0 - cover.Canopy));

    float3 albedo = cover.Albedo * detail;
    float3 radiance = ShadeGround(albedo, roughness, n, v, ao, rel);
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

#include "GroundPavement.fxh"
