// Volumetric clouds (Engine/Graphics/Clouds/CloudRenderer.cs; research 14 N1): one march per half-resolution texel through
// every layer up to the farthest surface of its screen block, one history, a full-resolution composite at each pixel's
// own depth from the transmittance function the march stores (CloudNodes.hlsli); the sun's transmittance cascades
// (CloudShadow.hlsli), the column map of the diffuse light (CloudColumn.hlsli) and the discs' transmittance.
//
// References
//  - A. Schneider, N. Vos, "The Real-time Volumetric Cloudscapes of Horizon Zero Dawn", SIGGRAPH 2015 Advances
//    (Perlin-Worley shape + Worley detail noise, weather map, height gradients per type, Beer-Powder, cone light
//    samples, temporal reprojection).
//  - A. Schneider, "Nubis: Authoring Real-Time Volumetric Cloudscapes with the Decima Engine", SIGGRAPH 2017 Advances
//    (coverage remap, anvil bias, ambient, powder only away from the sun).
//  - A. Schneider, "Nubis, Evolved", SIGGRAPH 2022 Advances (flying through clouds, adaptive steps).
//  - S. Hillaire, "Physically Based Sky, Atmosphere and Cloud Rendering in Frostbite", SIGGRAPH 2016 (energy-conserving
//    integration, multiple-scattering octaves, cloud shadow map).
//  - J. Jendersie, E. d'Eon, "An Approximate Mie Scattering Function for Fog and Cloud Rendering", SIGGRAPH 2023 Talks
//    (HG + Draine phase function fitted to the droplet diameter).
//
// Render space is Y-up (x east, z south), camera-relative. Rays interpolated from the frustum corners have a forward
// component of 1, so |ray| converts view depth into distance along the ray. Earth curvature is included (spherical
// shells around the planet centre). Lighting is photometric and pre-exposed like the rest of the HDR scene.
#include "../Core/Common.hlsli"
#include "../Core/Frame.hlsli"
#include "../Atmosphere/SkyDecl.hlsli"
#include "../Atmosphere/CloudShadowDecl.hlsli"
#include "../Atmosphere/CloudColumnDecl.hlsli"
#include "../Atmosphere/CloudNodes.hlsli"
#include "../Core/Hash.hlsli"

static const float EarthRadius = 6360000.0;
static const float LargeScale = 0.1731;          // CloudWeatherMap.LargeScale
static const float LargeScaleAmplitude = 0.35;   // CloudWeatherMap.LargeScaleAmplitude
static const uint MaxLayers = 4;                  // CloudLayers.MaxVolumetric

// One cbuffer, read by both stages.
cbuffer CloudConstants : register(b0)
{
    FRAME_CONSTANTS
    SKY_CONSTANTS
    CLOUD_SHADOW_CONSTANTS
    CLOUD_COLUMN_CONSTANTS
    // ---- Frame
    float3 CornerTopLeft;        // view rays through the screen corners
    float GroundAltitude;        // m MSL (analytic ground sphere: clouds end there)
    float3 CornerTopRight;
    float MaxDistance;           // m: the march ends there (the horizon, or where the haze lets nothing through)
    float3 CornerBottomLeft;
    float UseSceneDepth;         // 1 when SceneDepthTexture holds linear view depth (m)
    float3 CornerBottomRight;
    float FootprintAngle;        // angle covered by one march texel, rad (noise LOD)
    float4 MarchGrid;            // xy march and history size (texels), zw 1/size
    float4 BlockGrid;            // xy the scheduled march's size (one texel per 2×2 block; the history's with a stride of 1), zw 1/size
    float4 SceneGrid;            // xy scene (linear depth) size (pixels), zw 1/size
    float4 Schedule;             // xy this frame's texel of each block, z texels per block (1: every texel every frame; negative: no extra march this frame), w every-frame distance (m)
    float4 BlockDims;            // xy a scheduled block's size in history texels (4×2, 2×2 or 1×1), zw 1/xy
    float2 MarchJitter;          // this frame's offset of the march rays inside their texel (texels, ±0.5)
    float2 BlueNoiseScale;       // march target size / 64
    float4 MarchParams;          // x blue-noise temporal offset, y steps per layer, z min step (m), w max step growth with distance
    // ---- Lighting
    float4 LightParams;          // x powder strength, y scale of the scattering octaves 1–2, z slab distance (m), w unused
    float4 OctaveParams;         // scattering octaves (Wrenninge 2017): x a (weight), y b (extinction), z c (anisotropy)
    float DensityContrast;       // the remapped noise density is scaled by it before saturating (Contrast)
    float LayerCount;
    float4 SunLutParams;         // x 1/max altitude (m), y scale to lux · PreExposure (0: no sun on any cloud), zw texel scale/offset of the table
    // ---- All layers
    float4 LayerGeom[MaxLayers];     // base, top (m MSL), 1/thickness, sigma max
    float4 LayerProfile[MaxLayers];  // smoothstep profile a, b, c, d
    float4 LayerShape[MaxLayers];    // erosion, cellularity, anvil, layer coverage (oktas/8)
    float4 LayerWeather[MaxLayers];  // 1/tile size (m), field median, field gain, 1/shape scale (m)
    float4 LayerWeatherUv[MaxLayers]; // xy small-scale uv at the camera, zw large-scale uv at the camera
    float4 LayerHex[MaxLayers];      // xy the camera in the skewed tiling grid of the shape noise (modulo 1024), z seed
    float4 LayerDetail[MaxLayers];   // xyz rotated detail noise coordinate at the camera, w 1/detail scale (m)
    float4 LayerWarp[MaxLayers];     // xy wind shear of the top (render x/z, m), zw curl uv at the camera
    float4 LayerPhase[MaxLayers];    // HG + Draine for the layer's droplet diameter: x g_HG, y g_D, z alpha, w w_D
    float4 LayerKind[MaxLayers];     // x 1 = stratiform: a slab beyond LightParams.z (N1 decision 7)
    // ---- Shape modelling
    float4 WarpParams;           // x curl warp amplitude (fraction of shape tile), y shape tile / curl tile, w curl change over the layer height
    float BaseCloudMean;         // mean base-cloud value of the shape volume (CloudNoise.BaseCloudMean)
    float4 CoverageThresholds[16]; // base-cloud threshold for coverage w = i/63 (CloudNoise.CoverageThresholds)
    // ---- Cirrus sheet
    float4 CirrusGeom;           // x altitude (m MSL), y vertical optical depth at full cover, z 1/scale (m), w coverage
    float4 CirrusUv;             // xy uv at the camera, zw streak direction (cos, sin)
    float4 CirrusStyle;          // genus: x along-wind frequency (Ci 1, Cs 3), y contrast (Ci 1, Cs 0.25 veil), z cells (Cc 1), w 22° halo (Cs 1)
    // ---- Reconstruction and composite
    float4x4 PreviousViewProjection;   // previous frame's view · projection (rotation only, camera-relative)
    float3 CameraDelta;          // current camera − previous camera, m
    float3 WindDelta;            // displacement of the cloud field since the previous frame (wind advection), m
    float4 TemporalParams;       // x history valid, y blend of a fresh sample at its visit, z clip box width (sigmas), w unused
    float4 ColumnSky;            // rgb clear sky's diffuse irradiance on a horizontal plane above the layers, a ground albedo (PS_Column)
    // ---- Transmittance cascades being built (CloudShadowCascades; the CloudShadow* constants are the finished ones)
    float3 ShadowRight;          // the cascades' axes across the sun
    float3 ShadowUp;
    float3 ShadowSun;            // towards the sun the cascades are built for
    float4 ShadowNear;           // xyz near cascade's centre, camera-relative (m), w its width (m)
    float4 ShadowFar;            // xyz far cascade's centre, camera-relative (m), w its width (m)
    float4 ShadowParams;         // x near texels per side, y far texels per side, z near / w far march steps per layer
};

// Textures. Each pass reads its own group, and the groups share registers (a register is bound per pixel shader):
//   march:          noise volumes 0, 1, 4, curl 3, weather 5, blue noise 6, sun table 7, scene depth 8, previous span 9;
//   reconstruction: this frame's extra march 0–3, the previous history 4–7, the scheduled march 8, 9, 13, 10;
//   composite:      the history 0–2, scene depth 8.
Texture3D<float4> ShapeTexture : register(t0);
Texture3D<float4> ShapeLowTexture : register(t1);
Texture2D<float4> CurlTexture : register(t3);
Texture3D<float4> DetailTexture : register(t4);
Texture2D<float4> WeatherTexture : register(t5);
Texture2D<float4> BlueNoiseTexture : register(t6);
Texture2D<float4> SunLutTexture : register(t7);
Texture2D<float4> SceneDepthTexture : register(t8);
Texture2D<float4> PreviousSpanTexture : register(t9);
Texture2D<float4> FreshColorTexture : register(t0);
Texture2D<float4> FreshNodesTexture : register(t1);
Texture2D<float4> FreshSpanTexture : register(t2);
Texture2D<float4> FreshAgeTexture : register(t3);
Texture2D<float4> HistoryColorTexture : register(t4);
Texture2D<float4> HistoryNodesTexture : register(t5);
Texture2D<float4> HistorySpanTexture : register(t6);
Texture2D<float4> HistoryAgeTexture : register(t7);
Texture2D<float4> ScheduledColorTexture : register(t8);
Texture2D<float4> ScheduledNodesTexture : register(t9);
Texture2D<float4> ScheduledSpanTexture : register(t13);
Texture2D<float4> ScheduledAgeTexture : register(t10);
Texture2D<float4> CloudColorTexture : register(t0);
Texture2D<float4> CloudNodesTexture : register(t1);
Texture2D<float4> CloudSpanTexture : register(t2);
SamplerState ShapeSampler : register(s0) = sampler_state { Texture = (ShapeTexture); MinFilter = Linear; MagFilter = Linear; MipFilter = None; AddressU = Wrap; AddressV = Wrap; AddressW = Wrap; };
SamplerState ShapeLowSampler : register(s1) = sampler_state { Texture = (ShapeLowTexture); MinFilter = Linear; MagFilter = Linear; MipFilter = None; AddressU = Wrap; AddressV = Wrap; AddressW = Wrap; };
SamplerState CurlSampler : register(s3) = sampler_state { Texture = (CurlTexture); MinFilter = Linear; MagFilter = Linear; MipFilter = None; AddressU = Wrap; AddressV = Wrap; };
SamplerState DetailSampler : register(s4) = sampler_state { Texture = (DetailTexture); MinFilter = Linear; MagFilter = Linear; MipFilter = None; AddressU = Wrap; AddressV = Wrap; AddressW = Wrap; };
SamplerState WeatherSampler : register(s5) = sampler_state { Texture = (WeatherTexture); MinFilter = Linear; MagFilter = Linear; MipFilter = None; AddressU = Wrap; AddressV = Wrap; };
SamplerState BlueNoiseSampler : register(s6) = sampler_state { Texture = (BlueNoiseTexture); MinFilter = Point; MagFilter = Point; MipFilter = None; AddressU = Wrap; AddressV = Wrap; };
SamplerState SunLutSampler : register(s7) = sampler_state { Texture = (SunLutTexture); MinFilter = Linear; MagFilter = Linear; MipFilter = None; AddressU = Clamp; AddressV = Clamp; };
SamplerState SceneDepthSampler : register(s8) = sampler_state { Texture = (SceneDepthTexture); MinFilter = Point; MagFilter = Point; MipFilter = None; AddressU = Clamp; AddressV = Clamp; };
SamplerState PreviousSpanSampler : register(s9) = sampler_state { Texture = (PreviousSpanTexture); MinFilter = Point; MagFilter = Point; MipFilter = None; AddressU = Clamp; AddressV = Clamp; };
SamplerState FreshColorSampler : register(s0) = sampler_state { Texture = (FreshColorTexture); MinFilter = Point; MagFilter = Point; MipFilter = None; AddressU = Clamp; AddressV = Clamp; };
SamplerState FreshNodesSampler : register(s1) = sampler_state { Texture = (FreshNodesTexture); MinFilter = Point; MagFilter = Point; MipFilter = None; AddressU = Clamp; AddressV = Clamp; };
SamplerState FreshSpanSampler : register(s2) = sampler_state { Texture = (FreshSpanTexture); MinFilter = Point; MagFilter = Point; MipFilter = None; AddressU = Clamp; AddressV = Clamp; };
SamplerState FreshAgeSampler : register(s3) = sampler_state { Texture = (FreshAgeTexture); MinFilter = Point; MagFilter = Point; MipFilter = None; AddressU = Clamp; AddressV = Clamp; };
SamplerState HistoryColorSampler : register(s4) = sampler_state { Texture = (HistoryColorTexture); MinFilter = Linear; MagFilter = Linear; MipFilter = None; AddressU = Clamp; AddressV = Clamp; };
// The transmittance function and the span are read at the nearest texel: distances do not blend across a silhouette (a
// blend of the flight deck at 2 m and a cloud at 3 km made a cloud at 0.5 km, marched every frame along every window edge).
SamplerState HistoryNodesSampler : register(s5) = sampler_state { Texture = (HistoryNodesTexture); MinFilter = Point; MagFilter = Point; MipFilter = None; AddressU = Clamp; AddressV = Clamp; };
SamplerState HistorySpanSampler : register(s6) = sampler_state { Texture = (HistorySpanTexture); MinFilter = Point; MagFilter = Point; MipFilter = None; AddressU = Clamp; AddressV = Clamp; };
SamplerState ScheduledColorSampler : register(s8) = sampler_state { Texture = (ScheduledColorTexture); MinFilter = Point; MagFilter = Point; MipFilter = None; AddressU = Clamp; AddressV = Clamp; };
SamplerState ScheduledNodesSampler : register(s9) = sampler_state { Texture = (ScheduledNodesTexture); MinFilter = Point; MagFilter = Point; MipFilter = None; AddressU = Clamp; AddressV = Clamp; };
SamplerState ScheduledSpanSampler : register(s13) = sampler_state { Texture = (ScheduledSpanTexture); MinFilter = Point; MagFilter = Point; MipFilter = None; AddressU = Clamp; AddressV = Clamp; };
SamplerState ScheduledAgeSampler : register(s10) = sampler_state { Texture = (ScheduledAgeTexture); MinFilter = Point; MagFilter = Point; MipFilter = None; AddressU = Clamp; AddressV = Clamp; };
SamplerState HistoryAgeSampler : register(s7) = sampler_state { Texture = (HistoryAgeTexture); MinFilter = Point; MagFilter = Point; MipFilter = None; AddressU = Clamp; AddressV = Clamp; };
SamplerState CloudColorSampler : register(s0) = sampler_state { Texture = (CloudColorTexture); MinFilter = Point; MagFilter = Point; MipFilter = None; AddressU = Clamp; AddressV = Clamp; };
SamplerState CloudNodesSampler : register(s1) = sampler_state { Texture = (CloudNodesTexture); MinFilter = Point; MagFilter = Point; MipFilter = None; AddressU = Clamp; AddressV = Clamp; };
SamplerState CloudSpanSampler : register(s2) = sampler_state { Texture = (CloudSpanTexture); MinFilter = Point; MagFilter = Point; MipFilter = None; AddressU = Clamp; AddressV = Clamp; };
CLOUD_SHADOW_RESOURCES(10)
SKY_RESOURCES(11)
CLOUD_COLUMN_RESOURCES(12, 14, 15)

#include "../Atmosphere/Sky.hlsli"
#include "../Atmosphere/CloudShadow.hlsli"
#include "../Atmosphere/Transmittance.hlsli"
#include "../Atmosphere/CloudColumn.hlsli"

// ---- Full-screen triangle -----------------------------------------------------------------------------------------
struct RayIn
{
    float4 Position : POSITION0;
    float2 Uv : TEXCOORD0;
};

struct RayOut
{
    float4 Position : SV_Position;
    float2 Uv : TEXCOORD0;
    float3 Ray : TEXCOORD1;
};

float3 RayAt(float2 uv)
{
    return lerp(lerp(CornerTopLeft, CornerTopRight, uv.x), lerp(CornerBottomLeft, CornerBottomRight, uv.x), uv.y);
}

RayOut VS_Ray(RayIn i)
{
    RayOut o;
    o.Position = float4(i.Position.xy, 0.0, 1.0);
    o.Uv = i.Uv;
    o.Ray = RayAt(o.Uv);
    return o;
}

// ---- Geometry helpers ---------------------------------------------------------------------------------------------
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

// Intersections of a ray starting at altitude h0, with b = dir · (origin − planet centre), and the sphere at altitude
// hs. Numerically stable: c is formed as a product of small factors and the small root as c / q, so there is no
// b² − c cancellation at planetary radii in fp32. Returns (near, far); near > far means no intersection.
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

// Distance interval of a ray from the camera inside the shell [hb, ht] (first segment only; the ground ends the ray
// before any second one). Returns (t0, t1); t1 <= t0 when the ray misses the shell.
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

// ---- Layer parameters ---------------------------------------------------------------------------------------------
struct Layer
{
    float4 Geom;
    float4 Profile;
    float4 Shape;
    float4 Weather;
    float4 WeatherUv;
    float4 Hex;
    float4 Detail;
    float4 Warp;
    float4 Phase;
};

Layer SelectLayer(uint k)
{
    Layer l;
    l.Geom = LayerGeom[k];
    l.Profile = LayerProfile[k];
    l.Shape = LayerShape[k];
    l.Weather = LayerWeather[k];
    l.WeatherUv = LayerWeatherUv[k];
    l.Hex = LayerHex[k];
    l.Detail = LayerDetail[k];
    l.Warp = LayerWarp[k];
    l.Phase = LayerPhase[k];
    return l;
}

// ---- Density ------------------------------------------------------------------------------------------------------
// Individual clouds come from the 3D Perlin-Worley noise, not from the weather map: the map only sets the local cloud
// fraction w (clusters and clear areas), and the noise threshold is calibrated so that a fraction w of the area is
// covered (CoverageThresholds). Cloud walls therefore vary with height through the 3D noise, the curl warp and the
// shear, instead of being a 2D footprint extruded vertically.

// Noise-frame rotations (CloudNoise.ShapeRotation / DetailRotation): the vertical maps onto a lattice diagonal, so
// trilinear texel planes never line up with altitude (terraced contour lines on smooth tops otherwise).
static const float3x3 ShapeRotation = float3x3(0.808712, 0.57735, 0.112481,
                                               -0.306944, 0.57735, -0.756606,
                                               -0.501768, 0.57735, 0.644124);
static const float3x3 DetailRotation = float3x3(0.007346, -0.57735, 0.816464,
                                                0.710751, 0.57735, 0.40187,
                                                -0.703405, 0.57735, 0.414593);

// Large-scale cloudiness (channel B at LargeScale: features of hundreds of kilometres). A ray's march reads it once,
// at the middle of its segment through the layer, and passes it to Coverage (one weather fetch per sample, not two).
float LargeAt(float3 p, Layer l)
{
    float2 xy = float2(p.x, -p.z) * l.Weather.x;
    return WeatherTexture.SampleLevel(WeatherSampler, xy * LargeScale + l.WeatherUv.zw, 0).b;
}

// Local cloud fraction w: the same expression as CloudLayers.LocalCoverage on the CPU (`large` = LargeAt, which
// varies by well under 1 % across a ray's segment).
float Coverage(float3 p, float hn, Layer l, float large)
{
    float2 xy = float2(p.x, -p.z) * l.Weather.x;
    float2 rg = WeatherTexture.SampleLevel(WeatherSampler, xy + l.WeatherUv.xy, 0).rg;
    float field = lerp(rg.r, rg.g, l.Shape.y) + (large - 0.5) * LargeScaleAmplitude;
    float w = saturate(l.Shape.w + (field - l.Weather.y) * l.Weather.z);
    // Anvil bias (Nubis 2015): coverage spreads out towards the top of deep convection.
    return pow(max(w, 1e-4), 1.0 - l.Shape.z * 0.7 * smoothstep(0.6, 0.95, hn));
}

float HeightProfile(float hn, float4 abcd)
{
    return smoothstep(abcd.x, abcd.y, hn) * (1.0 - smoothstep(abcd.z, abcd.w, hn));
}

// Warped sample position (camera-relative x/z, absolute altitude in y): divergence-free curl noise whose lookup slides
// with height bends the cloud sides into bulges, and the wind shear leans the tops downwind.
float3 CloudPosition(float3 p, float h, float hn, Layer l)
{
    float2 uv = p.xz * (l.Weather.w * WarpParams.y) + l.Warp.zw + hn * float2(0.37, 0.61) * WarpParams.w;
    float2 curl = CurlTexture.SampleLevel(CurlSampler, uv, 0).rg * 2.0 - 1.0;
    float amplitude = WarpParams.x / l.Weather.w * (0.4 + 0.6 * saturate(hn * 2.0));
    return float3(p.x + curl.x * amplitude + l.Warp.x * hn, h, p.z + curl.y * amplitude + l.Warp.y * hn);
}

// lod < 1 reads the full 128³ volume, > 2 the 32³ one, and the band in between blends both.
float4 ShapeNoise(float3 c, float lod)
{
    if (lod < 1.0)
        return ShapeTexture.SampleLevel(ShapeSampler, c, 0);
    if (lod > 2.0)
        return ShapeLowTexture.SampleLevel(ShapeLowSampler, c, 0);
    return lerp(ShapeTexture.SampleLevel(ShapeSampler, c, 0), ShapeLowTexture.SampleLevel(ShapeLowSampler, c, 0), lod - 1.0);
}

// Non-repeating base-cloud field (Heitz & Neyret 2018, "High-Performance By-Example Noise using a
// Histogram-Preserving Blending Operator"; Mikkelsen 2022, "Practical Real-Time Hex-Tiling"). A horizontal slice of the
// tileable volume repeats exactly: the vertical sits on the lattice diagonal (ShapeRotation), so the plane holds the
// lattice vectors (1,−1,0) and (0,1,−1), and the field showed rows and columns of identical clouds every √2 tiles
// towards the horizon. Instead, each vertex of a triangle grid one tile apart reads the volume at its own random
// offset (also along the diagonal, i.e. through other horizontal slices: other clouds, not the same ones shifted).
// Every point blends the two vertices that matter most, weighted by (b − b_min)^16 of its barycentric coordinates b:
// continuous everywhere (the weight of a vertex reaches zero exactly where it stops being one of the two), one copy
// over most of the area. Both copies are always read, without branches (a branch per copy cost more than the fetch).
// The blend keeps the mean and variance of the base value, so the
// coverage calibration (CoverageThresholds) still holds where copies overlap.

// The copies covering one point: weights of the dominant and minor copy (sum 1), the variance gain, and the point's
// noise coordinate in each.
static const float TilingDeadZone = 0.03;

struct ShapeTiling
{
    float2 Weight;
    float Gain;            // 1 / sqrt(Σ w²): restores the variance the blend averages away
    float3 Coord0;
    float3 Coord1;
};

ShapeTiling TilingAt(float3 q, Layer l)
{
    // Skewed coordinates of the triangle grid (Heitz & Neyret 2018, TriangleGrid); Hex.xy is the drifted camera in
    // them, modulo the 1024-vertex period of the hash.
    float2 g = q.xz * l.Weather.w;
    float2 skewed = float2(g.x - 0.57735027 * g.y, 1.15470054 * g.y) + l.Hex.xy;
    float2 cell = floor(skewed);
    float2 f = skewed - cell;
    float fz = 1.0 - f.x - f.y;
    bool upper = fz < 0.0;
    float s = upper ? 1.0 : 0.0;
    float s2 = 2.0 * s - 1.0;
    float3 b = max(float3(-fz * s2, s - f.y * s2, s - f.x * s2), 0.0);
    // Noise coordinate of the point relative to the cell corner; each vertex subtracts its corner's (constant) image
    // R·skew⁻¹(corner) and adds its random offset. Corners: (1,1) → (1.5, 0, 0.866), (1,0) → (1, 0, 0),
    // (0,1) → (0.5, 0, 0.866).
    float3 c0 = mul(ShapeRotation, float3(f.x + 0.5 * f.y, q.y * l.Weather.w, 0.8660254 * f.y));
    float2 key = cell - 1024.0 * floor(cell * (1.0 / 1024.0)) + l.Hex.z * 1031.0;
    float3 k11 = ShapeRotation._m00_m10_m20 * 1.5 + ShapeRotation._m02_m12_m22 * 0.8660254;
    float3 k10 = ShapeRotation._m00_m10_m20;
    float3 k01 = ShapeRotation._m00_m10_m20 * 0.5 + ShapeRotation._m02_m12_m22 * 0.8660254;
    float3 kx = upper ? k11 : 0.0, ky = upper ? k10 : k01, kz = upper ? k01 : k10;
    float2 ox = s, oy = float2(s, 1.0 - s), oz = float2(1.0 - s, s);
    // Order the vertices: dominant (largest b), minor (second), dropped (smallest).
    bool xFirst = b.x >= b.y && b.x >= b.z;
    bool yFirst = !xFirst && b.y >= b.z;
    float3 o = xFirst ? b : (yFirst ? b.yxz : b.zxy);          // o.x dominant, o.yz the other two in fixed order
    bool ySecond = o.y >= o.z;
    float2 w = max(float2(o.x, ySecond ? o.y : o.z) - (ySecond ? o.z : o.y), 0.0);
    w *= w;
    w *= w;
    w *= w;
    w *= w;                                                   // (b − b_min)^16
    w /= max(w.x + w.y, 1e-30);
    w.x = w.x + w.y > 0.0 ? w.x : 1.0;                        // the centroid itself: one copy
    // A dead zone below 3 %: (w − ε)/(1 − 2ε) keeps the sum at 1 and the two weights equal where the copies swap.
    w = saturate((w - TilingDeadZone) / (1.0 - 2.0 * TilingDeadZone));
    ShapeTiling t;
    t.Weight = w;
    t.Gain = rsqrt(dot(w, w));
    float3 kA = xFirst ? ky : kx, kB = xFirst || yFirst ? kz : ky;   // the two non-dominant vertices, fixed order
    float2 oA = xFirst ? oy : ox, oB = xFirst || yFirst ? oz : oy;
    t.Coord0 = c0 - (xFirst ? kx : (yFirst ? ky : kz)) + Hash32(key + (xFirst ? ox : (yFirst ? oy : oz)));
    t.Coord1 = c0 - (ySecond ? kA : kB) + Hash32(key + (ySecond ? oA : oB));
    return t;
}

// Noise coordinate of the minor copy at `delta`: where it has no weight, every lane reads the same texel (a cache
// hit) instead of a random one, so the branch-free second fetch costs little outside the overlap zones.
float3 MinorCoord(ShapeTiling t, float3 delta)
{
    return t.Weight.y > 0.0 ? t.Coord1 + delta : 0.0;
}

float CopyBase(float3 c, float lod)
{
    float4 n = ShapeNoise(c, lod);
    float fbm = dot(n.gba, float3(0.625, 0.25, 0.125));
    return saturate(Remap(n.r, fbm - 1.0, 1.0, 0.0, 1.0));
}

// Blended base-cloud value at noise-space displacement `delta` from the point the tiling was built for (the light
// march and the surface probes read through the copies of the point they belong to: no grid rebuilt per sample).
float TiledBase(ShapeTiling t, float3 delta, float lod)
{
    float mean = BaseCloudMean;
    float sum = t.Weight.x * (CopyBase(t.Coord0 + delta, lod) - mean) + t.Weight.y * (CopyBase(MinorCoord(t, delta), lod) - mean);
    return saturate(mean + sum * t.Gain);
}

// Noise-space displacement of a world-space one (render x/z, altitude in y; metres).
float3 NoiseDelta(float3 shift, Layer l)
{
    return mul(ShapeRotation, shift) * l.Weather.w;
}

// Low-frequency shape (Schneider & Vos 2015): Perlin-Worley dilated by Worley fbm (TiledBase), times the type's height
// gradient, then the coverage remap with the calibrated threshold. Density also grows with height (Nubis 2017): soft
// bases.
float CoverageThreshold(float w)
{
    float x = saturate(w) * 63.0;
    uint i = min((uint)x, 62u);
    float a = CoverageThresholds[i >> 2][i & 3u];
    float b = CoverageThresholds[(i + 1) >> 2][(i + 1) & 3u];
    return lerp(a, b, x - i);
}

// Base value at or below which the density is zero at height hn (≥ 1: no cloud possible, nothing to read).
float EmptyBelow(float hn, float threshold, Layer l)
{
    return threshold / max(HeightProfile(hn, l.Profile), 1e-6);
}

float TiledDensity(ShapeTiling t, float3 delta, float lod, float hn, float threshold, Layer l)
{
    float emptyBelow = EmptyBelow(hn, threshold, l);
    [branch] if (emptyBelow >= 1.0)
        return 0.0;
    float base = TiledBase(t, delta, lod) * HeightProfile(hn, l.Profile);
    float density = saturate((base - threshold) / max(1.0 - threshold, 1e-3));
    return density * lerp(0.45, 1.0, smoothstep(0.0, 0.35, hn));
}

float ShapeDensity(float3 q, float hn, float w, Layer l, float lod)
{
    float threshold = CoverageThreshold(w);
    [branch] if (EmptyBelow(hn, threshold, l) >= 1.0)
        return 0.0;
    return TiledDensity(TilingAt(q, l), 0.0, lod, hn, threshold, l);
}

// High-frequency Worley erosion of the edges: fbm (wispy) at the base, inverted fbm (billowy) higher up (HZD 2015);
// strongest towards the top (cauliflower) and weakest at the base. A cumulus base is the flat condensation level
// (photographs: smooth, dark, level bases). Eroded hardest there, the density ramp at the base broke into thin
// layered sheets, and the sunlight through them drew fine parallel bands on near bases seen from below (research
// 08 §9.5).
float Erode(float density, float3 q, float hn, Layer l, float fade)
{
    float3 c = mul(DetailRotation, q) * l.Detail.w + l.Detail.xyz;
    float3 d = DetailTexture.SampleLevel(DetailSampler, c, 0).rgb;
    float hf = dot(d, float3(0.625, 0.25, 0.125));
    hf = lerp(hf, 1.0 - hf, saturate(hn * 4.0));
    float strength = fade * l.Shape.x * (1.0 - 0.3 * (1.0 - smoothstep(0.0, 0.3, hn)) + 0.3 * smoothstep(0.55, 1.0, hn));
    return saturate(Remap(density, hf * strength, 1.0, 0.0, 1.0));
}

// Density contrast (≈ 4): a cumulus has a sharp edge (σ ≈ 0.05/m reaches optical depth 1 within ~20 m) and is
// optically thick inside; the coverage remap ramps the density up over hundreds of metres instead. Scaling the remapped
// density before saturating keeps where clouds are and fixes how they look; every pass applies it.
float Contrast(float density)
{
    return saturate(density * DensityContrast);
}

// ---- Phase functions ----------------------------------------------------------------------------------------------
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

// Jendersie & d'Eon 2023: HG + Draine blend for the layer's droplet diameter (`phase`, computed per layer on the CPU).
// `scale` shrinks the anisotropy for the multiple-scattering octaves (Wrenninge 2017; Hillaire 2016).
float CloudPhase(float mu, float scale, float4 phase)
{
    return lerp(HenyeyGreenstein(mu, phase.x * scale), Draine(mu, phase.y * scale, phase.z), phase.w);
}

// Phase of the three scattering octaves: octave i has weight a^i, extinction b^i, anisotropy c^i (OctaveParams); octave
// 0 is single scattering, octaves 1 and 2 the low orders of the lit shell, scaled by LightParams.y (the deep diffusion is
// the column's).
float3 OctavePhases(float mu, float4 phase)
{
    return float3(CloudPhase(mu, 1.0, phase),
                  CloudPhase(mu, OctaveParams.z, phase) * OctaveParams.x * LightParams.y,
                  CloudPhase(mu, OctaveParams.z * OctaveParams.z, phase) * OctaveParams.x * OctaveParams.x * LightParams.y);
}

// ---- Light march (shape only, coarse volume) ----------------------------------------------------------------------
// Cone samples towards the sun at distances growing geometrically (HZD 2015, Nubis) for the light just around the
// sample, each standing for the segment since the previous one. The rest of the line to the sun comes from the
// transmittance cascades (Atmosphere/CloudShadow.hlsli, N1 §3.1), which integrate every layer along it at any sun
// elevation: the shadow a tower casts on its own flank and on its neighbours, which a single sample 3 km away (still
// used until the cascades are first built) mostly missed, so the
// tops read flat (in-cloud contrast 1.39 at cruise against 1.55 in the reference photograph, research 12). The
// distances slide with a per-pixel blue-noise jitter (varying per frame and resolved by the reconstruction): with
// fixed distances a cloud top's light came from one sample a few tens of metres up, and the line where that sample
// left the dome showed as a hard ring parallel to its outline. Three samples near the camera, two beyond 3 km, one
// beyond 12 km; all read the coarse 32³ volume.
float LightOpticalDepth(float3 p, float h0, ShapeTiling tiling, float3 delta0, float threshold0, Layer l, float t, float jitter)
{
    bool far = t > 3000.0;
    bool distant = t > 12000.0;   // a march pixel covers ≳ 100 m: two cone samples resolve what it shows
    uint count = distant ? 1 : far ? 2 : 3;
    float growth = 4.0;
    float first = distant ? 300.0 : far ? 100.0 : 25.0;
    // The last cone sample stands for the rest of the cone (to ≈ 675 m near, 900 m far, 600 m distant).
    float reach = distant ? 2.0 : far ? 2.25 : 1.7;
    float od = 0.0;
    float previous = 0.0;
    float dist = first * pow(growth, jitter);
    [loop] for (uint i = 0; i < count; i++)
    {
        float3 offset = (SunDirection + float3(sin(i * 2.3 + 1.0), cos(i * 3.1 + 2.0), sin(i * 4.7 + 3.0)) * 0.3) * dist;
        float3 pq = p + offset;
        float hq = AltitudeAt(pq);
        float hnq = (hq - l.Geom.x) * l.Geom.z;
        if (hnq >= 0.0 && hnq <= 1.0)
        {
            float thq = threshold0;
            // The warped position moves with the sample (no new curl lookup: optical depth is smooth).
            float segment = (i + 1 == count ? dist * reach : dist) - previous;
            od += Contrast(TiledDensity(tiling, delta0 + NoiseDelta(float3(offset.x, hq - h0, offset.z), l), 3.0, hnq, thq, l)) * segment;
        }
        previous = dist;
        dist *= growth;
    }
    // Beyond the cone: the cascades from the cone's end; before they are built, one sample 3 km away (it keeps the
    // coverage of the lit point: the weather cells are ≈ 5 km across).
    od *= l.Geom.w;
    [branch] if (CloudShadowParams.z > 0.5)
        return od + CloudShadowOpticalDepth(p + SunDirection * (previous * reach));
    float3 off = SunDirection * 3000.0;
    float3 pf = p + off;
    float hf = AltitudeAt(pf);
    float hnf = (hf - l.Geom.x) * l.Geom.z;
    if (hnf >= 0.0 && hnf <= 1.0)
        od += Contrast(TiledDensity(tiling, delta0 + NoiseDelta(float3(off.x, hf - h0, off.z), l), 3.0, hnf, threshold0, l)) * 1500.0 * l.Geom.w;
    return od;
}

// Sun illuminance after the atmosphere at an altitude (CPU-built table along altitude).
float3 SunAt(float h)
{
    float u = saturate(h * SunLutParams.x) * SunLutParams.z + SunLutParams.w;
    return SunLutTexture.SampleLevel(SunLutSampler, float2(u, 0.5), 0).rgb * SunLutParams.y;
}

// Aerial perspective on the clouds: the extinction of the opaque scene's air (aerosol and Rayleigh, per channel:
// Atmosphere/Transmittance, as ApplyAtmosphere) at the cloud's transmittance-weighted mean depth. The aerosol alone
// left out the Rayleigh optical depth (≈ 0.7 in green over 50 km near the ground) and the per-channel reddening.
float3 HazeTransmittance(float3 dir, float dist)
{
    return exp(-AerialOpticalDepth(dir, dist, max(CameraAltitude, 0.0)));
}

float SceneViewDepth(float2 uv)
{
    return SceneDepthTexture.SampleLevel(SceneDepthSampler, uv, 0).r;
}

// ---- Column map (N1 §3.2): the diffuse light of every layer, per column cell around the camera ----------------------
// The δ-Eddington two-stream solution of each layer joined by the adding method between the layers and the ground,
// exactly as Environment/Weather/CloudColumnTransport.Solve (its tests are the reference): coverage of each layer from
// the weather map at the cell (Coverage, as the march reads it), the cloudy part's vertical optical depth
// (ColumnLayerGeom.z = σmax · thickness · ∫P), the clear sun at each layer top (SunAt) and the clear sky's diffuse
// light above the stack (ColumnSky). A texel is (cell x, layer band · cells + cell y); the column is solved whole for
// every texel (four layers at most) and the three targets take that layer's boundaries.
struct ColumnTargets
{
    float4 Down : SV_Target0;   // rgb diffuse light onto the layer top, a beam share the layers above let through
    float4 Up : SV_Target1;     // rgb diffuse light leaving the cloud top, a luminance of what rises onto the base
    float4 Base : SV_Target2;   // rgb diffuse light leaving the cloud base, a local coverage
};

ColumnTargets PS_Column(RayOut i)
{
    float n = ColumnParams.y;
    float2 texel = floor(i.Position.xy);
    uint band = (uint)(texel.y / n);
    float2 cell = float2(texel.x, texel.y - band * n);
    float2 xz = ColumnCellCentre(cell);
    uint count = (uint)min(LayerCount, (float)MaxLayers);
    float mu0 = SunDirection.y;
    bool sunUp = mu0 > 1e-3 && SunLutParams.y > 0.0;

    // Coverage of every layer in this cell and the diffuse reflectance of what lies below each one (bottom up).
    float coverage[MaxLayers];
    float below[MaxLayers + 1];
    below[0] = ColumnSky.w;
    [unroll] for (uint k = 0; k < MaxLayers; k++)
    {
        coverage[k] = 0.0;
        below[k + 1] = below[k];
        if (k < count)
        {
            Layer l = SelectLayer(k);
            float3 p = float3(xz.x, 0.5 * (l.Geom.x + l.Geom.y) - CameraAltitude, xz.y);
            coverage[k] = Coverage(p, 0.5, l, LargeAt(p, l));
            float rd = coverage[k] * ColumnSlab(ColumnLayerGeom[k].z, 1.0).w;
            float td = 1.0 - rd;   // conservative scattering: what the layer does not reflect it transmits
            float rb = below[k];
            below[k + 1] = rd + td * td * rb / (1.0 - rd * rb);
        }
    }

    // Top down: the beam and the diffuse light through each layer.
    float3 down = ColumnSky.rgb;
    float beamShare = 1.0;
    ColumnTargets o = (ColumnTargets)0;
    [unroll] for (uint m = 0; m < MaxLayers; m++)
    {
        if (m < count)
        {
            uint k = count - 1 - m;
            float c = coverage[k];
            float4 slab = ColumnSlab(ColumnLayerGeom[k].z, sunUp ? mu0 : 1.0);
            float3 beam = sunUp ? SunAt(ColumnLayerGeom[k].y) * (mu0 * beamShare) : 0.0;
            float rd = c * slab.w;
            float beamThrough = 1.0 - c + c * slab.z;
            float rb = below[k];
            float3 beamOut = beam * beamThrough;
            // The cloudy part's diffuse transmission is bluer than what it receives (CloudColumnTransport.TransmissionTint).
            float3 tint = ColumnLayerTint[k].rgb;
            float3 throughCloud = (beam * slab.y + down * (1.0 - slab.w)) * tint;
            float3 downBase = (throughCloud * c + down * (1.0 - c) + beamOut * (rb * rd)) / (1.0 - rd * rb);
            float3 upBase = (downBase + beamOut) * rb;
            float3 upTop = beam * slab.x + down * slab.w + upBase * tint * (1.0 - slab.w);
            float3 downBaseCloud = throughCloud + upBase * slab.w;
            if (k == band)
            {
                o.Down = float4(down, beamShare);
                o.Up = float4(upTop, dot(upBase, float3(0.2126, 0.7152, 0.0722)));
                o.Base = float4(downBaseCloud, c);
            }
            down = downBase;
            beamShare *= beamThrough;
        }
    }
    o.Down = Finite(o.Down, 0.0, 65000.0);
    o.Up = Finite(o.Up, 0.0, 65000.0);
    o.Base = Finite(o.Base, 0.0, 65000.0);
    return o;
}

// ---- Pass 1: the march (N1 §3.3) --------------------------------------------------------------------------------------
// One ray per half-resolution texel through every layer and the cirrus sheet, in the order the ray meets them, up to the
// farthest opaque surface of the texel's block of screen pixels (or the ground, or where the haze lets nothing through):
// the clouds in front of every pixel of the block are on that one ray, and the composite cuts it at each pixel's own
// depth. A texel is marched this frame when it is this frame's texel of its 2×2 block (one in four per frame, as Horizon
// Zero Dawn and Nubis), when its first layer begins within Schedule.w (the parallax close to the camera would ghost with
// a four-frame latency), or when its history cannot stand for it (off screen last frame, or cut short by a surface that
// has moved away). The march writes the radiance with the haze in front of it, the total transmittance, and the
// transmittance along the ray as the distances where it falls to 0.75, 0.5, 0.25 and 0.05 (CloudNodes.hlsli).
static const float2 QuadOffset[4] = { float2(0, 0), float2(1, 0), float2(0, 1), float2(1, 1) };

// Where a camera-relative point was on screen last frame (the cloud field drifts with the wind).
float2 PreviousUv(float3 p, out float w)
{
    float4 prev = mul(float4(p + CameraDelta - WindDelta, 1.0), PreviousViewProjection);
    w = prev.w;
    return prev.xy / max(prev.w, 1e-4) * float2(0.5, -0.5) + 0.5;
}
// A ray ends where less than 1 % of what lies behind shows through, and is written opaque (OpaqueTau): below 1 % neither the
// background nor the clouds beyond add a visible share, and the discs, which would, have their exact transmittance
// (BodySlices). Marching on to 10⁻³ cost half as many steps again inside thick cloud.
static const float OpaqueT = 0.01;
static const float OpaqueTau = 20.0;   // the optical depth written for a ray that ended opaque

// Weight of the layer's own distance in the reprojection distance (AnchorWeight × the distance where the ray crosses its
// first layer, added to the transmittance-weighted cloud distance): a ray through a gap has no cloud to weigh, and its
// gap belongs to the layer and moves with it (research 12: gaps of the deck below trailed behind the camera's motion
// when they were reprojected as if at the horizon). Against a cloud's own weight (≥ 0.01 where it shows) it is negligible.
static const float AnchorWeight = 1e-3;

struct CloudTexel
{
    float4 Age : SV_Target0;     // r: from the march, 1 = marched this frame; in the history, samples accumulated
    float4 Color : SV_Target1;   // rgb in-scattered radiance (pre-exposed, with the haze in front), a total transmittance
    float4 Nodes : SV_Target2;   // where the transmittance falls to 0.75, 0.5, 0.25, 0.05, as fractions of the span (CloudNodes.hlsli)
    float4 Span : SV_Target3;    // km: x first cloud, y last cloud, z reprojection distance, w the farthest scene surface around the block (CloudSkyKm sky)
};

struct MarchState
{
    float3 L;          // radiance reaching the camera
    float T;           // transmittance from the camera, up to the segment being marched
    float Tau;         // optical depth from the camera, inside the segment too
    float4 Nodes;      // distances where Tau reached CloudNodeTaus (−1 until then)
    float First;       // the first and the last cloud along the ray
    float Last;
    float DepthSum;    // the transmittance-weighted cloud distance (reprojection)
    float DepthWeight;
    float3 HazeSource; // the air's in-scatter per unit of its opacity along this ray (FinishSegment)
};

// One step of length ds centred on t, extinction sigma, source radiance `source`: the energy-conserving update (Hillaire
// 2016, albedo 1) of the segment's own radiance and transmittance, and the nodes of the transmittance function crossed
// inside the step (linear in optical depth within it).
void Absorb(inout MarchState s, inout float3 segmentL, inout float segmentT, inout float2 segmentDepth, float t, float ds,
            float sigma, float3 source)
{
    float tau = sigma * ds;
    float e = exp(-tau);
    float weight = segmentT * (1.0 - e);
    segmentL += source * weight;
    segmentDepth += float2(t * weight, weight);
    float start = t - 0.5 * ds;
    [unroll] for (uint k = 0; k < 4; k++)
    {
        if (s.Tau < CloudNodeTaus[k] && s.Tau + tau >= CloudNodeTaus[k])
            s.Nodes[k] = start + ds * (CloudNodeTaus[k] - s.Tau) / max(tau, 1e-9);
    }
    s.First = min(s.First, start);
    s.Last = max(s.Last, start + ds);
    s.Tau += tau;
    segmentT *= e;
}

// The haze between the camera and a segment's clouds at their transmittance-weighted distance: the clouds seen through
// the air's extinction, and the air's in-scatter in front of them where they hide what lies behind (the scene's aerial
// perspective, AerialPerspective.hlsli, relit by the light at the camera the same way). The in-scatter up to distance d
// is the source function times the air's opacity, (J/σ)(1 − T(d)), with J/σ nearly constant along one ray: it is taken
// once per ray (HazeSource, from RelitInScatter at the first layer) instead of from the sky tables at every segment, which
// held 28 more registers at the march's peak and halved its occupancy (--pipeline-statistics: 124 → 96).
void FinishSegment(inout MarchState s, float3 rd, float3 segmentL, float segmentT, float2 segmentDepth, float depth)
{
    float3 tap = HazeTransmittance(rd, depth);
    float3 haze = s.HazeSource * (1.0 - tap);
    s.L += s.T * (segmentL * tap + haze * (1.0 - segmentT));
    s.DepthSum += s.T * segmentDepth.x;
    s.DepthWeight += s.T * segmentDepth.y;
    s.T *= segmentT;
}

// Sun light scattered at a point with optical depth tauL towards the sun: single scattering and the two Wrenninge octaves
// of the lit shell (OctavePhases); the light diffused deep inside the layer comes from the column (ColumnDiffuse).
float SunScattering(float3 phase, float tauL)
{
    return phase.x * exp(-tauL) + phase.y * exp(-OctaveParams.y * tauL) + phase.z * exp(-OctaveParams.y * OctaveParams.y * tauL);
}

// Layer k between t0 and t1 along rd: density from the noise and the coverage (unchanged from the field the physics
// reads), sun light by the cone and the transmittance cascades, diffuse light from the column map.
void MarchSegment(inout MarchState s, float3 rd, uint k, float t0, float t1, float jitter)
{
    Layer l = SelectLayer(k);
    float3 segmentL = 0.0;
    float segmentT = 1.0;
    float2 segmentDepth = 0.0;
    float large = LargeAt(rd * (0.5 * (t0 + t1)), l);
    // Step: a fixed count across the segment, kept between a near bound (fine detail close by) and a far bound that
    // grows with distance, so a camera inside a thick layer still samples densely near itself.
    // Near and far resolution along the ray (N1 §7, the two-resolution march): a segment that starts beyond 3 km takes
    // fewer steps, down to half at 15 km, where a march texel covers tens of metres of cloud and the haze in front
    // softens what the steps resolve (the noise LOD follows the step: footprint below).
    float dsSegment = (t1 - t0) / (MarchParams.y * lerp(1.0, 0.5, saturate((t0 - 3000.0) / 12000.0)));
    float ds = clamp(dsSegment, MarchParams.z + t0 * 0.004, MarchParams.z + t0 * MarchParams.w);
    float t = t0 + ds * jitter;
    bool wasEmpty = false;
    [loop] for (uint n = 0; n < 256; n++)
    {
        if (t >= t1 || s.T * segmentT < OpaqueT)
            break;
        // Every 16 samples: nothing behind 99 % of haze shows (a grazing ray through a layer crosses tens of km of it).
        [branch] if ((n & 15u) == 15u)
        {
            float3 haze = HazeTransmittance(rd, t);
            if (max(haze.r, max(haze.g, haze.b)) < 0.01)
                break;
        }
        float3 p = rd * t;
        float h = AltitudeAt(p);
        float hn = (h - l.Geom.x) * l.Geom.z;
        float stepScale = 2.0;   // empty space: stride twice as far (HZD "cheap" mode), four times where none can be
        if (hn >= 0.0 && hn <= 1.0)
        {
            // Noise LOD from the larger of the texel footprint and the step: coarse volume where the fine one would
            // alias, erosion faded out where the detail texels get smaller than about two texels.
            float footprint = max(ds * 0.5, t * FootprintAngle);
            float mip = clamp(log2(footprint * l.Weather.w * 128.0), 0.0, 3.0);   // texel = tile / 128
            float detailFade = saturate(2.0 - footprint * l.Detail.w * 32.0 * 0.5);
            float w = Coverage(p, hn, l, large);
            float3 q = CloudPosition(p, h, hn, l);
            float threshold = CoverageThreshold(w);
            ShapeTiling tiling = (ShapeTiling)0;
            float base = 0.0;
            bool possible = EmptyBelow(hn, threshold, l) < 1.0;   // the coverage here allows cloud at this height
            [branch] if (possible)
            {
                tiling = TilingAt(q, l);
                base = TiledDensity(tiling, 0.0, mip, hn, threshold, l);
            }
            else
            {
                stepScale = 4.0;   // the coverage varies over kilometres: no cloud can start within four steps
            }
            // Where the light is read. The first sample after an empty stride lies anywhere up to two strides inside
            // the cloud; lit from there, a top's brightness followed that depth, which repeats along spherical shells of
            // the step grid around the camera: rings on every dome. On a hit the empty stride is bisected for the
            // surface and the sample is lit from just under it, within the first optical depth (≈ 1/σmax). The probes
            // read this sample's tiling copies, coverage and curl warp: one shape fetch each, no extra samples.
            float3 lightP = p;
            float lightH = h;
            float3 lightDelta = 0.0;
            [branch] if (base > 0.0 && wasEmpty && s.T * segmentT > 0.5 && t < 15000.0)
            {
                float lo = max(t - 2.0 * ds, t0);
                float quarter = 0.25 * (t - lo);
                float hi = t;
                [unroll] for (int m = 2; m >= 0; m--)
                {
                    float tk = lo + quarter * (m + 1);
                    float3 pm = rd * tk;
                    float hm = AltitudeAt(pm);
                    float hnm = (hm - l.Geom.x) * l.Geom.z;
                    float3 shift = float3(pm.x - p.x + l.Warp.x * (hnm - hn), hm - h, pm.z - p.z + l.Warp.y * (hnm - hn));
                    float probe = CopyBase(tiling.Coord0 + NoiseDelta(shift, l), mip) * HeightProfile(saturate(hnm), l.Profile);
                    hi = probe > threshold ? tk : hi;
                }
                hi -= 0.5 * quarter;
                float ts = min(hi + min(ds, 2.0 / max(l.Geom.w, 1e-3)) * frac(jitter + 0.5 * n), t);
                lightP = rd * ts;
                lightH = AltitudeAt(lightP);
                float hnL = (lightH - l.Geom.x) * l.Geom.z;
                lightDelta = NoiseDelta(float3(lightP.x - p.x + l.Warp.x * (hnL - hn), lightH - h,
                                               lightP.z - p.z + l.Warp.y * (hnL - hn)), l);
            }
            wasEmpty = base <= 0.0;
            if (base > 0.0)
            {
                stepScale = 1.0;
                if (detailFade > 0.0)
                    base = Erode(base, q, hn, l, detailFade);
                // Pre-filtered contrast: an edge sharper than about two texels aliases into stair steps at the march
                // grid, so the contrast fades towards 1 where a texel covers more than ~75 m of cloud.
                base = saturate(base * clamp(150.0 / footprint, 1.0, DensityContrast));
                float sigma = base * l.Geom.w;
                if (sigma > 1e-6)
                {
                    // The column map is small (2.5 km cells) and read where there is cloud only: kept across the samples
                    // it held 28 more registers at the march's peak for no measured gain (--pipeline-statistics).
                    float3 source = ColumnDiffuse(ColumnAt(p, k), hn, rd);
                    // No sun on any cloud (night: SunLutParams.y = 0): no light march.
                    [branch] if (SunLutParams.y > 0.0)
                    {
                        float tauL = LightOpticalDepth(lightP, lightH, tiling, lightDelta, threshold, l, t, frac(jitter + n * 0.618034));
                        // Powder (Beer-Powder, HZD 2015) only away from the sun, as in Nubis 2017.
                        float mu = dot(rd, SunDirection);
                        float powder = lerp(1.0, 1.0 - exp(-2.0 * tauL - 0.15), LightParams.x * saturate(0.5 - 0.5 * mu));
                        source += SunAt(lightH) * (SunScattering(OctavePhases(mu, l.Phase), tauL) * powder);
                    }
                    Absorb(s, segmentL, segmentT, segmentDepth, t, ds, sigma, source);
                }
            }
        }
        else
        {
            wasEmpty = true;
        }
        t += ds * stepScale;
        ds = clamp(dsSegment, MarchParams.z, MarchParams.z + t * MarchParams.w);
    }
    FinishSegment(s, rd, segmentL, segmentT, segmentDepth, segmentDepth.y > 1e-6 ? segmentDepth.x / segmentDepth.y : 0.5 * (t0 + t1));
}

// A stratiform layer beyond the slab distance (N1 decision 7): the deck to the horizon as its column, the cloudy part a
// uniform slab with the column's vertical optical depth and its diffuse light (base seen from below, top from above),
// closed up along slant rays (ColumnSlantCoverage), and the gaps clear. One step for the transmittance function.
void SlabSegment(inout MarchState s, float3 rd, uint k, float t0, float t1)
{
    float4 geom = ColumnLayerGeom[k];   // base, top (m MSL), cloudy vertical optical depth, cloud size (m)
    Layer l = SelectLayer(k);
    float3 pm = rd * (0.5 * (t0 + t1));
    float hn = saturate((AltitudeAt(pm) - l.Geom.x) * l.Geom.z);
    float c = Coverage(pm, hn, l, LargeAt(pm, l));
    float3 up = normalize(float3(pm.x, EarthRadius + CameraAltitude + pm.y, pm.z));
    float mu = dot(rd, up);
    float thickness = max(geom.y - geom.x, 1.0);
    float cloudy = ColumnSlantCoverage(c, thickness, geom.w, abs(mu));
    float tauCloud = geom.z * (t1 - t0) / thickness;
    float slabT = 1.0 - cloudy + cloudy * exp(-tauCloud);
    ColumnLight column = ColumnAt(pm, k);
    float3 source = (mu >= 0.0 ? column.DownBaseCloud : column.UpTopCloud) * (1.0 / PI);
    float ds = max(t1 - t0, 1.0);
    float3 segmentL = 0.0;
    float segmentT = 1.0;
    float2 segmentDepth = 0.0;
    Absorb(s, segmentL, segmentT, segmentDepth, 0.5 * (t0 + t1), ds, -log(max(slabT, 1e-6)) / ds, source);
    FinishSegment(s, rd, segmentL, segmentT, segmentDepth, 0.5 * (t0 + t1));
}

// Cirrus: a thin sheet at CirrusGeom.x. Its density (0–cover) at the camera-relative point p of the sheet; the slant
// optical depth is CirrusGeom.y · density / |cos| of the ray to the local vertical (CirrusOpticalDepth).
float CirrusDensity(float3 p)
{
    float2 xy = float2(p.x, -p.z) * CirrusGeom.z + CirrusUv.xy;
    float2 s = float2(dot(xy, CirrusUv.zw), dot(xy, float2(-CirrusUv.w, CirrusUv.z)));
    // Fibrous streaks: Worley octaves of the shape volume, stretched along the wind.
    float4 n = ShapeTexture.SampleLevel(ShapeSampler, float3(s.x * 0.25 * CirrusStyle.x, 0.37, s.y * 2.5), 0);
    float4 n2 = ShapeTexture.SampleLevel(ShapeSampler, float3(s.x * 0.9 * CirrusStyle.x + 0.3, 0.71, s.y * 7.0), 0);
    float large = WeatherTexture.SampleLevel(WeatherSampler, xy * 0.11, 0).b;
    float fib = n.r * 0.6 + n2.g * 0.4 + (large - 0.5) * 0.6;
    [branch] if (CirrusStyle.z > 0.0)
    {
        // Cirrocumulus: rows of small rounded ice cells (mackerel sky) instead of fibres.
        float cells = ShapeTexture.SampleLevel(ShapeSampler, float3(xy * float2(5.0, 7.0), 0.53), 0).g;
        fib = lerp(fib, cells * 0.9 + (large - 0.5) * 0.5 + 0.08, CirrusStyle.z);
    }
    float cover = CirrusGeom.w;
    float density = saturate(Remap(fib, 1.0 - cover, 1.0, 0.0, 1.0)) * cover;
    // Cirrostratus: a nearly uniform veil with faint fibres.
    return lerp(cover * (0.75 + 0.25 * fib), density, CirrusStyle.y);
}

// Slant optical depth of the sheet at its point p along the unit direction rd (grazing paths capped at 1/0.08).
float CirrusOpticalDepth(float3 p, float3 rd)
{
    float3 up = normalize(float3(p.x, EarthRadius + CameraAltitude + p.y, p.z));
    return CirrusGeom.y * CirrusDensity(p) / max(abs(dot(rd, up)), 0.08);
}

// Distance along rd (from the camera, b = rd · (camera − planet centre)) to the cirrus sheet, or −1.
float CirrusDistance(float b)
{
    if (CirrusGeom.w <= 0.0)
        return -1.0;
    float2 r = SphereRoots(b, CameraAltitude, CirrusGeom.x);
    float t = CameraAltitude < CirrusGeom.x ? r.y : r.x;
    return r.x <= r.y && t > 0.0 ? t : -1.0;
}

// The cirrus sheet at distance t: ice crystals, a strongly forward-scattering HG, and the 22° halo of a cirrostratus veil
// (hexagonal columns and plates refract at minimum deviation), lit by the sun above the weather and the clear sky.
void CirrusSegment(inout MarchState s, float3 rd, float t)
{
    float3 p = rd * t;
    float tau = CirrusOpticalDepth(p, rd);
    if (tau < 1e-4)
        return;
    float mu = dot(rd, SunDirection);
    float ring = acos(clamp(mu, -1.0, 1.0)) - 0.3840;
    float halo = CirrusStyle.w * 0.35 * exp(-ring * ring / (2.0 * 0.012 * 0.012));
    float3 source = SunAt(CirrusGeom.x) * (HenyeyGreenstein(mu, 0.75) * 0.7 + 0.3 / (4.0 * PI) + halo) + ColumnSky.rgb * (1.0 / PI);
    float3 segmentL = 0.0;
    float segmentT = 1.0;
    float2 segmentDepth = 0.0;
    float ds = 200.0;   // the sheet's depth along the ray, for the transmittance function
    Absorb(s, segmentL, segmentT, segmentDepth, t, ds, tau / ds, source);
    FinishSegment(s, rd, segmentL, segmentT, segmentDepth, t);
}

// The segment of layer k along a ray from the camera (b = rd · (camera − planet centre)), ended at `limit`.
float2 LayerSegment(float b, uint k, float limit)
{
    float2 seg = ShellSegment(b, max(LayerGeom[k].x, GroundAltitude), LayerGeom[k].y);
    return float2(seg.x, min(seg.y, limit));
}

// Whether texel is this frame's texel of its block (every texel with blocks of one texel).
bool Scheduled(float2 texel)
{
    return all(texel - floor(texel * BlockDims.zw) * BlockDims.xy == Schedule.xy);
}

// The march of one history texel.
CloudTexel MarchTexel(float2 texel)
{
    CloudTexel o = (CloudTexel)0;
    float2 uv = (texel + 0.5 + MarchJitter) * MarchGrid.zw;
    float3 ray = RayAt(uv);
    float rayLength = length(ray);
    float3 rd = ray / rayLength;
    float b = rd.y * (EarthRadius + CameraAltitude);

    // Where the march ends: the farthest scene pixel around the texel's block (the block and a pixel's border: 4×4 pixels
    // in four gathers), the ground sphere, MaxDistance. The border keeps the limit still under the frame's sub-pixel
    // jitter: with the block alone, a block on a silhouette would see the far side one frame and not the next.
    float sceneLimit = 1e9;   // the farthest scene surface around the block (1e9: sky), kept in Span.w
    [branch] if (UseSceneDepth > 0.5)
    {
        float2 scale = SceneGrid.xy * MarchGrid.zw;   // screen pixels per texel
        float2 centre = (texel + 0.5) * scale;          // the block's centre, in pixels
        float deepest = 0.0;
        [unroll] for (uint q = 0; q < 4; q++)
        {
            // Each gather reads the 2×2 pixels around a pixel corner one pixel from the block's centre.
            float2 corner = clamp(centre + (QuadOffset[q] * 2.0 - 1.0), 1.0, SceneGrid.xy - 1.0);
            float4 g = SceneDepthTexture.GatherRed(SceneDepthSampler, corner * SceneGrid.zw);
            deepest = max(deepest, max(max(g.x, g.y), max(g.z, g.w)));
        }
        sceneLimit = min(deepest * rayLength, 1e9);
    }
    float limit = min(MaxDistance, sceneLimit);
    if (CameraAltitude > GroundAltitude)
    {
        float2 g = SphereRoots(b, CameraAltitude, GroundAltitude);
        if (g.x <= g.y && g.x > 0.0)
            limit = min(limit, g.x);
    }

    // The segments of every layer, and the first distance at which the ray meets one.
    uint count = (uint)min(LayerCount, (float)MaxLayers);
    // (Recomputed at each choice below rather than kept in registers across the march: they are its occupancy.)
    float firstEntry = 1e30;
    [unroll] for (uint k = 0; k < MaxLayers; k++)
    {
        if (k < count)
        {
            float2 seg = LayerSegment(b, k, limit);
            if (seg.y > seg.x)
                firstEntry = min(firstEntry, seg.x);
        }
    }
    float cirrus = CirrusDistance(b);
    cirrus = cirrus < limit ? cirrus : -1.0;
    if (cirrus > 0.0)
        firstEntry = min(firstEntry, cirrus);

    // The air's source function along this ray (FinishSegment), at the first layer (or the end of the march), at least
    // 2 km out so that its opacity is not vanishingly small.
    float hazeAt = clamp(firstEntry < 1e29 ? firstEntry : limit, 2000.0, max(limit, 2000.0));
    float3 hazeOpacity = max(1.0 - HazeTransmittance(rd, hazeAt), 1e-4);

    MarchState s;
    s.HazeSource = RelitInScatter(rd, hazeAt, 1.0 - hazeOpacity, CloudShadow(0.0)) / hazeOpacity;
    s.L = 0.0;
    s.T = 1.0;
    s.Tau = 0.0;
    s.Nodes = -1.0;
    s.First = 1e30;
    s.Last = 0.0;
    s.DepthSum = 0.0;
    s.DepthWeight = 0.0;
    float jitter = frac(BlueNoiseTexture.SampleLevel(BlueNoiseSampler, uv * BlueNoiseScale, 0).r + MarchParams.x);
    float slab = LightParams.z;

    // The layers and the sheet in the order the ray meets them: they do not overlap in altitude, so a ray going up meets
    // them from the lowest, a ray going down from the highest (its first segment through each: ShellSegment). The sheet
    // goes in where its altitude falls.
    bool up = rd.y >= 0.0;
    bool cirrusDone = cirrus <= 0.0;
    [loop] for (uint m = 0; m < count; m++)
    {
        if (s.T < OpaqueT)
            break;
        uint k = up ? m : count - 1 - m;
        if (!cirrusDone && (up ? CirrusGeom.x < LayerGeom[k].x : CirrusGeom.x > LayerGeom[k].y))
        {
            CirrusSegment(s, rd, cirrus);
            cirrusDone = true;
        }
        float2 seg = LayerSegment(b, k, limit);
        if (seg.y <= seg.x)
            continue;
        // Behind 99 % of haze nothing shows: the march ends there (along the ray, not at a fixed distance, so a deck above
        // the hazy air is marched to its horizon).
        float3 hazeT = HazeTransmittance(rd, seg.x);
        if (max(hazeT.r, max(hazeT.g, hazeT.b)) < 0.01)
            break;
        bool stratiform = LayerKind[k].x > 0.5;
        float marchEnd = stratiform ? min(seg.y, max(seg.x, slab)) : seg.y;
        if (marchEnd > seg.x)
            MarchSegment(s, rd, k, seg.x, marchEnd, jitter);
        if (seg.y > marchEnd && s.T >= OpaqueT)
            SlabSegment(s, rd, k, marchEnd, seg.y);
    }
    if (!cirrusDone && s.T >= OpaqueT)
        CirrusSegment(s, rd, cirrus);

    float anchor = firstEntry < 1e29 ? firstEntry : limit;
    bool cloud = s.First < 1e29;
    float first = cloud ? s.First : anchor;
    float last = cloud ? s.Last : anchor;
    float tau = s.T < OpaqueT ? OpaqueTau : s.Tau;
    float4 nodes = s.Nodes;
    [unroll] for (uint n = 0; n < 4; n++)
        nodes[n] = nodes[n] < 0.0 ? last : nodes[n];
    o.Color = Finite(float4(s.L, exp(-tau)), 0.0, float4(65000.0, 65000.0, 65000.0, 1.0));
    CloudNodesEncode(nodes, float4(first, last, (s.DepthSum + anchor * AnchorWeight) / (s.DepthWeight + AnchorWeight), sceneLimit),
                     o.Nodes, o.Span);
    o.Age = float4(1.0, 0.0, 0.0, 1.0);
    return o;
}

// The scheduled march: one texel per 2×2 block of the history (the whole history with a stride of 1) into a target of
// the block grid, so the lanes of a warp all march: marching one texel in four of the history grid in place left three
// lanes in four idle and cost as much as marching them all.
CloudTexel PS_March(RayOut i)
{
    float2 block = floor(i.Position.xy);
    float2 texel = block * BlockDims.xy + Schedule.xy;
    if (any(texel >= MarchGrid.xy))
        return (CloudTexel)0;
    return MarchTexel(texel);
}

// The texels outside this frame's schedule that must be marched now, marked in the stencil (PS_MarchNeed discards the
// others) so that PS_MarchExtra runs only on them: a pixel shader the size of the march leaving early still cost
// 0.3–0.8 ms over the whole grid (its registers limit how many warps hide a fetch). They lie in coherent regions (the
// clouds near the camera, a silhouette's wake), so their warps stay mostly full. Marched every frame: where the
// history's first cloud is within Schedule.w (inside a layer: every texel that sees cloud); and where the history
// cannot hold the texel: off screen last frame, or bounded by a surface nearer than the one now (a surface that has
// moved away), judged from one scene-depth tap at its centre (the march reads the whole block).
float4 PS_MarchNeed(RayOut i) : SV_Target0
{
    float2 texel = floor(i.Position.xy);
    if (Scheduled(texel))
        discard;
    [branch] if (TemporalParams.x > 0.5)
    {
        float2 uv = (texel + 0.5) * MarchGrid.zw;
        float3 ray = RayAt(uv);
        float rayLength = length(ray);
        float scene = UseSceneDepth > 0.5 ? SceneDepthTexture.SampleLevel(SceneDepthSampler, uv, 0).r * rayLength : 1e9;
        float limit = min(MaxDistance, scene);
        float prevW;
        float2 puv = PreviousUv(ray / rayLength * min(limit, 1e6), prevW);
        float4 previous = PreviousSpanTexture.SampleLevel(PreviousSpanSampler, puv, 0) * 1000.0;   // km → m
        bool needed = prevW <= 0.0 || any(puv < 0.0) || any(puv > 1.0) || min(previous.w, MaxDistance) < 0.25 * limit
                      || (previous.x < Schedule.w && previous.x < previous.y);
        if (!needed)
            discard;   // Age 0 (cleared): the reconstruction keeps the history
    }
    return 0.0;
}

CloudTexel PS_MarchExtra(RayOut i)
{
    return MarchTexel(floor(i.Position.xy));
}

// ---- Pass 2: the reconstruction (N1 §3.4, decision 5) -----------------------------------------------------------------
// One history at the march's resolution. Every texel is reprojected along its cloud distance and the wind's drift of the
// field; a texel marched this frame is blended into it at 1/(n+1) of its n accumulated samples (down to the blend at
// rest, more with motion), the others keep their history clipped to the YCoCg + T box of this frame's marched texels
// around them (Salvi 2016; Karis 2014). The transmittance function (nodes and span) is reprojected and blended with the
// colour. Where the history cannot stand for a texel that was not marched (a cut), the marched texels around it fill it.
float3 RgbToYCoCg(float3 c)
{
    return float3(dot(c, float3(0.25, 0.5, 0.25)), dot(c, float3(0.5, 0.0, -0.5)), dot(c, float3(-0.25, 0.5, -0.25)));
}

float3 YCoCgToRgb(float3 c)
{
    return float3(c.x + c.y - c.z, c.x + c.z, c.x - c.y - c.z);
}

// Where this frame's march of a history texel is: the scheduled pass's block texel (scheduled = true) or the extra pass's
// in place, as a uv of that target.
float2 FreshUv(float2 texel, out bool scheduled)
{
    scheduled = Scheduled(texel);
    float2 block = floor(texel * BlockDims.zw);
    return scheduled ? (block + 0.5) * BlockGrid.zw : (texel + 0.5) * MarchGrid.zw;
}

// This frame's march of a history texel: the scheduled pass's block texel, or the extra pass's in place. Returns whether
// the texel was marched this frame.
bool FreshAt(float2 texel, out float4 color, out float4 nodes, out float4 span)
{
    float4 age;
    [branch] if (Scheduled(texel))
    {
        float2 block = floor(texel * BlockDims.zw);
        float2 buv = (block + 0.5) * BlockGrid.zw;
        color = ScheduledColorTexture.SampleLevel(ScheduledColorSampler, buv, 0);
        nodes = ScheduledNodesTexture.SampleLevel(ScheduledNodesSampler, buv, 0);
        span = ScheduledSpanTexture.SampleLevel(ScheduledSpanSampler, buv, 0);
        age = ScheduledAgeTexture.SampleLevel(ScheduledAgeSampler, buv, 0);
    }
    else if (Schedule.z < 0.0)
    {
        // No extra march this frame (CloudRenderer.ExtraMarchNeeded): only the scheduled texels are fresh.
        color = 0.0;
        nodes = 0.0;
        span = 0.0;
        age = 0.0;
    }
    else
    {
        // The age first: the extra march wrote only the texels it marked (cleared to 0 elsewhere), and they lie in
        // coherent regions, so most warps skip the other three reads.
        float2 uv = (texel + 0.5) * MarchGrid.zw;
        age = FreshAgeTexture.SampleLevel(FreshAgeSampler, uv, 0);
        color = 0.0;
        nodes = 0.0;
        span = 0.0;
        [branch] if (age.r > 0.5)
        {
            color = FreshColorTexture.SampleLevel(FreshColorSampler, uv, 0);
            nodes = FreshNodesTexture.SampleLevel(FreshNodesSampler, uv, 0);
            span = FreshSpanTexture.SampleLevel(FreshSpanSampler, uv, 0);
        }
    }
    return age.r > 0.5 && all(texel < MarchGrid.xy) && all(texel >= 0.0);
}

CloudTexel PS_Reconstruct(RayOut i)
{
    float2 texel = floor(i.Position.xy);
    float2 uv = (texel + 0.5) * MarchGrid.zw;
    float4 freshColor, freshNodes, freshSpan;
    bool fresh = FreshAt(texel, freshColor, freshNodes, freshSpan);

    // The 3×3 scheduled texels around this one on the block grid (all marched this frame): the clip box, and the
    // spatial fill. (Only the scheduled texels inside a 3×3 of the history grid gave the box one to four samples, and
    // edges flickered between them; the 2×2 nearest blocks alone flickered in motion: core-c-day-sp 1 731 → 6 255 ppm.)
    // The span around this texel (km): this frame's march, or the history in place (a foreground fixed on screen, the
    // flight deck's posts and the aircraft, stays where it was).
    float4 ownSpan = fresh ? freshSpan : HistorySpanTexture.SampleLevel(HistorySpanSampler, uv, 0);
    float2 block = floor(texel * BlockDims.zw);
    float4 mean = 0.0, sq = 0.0, lo = 1e9, hi = -1e9;
    float count = 0.0;
    [unroll] for (int k = 0; k < 9; k++)
    {
        // Clamped to the grid (the sampler clamps too): no branch, so the nine reads are issued together.
        float2 bq = clamp(block + float2(k % 3 - 1, k / 3 - 1), 0.0, BlockGrid.xy - 1.0);
        float2 buv = (bq + 0.5) * BlockGrid.zw;
        float4 c = ScheduledColorTexture.SampleLevel(ScheduledColorSampler, buv, 0);
        float4 sp = ScheduledSpanTexture.SampleLevel(ScheduledSpanSampler, buv, 0);
        // Only the neighbours that see the same clouds: one whose march a near surface ended before this texel's clouds
        // begin, or that sees clouds beyond where this one's surface ends it, stands for other light. A post of the flight
        // deck, its texels clear and ending a metre away, took the clouds beside it from the box,
        // and the composite then put that opacity at the end of the texel's span, in front of the post: bright blocks
        // flickering on the post in motion (core-c-day-sp without the TAA: 4 342 ppm of oscillation, the former
        // pipeline 272).
        float same = sp.w >= 0.5 * ownSpan.x && ownSpan.w >= 0.5 * sp.x ? 1.0 : 0.0;
        float2 offset = bq * BlockDims.xy + Schedule.xy - texel;
        float ws = exp(-0.5 * dot(offset, offset) / max(BlockDims.x * BlockDims.y * 0.25, 1.0)) * same;
        float4 y = float4(RgbToYCoCg(c.rgb), c.a);
        mean += y * ws;
        sq += y * y * ws;
        count += ws;
        lo = ws > 0.2 ? min(lo, y) : lo;
        hi = ws > 0.2 ? max(hi, y) : hi;
    }

    // Reprojection along the cloud distance (for a texel not marched, the history's own, found in two steps).
    float3 rd = normalize(RayAt(uv));
    float distance = ownSpan.z * 1000.0;
    float prevW;
    float2 puv = PreviousUv(rd * distance, prevW);
    [branch] if (!fresh)
    {
        distance = HistorySpanTexture.SampleLevel(HistorySpanSampler, puv, 0).z * 1000.0;
        puv = PreviousUv(rd * distance, prevW);
    }
    bool valid = TemporalParams.x > 0.5 && prevW > 0.0 && all(puv >= 0.0) && all(puv <= 1.0);
    float motion = length((puv - uv) * MarchGrid.xy);
    // Bilinear, as the nodes and the span. A Catmull-Rom lookup (5 taps, Jimenez 2016), even held within the four
    // texels around, kept a sharper history but sharpened the march noise at the edges the flight deck's posts cross
    // (core-c-day-sp 1 820–1 860 ppm against 1 348 bilinear).
    float4 historyColor = HistoryColorTexture.SampleLevel(HistoryColorSampler, puv, 0);
    float4 historyNodes = HistoryNodesTexture.SampleLevel(HistoryNodesSampler, puv, 0);
    float4 historySpan = HistorySpanTexture.SampleLevel(HistorySpanSampler, puv, 0);
    float historyAge = HistoryAgeTexture.SampleLevel(HistoryAgeSampler, puv, 0).r;
    valid = valid && historyAge > 0.0;

    // Variance clip of the history in YCoCg + T, in one step for colour and transmittance (the premultiplied pair kept
    // together: clamped apart, rgb / (1 − T) fell below the cloud's radiance at drifting edges, research 08 §9.3). At rest
    // the box is wide; with motion it tightens, gently: the marched texels of one frame are one in eight, and a box of
    // them that tightened at 0.5 per texel of motion (gamma) and 0.25 (floor) clipped the history to their noise at every
    // frame of an orbit (core-f-scattered-motion, 20°/s, 2.7 texels a frame: 15 400 ppm of the cloud band changing by > 8
    // levels after motion compensation, the former pipeline 520–655; at 0.2 and 0.1, 1 360). The box keeps a noise floor:
    // the marched texels of one frame share a jitter, and where a cloud is thinner than a step they hit or miss it together.
    [branch] if (valid && count > 1e-3)
    {
        mean /= count;
        float4 sigma = sqrt(max(sq / count - mean * mean, 0.0));
        float still = saturate(1.0 - motion * 0.2);
        float gamma = TemporalParams.z * (1.0 + 1.5 * still);
        float floorShare = saturate(1.0 - motion * 0.1);
        sigma.xyz = max(sigma.xyz, (0.2 * floorShare) * abs(mean.x));
        sigma.w = max(sigma.w, 0.15 * floorShare);
        float4 boxLo = min(mean - gamma * sigma, lo);
        float4 boxHi = max(mean + gamma * sigma, hi);
        float4 centre = 0.5 * (boxLo + boxHi);
        float4 extent = max(0.5 * (boxHi - boxLo), 1e-5);
        float4 offset = float4(RgbToYCoCg(historyColor.rgb), historyColor.a) - centre;
        float4 ratio = abs(offset) / extent;
        float excess = max(max(ratio.x, ratio.y), max(ratio.z, ratio.w));
        float4 clipped = excess > 1.0 ? centre + offset / excess : centre + offset;
        historyColor = float4(max(YCoCgToRgb(clipped.xyz), 0.0), saturate(clipped.w));
    }

    CloudTexel o;
    if (fresh)
    {
        float alpha = 1.0;
        if (valid)
        {
            // The blend is per visit (TemporalParams.y = TemporalBlend × texels per block / 4): a texel is visited once
            // in |Schedule.z| frames, and between visits the reprojection resamples it, which spreads it over its
            // neighbours (a fraction of a texel per frame: 0.15 at cruise in the cockpit). At 1 in 8 the blend of 1 in 4,
            // halved at rest, let the resampling blur the gaps of a cumulus deck at cruise (a gap 157 levels against 130
            // in the full-resolution reference with history, which blurred by σ 5 px reads 155) and each visit pulled
            // them back (core-c-day-sp 1 512 ppm); at 0.4 per visit the gap is 144 (the former pipeline 146). No blend is
            // added with the motion: the reprojection follows the clouds and the clip box rejects what it cannot follow;
            // with the former gain (0.015 per texel of motion) the gap stayed at 157.
            // At rest (under 1/8 texel of motion a frame) half of it: the march noise converges, and the still preview
            // under real weather keeps its sky steady (core-p-realwx-sbrj 61 ppm with the full blend, criterion 46). In fast
            // motion (two texels a frame and more) back to the 1-in-4 rate per visit: the reprojection itself carries the
            // clouds then, and 0.4 of a raw sample at each visit raised the orbit's contrast and change (flicker check
            // 81 100 ppm, the former pipeline 79 800; 78 500 at 0.2).
            float rest = saturate(1.0 - motion * 8.0);
            alpha = max(TemporalParams.y * lerp(1.0, 4.0 / abs(Schedule.z), saturate(motion * 0.5)) * (1.0 - 0.5 * rest), 1.0 / (historyAge + 1.0));
        }
        o.Color = lerp(historyColor, freshColor, alpha);
        o.Nodes = lerp(historyNodes, freshNodes, alpha);
        o.Span = float4(lerp(historySpan.xyz, freshSpan.xyz, alpha), freshSpan.w);
        o.Age = float4(valid ? min(historyAge + 1.0, 64.0) : 1.0, 0.0, 0.0, 1.0);
    }
    else if (valid)
    {
        // The history alone between visits. A pull towards this frame's marched texels around, in proportion to the
        // motion (0.15 per texel, at most 0.3), fed their sparse noise into every texel at every frame of fast motion:
        // in the 20°/s orbit 15 400 → 3 400 ppm of motion-compensated change without it.
        o.Color = historyColor;
        o.Nodes = historyNodes;
        o.Span = historySpan;
        o.Age = float4(historyAge, 0.0, 0.0, 1.0);
    }
    else
    {
        // The marched texels around, nearest first by weight (a cut: the history cannot stand for this texel).
        float4 fillColor = 0.0, fillNodes = 0.0, fillSpan = 0.0;
        float fillWeight = 0.0;
        [loop] for (int k = 0; k < 9; k++)
        {
            float2 bq = clamp(block + float2(k % 3 - 1, k / 3 - 1), 0.0, BlockGrid.xy - 1.0);
            float2 buv = (bq + 0.5) * BlockGrid.zw;
            float2 offset = bq * BlockDims.xy + Schedule.xy - texel;   // in history texels
            float4 sp = ScheduledSpanTexture.SampleLevel(ScheduledSpanSampler, buv, 0);
            // Neighbours that a near surface cut short stand for nothing beyond it.
            float w = exp(-0.5 * dot(offset, offset)) * (sp.w >= 0.25 * min(ownSpan.w, MaxDistance * 0.001) ? 1.0 : 0.01);
            fillColor += ScheduledColorTexture.SampleLevel(ScheduledColorSampler, buv, 0) * w;
            fillNodes += ScheduledNodesTexture.SampleLevel(ScheduledNodesSampler, buv, 0) * w;
            fillSpan += sp * w;
            fillWeight += w;
        }
        o.Color = fillColor / fillWeight;
        o.Nodes = fillNodes / fillWeight;
        o.Span = fillSpan / fillWeight;
        o.Age = float4(0.5, 0.0, 0.0, 1.0);   // the next sample marched here replaces most of it
    }
    o.Color = Finite(o.Color, 0.0, float4(65000.0, 65000.0, 65000.0, 1.0));
    o.Nodes = Finite(o.Nodes, 0.0, 1.0);
    o.Span = Finite(o.Span, 0.0, CloudSkyKm);
    return o;
}

// ---- Pass 3: the composite (N1 §3.5, decision 6) -----------------------------------------------------------------------
// At full resolution, each of the four nearest history texels evaluates its transmittance function at the pixel's own
// distance and contributes bilinearly: no depth matching, no edge march, no block at a silhouette. A texel whose march
// ended in front of the pixel (a nearer surface filled its whole block) knows nothing of the clouds beyond and is left
// out. Returns (L, T) for dst · T + L, and the distance at which the clouds hide half of what is behind (the TAA depth).
float4 CloudsAt(float2 uv, float distance, out float halfDistance)
{
    float2 tc = uv * MarchGrid.xy - 0.5;
    float2 t0 = floor(tc);
    float2 f = tc - t0;
    float4 sum = 0.0;
    float weight = 0.0;
    float2 halfSum = 0.0;
    float reach = min(distance, MaxDistance);
    // The four texels' first clouds in one gather: where all of them lie at or beyond the pixel (the ground under a deck,
    // the sky between cumulus), nothing is in front of it and the colour and node reads are skipped.
    float4 firsts = CloudSpanTexture.GatherRed(CloudSpanSampler, (t0 + 1.0) * MarchGrid.zw) * 1000.0;
    halfDistance = 1e9;
    [branch] if (all(firsts >= reach))
        return float4(0.0, 0.0, 0.0, 1.0);
    [unroll] for (uint q = 0; q < 4; q++)
    {
        float2 o = QuadOffset[q];
        float2 tuv = (t0 + o + 0.5) * MarchGrid.zw;
        float4 c = CloudColorTexture.SampleLevel(CloudColorSampler, tuv, 0);
        float4 nodes, span;
        CloudNodesDecode(CloudNodesTexture.SampleLevel(CloudNodesSampler, tuv, 0), CloudSpanTexture.SampleLevel(CloudSpanSampler, tuv, 0),
                         nodes, span);
        float bil = (o.x > 0.5 ? f.x : 1.0 - f.x) * (o.y > 0.5 ? f.y : 1.0 - f.y) + 1e-4;
        // A texel whose march ended in front of the pixel (a nearer surface filled its block) knows nothing beyond: faded
        // out continuously below 95 % of the pixel's distance (a hard cut switches a texel of a reprojected history in and
        // out as its stored surface drifts with the parallax).
        float w = bil * max(smoothstep(0.6, 0.95, span.w / max(reach, 1.0)), 1e-3);
        float tauTotal = -log(max(c.a, 1e-9));
        float T = exp(-CloudTauAt(nodes, span.xy, tauTotal, distance));
        float opacity = 1.0 - c.a;
        // The share of the clouds' light in front of the pixel, (1 − T) / (1 − T_total), at most 1: the transmittance
        // function and the total come from separate blends of the history, and a texel whose total is nearly clear while
        // its nodes still hold a cloud would multiply its light without bound.
        float3 L = c.rgb * saturate((1.0 - T) / max(opacity, 1e-5));
        sum += float4(L, T) * w;
        weight += w;
        if (T < 0.5)
            halfSum += float2(min(nodes.y, distance), 1.0) * w;
    }
    halfDistance = halfSum.y > 0.0 ? halfSum.x / halfSum.y : 1e9;
    return sum / max(weight, 1e-9);
}

// Opacity above which a pixel carries the clouds' motion (CloudMotion).
static const float CloudMotionOpacity = 0.2;

// The clouds' screen motion for the frame's TAA (HdrTargets.Motion: current − previous uv) where they show (opacity above
// CloudMotionOpacity) and lie in front of the opaque scene: the point at their TAA depth moved back by the camera and by
// the wind's drift of the cloud field, blended by their opacity with the motion of the static background behind them
// (the camera's alone; the sky's is its rotation). y carries +16 (PostTemporal.fx CloudMotionTag): their reprojection is
// exact, so the resolve keeps the wide variance box of still pixels for them; w = 0 elsewhere, where the blend keeps the
// scene's motion (moving objects in front of the clouds). The blend runs from CloudMotionOpacity to 1 −
// CloudMotionOpacity, so the motion is continuous across a cloud edge and the ground seen through a gap keeps its own.
float4 CloudMotion(RayOut i, float opacity, float taaDepth, float sceneDepth)
{
    if (opacity <= CloudMotionOpacity || taaDepth >= sceneDepth * 0.98)
        return 0.0;
    float cloudW;
    float2 cloud = PreviousUv(i.Ray * taaDepth, cloudW);
    float4 background = mul(float4(i.Ray * min(sceneDepth, 1.0e7) + CameraDelta, 1.0), PreviousViewProjection);
    if (cloudW <= 0.0 || background.w <= 0.0)
        return 0.0;
    float2 backgroundUv = background.xy / background.w * float2(0.5, -0.5) + 0.5;
    float2 previous = lerp(backgroundUv, cloud, smoothstep(CloudMotionOpacity, 1.0 - CloudMotionOpacity, opacity));
    return float4(i.Uv - previous + float2(0.0, 16.0), 0.0, 1.0);
}

// The clouds at a pixel and their TAA view depth (the distance where they hide half, 1e9 where they hide less).
float4 CompositeAt(RayOut i, out float taaDepth, out float sceneDepth)
{
    sceneDepth = SceneViewDepth(i.Uv);
    float rayLength = length(i.Ray);
    float halfDistance;
    float4 clouds = CloudsAt(i.Uv, sceneDepth * rayLength, halfDistance);
    taaDepth = clouds.a < 0.5 ? halfDistance / rayLength : 1e9;
    return clouds;
}

float4 PS_Composite(RayOut i) : SV_Target0
{
    float taaDepth, sceneDepth;
    return CompositeAt(i, taaDepth, sceneDepth);
}

struct CompositeMotionOut
{
    float4 Color : SV_Target0;
    float4 Motion : SV_Target1;
    float4 Depth : SV_Target2;   // r the clouds' TAA view depth (1e9 where they hide less than half), for PS_DepthMerge
};

// Composite, cloud motion and their TAA depth in one full-resolution pass (scene colour, TAA motion, a depth target).
CompositeMotionOut PS_CompositeMotion(RayOut i)
{
    float taaDepth, sceneDepth;
    CompositeMotionOut o;
    o.Color = CompositeAt(i, taaDepth, sceneDepth);
    o.Motion = CloudMotion(i, 1.0 - o.Color.a, taaDepth, sceneDepth);
    o.Depth = float4(taaDepth, 0.0, 0.0, 1.0);
    return o;
}

// Lowers the frame's linear depth to the clouds' TAA depth written by the composite (blend Min keeps whichever is nearer)
// where they hide more than half of what is behind them, so depth and motion agree. (The composite cannot write it
// itself: it reads the linear depth.)
Texture2D<float4> CloudTaaDepthTexture : register(t0);
SamplerState CloudTaaDepthSampler : register(s0) = sampler_state { Texture = (CloudTaaDepthTexture); MinFilter = Point; MagFilter = Point; MipFilter = None; AddressU = Clamp; AddressV = Clamp; };

float4 PS_DepthMerge(RayOut i) : SV_Target0
{
    float taaDepth = CloudTaaDepthTexture.SampleLevel(CloudTaaDepthSampler, i.Uv, 0).r;
    if (taaDepth > 1.0e8)
        discard;   // no cloud hides the scene here: the min blend would keep the scene's depth anyway
    return float4(taaDepth, 0.0, 0.0, 1.0);
}

// ---- Pass 4: transmittance cascades (N1 §3.1) ------------------------------------------------------------------------
// The interval of a ray from a point at altitude h0 inside the shell [hb, ht], given b = dir · (point − planet centre):
// (t0, t1) with t1 <= t0 when it misses.
float2 ShellFrom(float b, float h0, float hb, float ht)
{
    float2 top = SphereRoots(b, h0, ht);
    float2 bot = SphereRoots(b, h0, hb);
    bool hitBot = bot.x <= bot.y && bot.x > 0.0;
    if (h0 > ht)
    {
        if (top.x > top.y || top.x < 0.0)
            return float2(1.0, 0.0);
        return float2(top.x, hitBot ? bot.x : top.y);
    }
    if (h0 < hb)
        return float2(bot.y, top.y);
    return float2(0.0, hitBot ? bot.x : top.y);
}

// One texel of the atlas: the near cascade's per-layer maps side by side in the first ShadowParams.x rows, the far
// cascade's below. Along the texel's line towards the sun: where it enters the layer stack (the top of the highest
// layer, any sun elevation), then, for this texel's layer, the first cloud, the mean extinction behind it and the
// optical depth across the layer, marched with the coarse density the far march reads.
float4 PS_ShadowCascade(RayOut i) : SV_Target0
{
    float2 pixel = floor(i.Position.xy);
    bool near = pixel.y < ShadowParams.x;
    float n = near ? ShadowParams.x : ShadowParams.y;
    float4 cascade = near ? ShadowNear : ShadowFar;
    uint layer = (uint)(pixel.x / n);
    float2 texel = float2(pixel.x - layer * n, near ? pixel.y : pixel.y - ShadowParams.x);
    uint count = (uint)min(LayerCount, (float)MaxLayers);
    if (layer >= count || texel.y >= n)
        return float4(0.0, 0.0, 0.0, 0.0);
    float2 ab = (texel + 0.5) / n - 0.5;
    float3 p0 = cascade.xyz + (ShadowRight * ab.x + ShadowUp * ab.y) * cascade.w;
    float3 planet = float3(0.0, EarthRadius + CameraAltitude, 0.0);

    // The line's entry into the stack: the sunward crossing of the highest top.
    float highest = LayerGeom[count - 1].y;
    float h0 = AltitudeAt(p0);
    float2 roots = SphereRoots(dot(ShadowSun, p0 + planet), h0, highest);
    if (roots.x > roots.y)
        return float4(0.0, 0.0, 0.0, 0.0);   // the line passes above the whole stack
    float sTop = roots.y;                     // the sunward crossing (behind p0 when p0 is above the stack)
    float3 entry = p0 + ShadowSun * sTop;
    float hEntry = highest;                   // on that sphere (AltitudeAt's second order could put it just above)
    float3 dir = -ShadowSun;

    Layer l = SelectLayer(layer);
    float2 seg = ShellFrom(dot(dir, entry + planet), hEntry, max(l.Geom.x, GroundAltitude), l.Geom.y);
    float front = 1e7, od = 0.0, last = 0.0;
    if (seg.y > seg.x)
    {
        uint steps = (uint)(near ? ShadowParams.z : ShadowParams.w);
        float ds = (seg.y - seg.x) / steps;
        [loop] for (uint k = 0; k < steps; k++)
        {
            float t = seg.x + (k + 0.5) * ds;
            float3 p = entry + dir * t;
            float h = AltitudeAt(p);
            float hn = (h - l.Geom.x) * l.Geom.z;
            if (hn >= 0.0 && hn <= 1.0)
            {
                float sigma = Contrast(ShapeDensity(CloudPosition(p, h, hn, l), hn, Coverage(p, hn, l, LargeAt(p, l)), l, 2.5)) * l.Geom.w;
                if (sigma > 1e-6)
                {
                    front = min(front, t - 0.5 * ds);
                    last = t + 0.5 * ds;
                    od += sigma * ds;
                }
            }
        }
    }
    // A clear texel keeps the layer's entry as its front, so filtering between clear and cloudy texels stays smooth.
    if (front > 1e6)
    {
        front = max(seg.x, 0.0);
        last = front;
    }
    float span = max(last - front, 1.0);
    // Kilometres; the line's entry measured along the sun from the cascade's centre plane.
    return float4(front * 0.001, od / span * 1000.0, od, (sTop + dot(p0 - cascade.xyz, ShadowSun)) * 0.001);
}

// ---- Pass 5: transmittance of the sun's and the Moon's discs (N1 decision 11) ------------------------------------------
// The clouds between the camera and each disc, at the march's full-detail density and in fp32, through every layer and
// the cirrus sheet: the march stops at T = 0.01, and 1 % of the solar disc (≈ 1.6·10⁹ cd/m²) still outshines a storm's
// base ten thousand times (FECHA 4.12). BodySlices pixels per disc (row 0 the sun, row 1 the Moon) each integrate one
// slice of every layer's segment along it; the disc's own pixels sum them (Atmosphere/BodyTransmittance.hlsli), so no
// reduction pass (and no render-target switch) is needed.
static const uint BodySlices = 64;          // CloudRenderer.BodySlices, BODY_SLICES
static const uint BodyStepsPerSlice = 16;   // 1 024 samples per layer: ≤ 100 m steps on a 100 km grazing path

float4 PS_BodySlices(RayOut i) : SV_Target0
{
    uint2 pixel = (uint2)i.Position.xy;
    float3 rd = pixel.y == 0 ? SunDirection : MoonDirection;
    float b = rd.y * (EarthRadius + CameraAltitude);
    uint count = (uint)min(LayerCount, (float)MaxLayers);
    float od = 0.0;
    [loop] for (uint k = 0; k < count; k++)
    {
        Layer l = SelectLayer(k);
        float2 seg = ShellSegment(b, max(l.Geom.x, GroundAltitude), l.Geom.y);
        if (seg.y <= seg.x)
            continue;
        float slice = (seg.y - seg.x) / BodySlices;
        float ds = slice / BodyStepsPerSlice;
        float t0 = seg.x + pixel.x * slice;
        [loop] for (uint n = 0; n < BodyStepsPerSlice; n++)
        {
            float3 p = rd * (t0 + (n + 0.5) * ds);
            float h = AltitudeAt(p);
            float hn = (h - l.Geom.x) * l.Geom.z;
            if (hn >= 0.0 && hn <= 1.0)
            {
                float3 q = CloudPosition(p, h, hn, l);
                float base = ShapeDensity(q, hn, Coverage(p, hn, l, LargeAt(p, l)), l, 0.0);
                if (base > 0.0)
                    od += Contrast(Erode(base, q, hn, l, 1.0)) * l.Geom.w * ds;
            }
        }
    }
    [branch] if (pixel.x == 0 && CirrusGeom.w > 0.0)
    {
        float2 r = SphereRoots(b, CameraAltitude, CirrusGeom.x);
        float t = CameraAltitude < CirrusGeom.x ? r.y : r.x;
        if (r.x <= r.y && t > 0.0)
            od += CirrusOpticalDepth(rd * t, rd);
    }
    return float4(od, 0.0, 0.0, 1.0);
}

#define CLOUD_TECHNIQUE(name, ps) technique name { pass P0 { VertexShader = compile vs_6_0 VS_Ray(); PixelShader = compile ps_6_0 ps(); } }
CLOUD_TECHNIQUE(March, PS_March)
CLOUD_TECHNIQUE(MarchNeed, PS_MarchNeed)
CLOUD_TECHNIQUE(MarchExtra, PS_MarchExtra)
CLOUD_TECHNIQUE(Reconstruct, PS_Reconstruct)
CLOUD_TECHNIQUE(Composite, PS_Composite)
CLOUD_TECHNIQUE(DepthMerge, PS_DepthMerge)
CLOUD_TECHNIQUE(CompositeMotion, PS_CompositeMotion)
CLOUD_TECHNIQUE(Column, PS_Column)
CLOUD_TECHNIQUE(ShadowCascade, PS_ShadowCascade)
CLOUD_TECHNIQUE(BodySlices, PS_BodySlices)
