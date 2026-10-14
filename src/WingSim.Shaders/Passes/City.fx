// City buildings and bridges (Engine/Graphics/City/CityRenderer.cs, docs/WORLD_DATA.md §9): streamed per-tile meshes
// from OpenStreetMap, shaded through Lighting/Shading (sun shadows, IBL, GTAO, local lights) with procedural facades:
// window grids by style (punched, apartment, ribbon, curtain wall, industrial, house, tall, blank), box-filtered over
// the pixel footprint so they average to the right mean albedo at any distance instead of shimmering, glass as a smooth
// dark dielectric that reflects the sky, and lit windows at night by occupancy class. Roofs are rough dielectrics (seen
// edge-on from the ground they must not mirror the bright horizon).
//
// Vertices are 16-bit, in their tile's frame (east, up, south about the tile centre); TileToCamera, composed on the CPU
// in double, takes them to camera-relative render space (as the terrain does).
#include "../Core/Common.hlsli"
#include "../Core/Frame.hlsli"
#include "../Core/Hash.hlsli"
#include "../Atmosphere/SkyDecl.hlsli"
#include "../Atmosphere/CloudShadowDecl.hlsli"
#include "../Lighting/LightingDecl.hlsli"

cbuffer CityVertexConstants : register(b0)
{
    float4x4 ViewProj;               // camera-relative render space → clip
    float4x4 TileToCamera;           // tile frame → camera-relative render space
    float4x4 ShadowViewProj;         // camera-relative render space → light clip (shadow casters)
};

cbuffer CityPixelConstants : register(b0)
{
    FRAME_CONSTANTS
    SKY_CONSTANTS
    CLOUD_SHADOW_CONSTANTS
    LIGHTING_CONSTANTS
    float4 LodBand;                  // fade-in band (view depth, m) xy, fade-out band zw: dithered cross-fade between levels
    // Night windows: lit shares of residential (x), office and shop (y), industrial and civic (z) windows; w window
    // luminance (cd/m²) × how far the lights are on (sunset). The shader applies PreExposure.
    float4 CityLights;
    float CityDitherFrame;           // frame index of the LOD dither (0..63); negative without TAA: per-building switch
    float CityDistantDistance;       // beyond it (m) the cheap distant shading takes over
    float CityGroundLuminance;       // mean luminance of the lit ground around the camera at night (cd/m²)
    float4 LocalLightReach;          // camera-relative sphere outside which no local light is perceptible
};

// Textures: lighting 0–4, cloud shadow 5, sky tables 6–7.
LIGHTING_RESOURCES(0, 1, 2, 3, 4)
CLOUD_SHADOW_RESOURCES(5)
SKY_RESOURCES(6, 7)

#include "../Atmosphere/CloudShadow.hlsli"
#include "../Atmosphere/AerialPerspective.hlsli"
#include "../Lighting/Shading.hlsli"

// Packed 16-bit positions and facade coordinates in 1/8 m (CityVertex.UnitsPerMetre), positions relative to the tile
// centre lifted by the mesh's base height (in TileToCamera's translation).
static const float CityUnit = 0.125;

// Short4 and Short2 elements reach a Vulkan shader as signed integers (VK_FORMAT_R16…_SINT), so they are declared int.
struct CityVSIn
{
    int4 Position : POSITION0;     // Short4, 1/8 m
    float4 Normal : NORMAL0;       // xyz · 0.5 + 0.5, w surface (0 wall, 1 roof, 2 deck) / 255
    int2 Facade : TEXCOORD0;       // Short2, 1/8 m: u along the wall, v above the ground; plan metres on roofs
    float4 Albedo : COLOR0;        // sRGB, a facade style (+8 shop fronts) / 255
    float4 Building : COLOR1;      // x seed, y storey height (dm), z occupancy class, all / 255
};

struct CityVSOut
{
    float4 Position : SV_Position;
    float4 RelDepth : TEXCOORD0;                   // camera-relative position, view depth
    float3 Normal : TEXCOORD1;                     // render space
    float2 Facade : TEXCOORD2;
    float3 Albedo : TEXCOORD3;                     // sRGB
    // Per building: surface, style byte, seed, storey (dm), occupancy. Constant per triangle (no interpolation), so the
    // window hash cannot differ between the pixels of one wall.
    nointerpolation float4 Building : TEXCOORD4;   // seed, storey (dm), occupancy, style byte
    nointerpolation float Surface : TEXCOORD5;
};

CityVSOut VS_City(CityVSIn i)
{
    CityVSOut o;
    float3 rel = mul(float4((float3)i.Position.xyz * CityUnit, 1.0), TileToCamera).xyz;
    o.Position = mul(float4(rel, 1.0), ViewProj);
    o.RelDepth = float4(rel, o.Position.w);
    o.Normal = mul(i.Normal.xyz * 2.0 - 1.0, (float3x3)TileToCamera);
    o.Facade = (float2)i.Facade * CityUnit;
    o.Albedo = i.Albedo.rgb;
    o.Building = round(float4(i.Building.xyz, i.Albedo.a) * 255.0);
    o.Surface = round(i.Normal.w * 255.0);
    return o;
}

// Same test as the terrain: hidden behind something the half-resolution pre-pass saw nearer.
bool CityHiddenByPrepass(float3 rel, float depth)
{
    float2 t = ScreenUv(rel) * AoParams.xy - 0.5;
    float2 base = (floor(t) + 0.5) * AoParams.zw;
    float d00 = AoMap.SampleLevel(AoSampler, base, 0).y;
    float d10 = AoMap.SampleLevel(AoSampler, base + float2(AoParams.z, 0.0), 0).y;
    float d01 = AoMap.SampleLevel(AoSampler, base + float2(0.0, AoParams.w), 0).y;
    float d11 = AoMap.SampleLevel(AoSampler, base + AoParams.zw, 0).y;
    return AoEnabled > 0.1 && depth > max(max(d00, d10), max(d01, d11)) * 1.03 + 3.0;
}

// Cross-fade between levels. With TAA: a per-pixel dither that changes every frame (the resolve averages it), keeping
// the fragment with the probability of its level at this depth. Without TAA that dither cannot average and the whole
// transition band blinked from frame to frame (owner's video, 2026-10-14, SMAA: 5 500 ppm of the city band). Then each
// building switches level whole, at its own depth inside the band (its seed): the level fading in shows it where the
// level fading out stops (complementary thresholds), so a building changes once as the distance crosses the band.
void LodClip(float depth, float2 pixel, float seed)
{
    float fadeIn = saturate((depth - LodBand.x) / max(LodBand.y - LodBand.x, 1e-3));
    float fadeOut = 1.0 - saturate((depth - LodBand.z) / max(LodBand.w - LodBand.z, 1e-3));
    [branch] if (CityDitherFrame < 0.0)
    {
        float n = (seed + 0.5) / 256.0;
        clip(min(fadeIn - (1.0 - n), fadeOut - n) - 1e-4);
        return;
    }
    float noise = InterleavedGradientNoise(pixel + CityDitherFrame * float2(5.588238, 5.588238));
    clip(min(fadeIn, fadeOut) - noise - 1e-4);
}

// sRGB → linear (polynomial fit, < 0.2 % error: vertex colours, not textures).
float3 SrgbToLinearFit(float3 c)
{
    return c * (c * (c * 0.305306011 + 0.682171111) + 0.012522878);
}

// Street lighting: the mean of the terrain's ground lamp mix (high-pressure sodium and 4000 K LED, about a third LED),
// unit luminance, xy (0.47, 0.40) on the Planckian locus; the colour of the skyglow and the city light under the clouds.
static const float3 StreetLamp = float3(2.071, 0.761, 0.191);

// Integral of a pulse train (1 on [a, b) of every period P, 0 elsewhere) from 0 to x.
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
    float Roughness;
    float3 Emissive;    // cd/m² (the caller applies PreExposure)
};

// Facade styles and their window grids: bay width and window width (m), sill and top as fractions of the storey.
static const uint StyleCurtainWall = 3;
static const uint StyleBlank = 7;
static const float4 StyleGrid[7] =
{
    float4(3.0, 1.25, 0.30, 0.76),   // 0 punched
    float4(3.4, 1.90, 0.25, 0.80),   // 1 apartment
    float4(1.5, 1.38, 0.30, 0.82),   // 2 ribbon
    float4(1.5, 1.42, 0.10, 0.88),   // 3 curtain wall
    float4(4.0, 2.40, 0.80, 0.92),   // 4 industrial (storeys ≥ 6 m)
    float4(4.0, 1.10, 0.33, 0.73),   // 5 house
    float4(5.0, 1.10, 0.25, 0.85),   // 6 tall (storeys ≥ 5 m)
};

// Occupancy classes: 0 residential, 1 offices and shops, 2 industrial and civic.
FacadeSample EvaluateFacade(float2 uv, float2 footprint, float3 wall, uint style, bool shops, float seed, float storey, uint occupancy)
{
    float4 grid = style < StyleBlank ? StyleGrid[style] : float4(3.0, 1.2, 0.32, 0.75);
    float bay = grid.x, win = grid.y, sill = grid.z, top = grid.w;
    if (style == 4)
        storey = max(storey, 6.0);
    else if (style == 6)
        storey = max(storey, 5.0);

    // Ground floor with shop fronts: one tall glazed band (doors and display windows).
    bool ground = shops && uv.y < storey;
    float a = 0.5 * (bay - win);
    float px = FilteredPulse(uv.x, footprint.x, a, a + win, bay);
    float py = FilteredPulse(uv.y, footprint.y, sill * storey, top * storey, storey);
    if (ground)
    {
        px = FilteredPulse(uv.x, footprint.x, 0.25, bay * 2.0 - 0.25, bay * 2.0);
        py = FilteredPulse(uv.y, footprint.y, 0.3, storey - 0.6, storey);
    }
    float glass = style >= StyleBlank ? 0.0 : px * py;

    // Per window: interior brightness, blinds, lit or not. Far away (footprint ≫ window) the mean takes over.
    float2 cellId = floor(float2(uv.x / bay, uv.y / storey));
    float h = Hash12(cellId + seed * 7.31);
    float h2 = Hash12(cellId.yx * 1.37 + seed * 3.17 + 11.0);
    float resolved = 1.0 - saturate(max(footprint.x / bay, footprint.y / storey) * 1.5 - 0.5);
    float litShare = occupancy == 0 ? CityLights.x : occupancy == 1 ? CityLights.y : occupancy == 2 ? CityLights.z : 0.0;
    litShare = ground ? CityLights.y * 1.3 : litShare;
    float lit = lerp(litShare, h < litShare ? 1.0 : 0.0, resolved);
    // Interior light colours at unit luminance (linear Rec.709 of the blackbody, CIE 1931 2°: 2700 K (1.914, 0.810,
    // 0.191), 3000 K (1.755, 0.849, 0.271), 3500 K (1.553, 0.896, 0.405), 4000 K (1.406, 0.926, 0.533), 5000 K (1.209,
    // 0.962, 0.762)). Homes: 75 % warm white (2700–3000 K), 13 % neutral (4000 K), 12 % cool-white LED, seen through
    // curtains and blinds at half the luminance of an office window. Offices, shops and the rest: 3500–4000 K, 20 % at
    // 5000 K.
    bool home = occupancy == 0 && !ground;
    float3 warm = home ? lerp(float3(1.914, 0.810, 0.191), float3(1.755, 0.849, 0.271), saturate(h2 / 0.75))
                       : lerp(float3(1.553, 0.896, 0.405), float3(1.406, 0.926, 0.533), saturate(h2 / 0.8));
    warm = home && h2 > 0.75 ? float3(1.406, 0.926, 0.533) : warm;
    warm = home && h2 > 0.88 ? float3(0.981, 1.002, 1.033) : warm;
    warm = !home && h2 > 0.8 ? float3(1.209, 0.962, 0.762) : warm;
    warm *= home ? 0.5 : 1.0;
    float blinds = lerp(0.03, 0.12, lerp(0.35, h2, resolved));   // dark interior … pale blinds

    bool curtainWall = style == StyleCurtainWall;
    float3 glassAlbedo = curtainWall ? wall * 0.18 + 0.01 : blinds * float3(0.9, 0.95, 1.0);
    float spandrelDark = curtainWall ? 0.7 : 1.0;                // curtain walls: tinted panels

    FacadeSample f;
    f.Albedo = lerp(wall * spandrelDark, glassAlbedo, glass);
    f.Roughness = lerp(0.85, 0.06, glass);
    f.Emissive = warm * (glass * lit * CityLights.w);
    return f;
}

// Roof albedo stains: two octaves of value noise in plan metres (3 m and 11 m), ±12 %, averaged out by distance.
float RoofStain(float2 p, float footprint)
{
    float n1 = Hash12(floor(p / 3.0)) - 0.5;
    float n2 = Hash12(floor(p / 11.0) + 17.0) - 0.5;
    float fade1 = saturate(1.5 - footprint / 3.0);
    float fade2 = saturate(1.5 - footprint / 11.0);
    return 1.0 + 0.16 * n1 * fade1 + 0.12 * n2 * fade2;
}

// Distant shading (beyond CityDistantDistance): sun and Moon diffuse with the view cascades' shadow and the cloud shadow
// (no focus cascade, GTAO or lamps out there), sky + ground irradiance, a split-sum environment specular from the
// irradiance (as blurry as these lobes are far) or the prefiltered map for glass.
float3 ShadeDistant(float3 albedo, float roughness, float3 n, float3 v, float3 rel, float depth, float2 pixel)
{
    float nv = max(dot(n, v), 1e-3);
    float2 dfg = EnvDfg(nv, roughness);
    float3 fss = 0.04 * dfg.x + dfg.y;
    float3 kD = albedo * (1.0 - fss);
    float nl = dot(n, ShadowLightDirection);
    float visibility = nl > 0.0 ? ViewShadow(rel, n, nl, depth, InterleavedGradientNoise(pixel) * (2.0 * PI)) : 0.0;
    float3 direct = SunColor * (saturate(dot(n, SunDirection)) * visibility * CloudShadow(rel))
                  + MoonColor * (saturate(dot(n, MoonDirection)) * visibility);
    float3 irradiance = max(SkyIrradiance(n) + GroundIrradiance(n), 0.0);
    float3 r = reflect(-v, n);
    float3 env = roughness < 0.5 ? IblSpecular(r, roughness) : max(SkyIrradiance(r) + GroundIrradiance(r), 0.0) / PI;
    return kD / PI * (direct + irradiance) + fss * env * saturate(1.0 + dot(r, n));
}

struct CityOutput
{
    float4 Color : SV_Target0;
    float4 LinearDepth : SV_Target1;
    float Depth : SV_Depth;
};

CityOutput PS_City(CityVSOut i)
{
    float3 rel = i.RelDepth.xyz;
    float depth = i.RelDepth.w;
    // Screen-space derivatives first (uniform control flow): facade footprint in metres per pixel.
    float2 footprint = float2(length(float2(ddx(i.Facade.x), ddy(i.Facade.x))), length(float2(ddx(i.Facade.y), ddy(i.Facade.y))));
    float2 pixel = ScreenUv(rel) * LightScreenSize;
    float3 ng = normalize(i.Normal);
    float alphaRough = SpecularAntiAliasedAlpha(ng, 0.85 * 0.85);
    float alphaGlass = SpecularAntiAliasedAlpha(ng, 0.06 * 0.06);
    [branch] if (CityHiddenByPrepass(rel, depth))
        discard;
    LodClip(depth, pixel, i.Building.x);

    float dist = length(rel);
    float3 v = rel / -dist;
    float3 albedo = SrgbToLinearFit(i.Albedo);
    float roughness;
    float3 emissive = 0.0;
    float glassShare = 0.0;
    uint surface = (uint)i.Surface;
    if (surface == 0)
    {
        uint styleByte = (uint)i.Building.w;
        bool shops = styleByte >= 8;
        FacadeSample f = EvaluateFacade(i.Facade, footprint, albedo, shops ? styleByte - 8 : styleByte, shops,
                                        i.Building.x, i.Building.y * 0.1, (uint)i.Building.z);
        albedo = f.Albedo;
        roughness = f.Roughness;
        emissive = f.Emissive;
        glassShare = saturate((0.85 - roughness) / 0.79);
    }
    else
    {
        float stainFootprint = max(footprint.x, footprint.y);
        albedo *= RoofStain(surface == 1 ? i.Facade : i.Facade * 0.5, stainFootprint);
        roughness = surface == 1 ? 0.88 : 0.92;
    }
    float alpha = lerp(alphaRough, alphaGlass, glassShare);

    float3 radiance;
    [branch] if (dist < CityDistantDistance)
    {
        SurfaceLighting lighting = MakeSurfaceLighting(rel, ng, depth);
        float3 toLights = rel - LocalLightReach.xyz;
        lighting.LocalLights = dot(toLights, toLights) < LocalLightReach.w * LocalLightReach.w ? LocalLightCount : 0.0;
        ShadingResult r = ShadeSurfaceWithAlpha(albedo, 0.0, roughness, alpha, ng, v, lighting);
        radiance = r.Diffuse + r.Specular;
    }
    else
        radiance = ShadeDistant(albedo, roughness, ng, v, rel, depth, pixel);
    // Night: the lit streets below light the facades. A wall over a uniform ground of luminance L receives E = πL/2 and
    // returns ρL/2; in a built-up block most of that hemisphere is other dark walls and roofs, so only ~30 % of it is lit
    // street, while within ~10 m of the street the lamps themselves add up to three times the open-ground value (EN 13201
    // façade spill). Roofs see the sky, not the ground.
    float street = surface == 0 ? 0.5 * saturate(-ng.y + 1.0) * (0.3 + 3.0 * exp(-max(i.Facade.y, 0.0) / 8.0)) : 0.0;
    radiance += (emissive + albedo * StreetLamp * (CityGroundLuminance * street)) * PreExposure;

    CityOutput o;
    o.Color = float4(ApplyAtmosphere(DebugAerialPerspectiveInput(radiance), rel), 1.0);
    o.LinearDepth = float4(depth, 0.0, 0.0, 1.0);
    o.Depth = LogDepth(depth);
    return o;
}

// ---- Depth/normal pre-pass (GTAO) and shadow casters --------------------------------------------------------------
PrepassOutput PS_CityPrepass(CityVSOut i)
{
    LodClip(i.RelDepth.w, ScreenUv(i.RelDepth.xyz) * LightScreenSize * 0.5, i.Building.x);
    return MakePrepassOutput(i.RelDepth.w, i.Normal);
}

struct CasterVSIn
{
    int4 Position : POSITION0;     // the only input a caster reads (Short4)
};

struct CasterVSOut
{
    float4 Position : SV_Position;
    float Depth : TEXCOORD0;
};

CasterVSOut VS_CityCaster(CasterVSIn i)
{
    CasterVSOut o;
    o.Position = mul(mul(float4((float3)i.Position.xyz * CityUnit, 1.0), TileToCamera), ShadowViewProj);
    o.Depth = o.Position.z;
    return o;
}

float4 PS_CityCaster(CasterVSOut i) : SV_Target0
{
    return ShadowCasterColor(i.Depth);
}

technique City { pass P0 { VertexShader = compile vs_6_0 VS_City(); PixelShader = compile ps_6_0 PS_City(); } }
technique CityPrepass { pass P0 { VertexShader = compile vs_6_0 VS_City(); PixelShader = compile ps_6_0 PS_CityPrepass(); } }
technique CityShadowCaster { pass P0 { VertexShader = compile vs_6_0 VS_CityCaster(); PixelShader = compile ps_6_0 PS_CityCaster(); } }
