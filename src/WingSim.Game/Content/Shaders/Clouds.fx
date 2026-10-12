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

// Lighting is photometric and pre-exposed like the rest of the HDR scene (Common.fxh): SunDirection,
// SkyAmbient, GroundAmbient, the sky-view tables and the haze come from there; nothing is tone mapped here.
#include "Common.fxh"
#include "Finite.fxh"

static const float EarthRadius = 6360000.0;
static const float LargeScale = 0.1731;          // CloudWeatherMap.LargeScale
static const float LargeScaleAmplitude = 0.35;   // CloudWeatherMap.LargeScaleAmplitude

// ---- Frame -------------------------------------------------------------------------------------------
float3 CornerTopLeft;
float3 CornerTopRight;
float3 CornerBottomLeft;
float3 CornerBottomRight;
float2 RayUvOffset;      // sub-pixel offset of the rays (quarter-res pixel this march texel represents)
float GroundAltitude;    // m MSL (analytic ground sphere: clouds end there)
float MaxDistance;       // m
float4 MarchParams;      // x: blue-noise temporal offset, y: steps per layer, z: min step (m), w: max step growth with distance
float2 BlueNoiseScale;   // march target size / 64
float UseSceneDepth;     // 1 when SceneDepthTexture holds linear view depth (m)
float FootprintAngle;    // angle covered by one march pixel, rad (noise LOD)

// ---- Lighting ----------------------------------------------------------------------------------------
float4 PhaseParams;      // HG+Draine: x g_HG, y g_D, z alpha, w w_D
float4 LightParams;      // x: ambient scale, y: powder strength, z: multiple-scattering scale, w: output scale
float4 OctaveParams;     // multiple-scattering octaves (Wrenninge 2017): x: a (weight), y: b (extinction), z: c (anisotropy)
// Density contrast: the remapped noise density is scaled by it before saturating (Contrast()).
float DensityContrast;
float4 SunLutParams;     // x: 1/max altitude (m), y: scale to lux · PreExposure, z/w: texel scale/offset of the table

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
float4 CirrusStyle;        // genus of the sheet: x along-wind frequency (Ci 1, Cs 3), y contrast (Ci 1, Cs 0.25 veil), z cells (Cc 1), w 22° halo (Cs 1)

// ---- Temporal / composite ----------------------------------------------------------------------------
// Previous frame view * projection (rotation only) as the three clip columns needed (x, y, w). A
// float4x4 parameter whose z column is optimised away makes MonoGame overwrite the next constants.
float4 PrevClipX;
float4 PrevClipY;
float4 PrevClipW;
float3 CameraDelta;        // current camera - previous camera, m
float3 WindDelta;          // displacement of the cloud field since the previous frame (wind advection), m
float4 TemporalParams;     // xy: this frame's sub-pixel offset, z: history valid, w: blend of fresh samples
float4 TemporalParams2;    // x: march stride (1 or 2 temporal pixels), y: clip box width (sigmas), z: motion blend gain
float4 MarchSize;          // xy: march target size, zw: 1/size
float4 TargetSize;         // xy: temporal (reconstruction) target size, zw: 1/size
float NearDistance;        // m: cloud in front of nearer opaque surfaces is integrated per pixel (near pass)
float NearJitterOffset;     // per-frame jitter offset of the full/half-res near passes (0 without TAA: stable dither)
float4 NearParams;         // x: steps, y: max edge segment (m), z: full-res width / 64, w: full-res height / 64
float3 ShadowFactor;       // fraction of lit-surface radiance left without the direct sun (RenderContext.ShadowFactor)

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

texture NearMediumTexture;
sampler NearMediumSampler = sampler_state
{
    Texture = <NearMediumTexture>;
    MinFilter = Point; MagFilter = Point; MipFilter = None;
    AddressU = Clamp; AddressV = Clamp;
};

// Input of the near-medium blur (one axis per pass).
texture NearBlurInput;
sampler NearBlurSampler = sampler_state
{
    Texture = <NearBlurInput>;
    MinFilter = Point; MagFilter = Point; MipFilter = None;
    AddressU = Clamp; AddressV = Clamp;
};
float2 NearBlurStep;   // uv step of one texel along this pass's axis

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
    // RayUvOffset moves a march texel onto the reconstruction pixel it stands for (0 for other passes);
    // the scene depth and the ray are both read there.
    o.Uv = i.Uv + RayUvOffset;
    o.Ray = RayAt(o.Uv);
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

// Noise-frame rotations (CloudNoise.ShapeRotation / DetailRotation): the vertical maps onto a lattice
// diagonal, so trilinear texel planes never line up with altitude (they show as terraced contour lines on smooth tops otherwise).
static const float3 ShapeRot0 = float3(0.808712, 0.57735, 0.112481);
static const float3 ShapeRot1 = float3(-0.306944, 0.57735, -0.756606);
static const float3 ShapeRot2 = float3(-0.501768, 0.57735, 0.644124);
static const float3 DetailRot0 = float3(0.007346, -0.57735, 0.816464);
static const float3 DetailRot1 = float3(0.710751, 0.57735, 0.40187);
static const float3 DetailRot2 = float3(-0.703405, 0.57735, 0.414593);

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
float Erode(float density, float3 q, float hn, Layer l, float fade)
{
    float3 c = float3(dot(DetailRot0, q), dot(DetailRot1, q), dot(DetailRot2, q)) * l.Detail.w + l.Detail.xyz;
    float3 d = tex3Dlod(DetailSampler, float4(c, 0)).rgb;
    float hf = dot(d, float3(0.625, 0.25, 0.125));
    hf = lerp(hf, 1.0 - hf, saturate(hn * 4.0));
    float strength = fade * l.Shape.x * (1.0 + 0.6 * (1.0 - smoothstep(0.0, 0.3, hn)) + 0.3 * smoothstep(0.55, 1.0, hn));
    return saturate(Remap(density, hf * strength, 1.0, 0.0, 1.0));
}

// Density contrast (DensityContrast, ≈ 4). A cumulus has a sharp edge: σ ≈ 0.05/m reaches optical depth 1
// within ~20 m of it, and the cloud is optically thick everywhere inside. The coverage remap ramps the density
// up over hundreds of metres instead, which made clouds read as uniformly lit cotton wool: soft edges, and a
// light march that saw too little optical depth to shade the flanks away from the sun. Scaling the remapped
// density before saturating keeps where clouds are (the coverage calibration only depends on density > 0) and
// fixes how they look; the view march, the light march, the near pass and the shadow map all apply it.
float Contrast(float density)
{
    return saturate(density * DensityContrast);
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
// Three cone samples at growing distances (50 m … 800 m) plus one at 3 km for the shadow of towers
// (HZD 2015); beyond 3 km two coarser ones. The near samples reuse the coverage of the lit sample; all read
// the coarse 32³ volume, which is plenty for optical depth. A dynamic loop keeps the ps_3_0 register
// pressure low.
float LightOpticalDepth(float3 p, float3 q, float w0, Layer l, float t)
{
    // Far away the fine cone samples resolve detail smaller than a pixel: two of them (plus the long one)
    // are enough there.
    float count = t > 3000.0 ? 2.0 : 3.0;
    float growth = t > 3000.0 ? 5.0 : 4.0;   // 120 m, 600 m (far) or 50, 200, 800 m (near), then 3 km
    float od = 0.0;
    float previous = 0.0;
    float dist = t > 3000.0 ? 120.0 : 50.0;
    [loop] for (float i = 0.0; i < count; i += 1.0)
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
            od += Contrast(ShapeDensity(float3(q.x + offset.x, hq, q.z + offset.z), hnq, wq, l, 3.0)) * (dist - previous);
        }
        previous = dist;
        dist *= growth;
    }
    float3 off = SunDirection * 3000.0;
    float3 pf = p + off;
    float hf = AltitudeAt(pf);
    float hnf = (hf - l.Geom.x) * l.Geom.z;
    if (hnf >= 0.0 && hnf <= 1.0)
        od += Contrast(ShapeDensity(float3(q.x + off.x, hf, q.z + off.z), hnf, Coverage(pf, hnf, l), l, 3.0)) * 1500.0;
    return od * l.Geom.w;
}

// Sun illuminance after the atmosphere at an altitude (CPU-built table along altitude).
float3 SunAt(float h)
{
    float u = saturate(h * SunLutParams.x) * SunLutParams.z + SunLutParams.w;
    return tex2Dlod(SunLutSampler, float4(u, 0.5, 0, 0)).rgb * SunLutParams.y;
}

// ---- Aerial perspective on the clouds: the same exponential haze and sky-view table as the opaque scene
// (Common.fxh ApplyAtmosphere), evaluated at the cloud's transmittance-weighted mean depth.
float HazeTransmittance(float3 dir, float dist)
{
    float k = FogDensity * exp(-max(CameraAltitude, 0.0) / FogHeight);
    float dy = dir.y * dist / FogHeight;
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

float RayLimitFrom(float tLimit, float3 rd, float b, float rayLength, float2 uv)
{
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

float RayLimit(float3 rd, float b, float rayLength, float2 uv)
{
    return RayLimitFrom(MaxDistance, rd, b, rayLength, uv);
}

// Aerial perspective at the layer's mean depth: haze in front of the cloud replaces part of it.
MarchOut FinishLayer(float3 rd, float3 L, float T, float depthSum, float depthWeight)
{
    float depth = depthWeight > 1e-4 ? depthSum / depthWeight : MaxDistance;
    float tap = HazeTransmittance(rd, depth);
    float3 haze = SkySample(normalize(float3(rd.x, max(rd.y, -0.02), rd.z)));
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
    // The first NearDistance metres belong to the near pass (full-resolution depth handling).
    float t0 = max(seg.x, NearDistance);
    float t1 = min(seg.y, RayLimit(rd, b, rayLength, i.Uv));
    if (t1 <= t0)
        return Identity();
    // Inside thick cloud nothing beyond the near segment shows through: skip the far march.
    if (exp(-tex2Dlod(NearMediumSampler, float4(i.Uv, 0, 0)).a * NearDistance) < 0.005)
        return Identity();

    float jitter = frac(tex2Dlod(BlueNoiseSampler, float4(i.Uv * BlueNoiseScale, 0, 0)).r + MarchParams.x);
    float mu = dot(rd, SunDirection);
    // Octave i: weight a^i, extinction b^i, anisotropy c^i (a, b, c = OctaveParams). Octave 0 is single
    // scattering; the others stand for multiple scattering and are scaled by LightParams.z.
    float3 phase = float3(CloudPhase(mu, 1.0),
                          CloudPhase(mu, OctaveParams.z) * OctaveParams.x * LightParams.z,
                          CloudPhase(mu, OctaveParams.z * OctaveParams.z) * OctaveParams.x * OctaveParams.x * LightParams.z);

    float3 L = 0.0;
    float T = 1.0;
    float depthSum = 0.0, depthWeight = 0.0;
    // Step: fixed count per layer segment, never finer than a distance-dependent minimum.
    // Step: a fixed count across the layer segment, kept between a near bound (fine detail close by) and a
    // far bound that grows with distance, so a camera inside a thick layer (rays tens of km long) still
    // samples densely near itself instead of slicing the whole segment into a few huge steps.
    float dsSegment = (t1 - t0) / MarchParams.y;
    float ds = clamp(dsSegment, MarchParams.z + t0 * 0.004, MarchParams.z + t0 * MarchParams.w);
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
            // Noise LOD from the larger of the pixel footprint and the step: coarse volume where the fine
            // one would alias (MonoGame has no mipmapped Texture3D), erosion faded out where the detail
            // texels get smaller than about two pixels.
            float footprint = max(ds * 0.5, t * FootprintAngle);
            float mip = clamp(log2(footprint * l.Weather.w * 128.0), 0.0, 3.0); // texel = tile / 128
            float detailFade = saturate(2.0 - footprint * l.Detail.w * 32.0 * 0.5);
            float w = Coverage(p, hn, l);
            float3 q = CloudPosition(p, h, hn, l);
            float base = ShapeDensity(q, hn, w, l, mip);
            if (base > 0.0)
            {
                stepScale = 1.0;
                if (detailFade > 0.0)
                    base = Erode(base, q, hn, l, detailFade);
                // Pre-filtered contrast: an edge sharper than about two march pixels aliases into stair steps
                // at the march grid (quarter resolution) that the reconstruction cannot remove under motion,
                // so the contrast fades towards 1 where a march pixel covers more than ~75 m of cloud.
                base = saturate(base * clamp(150.0 / footprint, 1.0, DensityContrast));
                float sigma = base * l.Geom.w;
                if (sigma > 1e-6)
                {
                    float tauL = LightOpticalDepth(p, q, w, l, t);
                    // Multiple-scattering octaves (Wrenninge 2017; Hillaire 2016).
                    float ms = phase.x * exp(-tauL) + phase.y * exp(-OctaveParams.y * tauL)
                             + phase.z * exp(-OctaveParams.y * OctaveParams.y * tauL);
                    // Powder (Beer-Powder, HZD 2015) only away from the sun, as in Nubis 2017.
                    float powder = lerp(1.0, 1.0 - exp(-2.0 * tauL - 0.15), LightParams.y * saturate(0.5 - 0.5 * dot(rd, SunDirection)));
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
        ds = clamp(dsSegment, MarchParams.z, MarchParams.z + t * MarchParams.w);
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
    // The sheet is not limited by the march range: a veil reaches the horizon, where the aerial perspective
    // of FinishLayer fades it, instead of ending in an edge.
    if (r.x > r.y || t <= 0.0 || t > RayLimitFrom(1e7, rd, b, rayLength, i.Uv))
        return Identity();

    float3 p = rd * t;
    float2 xy = float2(p.x, -p.z) * CirrusGeom.z + CirrusUv.xy;
    float2 s = float2(dot(xy, CirrusUv.zw), dot(xy, float2(-CirrusUv.w, CirrusUv.z)));
    // Fibrous streaks: Worley octaves of the shape volume, stretched along the wind.
    float4 n = tex3Dlod(ShapeSampler, float4(s.x * 0.25 * CirrusStyle.x, 0.37, s.y * 2.5, 0));
    float4 n2 = tex3Dlod(ShapeSampler, float4(s.x * 0.9 * CirrusStyle.x + 0.3, 0.71, s.y * 7.0, 1));
    float large = tex2Dlod(WeatherSampler, float4(xy * 0.11, 0, 0)).b;
    float fib = n.r * 0.6 + n2.g * 0.4 + (large - 0.5) * 0.6;
    [branch] if (CirrusStyle.z > 0.0)
    {
        // Cirrocumulus: rows of small rounded ice cells (mackerel sky) instead of fibres.
        float cells = tex3Dlod(ShapeSampler, float4(xy * float2(5.0, 7.0), 0.53, 0)).g;
        fib = lerp(fib, cells * 0.9 + (large - 0.5) * 0.5 + 0.08, CirrusStyle.z);
    }
    float cover = CirrusGeom.w;
    float density = saturate(Remap(fib, 1.0 - cover, 1.0, 0.0, 1.0)) * cover;
    // Cirrostratus: a nearly uniform veil with faint fibres.
    density = lerp(cover * (0.75 + 0.25 * fib), density, CirrusStyle.y);
    // Slant path through the sheet.
    float3 up = normalize(float3(p.x, EarthRadius + CameraAltitude + p.y, p.z));
    float tau = CirrusGeom.y * density / max(abs(dot(rd, up)), 0.08);
    float tc = exp(-tau);
    float mu = dot(rd, SunDirection);
    // Ice crystals: strongly forward-scattering HG (the 22° halo is left for later).
    // Hexagonal columns and plates refract at 22° (minimum deviation): a veil of Cs shows the halo ring.
    float ring = acos(clamp(mu, -1.0, 1.0)) - 0.3840;
    float halo = CirrusStyle.w * 0.35 * exp(-ring * ring / (2.0 * 0.012 * 0.012));
    float3 source = SunAt(CirrusGeom.x) * (HenyeyGreenstein(mu, 0.75) * 0.7 + 0.3 / (4.0 * PI) + halo) + SkyAmbient * LightParams.x;
    return FinishLayer(rd, source * (1.0 - tc), tc, t * (1.0 - tc), 1.0 - tc);
}

// ---- Pass 2: temporal reconstruction (half resolution) -----------------------------------------------
// Every reconstruction pixel keeps (L, T) plus two depths: the cloud's transmittance-weighted distance (for
// reprojection) and the scene view depth its samples were bounded by (for disocclusion and for the
// depth-aware upsample). Fresh march samples are combined by joint-bilateral weights (bilinear × scene
// depth match), the reprojected history is clipped to the YCoCg mean ± γσ box of those samples
// (Salvi 2016, "An excursion in temporal supersampling"; Karis 2014), rejected on scene-depth changes,
// and blended with an α that grows with screen motion.
static const float2 QuadOffset[4] = { float2(0, 0), float2(1, 0), float2(0, 1), float2(1, 1) };

float MarchDepth(float2 uv)
{
    float2 d = tex2Dlod(MarchDepthSampler, float4(uv, 0, 0)).rg;
    return d.y > 1e-4 ? d.x * 1000.0 / d.y : MaxDistance;
}

float SceneViewDepth(float2 uv)
{
    return tex2Dlod(SceneDepthSampler, float4(uv, 0, 0)).r;
}

// 1 when two view depths belong to the same surface (relative difference below ~8 %), sky matches sky.
// Beyond the edge march's reach (NearParams.y, 30 km) every surface counts as sky: what lies behind a far
// cloud does not change it, and the terrain's horizon row (a pixel of ground 100+ km away under the sky)
// otherwise matched no reconstruction texel, was marched per pixel with 8 fresh jittered steps every frame
// and glittered as a line of bright dashes through gaps between clouds.
float DepthMatch(float a, float b)
{
    a = min(a, NearParams.y);
    b = min(b, NearParams.y);
    float r = abs(a - b) / max(min(a, b), 1.0);
    return exp(-r * r * 150.0);
}

float3 RgbToYCoCg(float3 c)
{
    return float3(dot(c, float3(0.25, 0.5, 0.25)), dot(c, float3(0.5, 0.0, -0.5)), dot(c, float3(-0.25, 0.5, -0.25)));
}

float3 YCoCgToRgb(float3 c)
{
    return float3(c.x + c.y - c.z, c.x + c.z, c.x - c.y - c.z);
}

struct TemporalOut
{
    float4 Color : COLOR0;   // rgb: radiance, a: transmittance
    float4 Depth : COLOR1;   // r: cloud distance (m), g: scene view depth the samples stop at (m), b: TAA depth
};

TemporalOut PS_Temporal(VSOut i)
{
    float2 px = floor(i.Uv * TargetSize.xy);
    float2 uv = (px + 0.5) * TargetSize.zw;
    float sceneDepth = SceneViewDepth(uv);
    float stride = TemporalParams2.x;

    // Continuous march coordinate of this pixel (march texel q stands for pixel q·stride + sub).
    float2 mc = (px - TemporalParams.xy) / stride;
    float2 m0 = floor(mc);
    float2 f = mc - m0;
    bool fresh = f.x < 0.01 && f.y < 0.01; // a march sample landed exactly here this frame

    float4 sum = 0.0;
    float sumW = 0.0, depthSum = 0.0;
    float3 mean = 0.0, sq = 0.0;
    float meanT = 0.0, sqT = 0.0, statW = 0.0;
    float4 nearest = 0.0;
    float nearestDepth = MaxDistance, bestMatch = -1.0;
    [unroll] for (int k = 0; k < 4; k++)
    {
        float2 o = QuadOffset[k];
        float2 q = m0 + o;
        float2 muv = (q + 0.5) * MarchSize.zw;
        float4 c = tex2Dlod(MarchSampler, float4(muv, 0, 0));
        float d = MarchDepth(muv);
        float match = DepthMatch(SceneViewDepth((q * stride + TemporalParams.xy + 0.5) * TargetSize.zw), sceneDepth);
        float bil = (o.x > 0.5 ? f.x : 1.0 - f.x) * (o.y > 0.5 ? f.y : 1.0 - f.y);
        float w = bil * match + 1e-5 * match;
        sum += c * w;
        depthSum += d * w;
        sumW += w;
        float3 y = RgbToYCoCg(c.rgb);
        mean += y * match;
        sq += y * y * match;
        meanT += c.a * match;
        sqT += c.a * c.a * match;
        statW += match;
        if (match > bestMatch)
        {
            bestMatch = match;
            nearest = c;
            nearestDepth = d;
        }
    }
    float4 current = sumW > 1e-4 ? sum / sumW : nearest;
    float currentDepth = sumW > 1e-4 ? depthSum / sumW : nearestDepth;
    float statSum = max(statW, 1e-4);
    mean /= statSum;
    meanT /= statSum;
    float3 sigma = sqrt(max(sq / statSum - mean * mean, 0.0));
    float sigmaT = sqrt(max(sqT / statSum - meanT * meanT, 0.0));

    // Reproject along the cloud distance; the cloud field itself drifts with the wind.
    float3 world = normalize(RayAt(uv)) * currentDepth + CameraDelta - WindDelta;
    float4 wp = float4(world, 1.0);
    float4 prev = float4(dot(wp, PrevClipX), dot(wp, PrevClipY), 0.0, dot(wp, PrevClipW));
    float2 puv = prev.xy / max(prev.w, 1e-4) * float2(0.5, -0.5) + 0.5;
    float3 historyDepth = tex2Dlod(HistoryDepthSampler, float4(puv, 0, 0)).rga;   // b is the TAA depth
    bool valid = TemporalParams.z > 0.5 && prev.w > 0.0 && all(puv >= 0.0) && all(puv <= 1.0)
                 && DepthMatch(historyDepth.g, sceneDepth) > 0.5;

    // Thin features (the horizon row, a distant ridge) may have no depth-matching fresh sample this frame:
    // then the neighbourhood says nothing about this pixel, so keep the history unclipped and refresh it
    // slowly instead of snapping to whichever mismatched sample happens to be nearest.
    bool supported = statW > 0.25;
    float4 result = current;
    if (valid && !supported)
    {
        result = lerp(tex2Dlod(HistorySampler, float4(puv, 0, 0)), current, 0.05);
    }
    else if (valid)
    {
        float4 history = tex2Dlod(HistorySampler, float4(puv, 0, 0));
        // Variance clipping in YCoCg: the history may only keep what the fresh neighbourhood supports. The
        // fresh samples are noisy (one jittered march each), so at rest the box is wide and the blend slow
        // (no shimmer); with screen motion both tighten so nothing ghosts.
        float motion = length((puv - uv) * TargetSize.xy);
        float still = saturate(1.0 - motion * 0.5);
        float gamma = TemporalParams2.y * (1.0 + 1.5 * still);
        // The four fresh samples share one frame's jitter pattern: where a distant cloud is thinner than a march
        // step (rays near the horizon cross kilometres per step) they hit or miss it together, so their spread
        // is no measure of the Monte Carlo noise and a box cut to them snapped the history of the whole 4×4
        // block to clear sky or to cloud every few frames (blocky blue streaks at the horizon). A pixel that
        // moves under 4 texels per frame keeps a noise floor in its box (up to a fifth of the luminance, 0.15 of transmittance) and
        // converges by accumulation; under motion the floor goes and the box is the fresh spread again.
        float floorShare = saturate(1.0 - motion * 0.25); // gone at 4 texels per frame (fast turns), not at 2
        sigma = max(sigma, (0.2 * floorShare) * abs(mean.x));
        sigmaT = max(sigmaT, 0.15 * floorShare);
        float3 y = clamp(RgbToYCoCg(history.rgb), mean - gamma * sigma, mean + gamma * sigma);
        history = float4(YCoCgToRgb(y), clamp(history.a, meanT - gamma * sigmaT, meanT + gamma * sigmaT));
        // Fresh samples blend in at α (halved at rest); interpolated ones only as fast as the image moves.
        float alpha = fresh ? TemporalParams.w * (1.0 - 0.5 * still) : 0.0;
        // Samples accumulated so far (history depth .a): right after a cut or a disocclusion the history is a
        // single interpolated frame, so fresh samples average in at 1 / (n + 1) and interpolated ones at half
        // that, until the exponential blend takes over. Without it far clouds kept the first frame's quarter-
        // resolution rows (stacked plates) for ~35 frames after every view change.
        float n = historyDepth.b;
        alpha = max(alpha, (fresh ? 1.0 : 0.5) / (n + 1.0));
        alpha = max(alpha, saturate(motion * TemporalParams2.z));
        result = lerp(history, current, alpha);
    }

    // Representative view depth for the frame's TAA, which reprojects the composited image with the linear
    // depth (sky = infinitely far): where the clouds hide more than half of what is behind them — inside
    // fog where the near segment's transmittance reaches ½ (ln 2 / σ̄), otherwise the far cloud's depth.
    float rayLength = length(RayAt(uv));
    float4 near = tex2Dlod(NearMediumSampler, float4(uv, 0, 0));
    float nearT = exp(-near.a * min(sceneDepth * rayLength, NearDistance));
    float taaDepth = 1e9;
    if (nearT < 0.5)
        taaDepth = 0.6931 / max(near.a, 1e-6) / rayLength;
    else if (nearT * result.a < 0.5)
        taaDepth = currentDepth / rayLength;

    TemporalOut o;
    o.Color = Finite(result, 0.0, float4(65000.0, 65000.0, 65000.0, 1.0)); // rgb radiance, a transmittance
    // Accumulated sample count (fresh samples count 1, interpolated ones a quarter), reset with the history.
    float count = !valid ? 1.0 : supported ? min(historyDepth.b + (fresh ? 1.0 : 0.25), 64.0) : historyDepth.b;
    o.Depth = float4(currentDepth, sceneDepth, taaDepth, count);
    return o;
}

// ---- Pass 3b: near segment ------------------------------------------------------------------------------
// The cloud between the camera and min(scene, NearDistance) — what veils the aircraft when flying in or
// along a layer — must follow the full-resolution depth exactly, or silhouettes go blocky. It is marched at
// half resolution as a *medium*: mean extinction σ̄ and mean source radiance S over the texel's segment;
// the full-resolution pass then evaluates T = exp(−σ̄·d), L = S·(1 − T) at each pixel's own distance d.
// Sun light comes from the Beer shadow map (no light march).
float4 MarchSegment(float3 rd, float tEnd, float jitter)
{
    float b = rd.y * (EarthRadius + CameraAltitude);
    float mu = dot(rd, SunDirection);
    float3 phase = float3(CloudPhase(mu, 1.0),
                          CloudPhase(mu, OctaveParams.z) * OctaveParams.x * LightParams.z,
                          CloudPhase(mu, OctaveParams.z * OctaveParams.z) * OctaveParams.x * OctaveParams.x * LightParams.z);
    float3 L = 0.0;
    float T = 1.0;
    // Layers in altitude order along the ray (upward rays ascending, downward descending).
    bool upward = rd.y >= 0.0;
    [loop] for (float s = 0.0; s < LayerCount; s += 1.0)
    {
        Layer l = SelectLayer(upward ? s : LayerCount - 1.0 - s);
        float2 seg = ShellSegment(b, l.Geom.x, l.Geom.y);
        float t0 = max(seg.x, 0.0);
        float t1 = min(seg.y, tEnd);
        if (t1 > t0 && T > 0.01)
        {
            float ds = (t1 - t0) / NearParams.x;
            float t = t0 + ds * jitter;
            // The weather field varies over kilometres: one lookup for the whole (short) segment.
            float3 pm = rd * (0.5 * (t0 + t1));
            float w = Coverage(pm, saturate((AltitudeAt(pm) - l.Geom.x) * l.Geom.z), l);
            [loop] for (float n = 0.0; n < NearParams.x; n += 1.0)
            {
                if (T < 0.01)
                    break;
                float3 p = rd * t;
                float h = AltitudeAt(p);
                float hn = (h - l.Geom.x) * l.Geom.z;
                if (hn >= 0.0 && hn <= 1.0)
                {
                    float3 q = CloudPosition(p, h, hn, l);
                    float base = ShapeDensity(q, hn, w, l, 0.0);
                    if (base > 0.0)
                    {
                        float sigma = Contrast(Erode(base, q, hn, l, 1.0)) * l.Geom.w;
                        float tauL = -log(max(CloudShadow(p), 1e-4));
                        float ms = phase.x * exp(-tauL) + phase.y * exp(-OctaveParams.y * tauL)
                                 + phase.z * exp(-OctaveParams.y * OctaveParams.y * tauL);
                        float3 ambient = (SkyAmbient * lerp(0.3, 1.0, smoothstep(0.0, 1.0, hn))
                                          + GroundAmbient * (0.6 * (1.0 - hn))) * LightParams.x;
                        float e = exp(-sigma * ds);
                        L += (SunAt(h) * ms + ambient) * (T * (1.0 - e));
                        T *= e;
                    }
                }
                t += ds;
            }
        }
    }
    return float4(L, T);
}

// ---- Environment (image-based lighting) ----------------------------------------------------------------
// The clouds around the camera in every direction, into an octahedral map with the IBL's parameterisation
// (Lighting.fxh OctEncode; render-space y is the pole). EnvironmentLighting composites it over the clear sky
// before GGX prefiltering, so glossy paint, glass and water reflect the clouds instead of a cloudless sky.
// Coarse on purpose (NearParams.x steps per layer, sun visibility from the cloud shadow map): every texel is
// a degree or more and the prefilter blurs it further.
float4 EnvParams;   // x: longest ray, m

float3 EnvOctDecode(float2 uv)
{
    float2 p = uv * 2.0 - 1.0;
    float y = 1.0 - abs(p.x) - abs(p.y);
    if (y < 0.0)
        p = (1.0 - abs(p.yx)) * float2(p.x >= 0.0 ? 1.0 : -1.0, p.y >= 0.0 ? 1.0 : -1.0);
    return normalize(float3(p.x, y, p.y));
}

float4 PS_CloudEnvironment(VSOut i) : COLOR0
{
    float3 d = EnvOctDecode(i.Uv);
    float tEnd = EnvParams.x;
    if (CameraAltitude > GroundAltitude)
    {
        float2 g = SphereRoots(d.y * (EarthRadius + CameraAltitude), CameraAltitude, GroundAltitude);
        if (g.x <= g.y && g.x > 0.0)
            tEnd = min(tEnd, g.x);
    }
    float4 s = MarchSegment(d, tEnd, 0.5);
    return float4(s.rgb * LightParams.w, s.a);
}

technique CloudEnvironment
{
    pass P0
    {
        VertexShader = compile VS_SHADERMODEL VS_FullScreen();
        PixelShader = compile PS_SHADERMODEL PS_CloudEnvironment();
    }
}

// Half resolution (reconstruction grid): the near segment of this texel as a medium (S, σ̄).
float4 PS_NearMedium(VSOut i) : COLOR0
{
    float rayLength = length(i.Ray);
    float3 rd = i.Ray / rayLength;
    float d = min(SceneViewDepth(i.Uv) * rayLength, NearDistance);
    float jitter = frac(tex2Dlod(BlueNoiseSampler, float4(i.Uv * NearParams.zw, 0, 0)).r + NearJitterOffset);
    float4 seg = MarchSegment(rd, d, jitter);
    float opacity = 1.0 - seg.a;
    float sigmaMean = d > 1e-3 ? -log(max(seg.a, 1e-6)) / d : 0.0;
    return float4(opacity > 1e-4 ? seg.rgb / opacity : 0.0, sigmaMean);
}

// Near medium denoise: the near segment is marched with few jittered steps and has no history of its own, so on
// its own it is blue-noise speckle that the frame's TAA averages only slowly while the camera moves (the "sponge"
// texture of cumulus close to the aircraft). The medium (mean source S, mean extinction σ̄ over the segment) is
// smooth in space, so a separable 5-tap binomial blur removes most of the variance; taps whose segment length
// differs (a nearer surface cut them short: the aircraft's silhouette) are excluded.
float4 PS_NearBlur(VSOut i) : COLOR0
{
    float rayLength = length(i.Ray);
    float dc = min(SceneViewDepth(i.Uv) * rayLength, NearDistance);
    float4 sum = 0.0;
    float weight = 0.0;
    // Gaussian, σ = 2 texels over ±4 (9 taps per axis): the 5-tap binomial left the march noise as blotches
    // of a few texels that read as dust on every near cloud.
    [unroll] for (int k = -4; k <= 4; k++)
    {
        float2 uv = i.Uv + NearBlurStep * k;
        float d = min(SceneViewDepth(uv) * rayLength, NearDistance);
        float w = exp(-0.125 * k * k) * (abs(d - dc) <= 0.1 * dc + 1.0 ? 1.0 : 0.0);
        sum += tex2Dlod(NearBlurSampler, float4(uv, 0, 0)) * w;
        weight += w;
    }
    return sum / weight;
}

// Near medium accumulation: the denoised medium of this frame blended into the reprojected history. The
// medium is a property of the ray segment, so it is reprojected through the segment's midpoint (moving with
// the cloud field), and the history is kept only where the segment had the same length last frame (no
// surface cut it differently: aircraft silhouettes) and clipped to the neighbourhood of this frame's medium.
// Without it the near cloud was marched anew every frame with 8 jittered steps: a grain ("dust") over every
// cloud close to the aircraft that the spatial blur alone did not remove while flying.
float4 NearTemporalParams;   // x: history valid, y: weight of this frame, z: box widening (share of the range)

float4 PS_NearTemporal(VSOut i) : COLOR0
{
    float rayLength = length(i.Ray);
    float d = min(SceneViewDepth(i.Uv) * rayLength, NearDistance);
    float4 current = tex2Dlod(NearBlurSampler, float4(i.Uv, 0, 0));
    float4 lo = current, hi = current;
    [unroll] for (int k = 0; k < 4; k++)
    {
        float2 o = k == 0 ? float2(-1, 0) : k == 1 ? float2(1, 0) : k == 2 ? float2(0, -1) : float2(0, 1);
        float4 c = tex2Dlod(NearBlurSampler, float4(i.Uv + o * TargetSize.zw, 0, 0));
        lo = min(lo, c);
        hi = max(hi, c);
    }
    // Widened by a share of the neighbourhood's range only: a floor relative to the medium kept a stale veil
    // (the cloud just flown out of) where the fresh medium was thin, a wedge of fog over clear sky.
    float4 widen = (hi - lo) * NearTemporalParams.z;
    float3 world = i.Ray / rayLength * (0.5 * d) + CameraDelta - WindDelta;
    float4 wp = float4(world, 1.0);
    float4 prev = float4(dot(wp, PrevClipX), dot(wp, PrevClipY), 0.0, dot(wp, PrevClipW));
    float2 puv = prev.xy / max(prev.w, 1e-4) * float2(0.5, -0.5) + 0.5;
    float dPrev = min(tex2Dlod(HistoryDepthSampler, float4(puv, 0, 0)).g * rayLength, NearDistance);
    bool valid = NearTemporalParams.x > 0.5 && prev.w > 0.0 && all(puv >= 0.0) && all(puv <= 1.0)
                 && abs(dPrev - d) <= 0.1 * d + 2.0;
    if (!valid)
        return Finite(current, 0.0, 65000.0);
    float4 history = clamp(tex2Dlod(HistorySampler, float4(puv, 0, 0)), lo - widen, hi + widen);
    return Finite(lerp(history, current, NearTemporalParams.y), 0.0, 65000.0); // source radiance, extinction
}

technique NearTemporal
{
    pass P0
    {
        VertexShader = compile VS_SHADERMODEL VS_FullScreen();
        PixelShader = compile PS_SHADERMODEL PS_NearTemporal();
    }
}

technique NearBlur
{
    pass P0
    {
        VertexShader = compile VS_SHADERMODEL VS_FullScreen();
        PixelShader = compile PS_SHADERMODEL PS_NearBlur();
    }
}

// Depth-aware pick of the near medium among the four nearest half-resolution texels: a texel whose own
// segment was cut short by a nearer surface knows nothing beyond it.
float4 NearMediumAt(float2 uv, float sceneDepth, float rayLength, float d)
{
    float2 tc = uv * TargetSize.xy - 0.5;
    float2 t0 = floor(tc);
    float2 f = tc - t0;
    float4 medium = 0.0;
    float sumW = 0.0;
    float4 nearest = 0.0;
    float best = -1.0;
    [unroll] for (int k = 0; k < 4; k++)
    {
        float2 o = QuadOffset[k];
        float2 tuv = (t0 + o + 0.5) * TargetSize.zw;
        float g = tex2Dlod(HistoryDepthSampler, float4(tuv, 0, 0)).g;
        float4 m = tex2Dlod(NearMediumSampler, float4(tuv, 0, 0));
        float match = min(g, sceneDepth) * rayLength >= d - 1.0 ? 1.0 : DepthMatch(g, sceneDepth);
        float bil = (o.x > 0.5 ? f.x : 1.0 - f.x) * (o.y > 0.5 ? f.y : 1.0 - f.y);
        float w = (bil + 0.02) * match;
        medium += m * w;
        sumW += w;
        if (match > best)
        {
            best = match;
            nearest = m;
        }
    }
    return sumW > 1e-4 ? medium / sumW : nearest;
}

// ---- Pass 3: composite (full resolution) -----------------------------------------------------------------
// Depth-aware upsample of the far clouds: only reconstruction texels whose scene depth matches this
// pixel's may contribute, so a cloud sample from behind the aircraft never bleeds onto its silhouette.
float EdgeWeights(float2 uv, float sceneDepth, out float4 color)
{
    float2 tc = uv * TargetSize.xy - 0.5;
    float2 t0 = floor(tc);
    float2 f = tc - t0;
    float4 sum = 0.0;
    float sumW = 0.0;
    [unroll] for (int k = 0; k < 4; k++)
    {
        float2 o = QuadOffset[k];
        float2 tuv = (t0 + o + 0.5) * TargetSize.zw;
        float g = tex2Dlod(HistoryDepthSampler, float4(tuv, 0, 0)).g;
        float bil = (o.x > 0.5 ? f.x : 1.0 - f.x) * (o.y > 0.5 ? f.y : 1.0 - f.y);
        float w = (bil + 0.02) * DepthMatch(g, sceneDepth);
        sum += tex2Dlod(HistorySampler, float4(tuv, 0, 0)) * w;
        sumW += w;
    }
    color = sumW > 1e-4 ? sum / sumW : float4(0, 0, 0, 1);
    return sumW;
}

// True on pixels beyond NearDistance with no depth-matching reconstruction texel (thin silhouettes):
// their whole segment is marched at full resolution by the EdgeMarch pass instead.
bool IsEdge(float2 uv, float sceneDepth, float rayLength)
{
    if (sceneDepth * rayLength <= NearDistance)
        return false;
    float2 t0 = floor(uv * TargetSize.xy - 0.5);
    float match = 0.0;
    [unroll] for (int k = 0; k < 4; k++)
        match = max(match, DepthMatch(tex2Dlod(HistoryDepthSampler, float4((t0 + QuadOffset[k] + 0.5) * TargetSize.zw, 0, 0)).g, sceneDepth));
    return match < 0.1;
}

// Near medium evaluated at this pixel's exact distance (crisp silhouettes) over the depth-aware far clouds.
float4 PS_Composite(VSOut i) : COLOR0
{
    float sceneDepth = SceneViewDepth(i.Uv);
    float rayLength = length(i.Ray);
    float distance = sceneDepth * rayLength;
    float d = min(distance, NearDistance);
    bool beyond = distance > NearDistance;
    // One pass over the four nearest reconstruction texels: far clouds (depth-matched), near medium
    // (texels whose segment covers d), and the edge test.
    float2 tc = i.Uv * TargetSize.xy - 0.5;
    float2 t0 = floor(tc);
    float4 g;
    g.x = tex2Dlod(HistoryDepthSampler, float4((t0 + 0.5) * TargetSize.zw, 0, 0)).g;
    g.y = tex2Dlod(HistoryDepthSampler, float4((t0 + float2(1.5, 0.5)) * TargetSize.zw, 0, 0)).g;
    g.z = tex2Dlod(HistoryDepthSampler, float4((t0 + float2(0.5, 1.5)) * TargetSize.zw, 0, 0)).g;
    g.w = tex2Dlod(HistoryDepthSampler, float4((t0 + 1.5) * TargetSize.zw, 0, 0)).g;
    float maxMatch = max(max(DepthMatch(g.x, sceneDepth), DepthMatch(g.y, sceneDepth)),
                         max(DepthMatch(g.z, sceneDepth), DepthMatch(g.w, sceneDepth)));
    // Edge pixels (beyond the near segment, no texel at their depth) are marched by the EdgeMarch pass.
    if (beyond && maxMatch < 0.1)
        return float4(0, 0, 0, 1);
    float2 f = tc - t0;
    float4 far = 0.0, medium = 0.0, nearestMedium = 0.0;
    float farW = 0.0, mediumW = 0.0, bestMatch = -1.0;
    [unroll] for (int k = 0; k < 4; k++)
    {
        float2 o = QuadOffset[k];
        float2 tuv = (t0 + o + 0.5) * TargetSize.zw;
        float bil = (o.x > 0.5 ? f.x : 1.0 - f.x) * (o.y > 0.5 ? f.y : 1.0 - f.y) + 0.02;
        float match = DepthMatch(g[k], sceneDepth);
        far += tex2Dlod(HistorySampler, float4(tuv, 0, 0)) * (bil * match);
        farW += bil * match;
        float4 m = tex2Dlod(NearMediumSampler, float4(tuv, 0, 0));
        float covers = min(g[k], sceneDepth) * rayLength >= d - 1.0 ? 1.0 : match;
        medium += m * (bil * covers);
        mediumW += bil * covers;
        if (covers > bestMatch)
        {
            bestMatch = covers;
            nearestMedium = m;
        }
    }
    far = beyond && farW > 1e-4 ? far / farW : float4(0, 0, 0, 1);
    medium = mediumW > 1e-4 ? medium / mediumW : nearestMedium;
    float T = exp(-medium.a * d);
    return float4(medium.rgb * (1.0 - T) + T * far.rgb, T * far.a);
}

// Edge pixels only (others discarded): the whole segment up to the surface, marched at full resolution.
float4 PS_EdgeMarch(VSOut i) : COLOR0
{
    float sceneDepth = SceneViewDepth(i.Uv);
    float rayLength = length(i.Ray);
    clip(IsEdge(i.Uv, sceneDepth, rayLength) ? 1.0 : -1.0);
    float jitter = frac(tex2Dlod(BlueNoiseSampler, float4(i.Uv * NearParams.zw, 0, 0)).r + NearJitterOffset);
    float3 rd = i.Ray / rayLength;
    float b = rd.y * (EarthRadius + CameraAltitude);
    return MarchSegment(rd, min(min(sceneDepth * rayLength, NearParams.y), RayLimit(rd, b, rayLength, i.Uv)), jitter);
}

// Lowers the frame's linear depth to the clouds' TAA depth (blend Min keeps whichever is nearer).
float4 PS_DepthMerge(VSOut i) : COLOR0
{
    return float4(tex2Dlod(HistoryDepthSampler, float4(i.Uv, 0, 0)).b, 0, 0, 1);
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
                float sigma = Contrast(ShapeDensity(CloudPosition(p, h, hn, l), hn, Coverage(p, hn, l), l, 2.5)) * l.Geom.w;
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

// Cloud shadow on the opaque scene, reconstructed from the linear depth (multiplicative blend, Zero /
// SrcColor): only the direct-sun share of the radiance is removed (RenderContext.ShadowFactor). Interim
// until the terrain/aircraft shaders call CloudShadow() themselves with the right normal.
float4 PS_SceneShadow(VSOut i) : COLOR0
{
    float viewDepth = tex2Dlod(SceneDepthSampler, float4(i.Uv, 0, 0)).r;
    if (viewDepth > 1.0e8)
        return 1.0;
    float shadow = CloudShadow(i.Ray * viewDepth);
    return float4(lerp(ShadowFactor, 1.0, shadow), 1.0);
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

technique Composite
{
    pass P0
    {
        VertexShader = compile VS_SHADERMODEL VS_FullScreen();
        PixelShader = compile PS_SHADERMODEL PS_Composite();
    }
}

technique EdgeMarch
{
    pass P0
    {
        VertexShader = compile VS_SHADERMODEL VS_FullScreen();
        PixelShader = compile PS_SHADERMODEL PS_EdgeMarch();
    }
}

technique DepthMerge
{
    pass P0
    {
        VertexShader = compile VS_SHADERMODEL VS_FullScreen();
        PixelShader = compile PS_SHADERMODEL PS_DepthMerge();
    }
}

technique NearMedium
{
    pass P0
    {
        VertexShader = compile VS_SHADERMODEL VS_FullScreen();
        PixelShader = compile PS_SHADERMODEL PS_NearMedium();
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

technique SceneShadow
{
    pass P0
    {
        VertexShader = compile VS_SHADERMODEL VS_FullScreen();
        PixelShader = compile PS_SHADERMODEL PS_SceneShadow();
    }
}
