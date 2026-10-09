// Volumetric clouds: ray march at quarter resolution, temporal reprojection, Beer shadow map, composite.
//
// References
//  - A. Schneider, N. Vos, "The Real-time Volumetric Cloudscapes of Horizon Zero Dawn", SIGGRAPH 2015
//    Advances in Real-Time Rendering (Perlin-Worley shape + Worley detail noise, weather map, height
//    gradients per type, Beer-Powder, cone light samples, temporal reprojection).
//  - A. Schneider, "Nubis: Authoring Real-Time Volumetric Cloudscapes with the Decima Engine", SIGGRAPH
//    2017 Advances (coverage remap, anvil bias, ambient, powder only away from the sun).
//  - A. Schneider, "Nubis, Evolved", SIGGRAPH 2022 Advances (flying through clouds, adaptive steps).
//  - S. Hillaire, "Physically Based Sky, Atmosphere and Cloud Rendering in Frostbite", SIGGRAPH 2016
//    (energy-conserving integration, multiple-scattering octaves, cloud shadow map).
//  - J. Jendersie, E. d'Eon, "An Approximate Mie Scattering Function for Fog and Cloud Rendering",
//    SIGGRAPH 2023 Talks (HG + Draine phase function fitted to the droplet diameter).
//
// Conventions: render space is Y-up (x east, z south), camera-relative (camera at the origin). Rays
// interpolated from the frustum corners have a forward component of 1, so |ray| converts view depth into
// distance along the ray. Earth curvature is included (spherical shells around the planet centre).

#if OPENGL
    #define VS_SHADERMODEL vs_3_0
    #define PS_SHADERMODEL ps_3_0
#else
    #define VS_SHADERMODEL vs_4_0
    #define PS_SHADERMODEL ps_4_0
#endif

static const float PI = 3.14159265;
static const float EarthRadius = 6360000.0;
static const float LargeScale = 0.1731;          // CloudWeatherMap.LargeScale
static const float LargeScaleAmplitude = 0.35;   // CloudWeatherMap.LargeScaleAmplitude

// ---- Frame -------------------------------------------------------------------------------------------
float3 CornerTopLeft;
float3 CornerTopRight;
float3 CornerBottomLeft;
float3 CornerBottomRight;
float2 RayUvOffset;      // sub-pixel offset of the rays (quarter-res pixel this march texel represents)
float3 SunDirection;
float CameraAltitude;    // m MSL
float GroundAltitude;    // m MSL (analytic ground sphere: clouds end there)
float MaxDistance;       // m
float4 MarchParams;      // x: blue-noise temporal offset, y: steps per layer, z: min step (m), w: detail distance (m)
float2 BlueNoiseScale;   // march target size / 64
float UseSceneDepth;     // 1 when SceneDepthTexture holds linear view depth (m)

// ---- Lighting ----------------------------------------------------------------------------------------
float3 SkyAmbient;       // mean sky radiance from above
float3 GroundAmbient;    // radiance from below
float4 PhaseParams;      // HG+Draine: x g_HG, y g_D, z alpha, w w_D
float4 LightParams;      // x: ambient scale, y: powder strength, z: multiple-scattering scale, w: output scale
float4 OctaveParams;     // multiple-scattering octaves (Wrenninge 2017): x: a (weight), y: b (extinction), z: c (anisotropy)
float4 HazeParams;       // x: sea-level haze extinction (1/m), y: haze scale height (m), z/w: sky LUT size
float4 SunLutParams;     // x: 1/max altitude (m), z/w: texel scale/offset of the table

// ---- Layer drawn by the current march pass (one draw per layer, see CloudRenderer) -------------------
float4 MarchGeom;          // base, top, 1/thickness, sigma max
float4 MarchProfile;       // smoothstep profile a, b, c, d
float4 MarchShape;         // erosion, cellularity, anvil, layer coverage (oktas/8)
float4 MarchWeather;       // 1/tile size (m), field median, field gain, 1/shape scale (m)
float4 MarchWeatherUv;     // xy: small-scale uv at the camera, zw: large-scale uv at the camera
float4 MarchShapeOffset;   // xyz: rotated shape noise coordinate at the camera (tile units)
float4 MarchDetail;        // xyz: rotated detail noise coordinate at the camera, w: 1/detail scale (m)
float4 MarchWarp;          // xy: wind shear of the top (render x/z, m), zw: curl uv at the camera
float MarchDirection;      // +1: this draw handles upward rays, -1: downward rays (front-to-back order)

// ---- All layers (shadow map pass) --------------------------------------------------------------------
float LayerCount;
float4 LayerGeom[4];
float4 LayerProfile[4];
float4 LayerShape[4];
float4 LayerWeather[4];
float4 LayerWeatherUv[4];
float4 LayerShapeOffset[4];
float4 LayerDetail[4];
float4 LayerWarp[4];

// ---- Shape modelling ---------------------------------------------------------------------------------
float4 WarpParams;         // x: curl warp amplitude (fraction of shape tile), y: shape tile / curl tile, w: curl change over the layer height
float4 CoverageLutParams;  // xy: texel scale/offset of the coverage threshold table
// ---- Cirrus sheet ------------------------------------------------------------------------------------
float4 CirrusGeom;         // x: altitude (m MSL), y: vertical optical depth at full cover, z: 1/scale (m), w: coverage
float4 CirrusUv;           // xy: uv at the camera, zw: streak direction (cos, sin)

// ---- Temporal / composite ----------------------------------------------------------------------------
// Previous frame view * projection (rotation only) as the three clip columns needed (x, y, w). A
// float4x4 parameter whose z column is optimised away makes MonoGame overwrite the next constants.
float4 PrevClipX;
float4 PrevClipY;
float4 PrevClipW;
float3 CameraDelta;        // current camera - previous camera, m
float4 TemporalParams;     // xy: this frame's sub-pixel (0/1), z: history valid, w: blend of new samples
float4 MarchSize;          // xy: march target size, zw: 1/size
float4 TargetSize;         // xy: quarter-res target size, zw: 1/size
float Exposure;            // legacy LDR composite only
float LogDepthFactor;      // 1 / log2(far + 1) (depth-write composite)
float DirectFraction;      // ground overlay: share of direct sun in the ground lighting

// ---- Shadow map pass ---------------------------------------------------------------------------------
float3 ShadowCenter;
float3 ShadowRight;
float3 ShadowUp;
float3 ShadowSun;          // sun direction of the map being built
float4 ShadowParams;       // x: extent (m), y: start distance along the sun (m), z: steps
float4 ShadowUvRect;       // band being rendered: xy offset, zw scale of the map uv

#include "CloudsShadow.fxh"

// ---- Textures ----------------------------------------------------------------------------------------
texture ShapeTexture;
sampler3D ShapeSampler = sampler_state
{
    Texture = <ShapeTexture>;
    MinFilter = Linear; MagFilter = Linear; MipFilter = None;
    AddressU = Wrap; AddressV = Wrap; AddressW = Wrap;
};

texture ShapeLowTexture;
sampler3D ShapeLowSampler = sampler_state
{
    Texture = <ShapeLowTexture>;
    MinFilter = Linear; MagFilter = Linear; MipFilter = None;
    AddressU = Wrap; AddressV = Wrap; AddressW = Wrap;
};

texture CurlTexture;
sampler CurlSampler = sampler_state
{
    Texture = <CurlTexture>;
    MinFilter = Linear; MagFilter = Linear; MipFilter = None;
    AddressU = Wrap; AddressV = Wrap;
};

texture CoverageLutTexture;
sampler CoverageLutSampler = sampler_state
{
    Texture = <CoverageLutTexture>;
    MinFilter = Linear; MagFilter = Linear; MipFilter = None;
    AddressU = Clamp; AddressV = Clamp;
};

texture DetailTexture;
sampler3D DetailSampler = sampler_state
{
    Texture = <DetailTexture>;
    MinFilter = Linear; MagFilter = Linear; MipFilter = None;
    AddressU = Wrap; AddressV = Wrap; AddressW = Wrap;
};

texture WeatherTexture;
sampler WeatherSampler = sampler_state
{
    Texture = <WeatherTexture>;
    MinFilter = Linear; MagFilter = Linear; MipFilter = None;
    AddressU = Wrap; AddressV = Wrap;
};

texture BlueNoiseTexture;
sampler BlueNoiseSampler = sampler_state
{
    Texture = <BlueNoiseTexture>;
    MinFilter = Point; MagFilter = Point; MipFilter = None;
    AddressU = Wrap; AddressV = Wrap;
};

texture SunLutTexture;
sampler SunLutSampler = sampler_state
{
    Texture = <SunLutTexture>;
    MinFilter = Linear; MagFilter = Linear; MipFilter = None;
    AddressU = Clamp; AddressV = Clamp;
};

texture SkyLutTexture;
sampler SkyLutSampler = sampler_state
{
    Texture = <SkyLutTexture>;
    MinFilter = Linear; MagFilter = Linear; MipFilter = None;
    AddressU = Clamp; AddressV = Clamp;
};

texture SceneDepthTexture;
sampler SceneDepthSampler = sampler_state
{
    Texture = <SceneDepthTexture>;
    MinFilter = Point; MagFilter = Point; MipFilter = None;
    AddressU = Clamp; AddressV = Clamp;
};

// One sampler per texture: MonoGame (GL) keeps filter state on the texture object, so a point and a
// bilinear view of the same texture would fight. "Point" reads sample exact texel centres instead.
texture MarchTexture;
sampler MarchSampler = sampler_state
{
    Texture = <MarchTexture>;
    MinFilter = Linear; MagFilter = Linear; MipFilter = None;
    AddressU = Clamp; AddressV = Clamp;
};

texture MarchDepthTexture;
sampler MarchDepthSampler = sampler_state
{
    Texture = <MarchDepthTexture>;
    MinFilter = Point; MagFilter = Point; MipFilter = None;
    AddressU = Clamp; AddressV = Clamp;
};

texture HistoryTexture;
sampler HistorySampler = sampler_state
{
    Texture = <HistoryTexture>;
    MinFilter = Linear; MagFilter = Linear; MipFilter = None;
    AddressU = Clamp; AddressV = Clamp;
};

texture HistoryDepthTexture;
sampler HistoryDepthSampler = sampler_state
{
    Texture = <HistoryDepthTexture>;
    MinFilter = Point; MagFilter = Point; MipFilter = None;
    AddressU = Clamp; AddressV = Clamp;
};

// ---- Full-screen triangle ----------------------------------------------------------------------------
struct VSIn
{
    float4 Position : POSITION0;
    float2 Uv       : TEXCOORD0;
};

struct VSOut
{
    float4 Position : POSITION0;
    float2 Uv       : TEXCOORD0;
    float3 Ray      : TEXCOORD1;
};

float3 RayAt(float2 uv)
{
    float3 top = lerp(CornerTopLeft, CornerTopRight, uv.x);
    float3 bottom = lerp(CornerBottomLeft, CornerBottomRight, uv.x);
    return lerp(top, bottom, uv.y);
}

VSOut VS_FullScreen(VSIn i)
{
    VSOut o;
    o.Position = float4(i.Position.xy, 0.0, 1.0);
    o.Uv = i.Uv;
    o.Ray = RayAt(i.Uv + RayUvOffset);
    return o;
}

// ---- Geometry helpers --------------------------------------------------------------------------------
float Remap(float v, float l0, float h0, float l1, float h1)
{
    return l1 + (v - l0) * (h1 - l1) / (h0 - l0);
}

// Altitude (m MSL) of a camera-relative point, to second order in the horizontal offset.
float AltitudeAt(float3 p)
{
    float rc = EarthRadius + CameraAltitude + p.y;
    return CameraAltitude + p.y + dot(p.xz, p.xz) / (2.0 * rc);
}

// Intersections of a ray starting at altitude h0, with b = dir · (origin − planet centre), and the sphere
// at altitude hs. Numerically stable: c is formed as a product of small factors and the small root as
// c / q, so there is no b² − c cancellation at planetary radii in fp32. Returns (near, far); near > far
// means no intersection.
float2 SphereRoots(float b, float h0, float hs)
{
    float c = (h0 - hs) * (2.0 * EarthRadius + h0 + hs);
    float disc = b * b - c;
    if (disc < 0.0)
        return float2(1.0, -1.0);
    float q = -(b + (b >= 0.0 ? 1.0 : -1.0) * sqrt(disc));
    float r1 = abs(q) > 1e-6 ? c / q : 0.0;
    return float2(min(q, r1), max(q, r1));
}

// Distance interval of a ray from the camera inside the shell [hb, ht] (first segment only; the ground
// ends the ray before any second one). Returns (t0, t1); t1 <= t0 when the ray misses the shell.
float2 ShellSegment(float b, float hb, float ht)
{
    float2 top = SphereRoots(b, CameraAltitude, ht);
    float2 bot = SphereRoots(b, CameraAltitude, hb);
    bool hitBot = bot.x <= bot.y && bot.x > 0.0;
    if (CameraAltitude > ht)
    {
        if (top.x > top.y || top.x < 0.0)
            return float2(1.0, 0.0);
        return float2(top.x, hitBot ? bot.x : top.y);
    }
    if (CameraAltitude < hb)
        return float2(bot.y, top.y);
    return float2(0.0, hitBot ? bot.x : top.y);
}

// ---- Layer parameters --------------------------------------------------------------------------------
struct Layer
{
    float4 Geom;
    float4 Profile;
    float4 Shape;
    float4 Weather;
    float4 WeatherUv;
    float4 ShapeOffset;
    float4 Detail;
    float4 Warp;
};

#define SELECT(arr, k) ((k) < 0.5 ? arr[0] : ((k) < 1.5 ? arr[1] : ((k) < 2.5 ? arr[2] : arr[3])))

// Shadow pass only (ps_3_0 cannot index constant arrays dynamically).
Layer SelectLayer(float k)
{
    Layer l;
    l.Geom = SELECT(LayerGeom, k);
    l.Profile = SELECT(LayerProfile, k);
    l.Shape = SELECT(LayerShape, k);
    l.Weather = SELECT(LayerWeather, k);
    l.WeatherUv = SELECT(LayerWeatherUv, k);
    l.ShapeOffset = SELECT(LayerShapeOffset, k);
    l.Detail = SELECT(LayerDetail, k);
    l.Warp = SELECT(LayerWarp, k);
    return l;
}

Layer MarchLayer()
{
    Layer l;
    l.Geom = MarchGeom;
    l.Profile = MarchProfile;
    l.Shape = MarchShape;
    l.Weather = MarchWeather;
    l.WeatherUv = MarchWeatherUv;
    l.ShapeOffset = MarchShapeOffset;
    l.Detail = MarchDetail;
    l.Warp = MarchWarp;
    return l;
}

// ---- Density -----------------------------------------------------------------------------------------
// Individual clouds come from the 3D Perlin-Worley noise, not from the weather map: the map only sets the
// local cloud fraction w (clusters and clear areas), and the noise threshold is calibrated so that a
// fraction w of the area is covered (CoverageLutTexture). Cloud walls therefore vary with height through
// the 3D noise, the curl warp and the shear, instead of being a 2D footprint extruded vertically.

// Noise-frame rotations (CloudNoise.ShapeRotation / DetailRotation): oblique lattices, so trilinear texel
// planes never line up with altitude (they show as terraced contour lines on smooth tops otherwise).
static const float3 ShapeRot0 = float3(0.809634, -0.050996, 0.584715);
static const float3 ShapeRot1 = float3(0.230164, 0.94401, -0.236368);
static const float3 ShapeRot2 = float3(-0.539923, 0.325952, 0.77604);
static const float3 DetailRot0 = float3(0.544663, -0.818735, 0.181699);
static const float3 DetailRot1 = float3(0.6366, 0.544663, 0.545969);
static const float3 DetailRot2 = float3(-0.545969, -0.181699, 0.817865);

// Local cloud fraction w: the same expression as CloudLayers.LocalCoverage on the CPU.
float Coverage(float3 p, float hn, Layer l)
{
    float2 xy = float2(p.x, -p.z) * l.Weather.x;
    float2 rg = tex2Dlod(WeatherSampler, float4(xy + l.WeatherUv.xy, 0, 0)).rg;
    float large = tex2Dlod(WeatherSampler, float4(xy * LargeScale + l.WeatherUv.zw, 0, 0)).b;
    float field = lerp(rg.r, rg.g, l.Shape.y) + (large - 0.5) * LargeScaleAmplitude;
    float w = saturate(l.Shape.w + (field - l.Weather.y) * l.Weather.z);
    // Anvil bias (Nubis 2015): coverage spreads out towards the top of deep convection.
    return pow(max(w, 1e-4), 1.0 - l.Shape.z * 0.7 * smoothstep(0.6, 0.95, hn));
}

float HeightProfile(float hn, float4 abcd)
{
    return smoothstep(abcd.x, abcd.y, hn) * (1.0 - smoothstep(abcd.z, abcd.w, hn));
}

// Warped sample position (camera-relative x/z, absolute altitude in y): divergence-free curl noise whose
// lookup slides with height bends the cloud sides into bulges, and the wind shear leans the tops downwind
// (HZD 2015 uses curl noise on the detail; here it also shapes the body so no vertical wall survives).
float3 CloudPosition(float3 p, float h, float hn, Layer l)
{
    float2 uv = p.xz * (l.Weather.w * WarpParams.y) + l.Warp.zw + hn * float2(0.37, 0.61) * WarpParams.w;
    float2 curl = tex2Dlod(CurlSampler, float4(uv, 0, 0)).rg * 2.0 - 1.0;
    float amplitude = WarpParams.x / l.Weather.w * (0.4 + 0.6 * saturate(hn * 2.0));
    return float3(p.x + curl.x * amplitude + l.Warp.x * hn, h, p.z + curl.y * amplitude + l.Warp.y * hn);
}

// `lod` < 1 reads the full 128³ volume, > 2 the 32³ one (MonoGame cannot mipmap a Texture3D), and the
// band in between blends both.
float4 ShapeNoise(float3 c, float lod)
{
    float4 s;
    if (lod < 1.0)
        s = tex3Dlod(ShapeSampler, float4(c, 0));
    else if (lod > 2.0)
        s = tex3Dlod(ShapeLowSampler, float4(c, 0));
    else
        s = lerp(tex3Dlod(ShapeSampler, float4(c, 0)), tex3Dlod(ShapeLowSampler, float4(c, 0)), lod - 1.0);
    return s;
}

// Low-frequency shape (Schneider & Vos 2015): Perlin-Worley dilated by Worley fbm, times the type's height
// gradient, then the coverage remap with the calibrated threshold. Density also grows with height
// (Nubis 2017), which keeps bases soft.
float ShapeDensity(float3 q, float hn, float w, Layer l, float lod)
{
    float3 c = float3(dot(ShapeRot0, q), dot(ShapeRot1, q), dot(ShapeRot2, q)) * l.Weather.w + l.ShapeOffset.xyz;
    float4 s = ShapeNoise(c, lod);
    float fbm = dot(s.gba, float3(0.625, 0.25, 0.125));
    float base = saturate(Remap(s.r, fbm - 1.0, 1.0, 0.0, 1.0)) * HeightProfile(hn, l.Profile);
    float threshold = tex2Dlod(CoverageLutSampler, float4(w * CoverageLutParams.x + CoverageLutParams.y, 0.5, 0, 0)).r;
    float density = saturate((base - threshold) / max(1.0 - threshold, 1e-3));
    return density * lerp(0.45, 1.0, smoothstep(0.0, 0.35, hn));
}

// High-frequency Worley erosion of the edges: fbm (wispy) at the base, inverted fbm (billowy) higher up
// (HZD 2015); strongest at the base (ragged, wispy bottoms) and again towards the top (cauliflower).
float Erode(float density, float3 q, float hn, Layer l)
{
    float3 c = float3(dot(DetailRot0, q), dot(DetailRot1, q), dot(DetailRot2, q)) * l.Detail.w + l.Detail.xyz;
    float3 d = tex3Dlod(DetailSampler, float4(c, 0)).rgb;
    float hf = dot(d, float3(0.625, 0.25, 0.125));
    hf = lerp(hf, 1.0 - hf, saturate(hn * 4.0));
    float strength = l.Shape.x * (1.0 + 0.6 * (1.0 - smoothstep(0.0, 0.3, hn)) + 0.3 * smoothstep(0.55, 1.0, hn));
    return saturate(Remap(density, hf * strength, 1.0, 0.0, 1.0));
}

// ---- Phase functions ---------------------------------------------------------------------------------
float HenyeyGreenstein(float mu, float g)
{
    float g2 = g * g;
    return (1.0 - g2) / (4.0 * PI * pow(max(1.0 + g2 - 2.0 * g * mu, 1e-5), 1.5));
}

float Draine(float mu, float g, float alpha)
{
    float g2 = g * g;
    return HenyeyGreenstein(mu, g) * (1.0 + alpha * mu * mu) / (1.0 + alpha * (1.0 + 2.0 * g2) / 3.0);
}

// Jendersie & d'Eon 2023: HG + Draine blend for a droplet diameter (parameters computed on the CPU).
// `scale` shrinks the anisotropy for the multiple-scattering octaves (Wrenninge 2017; Hillaire 2016).
float CloudPhase(float mu, float scale)
{
    float hg = HenyeyGreenstein(mu, PhaseParams.x * scale);
    float dr = Draine(mu, PhaseParams.y * scale, PhaseParams.z);
    return lerp(hg, dr, PhaseParams.w);
}

// ---- Light march (shape only, coarse volume) ----------------------------------------------------------
// Four cone samples at growing distances (40 m … 1.4 km) plus one at 3 km for the shadow of towers
// (HZD 2015). The near samples reuse the coverage of the lit sample; all read the coarse 32³ volume, which
// is plenty for optical depth and keeps them to one fetch. A dynamic loop keeps the ps_3_0 register
// pressure low.
float LightOpticalDepth(float3 p, float3 q, float w0, Layer l)
{
    float od = 0.0;
    float previous = 0.0;
    float dist = 40.0;
    [loop] for (float i = 0.0; i < 4.0; i += 1.0)
    {
        float3 offset = (SunDirection + float3(sin(i * 2.3 + 1.0), cos(i * 3.1 + 2.0), sin(i * 4.7 + 3.0)) * 0.3) * dist;
        float3 pq = p + offset;
        float hq = AltitudeAt(pq);
        float hnq = (hq - l.Geom.x) * l.Geom.z;
        if (hnq >= 0.0 && hnq <= 1.0)
        {
            float wq = w0;
            if (i > 1.5)
                wq = Coverage(pq, hnq, l);
            // The warped position moves with the sample (no new curl lookup: optical depth is smooth).
            od += ShapeDensity(float3(q.x + offset.x, hq, q.z + offset.z), hnq, wq, l, 3.0) * (dist - previous);
        }
        previous = dist;
        dist *= 3.0;
    }
    float3 off = SunDirection * 3000.0;
    float3 pf = p + off;
    float hf = AltitudeAt(pf);
    float hnf = (hf - l.Geom.x) * l.Geom.z;
    if (hnf >= 0.0 && hnf <= 1.0)
        od += ShapeDensity(float3(q.x + off.x, hf, q.z + off.z), hnf, Coverage(pf, hnf, l), l, 3.0) * 1500.0;
    return od * l.Geom.w;
}

// Sun illuminance after the atmosphere at an altitude (CPU-built table along altitude).
float3 SunAt(float h)
{
    float u = saturate(h * SunLutParams.x) * SunLutParams.z + SunLutParams.w;
    return tex2Dlod(SunLutSampler, float4(u, 0.5, 0, 0)).rgb;
}

// ---- Aerial perspective on the clouds (same model as the opaque geometry until the HDR pipeline) -----
float3 SkyRadiance(float3 dir)
{
    float elevationDeg = degrees(asin(clamp(dir.y, -1.0, 1.0)));
    float s = sqrt(saturate((elevationDeg + 10.0) / 100.0));
    float2 flatDir = dir.xz;
    float2 flatSun = SunDirection.xz;
    float cosPhi = dot(flatDir, flatSun) * rsqrt(max(dot(flatDir, flatDir) * dot(flatSun, flatSun), 1e-8));
    float phi = acos(clamp(cosPhi, -1.0, 1.0)) / PI;
    float2 size = HazeParams.zw;
    float2 uv = float2((phi * (size.x - 1.0) + 0.5) / size.x, (s * (size.y - 1.0) + 0.5) / size.y);
    return tex2Dlod(SkyLutSampler, float4(uv, 0, 0)).rgb;
}

float HazeTransmittance(float3 dir, float dist)
{
    float k = HazeParams.x * exp(-max(CameraAltitude, 0.0) / HazeParams.y);
    float dy = dir.y * dist / HazeParams.y;
    float od = abs(dy) > 1e-4 ? k * dist * (1.0 - exp(-dy)) / dy : k * dist;
    return exp(-od);
}

// ---- Pass 1: ray march, one draw per layer ------------------------------------------------------------
// Each draw marches a single layer and is blended front-to-back with the "under" operator
// (rgb += T_acc·rgb_layer, a = T_acc·T_layer). Rays going up visit the layers in ascending order and rays
// going down in descending order, so every pixel composites its layers in the right order while the layer
// parameters stay in constant registers (ps_3_0 cannot index constant arrays, and selecting them per
// sample exhausts the 32 temporaries).
struct MarchOut
{
    float4 Color : COLOR0;   // rgb: in-scattered radiance, a: transmittance of this layer
    float4 Depth : COLOR1;   // r: sum of distance x weight (km), g: sum of weights, a: transmittance
};

float RayLimit(float3 rd, float b, float rayLength, float2 uv)
{
    float tLimit = MaxDistance;
    if (CameraAltitude > GroundAltitude)
    {
        float2 g = SphereRoots(b, CameraAltitude, GroundAltitude);
        if (g.x <= g.y && g.x > 0.0)
            tLimit = min(tLimit, g.x);
    }
    if (UseSceneDepth > 0.5)
        tLimit = min(tLimit, tex2Dlod(SceneDepthSampler, float4(uv, 0, 0)).r * rayLength);
    return tLimit;
}

// Aerial perspective at the layer's mean depth: haze in front of the cloud replaces part of it.
MarchOut FinishLayer(float3 rd, float3 L, float T, float depthSum, float depthWeight)
{
    float depth = depthWeight > 1e-4 ? depthSum / depthWeight : MaxDistance;
    float tap = HazeTransmittance(rd, depth);
    float3 haze = SkyRadiance(float3(rd.x, max(rd.y, -0.02), rd.z));
    MarchOut o;
    o.Color = float4((L * tap + haze * (1.0 - T) * (1.0 - tap)) * LightParams.w, T);
    o.Depth = float4(depthSum * 0.001, depthWeight, 0.0, T);
    return o;
}

MarchOut Identity()
{
    MarchOut o;
    o.Color = float4(0.0, 0.0, 0.0, 1.0);
    o.Depth = float4(0.0, 0.0, 0.0, 1.0);
    return o;
}

MarchOut PS_MarchLayer(VSOut i)
{
    float rayLength = length(i.Ray);
    float3 rd = i.Ray / rayLength;
    if ((rd.y >= 0.0 ? 1.0 : -1.0) != MarchDirection)
        return Identity();
    float b = rd.y * (EarthRadius + CameraAltitude);
    Layer l = MarchLayer();
    float2 seg = ShellSegment(b, l.Geom.x, l.Geom.y);
    float t0 = max(seg.x, 0.0);
    float t1 = min(seg.y, RayLimit(rd, b, rayLength, i.Uv));
    if (t1 <= t0)
        return Identity();

    float jitter = frac(tex2Dlod(BlueNoiseSampler, float4(i.Uv * BlueNoiseScale, 0, 0)).r + MarchParams.x);
    float mu = dot(rd, SunDirection);
    // Octave i: weight a^i, extinction b^i, anisotropy c^i (a, b, c = OctaveParams). Octave 0 is single
    // scattering; the others stand for multiple scattering and are scaled by LightParams.z.
    float3 phase = float3(CloudPhase(mu, 1.0),
                          CloudPhase(mu, OctaveParams.z) * OctaveParams.x * LightParams.z,
                          CloudPhase(mu, OctaveParams.z * OctaveParams.z) * OctaveParams.x * OctaveParams.x * LightParams.z);
    // Powder (Beer-Powder, HZD 2015) only away from the sun, as in Nubis 2017.
    float powderMix = LightParams.y * saturate(0.5 - 0.5 * mu);
    // Shape texel size (m): mip selection from the larger of the pixel footprint and the step length.
    float texel = 1.0 / (l.Weather.w * 128.0);

    float3 L = 0.0;
    float T = 1.0;
    float depthSum = 0.0, depthWeight = 0.0;
    // Step: fixed count per layer segment, never finer than a distance-dependent minimum.
    float ds = max((t1 - t0) / MarchParams.y, MarchParams.z + t0 * 0.004);
    float t = t0 + ds * jitter;
    [loop] for (float n = 0.0; n < 200.0; n += 1.0)
    {
        if (t >= t1 || T < 0.01)
            break;
        float3 p = rd * t;
        float h = AltitudeAt(p);
        float hn = (h - l.Geom.x) * l.Geom.z;
        float stepScale = 2.0; // empty space: stride twice as far (HZD "cheap" mode)
        if (hn >= 0.0 && hn <= 1.0)
        {
            float mip = clamp(log2(max(ds * 0.35, t * 0.0019) / texel), 0.0, 4.0);
            float w = Coverage(p, hn, l);
            float3 q = CloudPosition(p, h, hn, l);
            float base = ShapeDensity(q, hn, w, l, mip);
            if (base > 0.0)
            {
                stepScale = 1.0;
                if (t < MarchParams.w)
                    base = Erode(base, q, hn, l);
                float sigma = base * l.Geom.w;
                if (sigma > 1e-6)
                {
                    float tauL = LightOpticalDepth(p, q, w, l);
                    // Multiple-scattering octaves (Wrenninge 2017; Hillaire 2016).
                    float ms = phase.x * exp(-tauL) + phase.y * exp(-OctaveParams.y * tauL)
                             + phase.z * exp(-OctaveParams.y * OctaveParams.y * tauL);
                    float powder = lerp(1.0, 1.0 - exp(-2.0 * tauL - 0.15), powderMix);
                    // Ambient: sky light from above, occluded towards the base (dark, flat Cu bases), plus
                    // light bounced off the ground below.
                    float3 ambient = (SkyAmbient * lerp(0.3, 1.0, smoothstep(0.0, 1.0, hn))
                                      + GroundAmbient * (0.6 * (1.0 - hn))) * LightParams.x;
                    float3 source = SunAt(h) * (ms * powder) + ambient;
                    // Energy-conserving integration over the step (Hillaire 2016), albedo ~ 1.
                    float e = exp(-sigma * ds);
                    float weight = T * (1.0 - e);
                    L += source * weight;
                    depthSum += t * weight;
                    depthWeight += weight;
                    T *= e;
                }
            }
        }
        t += ds * stepScale;
    }
    return FinishLayer(rd, L, T, depthSum, depthWeight);
}

// Cirrus: a thin 2D sheet at CirrusGeom.x, sorted with the volumetric layers by altitude.
MarchOut PS_MarchCirrus(VSOut i)
{
    float rayLength = length(i.Ray);
    float3 rd = i.Ray / rayLength;
    if ((rd.y >= 0.0 ? 1.0 : -1.0) != MarchDirection)
        return Identity();
    float b = rd.y * (EarthRadius + CameraAltitude);
    float2 r = SphereRoots(b, CameraAltitude, CirrusGeom.x);
    float t = CameraAltitude < CirrusGeom.x ? r.y : r.x;
    if (r.x > r.y || t <= 0.0 || t > RayLimit(rd, b, rayLength, i.Uv))
        return Identity();

    float3 p = rd * t;
    float2 xy = float2(p.x, -p.z) * CirrusGeom.z + CirrusUv.xy;
    float2 s = float2(dot(xy, CirrusUv.zw), dot(xy, float2(-CirrusUv.w, CirrusUv.z)));
    // Fibrous streaks: Worley octaves of the shape volume, stretched along the wind.
    float4 n = tex3Dlod(ShapeSampler, float4(s.x * 0.25, 0.37, s.y * 2.5, 0));
    float4 n2 = tex3Dlod(ShapeSampler, float4(s.x * 0.9 + 0.3, 0.71, s.y * 7.0, 1));
    float large = tex2Dlod(WeatherSampler, float4(xy * 0.11, 0, 0)).b;
    float fib = n.r * 0.6 + n2.g * 0.4 + (large - 0.5) * 0.6;
    float cover = CirrusGeom.w;
    float density = saturate(Remap(fib, 1.0 - cover, 1.0, 0.0, 1.0)) * cover;
    // Slant path through the sheet.
    float3 up = normalize(float3(p.x, EarthRadius + CameraAltitude + p.y, p.z));
    float tau = CirrusGeom.y * density / max(abs(dot(rd, up)), 0.08);
    float tc = exp(-tau);
    float mu = dot(rd, SunDirection);
    // Ice crystals: strongly forward-scattering HG (the 22° halo is left for later).
    float3 source = SunAt(CirrusGeom.x) * (HenyeyGreenstein(mu, 0.75) * 0.7 + 0.3 / (4.0 * PI)) + SkyAmbient * LightParams.x;
    return FinishLayer(rd, source * (1.0 - tc), tc, t * (1.0 - tc), 1.0 - tc);
}

// ---- Pass 2: temporal reprojection (quarter resolution) ------------------------------------------------
float MarchDepth(float2 uv)
{
    float2 d = tex2Dlod(MarchDepthSampler, float4(uv, 0, 0)).rg;
    return d.y > 1e-4 ? d.x * 1000.0 / d.y : MaxDistance;
}

struct TemporalOut
{
    float4 Color : COLOR0;   // rgb: radiance, a: transmittance
    float4 Depth : COLOR1;   // r: mean cloud distance (m)
};

TemporalOut PS_Temporal(VSOut i)
{
    float2 px = floor(i.Uv * TargetSize.xy);
    float2 q = floor(px * 0.5);
    float2 sub = px - 2.0 * q;
    bool updated = abs(sub.x - TemporalParams.x) < 0.5 && abs(sub.y - TemporalParams.y) < 0.5;

    float2 muv = (q + 0.5) * MarchSize.zw;
    float4 current = tex2Dlod(MarchSampler, float4(muv, 0, 0));
    float currentDepth = MarchDepth(muv);

    // Bilinear estimate at this pixel from the march texels (each sits at quarter pixel 2q + sub).
    float2 m = (px - TemporalParams.xy) * 0.5 + 0.5;
    float4 upsampled = tex2Dlod(MarchSampler, float4(m * MarchSize.zw, 0, 0));

    // Neighbourhood of the four nearest march texels, for history clamping.
    float2 m0 = (floor(m - 0.5) + 0.5) * MarchSize.zw;
    float4 a = tex2Dlod(MarchSampler, float4(m0, 0, 0));
    float4 bb = tex2Dlod(MarchSampler, float4(m0 + float2(MarchSize.z, 0), 0, 0));
    float4 c = tex2Dlod(MarchSampler, float4(m0 + float2(0, MarchSize.w), 0, 0));
    float4 d = tex2Dlod(MarchSampler, float4(m0 + MarchSize.zw, 0, 0));
    float4 lo = min(min(a, bb), min(c, d));
    float4 hi = max(max(a, bb), max(c, d));
    float nearDepth = min(min(MarchDepth(m0), MarchDepth(m0 + float2(MarchSize.z, 0))),
                          min(MarchDepth(m0 + float2(0, MarchSize.w)), MarchDepth(m0 + MarchSize.zw)));

    float depth = updated ? currentDepth : nearDepth;
    float3 ray = RayAt((px + 0.5) * TargetSize.zw);
    float3 world = normalize(ray) * depth + CameraDelta;
    float4 wp = float4(world, 1.0);
    float4 prev = float4(dot(wp, PrevClipX), dot(wp, PrevClipY), 0.0, dot(wp, PrevClipW));
    float2 puv = prev.xy / max(prev.w, 1e-4) * float2(0.5, -0.5) + 0.5;
    bool valid = TemporalParams.z > 0.5 && prev.w > 0.0 && all(puv >= 0.0) && all(puv <= 1.0);
    float4 history = tex2Dlod(HistorySampler, float4(puv, 0, 0));
    float historyDepth = tex2Dlod(HistoryDepthSampler, float4(puv, 0, 0)).r;

    float4 result;
    float resultDepth;
    if (!valid)
    {
        result = updated ? current : upsampled;
        resultDepth = depth;
    }
    else if (updated)
    {
        result = lerp(clamp(history, lo, hi), current, TemporalParams.w);
        resultDepth = currentDepth;
    }
    else
    {
        // Not re-marched this frame: keep the reprojected history, loosely bounded by the neighbourhood
        // so disocclusions and fast motion converge instead of smearing.
        float4 margin = (hi - lo) * 0.5 + float4(0.02, 0.02, 0.02, 0.05) * (hi + 0.1);
        result = clamp(history, lo - margin, hi + margin);
        resultDepth = historyDepth;
    }

    TemporalOut o;
    o.Color = result;
    o.Depth = float4(resultDepth, 0, 0, 1);
    return o;
}

// ---- Pass 3: composite ------------------------------------------------------------------------------------
// Legacy LDR back buffer (until the HDR pipeline): the opaque shaders tone map per pixel, so the cloud is
// tone mapped as an average radiance and blended with alpha = transmittance. Same curve as Common.fxh.
float3 LinearToSrgb(float3 c)
{
    float3 low = c * 12.92;
    float3 high = 1.055 * pow(max(c, 0.0031308), 1.0 / 2.4) - 0.055;
    return lerp(high, low, step(c, 0.0031308));
}

float3 LegacyToneMap(float3 hdr)
{
    float3 x = hdr * Exposure;
    float3 mapped = saturate((x * (2.51 * x + 0.03)) / (x * (2.43 * x + 0.59) + 0.14));
    return LinearToSrgb(mapped);
}

float4 PS_CompositeLdr(VSOut i) : COLOR0
{
    float4 c = tex2Dlod(HistorySampler, float4(i.Uv, 0, 0));
    float opacity = 1.0 - c.a;
    float3 mean = c.rgb / max(opacity, 1e-3);
    return float4(LegacyToneMap(mean) * opacity, c.a);
}

// HDR pipeline: scene·T + L (blend One / SrcAlpha), radiance already scaled by LightParams.w.
float4 PS_CompositeHdr(VSOut i) : COLOR0
{
    return tex2Dlod(HistorySampler, float4(i.Uv, 0, 0));
}

// Depth-only pass: dense cloud writes its log depth so geometry drawn afterwards is hidden behind it.
struct DepthOut
{
    float4 Color : COLOR0;
    float Depth : DEPTH0;
};

DepthOut PS_CloudDepth(VSOut i)
{
    float4 c = tex2Dlod(HistorySampler, float4(i.Uv, 0, 0));
    clip(0.5 - c.a);
    float distance = tex2Dlod(HistoryDepthSampler, float4(i.Uv, 0, 0)).r;
    float viewDepth = distance / length(i.Ray);
    DepthOut o;
    o.Color = 0.0;
    o.Depth = log2(max(1e-6, 1.0 + viewDepth)) * LogDepthFactor;
    return o;
}

// ---- Pass 4: Beer shadow map ------------------------------------------------------------------------------
float4 PS_Shadow(VSOut i) : COLOR0
{
    float extent = ShadowParams.x;
    float2 uv = ShadowUvRect.xy + i.Uv * ShadowUvRect.zw;
    float3 origin = ShadowCenter + ShadowRight * (uv.x - 0.5) * extent + ShadowUp * (uv.y - 0.5) * extent
                    + ShadowSun * ShadowParams.y;
    float3 dir = -ShadowSun;
    float h0 = AltitudeAt(origin);
    float3 centreToOrigin = origin + float3(0.0, EarthRadius + CameraAltitude, 0.0);
    float b = dot(dir, centreToOrigin);
    float lowest = max(LayerGeom[0].x, GroundAltitude);
    float highest = SELECT(LayerGeom, LayerCount - 1.0).y;
    float2 top = SphereRoots(b, h0, highest);
    float2 bot = SphereRoots(b, h0, lowest);
    float t0 = max(top.x, 0.0);
    float t1 = (bot.x <= bot.y && bot.x > 0.0) ? bot.x : top.y;

    float front = 1e7;
    float od = 0.0;
    float last = 0.0;
    if (LayerCount > 0.5 && top.x <= top.y && t1 > t0)
    {
        float steps = ShadowParams.z;
        float ds = (t1 - t0) / steps;
        [loop] for (float n = 0.0; n < steps; n += 1.0)
        {
            float t = t0 + (n + 0.5) * ds;
            float3 p = origin + dir * t;
            float h = AltitudeAt(p);
            float k = (h > LayerGeom[1].x ? 1.0 : 0.0) + (h > LayerGeom[2].x ? 1.0 : 0.0) + (h > LayerGeom[3].x ? 1.0 : 0.0);
            Layer l = SelectLayer(min(k, LayerCount - 1.0));
            float hn = (h - l.Geom.x) * l.Geom.z;
            if (hn >= 0.0 && hn <= 1.0)
            {
                float sigma = ShapeDensity(CloudPosition(p, h, hn, l), hn, Coverage(p, hn, l), l, 2.5) * l.Geom.w;
                if (sigma > 1e-6)
                {
                    front = min(front, t - 0.5 * ds);
                    last = t + 0.5 * ds;
                    od += sigma * ds;
                }
            }
        }
    }
    // Cloud-free texels store the shell entry as their front (not a sentinel), so bilinear filtering
    // between a clear and a cloudy texel blends the optical depth smoothly instead of stair-stepping.
    if (front > 1e6)
    {
        front = t0;
        last = t0;
    }
    float span = max(last - front, 1.0);
    // Kilometres keep the depths inside half-float range and precision (filterable format).
    return float4(front * 0.001, od / span * 1000.0, od, 1.0);
}

// Verification hook only: darkens the analytic ground by the cloud shadow (the terrain shader will call
// CloudShadow() itself once the HDR pipeline lands). Multiplicative blend (Zero / SrcColor).
float4 PS_GroundShadow(VSOut i) : COLOR0
{
    float3 rd = normalize(i.Ray);
    float b = rd.y * (EarthRadius + CameraAltitude);
    float2 g = SphereRoots(b, CameraAltitude, GroundAltitude);
    if (!(g.x <= g.y && g.x > 0.0))
        return 1.0;
    float shadow = CloudShadow(rd * g.x);
    return float4((1.0 - DirectFraction * (1.0 - shadow)).xxx, 1.0);
}

technique MarchLayer
{
    pass P0
    {
        VertexShader = compile VS_SHADERMODEL VS_FullScreen();
        PixelShader = compile PS_SHADERMODEL PS_MarchLayer();
    }
}

technique MarchCirrus
{
    pass P0
    {
        VertexShader = compile VS_SHADERMODEL VS_FullScreen();
        PixelShader = compile PS_SHADERMODEL PS_MarchCirrus();
    }
}

technique Temporal
{
    pass P0
    {
        VertexShader = compile VS_SHADERMODEL VS_FullScreen();
        PixelShader = compile PS_SHADERMODEL PS_Temporal();
    }
}

technique CompositeLdr
{
    pass P0
    {
        VertexShader = compile VS_SHADERMODEL VS_FullScreen();
        PixelShader = compile PS_SHADERMODEL PS_CompositeLdr();
    }
}

technique CompositeHdr
{
    pass P0
    {
        VertexShader = compile VS_SHADERMODEL VS_FullScreen();
        PixelShader = compile PS_SHADERMODEL PS_CompositeHdr();
    }
}

technique CloudDepth
{
    pass P0
    {
        VertexShader = compile VS_SHADERMODEL VS_FullScreen();
        PixelShader = compile PS_SHADERMODEL PS_CloudDepth();
    }
}

technique Shadow
{
    pass P0
    {
        VertexShader = compile VS_SHADERMODEL VS_FullScreen();
        PixelShader = compile PS_SHADERMODEL PS_Shadow();
    }
}

technique GroundShadow
{
    pass P0
    {
        VertexShader = compile VS_SHADERMODEL VS_FullScreen();
        PixelShader = compile PS_SHADERMODEL PS_GroundShadow();
    }
}
