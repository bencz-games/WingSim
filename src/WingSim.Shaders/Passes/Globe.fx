// The globe of the flight setup's location page (Engine/Globe): the Earth's surface draped with the base map and the
// streamed satellite imagery, the atmosphere seen from orbit down to the ground (single scattering, sunlit by the session's
// Sun), and the airport markers (one instanced draw). A map, not a scene: output is display-referred sRGB into the menu's
// backdrop target, lit softly enough that the night side stays legible.
//
// Coordinates: positions arrive camera-relative in ECEF metres (the camera is subtracted in double on the CPU, or as
// float high + low parts for the markers), so nothing large is ever rounded to float.
#include "../Core/Common.hlsli"
#include "../Core/Color.hlsli"
#include "../Core/Fullscreen.hlsli"

cbuffer GlobeConstants : register(b0)
{
    // Frame block.
    float4x4 ViewProj;          // camera-relative ECEF (m) → clip
    float4 CameraKm;            // camera position, ECEF km; w = Earth's semi-major axis, km
    float4 CameraHigh;          // camera ECEF (m), float part
    float4 CameraLow;           // camera ECEF (m), the remainder
    float4 SunDirection;        // unit vector to the Sun, ECEF; w = exposure gain
    float4 ViewRight;           // view x axis in ECEF; w = tan(fov/2) · aspect
    float4 ViewUp;              // view y axis in ECEF; w = tan(fov/2)
    float4 ViewBack;            // view z axis in ECEF (the camera looks along −z); w = optical axis shift, NDC
    float4 Viewport;            // width, height, 1/width, 1/height (pixels)
    float4 MarkerStyle;         // x = marker size scale (UI scale × range), y = time (s)
    float4 MarkerState;         // x = selected marker, y = hovered marker (−1: none)
    // Draw block (surface patches).
    float4 PatchOffset;         // patch origin − camera, m
    float4 ImageryTransform;    // patch uv → texture uv: scale u, scale v, offset u, offset v
};

Texture2D<float4> Imagery : register(t0);
SamplerState ImagerySampler : register(s0) = sampler_state { Texture = (Imagery); MinFilter = Linear; MagFilter = Linear; MipFilter = Linear; AddressU = Clamp; AddressV = Clamp; MaxAnisotropy = 4; };

// ---- Atmosphere (single scattering) ---------------------------------------------------------------------------------
// Rayleigh and Mie coefficients of the Earth's atmosphere at sea level (Hillaire 2020, "A Scalable and Production Ready
// Sky and Atmosphere Rendering Technique": β_R = (5.802, 13.558, 33.1)·10⁻⁶ m⁻¹, H_R = 8 km; β_M = 3.996·10⁻⁶ m⁻¹
// scattering, 4.40·10⁻⁶ extinction, H_M = 1.2 km, g = 0.8), here per km. The ellipsoid is a sphere of radius a after
// scaling z by a/b, so the ground the atmosphere sees is the drawn ellipsoid.
static const float3 RayleighBeta = float3(5.802e-3, 13.558e-3, 33.1e-3);
static const float MieScatter = 3.996e-3, MieExtinction = 4.40e-3;
static const float RayleighHeight = 8.0, MieHeight = 1.2, MieG = 0.8;
static const float AtmosphereTop = 80.0;    // km above the ground
static const float EllipsoidScale = 1.0033640898; // a / b of WGS-84
static const float SunIrradiance = 7.5;     // display units: a Lambertian albedo ρ under a zenith Sun gives radiance 2.4 ρ

float3 Scaled(float3 p) { return float3(p.xy, p.z * EllipsoidScale); }

// Entry and exit distances of a ray in a sphere of radius r about the origin (x > y when it misses).
float2 Sphere(float3 o, float3 d, float r)
{
    float b = dot(o, d);
    float c = dot(o, o) - r * r;
    float disc = b * b - c;
    if (disc < 0.0)
        return float2(1.0, -1.0);
    float s = sqrt(disc);
    return float2(-b - s, -b + s);
}

// Optical depth (Rayleigh, Mie) from p towards the Sun, 4 samples; infinite when the Earth is in the way.
float2 SunDepth(float3 p, float3 s, float rg)
{
    float2 ground = Sphere(p, s, rg);
    if (ground.x < ground.y && ground.x > 0.0)
        return float2(1e4, 1e4);
    float t1 = Sphere(p, s, rg + AtmosphereTop).y;
    float dt = t1 / 4.0;
    float2 depth = 0.0;
    [unroll] for (int i = 0; i < 4; i++)
    {
        float h = length(p + s * ((i + 0.5) * dt)) - rg;
        depth += exp(-h / float2(RayleighHeight, MieHeight)) * dt;
    }
    return depth;
}

float3 Extinction(float2 depth) { return exp(-(RayleighBeta * depth.x + MieExtinction * depth.y)); }

// In-scattered radiance along the ray o + d·t, t ∈ [t0, t1] (km, scaled space), and the transmittance over it.
float3 Scatter(float3 o, float3 d, float t0, float t1, float3 s, float rg, out float3 transmittance)
{
    const int Steps = 12;
    float dt = (t1 - t0) / Steps;
    float mu = dot(d, s);
    float phaseR = 3.0 / (16.0 * PI) * (1.0 + mu * mu);
    float g2 = MieG * MieG;
    float phaseM = 3.0 / (8.0 * PI) * (1.0 - g2) * (1.0 + mu * mu) / ((2.0 + g2) * pow(abs(1.0 + g2 - 2.0 * MieG * mu), 1.5));
    float2 viewDepth = 0.0;
    float3 light = 0.0;
    [loop] for (int i = 0; i < Steps; i++)
    {
        float3 p = o + d * (t0 + (i + 0.5) * dt);
        float h = length(p) - rg;
        float2 density = exp(-h / float2(RayleighHeight, MieHeight)) * dt;
        viewDepth += density * 0.5;
        float3 sunlit = Extinction(SunDepth(p, s, rg) + viewDepth);
        viewDepth += density * 0.5;
        light += sunlit * (RayleighBeta * density.x * phaseR + MieScatter * density.y * phaseM);
    }
    transmittance = Extinction(viewDepth);
    return light * SunIrradiance;
}

// Display mapping of the map: an exposure gain and a soft shoulder, then the sRGB encoding.
float3 Display(float3 radiance)
{
    float3 x = radiance * SunDirection.w;
    return LinearToSrgb(1.0 - exp(-x));
}

static const float3 SpaceColour = float3(0.0055, 0.0075, 0.012);

// ---- Sky and space (full screen, drawn first) ------------------------------------------------------------------------

float4 PS_Atmosphere(FullscreenOut i) : SV_Target0
{
    float2 ndc = float2(i.Uv.x * 2.0 - 1.0 - ViewBack.w, 1.0 - i.Uv.y * 2.0);
    float3 d = normalize(ViewRight.xyz * (ndc.x * ViewRight.w) + ViewUp.xyz * (ndc.y * ViewUp.w) - ViewBack.xyz);
    float3 o = Scaled(CameraKm.xyz);
    d = normalize(Scaled(d));
    float rg = CameraKm.w;
    // A faint vignette of deep space behind the globe.
    float3 background = SpaceColour * (1.0 - 0.35 * dot(ndc, ndc));
    float2 top = Sphere(o, d, rg + AtmosphereTop);
    if (top.x > top.y || top.y < 0.0)
        return float4(LinearToSrgb(background), 1.0);
    float t0 = max(top.x, 0.0), t1 = top.y;
    float2 ground = Sphere(o, d, rg);
    bool hitsGround = ground.x < ground.y && ground.x > 0.0;
    if (hitsGround)
    {
        // The surface is drawn over this pixel. Only near the limb, where the patches' chords may leave a sliver, is the
        // haze up to the ground worth computing; elsewhere a dark fill.
        float3 normal = normalize(o + d * ground.x);
        if (dot(normal, -d) > 0.2)
            return float4(LinearToSrgb(float3(0.02, 0.03, 0.05)), 1.0);
        t1 = ground.x;
    }
    float3 transmittance;
    float3 sky = Scatter(o, d, t0, t1, normalize(Scaled(SunDirection.xyz)), rg, transmittance);
    // Space behind the air is given in display units already (not scaled by the exposure).
    float3 behind = hitsGround ? float3(0.02, 0.03, 0.05) : background / max(SunDirection.w, 1e-3);
    return float4(Display(sky + behind * transmittance), 1.0);
}

// ---- Surface patches ------------------------------------------------------------------------------------------------

struct SurfaceIn
{
    float3 Position : POSITION0; // relative to the patch origin, m
    float2 Uv : TEXCOORD0;       // within the patch: (0, 0) north-west, (1, 1) south-east
    float3 Normal : NORMAL0;     // surface normal, ECEF (the relief's slopes; the ellipsoid's elsewhere)
};

struct SurfaceOut
{
    float4 Position : SV_Position;
    float2 Uv : TEXCOORD0;
    float3 Light : TEXCOORD1;         // irradiance factor on the ground (radiance = albedo · Light), through the view path
    float3 Haze : TEXCOORD2;          // in-scattered radiance along the view path
};

// Aerial perspective shown at this share of its physical value: the globe is a map, and the surface must stay legible
// through the haze of a view from orbit (the limb keeps the full value in PS_Atmosphere).
static const float MapHaze = 0.55;

// Lighting and aerial perspective per vertex: both vary over hundreds of kilometres, the vertices of a patch are at most
// ~20 pixels apart, and the 12 × 4 scattering samples per pixel cost 5 ms on a GTX 1050 Ti at 1600 × 900.
SurfaceOut VS_Surface(SurfaceIn i)
{
    SurfaceOut o;
    float3 relative = PatchOffset.xyz + i.Position;
    o.Position = mul(float4(relative, 1.0), ViewProj);
    o.Uv = i.Uv * ImageryTransform.xy + ImageryTransform.zw;

    float3 rel = relative * 0.001;                    // km
    float3 eye = Scaled(CameraKm.xyz);
    float3 p = Scaled(CameraKm.xyz + rel);
    float rg = CameraKm.w;
    float3 n = normalize(p);
    float3 s = normalize(Scaled(SunDirection.xyz));
    float mu = dot(n, s);
    // Sunlight through the atmosphere (reddened at the terminator) on the slope (the relief's shading), a sky term the
    // steep slopes see less of, and a floor that keeps the night side readable as a map.
    float slope = saturate(dot(normalize(i.Normal), SunDirection.xyz));
    float3 sun = Extinction(SunDepth(n * (rg + 0.05), s, rg)) * SunIrradiance / PI * slope * smoothstep(-0.02, 0.02, mu);
    float sky = 0.55 * smoothstep(-0.25, 0.35, mu) * (0.6 + 0.4 * dot(normalize(i.Normal), n));
    // The floor: moonlit-blue, about 40 % of the day side once displayed, so the night side stays a usable map.
    float3 light = sun + sky + float3(0.30, 0.33, 0.42);
    float3 d = p - eye;
    float distance = length(d);
    d /= max(distance, 1e-6);
    float2 top = Sphere(eye, d, rg + AtmosphereTop);
    float t0 = clamp(top.x, 0.0, distance);
    float3 transmittance = 1.0;
    float3 haze = 0.0;
    if (t0 < distance)
        haze = Scatter(eye, d, t0, distance, s, rg, transmittance);
    o.Light = light * lerp(1.0, transmittance, MapHaze);
    o.Haze = haze * MapHaze;
    return o;
}

float4 PS_Surface(SurfaceOut i) : SV_Target0
{
    // Imagery tiles store linear albedo encoded in sRGB (docs/WORLD_DATA.md §8).
    float3 albedo = SrgbToLinear(Imagery.Sample(ImagerySampler, i.Uv).rgb);
    return float4(Display(albedo * i.Light + i.Haze), 1.0);
}

// ---- Airport markers (instanced) --------------------------------------------------------------------------------------

struct MarkerIn
{
    float2 Corner : POSITION0;   // per vertex: (±1, ±1)
    float3 High : TEXCOORD1;     // per instance: ECEF (m), float part
    float3 Low : TEXCOORD2;      // per instance: the remainder
    float4 Info : TEXCOORD3;     // per instance: x = class, y = marker index, z = opacity (the CPU layout's distance fade)
};

struct MarkerOut
{
    float4 Position : SV_Position;
    float2 Corner : TEXCOORD0;
    nointerpolation float4 Style : TEXCOORD1; // x = class, y = alpha, z = radius (px), w = state (1 hovered, 2 selected)
};

float MarkerRadius(uint c)
{
    // Pixel radii of the classes: large, medium, small, unpaved, seaplane, heliport.
    static const float Radii[6] = { 7.0, 5.0, 3.6, 3.2, 3.4, 3.6 };
    return Radii[min(c, 5u)];
}

// The instances are the markers the CPU layout shows this frame (Engine/Globe/GlobeMarkerLayout: class ranges, horizon,
// screen), so what is drawn, labelled and picked agree by construction.
MarkerOut VS_Marker(MarkerIn i)
{
    MarkerOut o;
    // Camera-relative position in two float parts (Cozzi and Ring, "3D Engine Design for Virtual Globes", §5.4).
    float3 relative = (i.High - CameraHigh.xyz) + (i.Low - CameraLow.xyz);
    uint c = (uint)(i.Info.x + 0.5);
    float index = floor(i.Info.y + 0.5); // an id: compared exactly below
    uint state = index == MarkerState.y ? 1u : 0u;
    state = index == MarkerState.x ? 2u : state;
    float alpha = state != 0u ? 1.0 : i.Info.z;
    float radius = MarkerRadius(c) * MarkerStyle.x * (state == 2u ? 1.6 : state == 1u ? 1.3 : 1.0) + 1.5;
    float4 clip = mul(float4(relative, 1.0), ViewProj);
    clip.xy += i.Corner * radius * 2.0 * Viewport.zw * clip.w;
    clip.z = 0.0; // over the surface: the layout already left out what the Earth hides
    o.Position = alpha > 0.0 ? clip : float4(2.0, 2.0, 2.0, 1.0);
    o.Corner = i.Corner * radius;
    o.Style = float4(c, alpha, radius - 1.5, state);
    return o;
}

float4 PS_Marker(MarkerOut i) : SV_Target0
{
    uint c = (uint)(i.Style.x + 0.5);
    float r = i.Style.z;
    float2 p = i.Corner;
    float d;
    // Shapes: discs for paved airports, rings for strips and seaplane bases, a diamond for heliports.
    if (c == 5u)
        d = (abs(p.x) + abs(p.y)) * 0.7071 - r * 0.85;
    else
        d = length(p) - r;
    float ring = c == 3u || c == 4u ? abs(d + 1.0) - 1.0 : d;
    static const float3 Colours[6] =
    {
        float3(0.42, 0.78, 1.00), // large
        float3(0.30, 0.62, 0.98), // medium
        float3(0.48, 0.86, 0.80), // small paved
        float3(0.60, 0.84, 0.36), // unpaved
        float3(0.36, 0.78, 0.98), // seaplane
        float3(0.98, 0.56, 0.78), // heliport
    };
    float3 colour = Colours[min(c, 5u)];
    float fill = saturate(0.5 - ring);
    // A dark outline for contrast on bright ground; the selected and hovered markers get a white ring.
    float outline = saturate(0.5 - (d - 1.4)) * (1.0 - fill);
    uint state = (uint)(i.Style.w + 0.5);
    float halo = 0.0;
    if (state != 0u)
    {
        float pulse = state == 2u ? 0.5 + 0.5 * sin(MarkerStyle.y * 4.0) : 1.0;
        halo = saturate(0.5 - abs(length(p) - (r + 3.5)) + 0.6) * (0.55 + 0.45 * pulse);
    }
    float3 rgb = colour * fill + float3(0.02, 0.03, 0.05) * outline * 0.8 + halo;
    float a = saturate(fill + outline * 0.6 + halo) * i.Style.y;
    return float4(rgb * i.Style.y, a);
}

technique Atmosphere { pass P0 { VertexShader = compile vs_6_0 VS_Fullscreen(); PixelShader = compile ps_6_0 PS_Atmosphere(); } }
technique Surface { pass P0 { VertexShader = compile vs_6_0 VS_Surface(); PixelShader = compile ps_6_0 PS_Surface(); } }
technique Markers { pass P0 { VertexShader = compile vs_6_0 VS_Marker(); PixelShader = compile ps_6_0 PS_Marker(); } }
