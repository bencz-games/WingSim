// Volumetric clouds (Engine/Graphics/Clouds/CloudRenderer.cs): ray march at quarter resolution, temporal reconstruction,
// near segment as a medium, Beer shadow map, environment map for the IBL, composite.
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
    float MaxDistance;           // m
    float3 CornerBottomLeft;
    float UseSceneDepth;         // 1 when SceneDepthTexture holds linear view depth (m)
    float3 CornerBottomRight;
    float FootprintAngle;        // angle covered by one march pixel, rad (noise LOD)
    float2 RayUvOffset;          // sub-pixel offset of the rays (the reconstruction pixel a march texel stands for)
    float2 BlueNoiseScale;       // march target size / 64
    float4 MarchParams;          // x blue-noise temporal offset, y steps per layer, z min step (m), w max step growth with distance
    // ---- Lighting
    float4 PhaseParams;          // HG+Draine: x g_HG, y g_D, z alpha, w w_D
    float4 LightParams;          // x ambient scale, y powder strength, z multiple-scattering scale, w output scale
    float4 OctaveParams;         // multiple-scattering octaves (Wrenninge 2017): x a (weight), y b (extinction), z c (anisotropy)
    float DensityContrast;       // the remapped noise density is scaled by it before saturating (Contrast)
    float MarchDirection;        // +1: this draw handles upward rays, −1: downward rays (front-to-back order)
    float LayerCount;
    float NearDistance;          // m: cloud in front of nearer opaque surfaces is integrated per pixel (near pass)
    float4 SunLutParams;         // x 1/max altitude (m), y scale to lux · PreExposure (0: no sun on any cloud), zw texel scale/offset of the table
    // ---- The layer of the current march draw (one draw per layer)
    float4 MarchGeom;            // base, top, 1/thickness, sigma max
    float4 MarchProfile;         // smoothstep profile a, b, c, d
    float4 MarchShape;           // erosion, cellularity, anvil, layer coverage (oktas/8)
    float4 MarchWeather;         // 1/tile size (m), field median, field gain, 1/shape scale (m)
    float4 MarchWeatherUv;       // xy small-scale uv at the camera, zw large-scale uv at the camera
    float4 MarchHex;             // xy the camera in the skewed tiling grid of the shape noise (modulo 1024), z seed
    float4 MarchDetail;          // xyz rotated detail noise coordinate at the camera, w 1/detail scale (m)
    float4 MarchWarp;            // xy wind shear of the top (render x/z, m), zw curl uv at the camera
    // ---- All layers (shadow map, near segment, environment)
    float4 LayerGeom[MaxLayers];
    float4 LayerProfile[MaxLayers];
    float4 LayerShape[MaxLayers];
    float4 LayerWeather[MaxLayers];
    float4 LayerWeatherUv[MaxLayers];
    float4 LayerHex[MaxLayers];
    float4 LayerDetail[MaxLayers];
    float4 LayerWarp[MaxLayers];
    // ---- Shape modelling
    float4 WarpParams;           // x curl warp amplitude (fraction of shape tile), y shape tile / curl tile, w curl change over the layer height
    float BaseCloudMean;         // mean base-cloud value of the shape volume (CloudNoise.BaseCloudMean)
    float4 CoverageThresholds[16]; // base-cloud threshold for coverage w = i/63 (CloudNoise.CoverageThresholds)
    // ---- Cirrus sheet
    float4 CirrusGeom;           // x altitude (m MSL), y vertical optical depth at full cover, z 1/scale (m), w coverage
    float4 CirrusUv;             // xy uv at the camera, zw streak direction (cos, sin)
    float4 CirrusStyle;          // genus: x along-wind frequency (Ci 1, Cs 3), y contrast (Ci 1, Cs 0.25 veil), z cells (Cc 1), w 22° halo (Cs 1)
    // ---- Temporal / composite
    float4x4 PreviousViewProjection;   // previous frame's view · projection (rotation only, camera-relative)
    float3 CameraDelta;          // current camera − previous camera, m
    float3 WindDelta;            // displacement of the cloud field since the previous frame (wind advection), m
    float NearJitterOffset;      // per-frame jitter offset of the full/half-res near passes (0 without TAA)
    float4 TemporalParams;       // xy this frame's sub-pixel offset, z history valid, w blend of fresh samples
    float4 TemporalParams2;      // x march stride, y clip box width (sigmas), z motion blend gain
    float2 MarchJitter;          // this frame's sub-texel offset of the march rays, reconstruction pixels
    float4 MarchSize;            // xy march target size, zw 1/size
    float4 TargetSize;           // xy reconstruction target size, zw 1/size
    float4 NearParams;           // x steps, y max edge segment (m), zw full-res size / 64
    float4 NearTemporalParams;   // x history valid, y weight of this frame, z box widening (share of the range)
    float2 NearBlurStep;         // uv step of one texel along the blur pass's axis
    float3 ShadowFactor;         // fraction of lit-surface radiance left without the direct sun (RenderContext.ShadowFactor)
    float4 ColumnSky;            // rgb clear sky's diffuse irradiance on a horizontal plane above the layers, a ground albedo (PS_Column)
    // ---- Transmittance cascades being built (CloudShadowCascades; the CloudShadow* constants are the finished ones)
    float3 ShadowRight;          // the cascades' axes across the sun
    float3 ShadowUp;
    float3 ShadowSun;            // towards the sun the cascades are built for
    float4 ShadowNear;           // xyz near cascade's centre, camera-relative (m), w its width (m)
    float4 ShadowFar;            // xyz far cascade's centre, camera-relative (m), w its width (m)
    float4 ShadowParams;         // x near texels per side, y far texels per side, z near / w far march steps per layer
};

// Textures. The march group (noise volumes, coverage table) and the reconstruction group (march output, histories)
// are read by different pixel shaders and share registers 0, 1, 2 and 4; the edge march reads both, so the
// reconstruction depth it tests and the curl noise have registers of their own (curl shared t2 with the history: two
// combined image samplers on one binding, VUID-VkDescriptorSetLayoutCreateInfo-binding-00279, one of them unbound).
Texture3D<float4> ShapeTexture : register(t0);
Texture3D<float4> ShapeLowTexture : register(t1);
Texture2D<float4> CurlTexture : register(t3);
Texture3D<float4> DetailTexture : register(t4);
Texture2D<float4> MarchTexture : register(t0);
Texture2D<float4> MarchDepthTexture : register(t1);
Texture2D<float4> HistoryTexture : register(t2);
Texture2D<float4> HistoryDepthTexture : register(t13);
Texture2D<float4> NearBlurInput : register(t4);
Texture2D<float4> WeatherTexture : register(t5);
Texture2D<float4> BlueNoiseTexture : register(t6);
Texture2D<float4> SunLutTexture : register(t7);
Texture2D<float4> SceneDepthTexture : register(t8);
Texture2D<float4> NearMediumTexture : register(t9);
SamplerState ShapeSampler : register(s0) = sampler_state { Texture = (ShapeTexture); MinFilter = Linear; MagFilter = Linear; MipFilter = None; AddressU = Wrap; AddressV = Wrap; AddressW = Wrap; };
SamplerState ShapeLowSampler : register(s1) = sampler_state { Texture = (ShapeLowTexture); MinFilter = Linear; MagFilter = Linear; MipFilter = None; AddressU = Wrap; AddressV = Wrap; AddressW = Wrap; };
SamplerState CurlSampler : register(s3) = sampler_state { Texture = (CurlTexture); MinFilter = Linear; MagFilter = Linear; MipFilter = None; AddressU = Wrap; AddressV = Wrap; };
SamplerState DetailSampler : register(s4) = sampler_state { Texture = (DetailTexture); MinFilter = Linear; MagFilter = Linear; MipFilter = None; AddressU = Wrap; AddressV = Wrap; AddressW = Wrap; };
SamplerState MarchSampler : register(s0) = sampler_state { Texture = (MarchTexture); MinFilter = Linear; MagFilter = Linear; MipFilter = None; AddressU = Clamp; AddressV = Clamp; };
SamplerState MarchDepthSampler : register(s1) = sampler_state { Texture = (MarchDepthTexture); MinFilter = Point; MagFilter = Point; MipFilter = None; AddressU = Clamp; AddressV = Clamp; };
SamplerState HistorySampler : register(s2) = sampler_state { Texture = (HistoryTexture); MinFilter = Linear; MagFilter = Linear; MipFilter = None; AddressU = Clamp; AddressV = Clamp; };
SamplerState HistoryDepthSampler : register(s13) = sampler_state { Texture = (HistoryDepthTexture); MinFilter = Point; MagFilter = Point; MipFilter = None; AddressU = Clamp; AddressV = Clamp; };
SamplerState NearBlurSampler : register(s4) = sampler_state { Texture = (NearBlurInput); MinFilter = Linear; MagFilter = Linear; MipFilter = None; AddressU = Clamp; AddressV = Clamp; };
SamplerState WeatherSampler : register(s5) = sampler_state { Texture = (WeatherTexture); MinFilter = Linear; MagFilter = Linear; MipFilter = None; AddressU = Wrap; AddressV = Wrap; };
SamplerState BlueNoiseSampler : register(s6) = sampler_state { Texture = (BlueNoiseTexture); MinFilter = Point; MagFilter = Point; MipFilter = None; AddressU = Wrap; AddressV = Wrap; };
SamplerState SunLutSampler : register(s7) = sampler_state { Texture = (SunLutTexture); MinFilter = Linear; MagFilter = Linear; MipFilter = None; AddressU = Clamp; AddressV = Clamp; };
SamplerState SceneDepthSampler : register(s8) = sampler_state { Texture = (SceneDepthTexture); MinFilter = Point; MagFilter = Point; MipFilter = None; AddressU = Clamp; AddressV = Clamp; };
SamplerState NearMediumSampler : register(s9) = sampler_state { Texture = (NearMediumTexture); MinFilter = Point; MagFilter = Point; MipFilter = None; AddressU = Clamp; AddressV = Clamp; };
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
    // RayUvOffset moves a march texel onto the reconstruction pixel it stands for (0 for other passes); the scene
    // depth and the ray are both read there.
    o.Uv = i.Uv + RayUvOffset;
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
    l.Hex = MarchHex;
    l.Detail = MarchDetail;
    l.Warp = MarchWarp;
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

// Jendersie & d'Eon 2023: HG + Draine blend for a droplet diameter (parameters computed on the CPU). `scale` shrinks the
// anisotropy for the multiple-scattering octaves (Wrenninge 2017; Hillaire 2016).
float CloudPhase(float mu, float scale)
{
    return lerp(HenyeyGreenstein(mu, PhaseParams.x * scale), Draine(mu, PhaseParams.y * scale, PhaseParams.z), PhaseParams.w);
}

// Phase of the three scattering octaves: octave i has weight a^i, extinction b^i, anisotropy c^i (OctaveParams); octave
// 0 is single scattering, the others stand for multiple scattering and are scaled by LightParams.z.
float3 OctavePhases(float mu)
{
    return float3(CloudPhase(mu, 1.0),
                  CloudPhase(mu, OctaveParams.z) * OctaveParams.x * LightParams.z,
                  CloudPhase(mu, OctaveParams.z * OctaveParams.z) * OctaveParams.x * OctaveParams.x * LightParams.z);
}

// The deepest octave stands for the light diffused through the whole cloud. Exponential octaves (Wrenninge 2017) die
// out like e^(−b²τ) inside a thick cloud, while diffusion through a slab falls off like the two-stream transmittance
// 1 / (1 + ¾(1 − g)τ) (Bohren 1987): the base of a τ ≈ 30 deck transmits ≈ 0.25 of the sunlight, not e^(−4.8).
// OctaveParams.w = ¾(1 − g) of that octave's (more isotropic) phase.
float MultipleScattering(float3 phase, float tauL)
{
    return phase.x * exp(-tauL) + phase.y * exp(-OctaveParams.y * tauL) + phase.z / (1.0 + OctaveParams.w * tauL);
}

// Ambient: sky light from above, occluded towards the base (dark, flat Cu bases), plus light bounced off the ground.
// At the base the cloud above hides the upper sky: what reaches it is roughly the skylight the cloud transmits
// (≈ 0.25 for a 1 km deck), 0.2 of the sky term. With 0.3 the bases of the SBGR ground view were 1.12 × the blue sky
// beside them (the Corfidi photograph, research 12: 0.62–0.88); at 0.2, 0.99, and the Sc deck still transmits 0.255.
float3 CloudAmbient(float hn)
{
    return (SkyAmbient * lerp(0.2, 1.0, smoothstep(0.0, 1.0, hn)) + GroundAmbient * (0.6 * (1.0 - hn))) * LightParams.x;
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
            float rd = c * slab.w, td = 1.0 - rd;
            float beamThrough = 1.0 - c + c * slab.z;
            float rb = below[k];
            float3 beamOut = beam * beamThrough;
            float3 downBase = (beam * (c * slab.y) + down * td + beamOut * (rb * rd)) / (1.0 - rd * rb);
            float3 upBase = (downBase + beamOut) * rb;
            float3 upTop = beam * slab.x + down * slab.w + upBase * (1.0 - slab.w);
            float3 downBaseCloud = beam * slab.y + down * (1.0 - slab.w) + upBase * slab.w;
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

// ---- Pass 1: ray march, one draw per layer ------------------------------------------------------------------------
// Each draw marches a single layer and is blended front-to-back with the "under" operator (rgb += T_acc·rgb_layer,
// a = T_acc·T_layer). Rays going up visit the layers in ascending order and rays going down in descending order, so
// every pixel composites its layers in the right order.
struct MarchOutput
{
    float4 Color : SV_Target0;   // rgb in-scattered radiance, a transmittance of this layer
    float4 Depth : SV_Target1;   // r sum of distance × weight (km), g sum of weights, a transmittance
};

float RayLimitFrom(float tLimit, float b, float rayLength, float2 uv)
{
    if (CameraAltitude > GroundAltitude)
    {
        float2 g = SphereRoots(b, CameraAltitude, GroundAltitude);
        if (g.x <= g.y && g.x > 0.0)
            tLimit = min(tLimit, g.x);
    }
    if (UseSceneDepth > 0.5)
        tLimit = min(tLimit, SceneViewDepth(uv) * rayLength);
    return tLimit;
}

// Weight of the layer's own distance in the reprojection depth (AnchorWeight × the distance where the ray crosses the
// layer, added to the transmittance-weighted cloud distance). A ray through a gap of the layer has no cloud to weigh: its
// depth was the march's far limit, so the reconstruction reprojected the gap as if it were at the horizon. In cruise the
// gaps of the deck below then trailed behind the camera's motion and the history filled them with the cloud around them
// (gaps shrunk and blurred against the full-resolution reference, research 12). The gap belongs to the layer and moves
// with it. Against a cloud's own weight (≥ 0.01 where it shows) the anchor is negligible.
static const float AnchorWeight = 1e-3;

// Aerial perspective at the layer's mean depth: haze in front of the cloud replaces part of it. `anchor` is the distance
// where the ray crosses the layer (AnchorWeight).
MarchOutput FinishLayer(float3 rd, float3 L, float T, float depthSum, float depthWeight, float anchor)
{
    float depth = depthWeight > 1e-4 ? depthSum / depthWeight : MaxDistance;
    float3 tap = HazeTransmittance(rd, depth);
    float3 haze = SkySample(normalize(float3(rd.x, max(rd.y, -0.02), rd.z)));
    MarchOutput o;
    o.Color = float4((L * tap + haze * (1.0 - T) * (1.0 - tap)) * LightParams.w, T);
    o.Depth = float4((depthSum + anchor * AnchorWeight) * 0.001, depthWeight + AnchorWeight, 0.0, T);
    return o;
}

MarchOutput Identity()
{
    MarchOutput o;
    o.Color = float4(0.0, 0.0, 0.0, 1.0);
    o.Depth = float4(0.0, 0.0, 0.0, 1.0);
    return o;
}

MarchOutput PS_MarchLayer(RayOut i)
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
    float t1 = min(seg.y, RayLimitFrom(MaxDistance, b, rayLength, i.Uv));
    if (t1 <= t0)
        return Identity();
    // Inside thick cloud nothing beyond the near segment shows through: skip the far march.
    if (exp(-NearMediumTexture.SampleLevel(NearMediumSampler, i.Uv, 0).a * NearDistance) < 0.005)
        return Identity();

    float jitter = frac(BlueNoiseTexture.SampleLevel(BlueNoiseSampler, i.Uv * BlueNoiseScale, 0).r + MarchParams.x);
    float large = LargeAt(rd * (0.5 * (t0 + t1)), l);
    float3 phase = OctavePhases(dot(rd, SunDirection));
    // Powder (Beer-Powder, HZD 2015) only away from the sun, as in Nubis 2017.
    float powderWeight = LightParams.y * saturate(0.5 - 0.5 * dot(rd, SunDirection));

    float3 L = 0.0;
    float T = 1.0;
    float depthSum = 0.0, depthWeight = 0.0;
    // Step: a fixed count across the layer segment, kept between a near bound (fine detail close by) and a far bound
    // that grows with distance, so a camera inside a thick layer still samples densely near itself.
    float dsSegment = (t1 - t0) / MarchParams.y;
    float ds = clamp(dsSegment, MarchParams.z + t0 * 0.004, MarchParams.z + t0 * MarchParams.w);
    float t = t0 + ds * jitter;
    // Surface refinement: the first cloud sample after an empty stride lies anywhere up to two strides inside the
    // cloud. Lit from there, a top's brightness followed the depth of that sample below the surface, which repeats along
    // spherical shells of the step grid around the camera: rings at every step crossing on each dome (rim-and-hollow
    // "craters" seen from above; steps are 100–200 m at cruise distances). On a hit the march bisects the empty stride
    // for the surface and resumes just under it.
    bool wasEmpty = false;
    [loop] for (uint n = 0; n < 200; n++)
    {
        if (t >= t1 || T < 0.01)
            break;
        float3 p = rd * t;
        float h = AltitudeAt(p);
        float hn = (h - l.Geom.x) * l.Geom.z;
        float stepScale = 2.0;   // empty space: stride twice as far (HZD "cheap" mode)
        if (hn >= 0.0 && hn <= 1.0)
        {
            // Noise LOD from the larger of the pixel footprint and the step: coarse volume where the fine one would
            // alias, erosion faded out where the detail texels get smaller than about two pixels.
            float footprint = max(ds * 0.5, t * FootprintAngle);
            float mip = clamp(log2(footprint * l.Weather.w * 128.0), 0.0, 3.0);   // texel = tile / 128
            float detailFade = saturate(2.0 - footprint * l.Detail.w * 32.0 * 0.5);
            float w = Coverage(p, hn, l, large);
            float3 q = CloudPosition(p, h, hn, l);
            float threshold = CoverageThreshold(w);
            ShapeTiling tiling = (ShapeTiling)0;
            float base = 0.0;
            [branch] if (EmptyBelow(hn, threshold, l) < 1.0)
            {
                tiling = TilingAt(q, l);
                base = TiledDensity(tiling, 0.0, mip, hn, threshold, l);
            }
            // Where the light is read. The first sample after an empty stride lies anywhere up to two strides
            // inside the cloud (100–200 m at cruise distances); lit from there, a top's brightness followed that
            // depth, which repeats along spherical shells of the step grid around the camera: rings on every dome
            // (rim-and-hollow "craters" from above, dark ellipses on bases seen edge-on). On a hit the empty stride is
            // bisected for the surface and the sample is lit from just under it, within the first optical depth
            // (≈ 1/σmax) where a dense cloud's brightness comes from. The probes read this sample's tiling copies,
            // coverage and curl warp (smooth over a few hundred metres): one shape fetch each, and no extra samples.
            float3 lightP = p;
            float lightH = h;
            float3 lightDelta = 0.0;
            [branch] if (base > 0.0 && wasEmpty && T > 0.5 && t < 15000.0)
            {
                // Three probes at once (independent fetches, one latency), dominant copy only: the surface lies
                // between the last empty probe and the first cloudy one, ±1/8 of the stride.
                float lo = max(t - 2.0 * ds, t0);
                float quarter = 0.25 * (t - lo);
                float hi = t;
                [unroll] for (int k = 2; k >= 0; k--)
                {
                    float tk = lo + quarter * (k + 1);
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
                // Pre-filtered contrast: an edge sharper than about two march pixels aliases into stair steps at the
                // march grid that the reconstruction cannot remove under motion, so the contrast fades towards 1 where
                // a march pixel covers more than ~75 m of cloud.
                base = saturate(base * clamp(150.0 / footprint, 1.0, DensityContrast));
                float sigma = base * l.Geom.w;
                if (sigma > 1e-6)
                {
                    // No sun on any cloud (night: SunLutParams.y = 0): no light march, only the ambient term.
                    float3 source = CloudAmbient(hn);
                    [branch] if (SunLutParams.y > 0.0)
                    {
                        float tauL = LightOpticalDepth(lightP, lightH, tiling, lightDelta, threshold, l, t, frac(jitter + n * 0.618034));
                        float powder = lerp(1.0, 1.0 - exp(-2.0 * tauL - 0.15), powderWeight);
                        source += SunAt(lightH) * (MultipleScattering(phase, tauL) * powder);
                    }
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
        else
        {
            wasEmpty = true;
        }
        t += ds * stepScale;
        ds = clamp(dsSegment, MarchParams.z, MarchParams.z + t * MarchParams.w);
    }
    return FinishLayer(rd, L, T, depthSum, depthWeight, 0.5 * (t0 + t1));
}

// Cirrus: a thin 2D sheet at CirrusGeom.x, sorted with the volumetric layers by altitude. Its density (0–cover) at the
// camera-relative point p of the sheet; the slant optical depth is CirrusGeom.y · density / |cos| of the ray to the
// local vertical (CirrusOpticalDepth).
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

MarchOutput PS_MarchCirrus(RayOut i)
{
    float rayLength = length(i.Ray);
    float3 rd = i.Ray / rayLength;
    if ((rd.y >= 0.0 ? 1.0 : -1.0) != MarchDirection)
        return Identity();
    float b = rd.y * (EarthRadius + CameraAltitude);
    float2 r = SphereRoots(b, CameraAltitude, CirrusGeom.x);
    float t = CameraAltitude < CirrusGeom.x ? r.y : r.x;
    // The sheet is not limited by the march range: a veil reaches the horizon, where FinishLayer's aerial perspective
    // fades it, instead of ending in an edge.
    if (r.x > r.y || t <= 0.0 || t > RayLimitFrom(1e7, b, rayLength, i.Uv))
        return Identity();

    float3 p = rd * t;
    float tc = exp(-CirrusOpticalDepth(p, rd));
    float mu = dot(rd, SunDirection);
    // Ice crystals: strongly forward-scattering HG; hexagonal columns and plates refract at 22° (minimum deviation): a
    // veil of Cs shows the halo ring.
    float ring = acos(clamp(mu, -1.0, 1.0)) - 0.3840;
    float halo = CirrusStyle.w * 0.35 * exp(-ring * ring / (2.0 * 0.012 * 0.012));
    float3 source = SunAt(CirrusGeom.x) * (HenyeyGreenstein(mu, 0.75) * 0.7 + 0.3 / (4.0 * PI) + halo) + SkyAmbient * LightParams.x;
    return FinishLayer(rd, source * (1.0 - tc), tc, t * (1.0 - tc), 1.0 - tc, t);
}

// ---- Pass 2: temporal reconstruction (half resolution) ------------------------------------------------------------
// Every reconstruction pixel keeps (L, T) plus two depths: the cloud's transmittance-weighted distance (for
// reprojection) and the scene view depth its samples were bounded by (for disocclusion and for the depth-aware
// upsample). Fresh march samples are combined by joint-bilateral weights (bilinear × scene depth match), the
// reprojected history is clipped to the YCoCg mean ± γσ box of those samples (Salvi 2016; Karis 2014), rejected on
// scene-depth changes, and blended with an α that grows with screen motion.
static const float2 QuadOffset[4] = { float2(0, 0), float2(1, 0), float2(0, 1), float2(1, 1) };

float MarchDepth(float2 uv)
{
    float2 d = MarchDepthTexture.SampleLevel(MarchDepthSampler, uv, 0).rg;
    return d.y > 1e-6 ? d.x * 1000.0 / d.y : MaxDistance;
}

// 1 when two view depths belong to the same surface (relative difference below ~8 %), sky matches sky. Beyond the edge
// march's reach (NearParams.y, 30 km) every surface counts as sky: what lies behind a far cloud does not change it, and
// the terrain's horizon row otherwise matched no reconstruction texel and glittered.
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

// The reconstruction history at uv for a pixel that moved. A bilinear lookup, repeated at every reprojection by a fraction
// of a texel, blurred the history a little more each frame: the edges stayed soft and stepped along the half-resolution
// grid (stairs metric of the approach −0.100 with a bilinear history, −0.13 with Catmull-Rom, the supersampled reference
// −0.27; tools/parity/cloudedges.py). Catmull-Rom with five bilinear taps (the corners left out, Jimenez 2016), held
// within the four texels around uv (no overshoot to grow from frame to frame), and used only where the coverage or the
// shading changes across them: inside a cloud and in clear air it only sharpened the Monte Carlo noise (grain 0.66 →
// 0.70 in the approach), so there the lookup stays bilinear. Mitchell-Netravali (B = C = ⅓) instead of Catmull-Rom kept
// the grain but left the stairs and the blur (stairs −0.061, research 12).
float4 HistoryBicubic(float2 uv)
{
    float2 pos = uv * TargetSize.xy;
    float2 c = floor(pos - 0.5) + 0.5;
    float2 f = pos - c;
    float2 w0 = f * (-0.5 + f * (1.0 - 0.5 * f));
    float2 w1 = 1.0 + f * f * (-2.5 + 1.5 * f);
    float2 w2 = f * (0.5 + f * (2.0 - 1.5 * f));
    float2 w3 = f * f * (-0.5 + 0.5 * f);
    float2 w12 = w1 + w2;
    float2 t0 = (c - 1.0) * TargetSize.zw;
    float2 t3 = (c + 2.0) * TargetSize.zw;
    float2 t12 = (c + w2 / w12) * TargetSize.zw;
    float4 r = HistoryTexture.SampleLevel(HistorySampler, float2(t12.x, t0.y), 0) * (w12.x * w0.y)
             + HistoryTexture.SampleLevel(HistorySampler, float2(t0.x, t12.y), 0) * (w0.x * w12.y)
             + HistoryTexture.SampleLevel(HistorySampler, t12, 0) * (w12.x * w12.y)
             + HistoryTexture.SampleLevel(HistorySampler, float2(t3.x, t12.y), 0) * (w3.x * w12.y)
             + HistoryTexture.SampleLevel(HistorySampler, float2(t12.x, t3.y), 0) * (w12.x * w3.y);
    r /= w12.x * w0.y + w0.x * w12.y + w12.x * w12.y + w3.x * w12.y + w12.x * w3.y;
    // The four texels around uv: the bounds of the cubic and the bilinear lookup.
    float2 t = c * TargetSize.zw;
    float4 a = HistoryTexture.SampleLevel(HistorySampler, t, 0);
    float4 b = HistoryTexture.SampleLevel(HistorySampler, t + float2(TargetSize.z, 0.0), 0);
    float4 d = HistoryTexture.SampleLevel(HistorySampler, t + float2(0.0, TargetSize.w), 0);
    float4 e = HistoryTexture.SampleLevel(HistorySampler, t + TargetSize.zw, 0);
    float4 lo = min(min(a, b), min(d, e)), hi = max(max(a, b), max(d, e));
    r = clamp(r, lo, hi);
    float4 bilinear = lerp(lerp(a, b, f.x), lerp(d, e, f.x), f.y);
    // How much the four texels differ: the spread of the transmittance, or of the luminance relative to the brightest.
    float lumaLo = dot(lo.rgb, float3(0.25, 0.5, 0.25)), lumaHi = dot(hi.rgb, float3(0.25, 0.5, 0.25));
    float spread = max(hi.a - lo.a, (lumaHi - lumaLo) / max(lumaHi, 1e-6));
    r = lerp(bilinear, r, saturate(spread * 8.0));
    return float4(max(r.rgb, 0.0), saturate(r.a));
}

// Where a camera-relative point was on screen last frame (the cloud field drifts with the wind).
float2 PreviousUv(float3 p, out float w)
{
    float4 prev = mul(float4(p + CameraDelta - WindDelta, 1.0), PreviousViewProjection);
    w = prev.w;
    return prev.xy / max(prev.w, 1e-4) * float2(0.5, -0.5) + 0.5;
}

struct TemporalOutput
{
    float4 Color : SV_Target0;   // rgb radiance, a transmittance
    float4 Depth : SV_Target1;   // r cloud distance (m), g scene view depth the samples stop at (m), b TAA depth, a sample count
};

TemporalOutput PS_Temporal(RayOut i)
{
    float2 px = floor(i.Uv * TargetSize.xy);
    float2 uv = (px + 0.5) * TargetSize.zw;
    float sceneDepth = SceneViewDepth(uv);
    float stride = TemporalParams2.x;

    // Continuous march coordinate of this pixel (march texel q stands for pixel q·stride + sub).
    float2 mc = (px - TemporalParams.xy) / stride;
    float2 m0 = floor(mc);
    float2 f = mc - m0;
    bool fresh = f.x < 0.01 && f.y < 0.01;   // a march sample landed exactly here this frame

    float4 sum = 0.0;
    float sumW = 0.0, depthSum = 0.0;
    float3 mean = 0.0, sq = 0.0;
    float meanT = 0.0, sqT = 0.0, statW = 0.0;
    float4 lo = 1e9, hi = -1e9;
    float4 nearest = 0.0;
    float nearestDepth = MaxDistance, bestMatch = -1.0;
    // The 3×3 march texels around the nearest one: the bilinear 2×2 of this pixel is among them (it starts at m0, which is
    // the nearest texel or the one before it), and the clip box is centred on the pixel. The 2×2 alone (right and below
    // only) made a lopsided box: the cloud base orbited in ghosts-cloud kept more noise (ghost check 75 against 67,
    // frame-to-frame 3.0 against 2.8 levels; research 12).
    float2 mn = floor(mc + 0.5);
    [unroll] for (int k = 0; k < 9; k++)
    {
        float2 q = mn + float2(k % 3 - 1, k / 3 - 1);
        float2 muv = (q + 0.5) * MarchSize.zw;
        float4 c = MarchTexture.SampleLevel(MarchSampler, muv, 0);
        float d = MarchDepth(muv);
        // The scene depth where the sample's ray went (its jittered position), not at the texel's centre: a ray that
        // stopped on the aircraft beside a sky pixel holds clear air, and matched by the centre's depth it showed as a
        // speck of sky on the cloud along every silhouette.
        float match = DepthMatch(SceneViewDepth((q * stride + TemporalParams.xy + 0.5 + MarchJitter) * TargetSize.zw), sceneDepth);
        float2 o = q - m0;
        float2 tent = saturate(1.0 - abs(o - f));
        float bil = all(and(o >= 0.0, o <= 1.0)) ? tent.x * tent.y : 0.0;
        float w = bil * match + (bil > 0.0 ? 1e-5 * match : 0.0);
        sum += c * w;
        depthSum += d * w;
        sumW += w;
        float3 y = RgbToYCoCg(c.rgb);
        mean += y * match;
        sq += y * y * match;
        meanT += c.a * match;
        sqT += c.a * c.a * match;
        statW += match;
        if (match > 0.5)
        {
            lo = min(lo, float4(y, c.a));
            hi = max(hi, float4(y, c.a));
        }
        if (bil > 0.0 && match > bestMatch)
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

    // Reproject along the cloud distance.
    float prevW;
    float2 puv = PreviousUv(normalize(RayAt(uv)) * currentDepth, prevW);
    float4 historyDepth = HistoryDepthTexture.SampleLevel(HistoryDepthSampler, puv, 0);   // a: accumulated samples
    bool valid = TemporalParams.z > 0.5 && prevW > 0.0 && all(puv >= 0.0) && all(puv <= 1.0)
                 && DepthMatch(historyDepth.g, sceneDepth) > 0.5;

    // Thin features (the horizon row, a distant ridge) may have no depth-matching fresh sample this frame: then the
    // neighbourhood says nothing about this pixel, so keep the history unclipped and refresh it slowly.
    bool supported = statW > 0.25;
    float4 result = current;
    // A still pixel reads its history with one bilinear tap (at rest the lookup lands on the texel: nothing to blur, and
    // a cubic's negative lobes only sharpen the noise); a moving one bicubic (HistoryBicubic).
    float motion = length((puv - uv) * TargetSize.xy);
    float4 history = 0.0;
    [branch] if (valid)
        history = motion < 0.05 ? HistoryTexture.SampleLevel(HistorySampler, puv, 0) : HistoryBicubic(puv);
    if (valid && !supported)
    {
        result = lerp(history, current, 0.05);
    }
    else if (valid)
    {
        // Variance clipping in YCoCg: the history may only keep what the fresh neighbourhood supports. At rest the box
        // is wide and the blend slow (no shimmer); with screen motion both tighten so nothing ghosts.
        float still = saturate(1.0 - motion * 0.5);
        float gamma = TemporalParams2.y * (1.0 + 1.5 * still);
        // The four fresh samples share one frame's jitter pattern: where a distant cloud is thinner than a march step
        // they hit or miss it together, so their spread is no measure of the Monte Carlo noise. A pixel that moves
        // under 4 texels per frame keeps a noise floor in its box and converges by accumulation.
        float floorShare = saturate(1.0 - motion * 0.25);
        sigma = max(sigma, (0.2 * floorShare) * abs(mean.x));
        sigmaT = max(sigmaT, 0.15 * floorShare);
        // One clip for colour and transmittance together: towards the box centre along the line to the history, by
        // the factor of the most violated axis (Salvi's clip, in four dimensions). Clamping them apart broke the
        // premultiplied pair: at a drifting cloud edge the colour snapped to the fresh samples while the
        // transmittance (wider box) lagged, so rgb / (1 − T) fell far below the cloud's radiance: dark rims along
        // cloud edges and a dark dashed line under distant cloud fields (research 08 §9.3).
        // The box also spans the range of the depth-matching 3×3 texels, so a pixel between two march samples across a
        // cloud edge keeps the partial coverage its jittered samples accumulated.
        float4 boxLo = min(float4(mean, meanT) - float4(gamma * sigma, gamma * sigmaT), lo);
        float4 boxHi = max(float4(mean, meanT) + float4(gamma * sigma, gamma * sigmaT), hi);
        float4 centre = 0.5 * (boxLo + boxHi);
        float4 extent = max(0.5 * (boxHi - boxLo), 1e-5);
        float4 offset = float4(RgbToYCoCg(history.rgb), history.a) - centre;
        float4 ratio = abs(offset) / extent;
        float excess = max(max(ratio.x, ratio.y), max(ratio.z, ratio.w));
        float4 clipped = excess > 1.0 ? centre + offset / excess : centre + offset;
        history = float4(YCoCgToRgb(clipped.xyz), clipped.w);
        // Fresh samples blend in at α (halved at rest); interpolated ones only as fast as the image moves. Right after
        // a cut or a disocclusion the history is a single interpolated frame, so fresh samples average in at 1/(n+1).
        float alpha = fresh ? TemporalParams.w * (1.0 - 0.5 * still) : 0.0;
        float n = historyDepth.a;
        alpha = max(alpha, (fresh ? 1.0 : 0.5) / (n + 1.0));
        alpha = max(alpha, saturate(motion * TemporalParams2.z));
        result = lerp(history, current, alpha);
    }

    // Representative view depth for the frame's TAA, which reprojects the composited image with the linear depth (sky =
    // infinitely far): where the clouds hide more than half of what is behind them — inside fog where the near
    // segment's transmittance reaches ½ (ln 2 / σ̄), otherwise the far cloud's depth.
    float rayLength = length(RayAt(uv));
    float4 near = NearMediumTexture.SampleLevel(NearMediumSampler, uv, 0);
    float nearT = exp(-near.a * min(sceneDepth * rayLength, NearDistance));
    float taaDepth = 1e9;
    if (nearT < 0.5)
        taaDepth = 0.6931 / max(near.a, 1e-6) / rayLength;
    else if (nearT * result.a < 0.5)
        taaDepth = currentDepth / rayLength;

    TemporalOutput o;
    o.Color = Finite(result, 0.0, float4(65000.0, 65000.0, 65000.0, 1.0));
    // Accumulated sample count (fresh samples count 1, interpolated ones a quarter), reset with the history.
    float count = !valid ? 1.0 : supported ? min(historyDepth.a + (fresh ? 1.0 : 0.25), 64.0) : historyDepth.a;
    o.Depth = float4(currentDepth, sceneDepth, taaDepth, count);
    return o;
}

// ---- Pass 3b: near segment ----------------------------------------------------------------------------------------
// The cloud between the camera and min(scene, NearDistance) — what veils the aircraft when flying in or along a layer —
// must follow the full-resolution depth exactly, or silhouettes go blocky. It is marched at half resolution as a
// medium: mean extinction σ̄ and mean source radiance S over the texel's segment; the full-resolution pass evaluates
// T = exp(−σ̄·d), L = S·(1 − T) at each pixel's own distance d. Sun light from the Beer shadow map (no light march).
float4 MarchSegment(float3 rd, float tEnd, float jitter)
{
    float b = rd.y * (EarthRadius + CameraAltitude);
    float3 phase = OctavePhases(dot(rd, SunDirection));
    float3 L = 0.0;
    float T = 1.0;
    // Layers in altitude order along the ray (upward rays ascending, downward descending).
    bool upward = rd.y >= 0.0;
    uint count = (uint)min(LayerCount, (float)MaxLayers);
    uint steps = (uint)NearParams.x;
    [loop] for (uint s = 0; s < count; s++)
    {
        Layer l = SelectLayer(upward ? s : count - 1 - s);
        float2 seg = ShellSegment(b, l.Geom.x, l.Geom.y);
        float t0 = max(seg.x, 0.0);
        float t1 = min(seg.y, tEnd);
        if (t1 > t0 && T > 0.01)
        {
            float ds = (t1 - t0) / steps;
            float t = t0 + ds * jitter;
            // The weather field varies over kilometres: one lookup for the whole (short) segment.
            float3 pm = rd * (0.5 * (t0 + t1));
            float w = Coverage(pm, saturate((AltitudeAt(pm) - l.Geom.x) * l.Geom.z), l, LargeAt(pm, l));
            [loop] for (uint n = 0; n < steps; n++)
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
                        float e = exp(-sigma * ds);
                        L += (SunAt(h) * MultipleScattering(phase, tauL) + CloudAmbient(hn)) * (T * (1.0 - e));
                        T *= e;
                    }
                }
                t += ds;
            }
        }
    }
    return float4(L, T);
}

// Half resolution (reconstruction grid): the near segment of this texel as a medium (S, σ̄).
float4 PS_NearMedium(RayOut i) : SV_Target0
{
    float rayLength = length(i.Ray);
    float3 rd = i.Ray / rayLength;
    float d = min(SceneViewDepth(i.Uv) * rayLength, NearDistance);
    float jitter = frac(BlueNoiseTexture.SampleLevel(BlueNoiseSampler, i.Uv * NearParams.zw, 0).r + NearJitterOffset);
    float4 seg = MarchSegment(rd, d, jitter);
    float opacity = 1.0 - seg.a;
    float sigmaMean = d > 1e-3 ? -log(max(seg.a, 1e-6)) / d : 0.0;
    return float4(opacity > 1e-4 ? seg.rgb / opacity : 0.0, sigmaMean);
}

// Near medium denoise: the near segment is marched with few jittered steps and has no history of its own, so on its
// own it is blue-noise speckle. The medium (mean source S, mean extinction σ̄) is smooth in space: a separable Gaussian
// (σ = 2 texels over ±4) removes most of the variance; taps whose segment length differs (a nearer surface cut them
// short: the aircraft's silhouette) are excluded.
// Five bilinear taps per axis stand for the nine texels (Rákos 2010, "Efficient Gaussian blur with linear sampling"):
// each side tap sits between two texels at the offset that weights them as the Gaussian does.
static const float NearBlurOffsets[3] = { 0.0, 1.4073, 3.2942 };
static const float NearBlurWeights[3] = { 1.0, 1.4890, 0.4600 };

float4 PS_NearBlur(RayOut i) : SV_Target0
{
    float rayLength = length(i.Ray);
    float dc = min(SceneViewDepth(i.Uv) * rayLength, NearDistance);
    float4 sum = 0.0;
    float weight = 0.0;
    [unroll] for (int k = -2; k <= 2; k++)
    {
        float2 uv = i.Uv + NearBlurStep * (k < 0 ? -NearBlurOffsets[-k] : NearBlurOffsets[k]);
        float d = min(SceneViewDepth(uv) * rayLength, NearDistance);
        float w = NearBlurWeights[abs(k)] * (abs(d - dc) <= 0.1 * dc + 1.0 ? 1.0 : 0.0);
        sum += NearBlurInput.SampleLevel(NearBlurSampler, uv, 0) * w;
        weight += w;
    }
    return sum / weight;
}

// Near medium accumulation: the denoised medium of this frame blended into the reprojected history. The medium is a
// property of the ray segment, so it is reprojected through the segment's midpoint (moving with the cloud field), and
// the history is kept only where the segment had the same length last frame and clipped to the neighbourhood of this
// frame's medium.
float4 PS_NearTemporal(RayOut i) : SV_Target0
{
    float rayLength = length(i.Ray);
    float d = min(SceneViewDepth(i.Uv) * rayLength, NearDistance);
    float4 current = NearBlurInput.SampleLevel(NearBlurSampler, i.Uv, 0);
    float4 lo = current, hi = current;
    static const float2 Cross[4] = { float2(-1, 0), float2(1, 0), float2(0, -1), float2(0, 1) };
    [unroll] for (uint k = 0; k < 4; k++)
    {
        float4 c = NearBlurInput.SampleLevel(NearBlurSampler, i.Uv + Cross[k] * TargetSize.zw, 0);
        lo = min(lo, c);
        hi = max(hi, c);
    }
    // Widened by a share of the neighbourhood's range only: a floor relative to the medium kept a stale veil.
    float4 widen = (hi - lo) * NearTemporalParams.z;
    float prevW;
    float2 puv = PreviousUv(i.Ray / rayLength * (0.5 * d), prevW);
    float dPrev = min(HistoryDepthTexture.SampleLevel(HistoryDepthSampler, puv, 0).g * rayLength, NearDistance);
    bool valid = NearTemporalParams.x > 0.5 && prevW > 0.0 && all(puv >= 0.0) && all(puv <= 1.0) && abs(dPrev - d) <= 0.1 * d + 2.0;
    if (!valid)
        return Finite(current, 0.0, 65000.0);
    float4 history = clamp(HistoryTexture.SampleLevel(HistorySampler, puv, 0), lo - widen, hi + widen);
    return Finite(lerp(history, current, NearTemporalParams.y), 0.0, 65000.0);   // source radiance, extinction
}

// ---- Pass 3: composite (full resolution) --------------------------------------------------------------------------

// The far clouds of a silhouette pixel whose four nearest reconstruction texels all lie on the nearer surface: the
// texels of the surrounding 4×4 block at this pixel's depth, weighted by a Gaussian of their distance (σ ≈ 0.7 texel).
// The clouds behind a silhouette are smooth at that scale; marching such pixels at full resolution with the near
// segment's few steps and no history left a speckle of single samples along every silhouette, blue where all of them
// missed a cloud (R-FIX item 4). `found` is false when no texel of the block matches.
float4 EdgeFill(float2 t0, float2 f, float sceneDepth, out bool found)
{
    float4 sum = 0.0;
    float weight = 0.0;
    [unroll] for (int quad = 0; quad < 4; quad++)
    {
        float2 base = t0 + float2((quad & 1) * 2 - 1, (quad >> 1) * 2 - 1);
        float4 g = HistoryDepthTexture.GatherGreen(HistoryDepthSampler, (base + 1.0) * TargetSize.zw).wzxy;
        [unroll] for (uint k = 0; k < 4; k++)
        {
            float2 q = base + QuadOffset[k];
            float2 r = q - t0 - f;
            float w = DepthMatch(g[k], sceneDepth) * exp(-dot(r, r));
            [branch] if (w > 1e-3)
            {
                sum += HistoryTexture.SampleLevel(HistorySampler, (q + 0.5) * TargetSize.zw, 0) * w;
                weight += w;
            }
        }
    }
    found = weight > 1e-3;
    return found ? sum / weight : float4(0.0, 0.0, 0.0, 1.0);
}

// Near medium evaluated at this pixel's exact distance (crisp silhouettes) over the depth-aware far clouds: only
// reconstruction texels whose scene depth matches this pixel's contribute, so a cloud sample from behind the aircraft
// never bleeds onto its silhouette.
float4 CompositeColor(RayOut i)
{
    float sceneDepth = SceneViewDepth(i.Uv);
    float rayLength = length(i.Ray);
    float distance = sceneDepth * rayLength;
    float d = min(distance, NearDistance);
    bool beyond = distance > NearDistance;
    float2 tc = i.Uv * TargetSize.xy - 0.5;
    float2 t0 = floor(tc);
    float4 match;
    // The four texels' scene depth in one fetch (gather order: (0,1), (1,1), (1,0), (0,0); QuadOffset order below).
    float4 g = HistoryDepthTexture.GatherGreen(HistoryDepthSampler, (t0 + 1.0) * TargetSize.zw).wzxy;
    [unroll] for (uint k = 0; k < 4; k++)
    {
        match[k] = DepthMatch(g[k], sceneDepth);
    }
    // Edge pixels (beyond the near segment, no reconstruction texel of the 2×2 at their depth: a silhouette against
    // clouds) take the matching texels around them (EdgeFill); only where none of the 4×4 matches (a sliver of sky inside
    // the aircraft's outline) are they marched here at full resolution, up to the scene or EdgeMaxDistance.
    float2 f = tc - t0;
    bool edge = beyond && max(max(match.x, match.y), max(match.z, match.w)) < 0.1;
    float4 fill = 0.0;
    [branch] if (edge)
    {
        bool found;
        fill = EdgeFill(t0, f, sceneDepth, found);
        [branch] if (!found)
        {
            if (LayerCount < 0.5)
                return float4(0.0, 0.0, 0.0, 1.0);
            float jitter = frac(BlueNoiseTexture.SampleLevel(BlueNoiseSampler, i.Uv * NearParams.zw, 0).r + NearJitterOffset);
            float3 rd = i.Ray / rayLength;
            float b = rd.y * (EarthRadius + CameraAltitude);
            return MarchSegment(rd, min(min(distance, NearParams.y), RayLimitFrom(MaxDistance, b, rayLength, i.Uv)), jitter);
        }
    }
    float4 far = 0.0, medium = 0.0, nearestMedium = 0.0;
    float farW = 0.0, mediumW = 0.0, bestMatch = -1.0;
    [unroll] for (uint n = 0; n < 4; n++)
    {
        float2 o = QuadOffset[n];
        float2 tuv = (t0 + o + 0.5) * TargetSize.zw;
        float bil = (o.x > 0.5 ? f.x : 1.0 - f.x) * (o.y > 0.5 ? f.y : 1.0 - f.y) + 0.02;
        far += HistoryTexture.SampleLevel(HistorySampler, tuv, 0) * (bil * match[n]);
        farW += bil * match[n];
        float4 m = NearMediumTexture.SampleLevel(NearMediumSampler, tuv, 0);
        float covers = min(g[n], sceneDepth) * rayLength >= d - 1.0 ? 1.0 : match[n];
        medium += m * (bil * covers);
        mediumW += bil * covers;
        if (covers > bestMatch)
        {
            bestMatch = covers;
            nearestMedium = m;
        }
    }
    far = edge ? fill : beyond && farW > 1e-4 ? far / farW : float4(0.0, 0.0, 0.0, 1.0);
    medium = mediumW > 1e-4 ? medium / mediumW : nearestMedium;
    float T = exp(-medium.a * d);
    return float4(medium.rgb * (1.0 - T) + T * far.rgb, T * far.a);
}

// The clouds' TAA depth at a full-resolution pixel: the reconstruction texel's (its own TAA depth, or its cloud distance
// where the texel's clouds hid less than half).
float CloudTaaDepth(float2 uv, float3 ray)
{
    float4 depth = HistoryDepthTexture.SampleLevel(HistoryDepthSampler, uv, 0);
    return depth.b < 1.0e8 ? depth.b : depth.r / length(ray);
}

// Opacity above which a pixel carries the clouds' motion (CloudMotion).
static const float CloudMotionOpacity = 0.2;

// The clouds' screen motion for the frame's TAA (HdrTargets.Motion: current − previous uv) where they show (opacity above
// CloudMotionOpacity) and lie in front of the opaque scene: the point at their TAA depth moved back by the camera and by
// the wind's drift of the cloud field, blended by their opacity with the motion of the static background behind them
// (the camera's alone; the sky's is its rotation). y carries +16 (PostTemporal.fx CloudMotionTag): their reprojection
// is exact, so the resolve keeps the wide variance box of still pixels for them, without the depth test and the
// moving-object history; w = 0 elsewhere, where the blend keeps the scene's motion (moving objects in front of the clouds).
// The motion used to switch from the background's to the clouds' where a half-resolution texel's clouds hid more than
// half: a staircase of 2-pixel steps, and the TAA, reprojecting the two sides of it differently, printed it on every
// cloud edge in motion (R-FIX item 4; with SMAA the same edges were smooth). Switching at the full-resolution opacity
// left steps of one pixel; blended, the motion is continuous across the edge, as the edge itself is. The blend runs from
// CloudMotionOpacity to 1 − CloudMotionOpacity: the ground seen through a gap of a deck keeps its own motion.
float4 CloudMotion(RayOut i, float opacity)
{
    float sceneDepth = SceneViewDepth(i.Uv);
    float taaDepth = CloudTaaDepth(i.Uv, i.Ray);
    if (opacity <= CloudMotionOpacity || taaDepth >= sceneDepth * 0.98)
        return 0.0;
    float cloudW, backgroundW;
    float2 cloud = PreviousUv(i.Ray * taaDepth, cloudW);
    float4 background = mul(float4(i.Ray * min(sceneDepth, 1.0e7) + CameraDelta, 1.0), PreviousViewProjection);
    backgroundW = background.w;
    if (cloudW <= 0.0 || backgroundW <= 0.0)
        return 0.0;
    float2 backgroundUv = background.xy / background.w * float2(0.5, -0.5) + 0.5;
    float2 previous = lerp(backgroundUv, cloud, smoothstep(CloudMotionOpacity, 1.0 - CloudMotionOpacity, opacity));
    return float4(i.Uv - previous + float2(0.0, 16.0), 0.0, 1.0);
}

float4 PS_Composite(RayOut i) : SV_Target0
{
    return CompositeColor(i);
}

struct CompositeMotionOut
{
    float4 Color : SV_Target0;
    float4 Motion : SV_Target1;
};

// Composite and cloud motion in one full-resolution pass (scene colour + TAA motion targets).
CompositeMotionOut PS_CompositeMotion(RayOut i)
{
    CompositeMotionOut o;
    o.Color = CompositeColor(i);
    o.Motion = CloudMotion(i, 1.0 - o.Color.a);
    return o;
}

// Lowers the frame's linear depth to the clouds' TAA depth (blend Min keeps whichever is nearer), with the opacity the
// composite gave the pixel (far clouds bilinear, near segment at the pixel's distance), so depth and motion agree.
float4 PS_DepthMerge(RayOut i) : SV_Target0
{
    float rayLength = length(i.Ray);
    float4 near = NearMediumTexture.SampleLevel(NearMediumSampler, i.Uv, 0);
    float nearT = exp(-near.a * min(SceneViewDepth(i.Uv) * rayLength, NearDistance));
    float farT = HistoryTexture.SampleLevel(HistorySampler, i.Uv, 0).a;
    float depth = 1.0 - nearT * farT > 0.5 ? CloudTaaDepth(i.Uv, i.Ray) : 1.0e9;
    if (depth > 1.0e8)
        discard;   // no cloud hides the scene here: the min blend would keep the scene's depth anyway
    return float4(depth, 0.0, 0.0, 1.0);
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

// Cloud shadow on the opaque scene, reconstructed from the linear depth (multiplicative blend, Zero / SrcColor): only
// the direct-sun share of the radiance is removed (RenderContext.ShadowFactor).
float4 PS_SceneShadow(RayOut i) : SV_Target0
{
    float viewDepth = SceneViewDepth(i.Uv);
    if (viewDepth > 1.0e8)
        return 1.0;
    return float4(lerp(ShadowFactor, 1.0, CloudShadow(i.Ray * viewDepth)), 1.0);
}

#define CLOUD_TECHNIQUE(name, ps) technique name { pass P0 { VertexShader = compile vs_6_0 VS_Ray(); PixelShader = compile ps_6_0 ps(); } }
CLOUD_TECHNIQUE(MarchLayer, PS_MarchLayer)
CLOUD_TECHNIQUE(MarchCirrus, PS_MarchCirrus)
CLOUD_TECHNIQUE(Temporal, PS_Temporal)
CLOUD_TECHNIQUE(Composite, PS_Composite)
CLOUD_TECHNIQUE(DepthMerge, PS_DepthMerge)
CLOUD_TECHNIQUE(CompositeMotion, PS_CompositeMotion)
CLOUD_TECHNIQUE(NearMedium, PS_NearMedium)
CLOUD_TECHNIQUE(NearBlur, PS_NearBlur)
CLOUD_TECHNIQUE(NearTemporal, PS_NearTemporal)
CLOUD_TECHNIQUE(Column, PS_Column)
CLOUD_TECHNIQUE(ShadowCascade, PS_ShadowCascade)
CLOUD_TECHNIQUE(BodySlices, PS_BodySlices)
CLOUD_TECHNIQUE(SceneShadow, PS_SceneShadow)
