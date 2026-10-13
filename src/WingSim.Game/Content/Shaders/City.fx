// City buildings and bridges (Graphics/City/CityRenderer.cs, docs/WORLD_DATA.md §9): streamed per-tile meshes
// from OpenStreetMap, shaded through Lighting.fxh's ShadeSurface (sun shadows, IBL, GTAO, local lights) with
// procedural facades: window grids by style (punched, apartment, ribbon, curtain wall, industrial, house, tall,
// blank), box-filtered over the pixel footprint so they average to the right mean albedo at any distance instead of
// shimmering, glass as a smooth dark dielectric that reflects the sky, and lit windows at night by occupancy class.
// Roofs are rough dielectrics (seen edge-on from the ground they must not mirror the bright horizon).
//
// Vertices are floats in their tile's frame (east, up, south about the tile centre); TileToCamera* rows, composed on
// the CPU in double, take them to camera-relative render space (as the terrain does).
#include "Lighting.fxh"

float4x4 ViewProj;
float4 TileToCameraX;
float4 TileToCameraY;
float4 TileToCameraZ;

// x, y: fade-in band (view depth, m), z, w: fade-out band, for the dithered cross-fade between levels of detail.
float4 LodBand;
// Night windows: lit fractions of residential (x), offices and shops (y), industrial and civic (z) windows now; w:
// window luminance (cd/m²) × how far the lights are on (sunset); the shader applies PreExposure.
float4 CityLights;
// x: frame index for the dither, y: distance (m) beyond which the cheap distant shading takes over, z: mean luminance of
// the lit ground around the camera at night (cd/m², W2's night-light field).
float4 CityParams;
// Camera-relative sphere (xyz, radius w) outside which no local light is perceptible (the terrain's, see
// GlobeTerrainRenderer.PrepareLightReach): facades outside it skip the lamp loop.
float4 LocalLightReach;

float3 TileToRender(float4 p)
{
    return float3(dot(p, TileToCameraX), dot(p, TileToCameraY), dot(p, TileToCameraZ));
}

// Packed 16-bit positions and facade coordinates in 1/8 m (CityVertex.UnitsPerMetre), positions relative to the tile
// centre lifted by the mesh's base height (in TileToCamera's translation).
static const float CityUnit = 0.125;

struct CityVSIn
{
    float4 Position : POSITION0;   // Short4, 1/8 m
    float4 Normal   : NORMAL0;     // xyz * 0.5 + 0.5, w = surface (0 wall, 1 roof, 2 deck) / 255
    float2 Facade   : TEXCOORD0;   // Short2, 1/8 m: u along the wall, v above the ground; plan metres on roofs
    float4 Albedo   : COLOR0;      // sRGB, a = facade style (+8 shop fronts) / 255
    float4 Building : COLOR1;      // x seed, y storey height (dm), z occupancy class, all / 255
};

struct CityVSOut
{
    float4 Position : POSITION0;
    float4 RelDepth : TEXCOORD0;   // camera-relative position, view depth
    float4 Normal   : TEXCOORD1;   // render-space normal, surface
    float2 Facade   : TEXCOORD2;
    float4 Albedo   : TEXCOORD3;
    float4 Building : TEXCOORD4;
};

struct CityPSOut
{
    float4 Color       : COLOR0;
    float4 LinearDepth : COLOR1;
    float  Depth       : DEPTH0;
};

CityVSOut VS_City(CityVSIn i)
{
    CityVSOut o;
    float3 rel = TileToRender(float4(i.Position.xyz * CityUnit, 1.0));
    o.Position = mul(float4(rel, 1.0), ViewProj);
    o.RelDepth = float4(rel, o.Position.w);
    o.Normal = float4(TileToRender(float4(i.Normal.xyz * 2.0 - 1.0, 0.0)), i.Normal.w * 255.0);
    o.Facade = i.Facade * CityUnit;
    o.Albedo = i.Albedo;
    o.Building = i.Building * 255.0;
    return o;
}

// Same test as the terrain (Terrain.fx): hidden behind something the half-resolution pre-pass saw nearer.
bool CityHiddenByPrepass(float3 rel, float depth)
{
    float2 t = ScreenUv(rel) * AoParams.xy - 0.5;
    float2 base = (floor(t) + 0.5) * AoParams.zw;
    float d00 = tex2Dlod(AoSampler, float4(base, 0, 0)).y;
    float d10 = tex2Dlod(AoSampler, float4(base + float2(AoParams.z, 0), 0, 0)).y;
    float d01 = tex2Dlod(AoSampler, float4(base + float2(0, AoParams.w), 0, 0)).y;
    float d11 = tex2Dlod(AoSampler, float4(base + AoParams.zw, 0, 0)).y;
    return AoEnabled > 0.1 && depth > max(max(d00, d10), max(d01, d11)) * 1.03 + 3.0;
}

// Dithered cross-fade between levels: keep the fragment with the probability of its level at this depth.
void LodClip(float depth, float2 pixel)
{
    float fadeIn = saturate((depth - LodBand.x) / max(LodBand.y - LodBand.x, 1e-3));
    float fadeOut = 1.0 - saturate((depth - LodBand.z) / max(LodBand.w - LodBand.z, 1e-3));
    float noise = InterleavedGradientNoise(pixel + CityParams.x * float2(5.588238, 5.588238));
    clip(min(fadeIn, fadeOut) - noise - 1e-4);
}

// sRGB → linear (Ian Taylor's polynomial, < 0.2 % error: vertex colours, not textures).
float3 SrgbToLinearCity(float3 c)
{
    return c * (c * (c * 0.305306011 + 0.682171111) + 0.012522878);
}

// Street lighting: the mean of W2's ground lamp mix (TerrainLayeredPS: high-pressure sodium (2.40, 0.68, 0.02) and
// 4000 K LED (1.414, 0.924, 0.533), about a third LED), unit luminance, xy (0.47, 0.40) on the Planckian locus; the
// same colour as the skyglow and the city light under the clouds (WingSimGame.Skyglow). The older mean of W2's
// first palette, (1.24, 0.944, 0.578), was a 4400 K white and kept the Paulista facades khaki (4800 K over the frame).
static const float3 StreetLamp = float3(2.071, 0.761, 0.191);

float Hash12(float2 p)
{
    float3 p3 = frac(float3(p.xyx) * 0.1031);
    p3 += dot(p3, p3.yzx + 33.33);
    return frac((p3.x + p3.y) * p3.z);
}

// Integral of a pulse train (1 on [a, b) of every period P, 0 elsewhere) from 0 to x, in units of x.
float PulseIntegral(float x, float a, float b, float period)
{
    float k = floor(x / period);
    return k * (b - a) + clamp(x - k * period - a, 0.0, b - a);
}

// Box-filtered pulse train over the pixel footprint w (exact average; a hard step when the footprint is tiny).
float FilteredPulse(float x, float w, float a, float b, float period)
{
    w = max(w, 1e-3);
    return (PulseIntegral(x + 0.5 * w, a, b, period) - PulseIntegral(x - 0.5 * w, a, b, period)) / w;
}

struct FacadeSample
{
    float3 Albedo;
    float  Roughness;
    float3 Emissive;    // cd/m² × PreExposure
};

// Window grids: bay width, window width and height, sill (m), as fractions of the storey where noted.
// style: 0 punched, 1 apartment, 2 ribbon, 3 curtain wall, 4 industrial, 5 house, 6 tall, 7 blank.
FacadeSample EvaluateFacade(float2 uv, float2 footprint, float3 wall, float style, float shops, float seed, float storey, float occupancy)
{
    float bay = 3.0, win = 1.2, top = 0.75, sill = 0.32;     // per storey: sill and top as fractions
    if (style < 0.5)      { bay = 3.0; win = 1.25; sill = 0.30; top = 0.76; }
    else if (style < 1.5) { bay = 3.4; win = 1.9;  sill = 0.25; top = 0.80; }
    else if (style < 2.5) { bay = 1.5; win = 1.38; sill = 0.30; top = 0.82; }
    else if (style < 3.5) { bay = 1.5; win = 1.42; sill = 0.10; top = 0.88; }
    else if (style < 4.5) { bay = 4.0; win = 2.4;  sill = 0.80; top = 0.92; storey = max(storey, 6.0); }
    else if (style < 5.5) { bay = 4.0; win = 1.1;  sill = 0.33; top = 0.73; }
    else if (style < 6.5) { bay = 5.0; win = 1.1;  sill = 0.25; top = 0.85; storey = max(storey, 5.0); }

    // Ground floor with shop fronts: one tall glazed band (doors and display windows).
    float ground = shops > 0.5 && uv.y < storey ? 1.0 : 0.0;
    float a = 0.5 * (bay - win);
    float px = FilteredPulse(uv.x, footprint.x, a, a + win, bay);
    float py = FilteredPulse(uv.y, footprint.y, sill * storey, top * storey, storey);
    if (ground > 0.5)
    {
        px = FilteredPulse(uv.x, footprint.x, 0.25, bay * 2.0 - 0.25, bay * 2.0);
        py = FilteredPulse(uv.y, footprint.y, 0.3, storey - 0.6, storey);
    }
    float glass = style > 6.5 ? 0.0 : px * py;

    // Per window: interior brightness, blinds, lit or not. Far away (footprint ≫ window) the mean takes over.
    float2 cellId = floor(float2(uv.x / bay, uv.y / storey));
    float h = Hash12(cellId + seed * 7.31);
    float h2 = Hash12(cellId.yx * 1.37 + seed * 3.17 + 11.0);
    float resolved = 1.0 - saturate(max(footprint.x / bay, footprint.y / storey) * 1.5 - 0.5);
    float litShare = occupancy < 0.5 ? CityLights.x : occupancy < 1.5 ? CityLights.y : occupancy < 2.5 ? CityLights.z : 0.0;
    litShare = ground > 0.5 ? CityLights.y * 1.3 : litShare;
    float lit = lerp(litShare, h < litShare ? 1.0 : 0.0, resolved);
    // Interior light colours at unit luminance (linear Rec.709 of the blackbody, daylight white). Homes: 75 % warm white
    // (2 700–3 000 K), 13 % neutral (4 000 K), 12 % cool-white LED; seen through curtains and blinds at half the luminance
    // of an office window. Offices, shops and the rest: 3 500–4 000 K, 20 % at 5 000 K.
    bool home = occupancy < 0.5 && ground < 0.5;
    // (Blackbody at unit luminance, CIE 1931 2°: 2700 K (1.914, 0.810, 0.191), 3000 K (1.755, 0.849, 0.271), 3500 K
    // (1.553, 0.896, 0.405), 4000 K (1.406, 0.926, 0.533), 5000 K (1.209, 0.962, 0.762). The earlier triples sat about
    // 1000 K cooler than their labels: the Paulista towers read 4900 K and the night city khaki.)
    float3 warm = home ? lerp(float3(1.914, 0.810, 0.191), float3(1.755, 0.849, 0.271), saturate(h2 / 0.75))
                       : lerp(float3(1.553, 0.896, 0.405), float3(1.406, 0.926, 0.533), saturate(h2 / 0.8));
    warm = home && h2 > 0.75 ? float3(1.406, 0.926, 0.533) : warm;
    warm = home && h2 > 0.88 ? float3(0.981, 1.002, 1.033) : warm;
    warm = !home && h2 > 0.8 ? float3(1.209, 0.962, 0.762) : warm;
    warm *= home ? 0.5 : 1.0;
    float blinds = lerp(0.03, 0.12, lerp(0.35, h2, resolved));                     // dark interior … pale blinds

    float3 glassAlbedo = style > 2.5 && style < 3.5 ? wall * 0.18 + 0.01 : float3(blinds, blinds, blinds) * float3(0.9, 0.95, 1.0);
    float spandrelDark = style > 2.5 && style < 3.5 ? 0.7 : 1.0;                   // curtain walls: tinted panels

    FacadeSample f;
    f.Albedo = lerp(wall * spandrelDark, glassAlbedo, glass);
    f.Roughness = lerp(0.85, 0.06, glass);
    f.Emissive = warm * (glass * lit * CityLights.w);
    return f;
}

// Roof albedo stains: two octaves of value noise in plan metres (3 m and 11 m), ±12 %, averaged out by distance.
float RoofStain(float2 p, float footprint)
{
    float2 c = floor(p / 3.0);
    float n1 = Hash12(c) - 0.5;
    float2 d = floor(p / 11.0);
    float n2 = Hash12(d + 17.0) - 0.5;
    float fade1 = saturate(1.5 - footprint / 3.0);
    float fade2 = saturate(1.5 - footprint / 11.0);
    return 1.0 + 0.16 * n1 * fade1 + 0.12 * n2 * fade2;
}

// Distant shading (beyond CityParams.y): sun and Moon diffuse with the view cascades' shadow and the cloud shadow (no
// focus cascade, GTAO or lamps out there), sky + ground irradiance, a split-sum environment specular from the irradiance
// (as blurry as these lobes are far) or the prefiltered map for glass.
float3 ShadeDistant(float3 albedo, float roughness, float3 n, float3 v, float3 rel, float depth, float2 pixel)
{
    float nv = max(dot(n, v), 1e-3);
    float2 dfg = EnvDfg(nv, roughness);
    float3 fss = 0.04 * dfg.x + dfg.y;
    float3 kD = albedo * (1.0 - fss);
    float nl = dot(n, ShadowLightDirection);
    float visibility = nl > 0.0 ? ViewShadow(rel, n, nl, depth, InterleavedGradientNoise(pixel) * 6.2831853) : 0.0;
    float3 direct = SunColor * (saturate(dot(n, SunDirection)) * visibility * CloudShadow(rel)) + MoonColor * (saturate(dot(n, MoonDirection)) * visibility);
    float3 irradiance = max(SkyIrradiance(n) + GroundIrradiance(n), 0.0);
    float3 r = reflect(-v, n);
    float3 env = roughness < 0.5 ? IblSpecular(r, roughness) : max(SkyIrradiance(r) + GroundIrradiance(r), 0.0) / PI;
    return kD / PI * (direct + irradiance) + fss * env * saturate(1.0 + dot(r, n));
}

CityPSOut PS_City(CityVSOut i)
{
    float3 rel = i.RelDepth.xyz;
    float depth = i.RelDepth.w;
    // Screen-space derivatives first (uniform control flow): facade footprint in metres per pixel.
    float2 footprint = float2(length(float2(ddx(i.Facade.x), ddy(i.Facade.x))), length(float2(ddx(i.Facade.y), ddy(i.Facade.y))));
    float2 pixel = ScreenUv(rel) * LightScreenSize;
    float3 ng = normalize(i.Normal.xyz);
    float alphaRough = SpecularAntiAliasedAlpha(ng, 0.85 * 0.85);
    float alphaGlass = SpecularAntiAliasedAlpha(ng, 0.06 * 0.06);
    [branch]
    if (CityHiddenByPrepass(rel, depth))
    {
        clip(-1.0);
        return (CityPSOut)0;
    }
    LodClip(depth, pixel);

    float dist = length(rel);
    float3 v = rel / -dist;
    float surface = i.Normal.w;
    float3 albedo = SrgbToLinearCity(i.Albedo.rgb);
    float roughness = 0.88;
    float3 emissive = 0;
    float glassShare = 0;
    if (surface < 0.5)
    {
        float styleByte = floor(i.Albedo.a * 255.0 + 0.5);
        float shops = styleByte >= 8.0 ? 1.0 : 0.0;
        float style = styleByte - 8.0 * shops;
        // Seed, storey (dm) and occupancy are bytes, constant per building, but interpolated a few ulps off on
        // scattered pixels (ps_3_0 has no nointerpolation): rounded, so the window hash cannot differ between them.
        float3 building = floor(i.Building.xyz + 0.5);
        FacadeSample f = EvaluateFacade(i.Facade, footprint, albedo, style, shops, building.x, building.y * 0.1, building.z);
        albedo = f.Albedo;
        roughness = f.Roughness;
        emissive = f.Emissive;
        glassShare = saturate((0.85 - roughness) / 0.79);
    }
    else
    {
        float stainFootprint = max(footprint.x, footprint.y);
        albedo *= surface < 1.5 ? RoofStain(i.Facade, stainFootprint) : RoofStain(i.Facade * 0.5, stainFootprint);
        roughness = surface < 1.5 ? 0.88 : 0.92;
    }
    float alpha = lerp(alphaRough, alphaGlass, glassShare);

    float3 radiance;
    [branch]
    if (dist < CityParams.y)
    {
        SurfaceLighting lighting = MakeSurfaceLighting(rel, ng, depth);
        float3 toLights = rel - LocalLightReach.xyz;
        lighting.LocalLights = dot(toLights, toLights) < LocalLightReach.w * LocalLightReach.w ? LocalLightCount : 0.0;
        float3 diffuse, specular, envFresnel;
        ShadeSurfaceWithAlpha(albedo, 0.0, roughness, alpha, ng, v, lighting, diffuse, specular, envFresnel);
        radiance = diffuse + specular;
    }
    else
        radiance = ShadeDistant(albedo, roughness, ng, v, rel, depth, pixel);
    // Night: the lit streets below light the facades. A wall over a uniform ground of luminance L receives E = πL/2
    // (half its hemisphere is ground) and returns ρL/2; in a built-up block most of that hemisphere is other dark walls
    // and roofs, so only ~30 % of it is lit street, while within ~10 m of the street the lamps themselves add up to three
    // times the open-ground value (EN 13201 façade spill). Roofs see the sky, not the ground.
    float street = surface < 0.5 ? 0.5 * saturate(-ng.y + 1.0) * (0.3 + 3.0 * exp(-max(i.Facade.y, 0.0) / 8.0)) : 0.0;
    radiance += (emissive + albedo * StreetLamp * (CityParams.z * street)) * PreExposure;

    CityPSOut o;
    o.Color = float4(ApplyAtmosphere(DebugAerialPerspectiveInput(radiance), rel), 1.0);
    o.LinearDepth = float4(depth, 0, 0, 1);
    o.Depth = LogDepth(depth);
    return o;
}

// ---- Depth/normal pre-pass (GTAO) and shadow casters ---------------------------------------------------
PrepassOutput PS_CityPrepass(CityVSOut i)
{
    LodClip(i.RelDepth.w, ScreenUv(i.RelDepth.xyz) * LightScreenSize * 0.5);
    return MakePrepassOutput(i.RelDepth.w, i.Normal.xyz);
}

float4x4 ShadowViewProj;   // camera-relative render space -> light clip

struct CasterVSOut
{
    float4 Position : POSITION0;
    float  Depth    : TEXCOORD0;
};

CasterVSOut VS_CityCaster(CityVSIn i)
{
    CasterVSOut o;
    o.Position = mul(float4(TileToRender(float4(i.Position.xyz * CityUnit, 1.0)), 1.0), ShadowViewProj);
    o.Depth = o.Position.z;
    return o;
}

float4 PS_CityCaster(CasterVSOut i) : COLOR0
{
    return ShadowCasterColor(i.Depth);
}

technique City
{
    pass P0
    {
        VertexShader = compile VS_SHADERMODEL VS_City();
        PixelShader = compile PS_SHADERMODEL PS_City();
    }
}

technique CityPrepass
{
    pass P0
    {
        VertexShader = compile VS_SHADERMODEL VS_City();
        PixelShader = compile PS_SHADERMODEL PS_CityPrepass();
    }
}

technique CityShadowCaster
{
    pass P0
    {
        VertexShader = compile VS_SHADERMODEL VS_CityCaster();
        PixelShader = compile PS_SHADERMODEL PS_CityCaster();
    }
}
