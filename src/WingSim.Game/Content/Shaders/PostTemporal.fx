// Temporal anti-aliasing resolve (Graphics/Post/TemporalAntiAliasing.cs), in HDR before bloom/tonemap.
// After Karis, "High Quality Temporal Supersampling" (SIGGRAPH 2014), Pedersen, "Temporal Reprojection
// Anti-Aliasing in INSIDE" (GDC 2016) and Salvi, "An excursion in temporal supersampling" (GDC 2016):
//  - current sample: Gaussian reconstruction around the unjittered pixel centre from the 5-tap cross
//    (centre + 4 neighbours), which also gives the variance box: the pass is bound by fp16 texture
//    fetches on a GTX 1050 Ti (≈ 0.05 ms per full-screen RGBA16F tap at 1600×900), and the 4 diagonal
//    taps of a 3×3 cost 0.19 ms for little visible gain;
//  - motion: the closest depth of an X pattern (dilates silhouettes); moving objects carry their own
//    motion (HdrTargets.Motion), everything else is reprojected from depth with the camera motion;
//  - history: Catmull-Rom (5 bilinear taps; one bilinear tap for still pixels), clipped towards the
//    YCoCg neighbourhood variance box;
//  - disocclusion: the history stores 1000 / view depth in alpha (linear in screen space on planes, so
//    bilinear lookups stay exact on the ground); a mismatch with the expected depth drops the history;
//  - blending in a reversible tonemapped space c / (1 + Y) (Karis), which keeps HDR fireflies (sun glints,
//    lamp lenses) from dominating; the feedback grows with the motion speed to limit resampling blur.
// Outputs: COLOR0 = new history (tonemapped space, alpha = 1000 / depth), COLOR1 = resolved linear HDR.
#include "Post.fxh"

texture Scene;
sampler SceneSampler = sampler_state
{
    Texture = <Scene>;
    MinFilter = Point; MagFilter = Point; MipFilter = None;
    AddressU = Clamp; AddressV = Clamp;
};

texture SceneDepth;
sampler DepthSampler = sampler_state
{
    Texture = <SceneDepth>;
    MinFilter = Point; MagFilter = Point; MipFilter = None;
    AddressU = Clamp; AddressV = Clamp;
};

texture Motion;
sampler MotionSampler = sampler_state
{
    Texture = <Motion>;
    MinFilter = Point; MagFilter = Point; MipFilter = None;
    AddressU = Clamp; AddressV = Clamp;
};

texture History;
sampler HistorySampler = sampler_state
{
    Texture = <History>;
    MinFilter = Linear; MagFilter = Linear; MipFilter = None;
    AddressU = Clamp; AddressV = Clamp;
};

float4 TexelSize;      // xy = 1 / size, zw = size (render resolution)
// Reconstruction weights of the cross (centre, left, right, up, down; normalised; TemporalAntiAliasing.cs):
// the sample of pixel p + o lies at p + o − jitter, so they depend only on this frame's jitter.
float4 FilterWeights;
float FilterWeightDown;
float3 CameraRight;    // render-space camera basis of this frame (camera at the origin)
float3 CameraUp;
float3 CameraForward;
float2 TanHalfFov;     // tan(fov_x / 2), tan(fov_y / 2)
// Columns of Translation(c - c') · previous unjittered ViewProj as rows (no matrices in pixel shaders,
// see Lighting.fxh): current camera-relative position -> previous clip.
float4 PrevClipX;
float4 PrevClipY;
float4 PrevClipW;
float4 BlendParams;    // x current-frame weight at rest, y weight when moving fast, z speed (px/frame) for y, w history valid
float4 ClipParams;     // x variance-box gamma, y pre-exposure ratio (now / previous), z relative depth tolerance

static const float SkyDepth = 1.0e8;          // linear depth at or above this is sky (written as 1e9)
static const float NoMotionThreshold = 3.0;   // HdrTargets.NoMotionThreshold
static const float InverseDepthScale = 1000.0;
static const float2 Diagonals[4] = { float2(-1, -1), float2(1, -1), float2(-1, 1), float2(1, 1) };
static const float2 Cross[5] = { float2(0, 0), float2(-1, 0), float2(1, 0), float2(0, -1), float2(0, 1) };

// Reversible tonemap (Karis 2014): every channel divided by 1 + luminance, so the inverse is exact.
float3 Compress(float3 c)
{
    return c / (1.0 + Luminance(c));
}

float3 Expand(float3 c)
{
    return c / max(1.0 - Luminance(c), 1.0e-4);
}

float3 RgbToYCoCg(float3 c)
{
    return float3(dot(c, float3(0.25, 0.5, 0.25)), dot(c, float3(0.5, 0.0, -0.5)), dot(c, float3(-0.25, 0.5, -0.25)));
}

float3 YCoCgToRgb(float3 c)
{
    return float3(c.x + c.y - c.z, c.x + c.z, c.x - c.y - c.z);
}

float3 SceneAt(float2 uv)
{
    // fp16 can hold Inf after additive passes; keep the tonemap finite.
    return Compress(clamp(tex2Dlod(SceneSampler, float4(uv, 0, 0)).rgb, 0.0, 65000.0));
}

// Catmull-Rom history lookup with 5 bilinear taps (the 4 corner taps of the 9-tap version dropped;
// Jimenez 2016). Returns the filtered colour; centre.a is the bilinear 1000/depth near uv.
float3 SampleHistory(float2 uv, out float centreInverseDepth)
{
    float2 samplePos = uv * TexelSize.zw;
    float2 texPos1 = floor(samplePos - 0.5) + 0.5;
    float2 f = samplePos - texPos1;
    float2 w0 = f * (-0.5 + f * (1.0 - 0.5 * f));
    float2 w1 = 1.0 + f * f * (-2.5 + 1.5 * f);
    float2 w2 = f * (0.5 + f * (2.0 - 1.5 * f));
    float2 w3 = f * f * (-0.5 + 0.5 * f);
    float2 w12 = w1 + w2;
    float2 texPos0 = (texPos1 - 1.0) * TexelSize.xy;
    float2 texPos3 = (texPos1 + 2.0) * TexelSize.xy;
    float2 texPos12 = (texPos1 + w2 / w12) * TexelSize.xy;

    float4 centre = tex2Dlod(HistorySampler, float4(texPos12, 0, 0));
    float3 result = centre.rgb * (w12.x * w12.y);
    result += tex2Dlod(HistorySampler, float4(texPos12.x, texPos0.y, 0, 0)).rgb * (w12.x * w0.y);
    result += tex2Dlod(HistorySampler, float4(texPos0.x, texPos12.y, 0, 0)).rgb * (w0.x * w12.y);
    result += tex2Dlod(HistorySampler, float4(texPos3.x, texPos12.y, 0, 0)).rgb * (w3.x * w12.y);
    result += tex2Dlod(HistorySampler, float4(texPos12.x, texPos3.y, 0, 0)).rgb * (w12.x * w3.y);
    float weight = w12.x * w12.y + w12.x * w0.y + w0.x * w12.y + w3.x * w12.y + w12.x * w3.y;
    centreInverseDepth = centre.a;
    return max(result / weight, 0.0);
}

// Clips the history towards the centre of the box (Pedersen 2016): keeps its hue, unlike a per-channel clamp.
float3 ClipToBox(float3 history, float3 boxMin, float3 boxMax)
{
    float3 centre = 0.5 * (boxMax + boxMin);
    float3 extent = 0.5 * (boxMax - boxMin) + 1.0e-5;
    float3 offset = history - centre;
    float3 units = abs(offset / extent);
    float m = max(units.x, max(units.y, units.z));
    return m > 1.0 ? centre + offset / m : history;
}

struct ResolveOut
{
    float4 History  : COLOR0;
    float4 Resolved : COLOR1;
};

ResolveOut PS_Resolve(PostVSOut i)
{
    float2 uv = i.Uv;
    float2 texel = TexelSize.xy;

    // 1. Neighbourhood: reconstruction of the unjittered pixel and the variance box (YCoCg).
    float3 filtered = 0.0;
    float3 m1 = 0.0, m2 = 0.0;
    float3 lo = 1.0e9, hi = -1.0e9;
    float weights[5] = { FilterWeights.x, FilterWeights.y, FilterWeights.z, FilterWeights.w, FilterWeightDown };
    [unroll]
    for (int k = 0; k < 5; k++)
    {
        float3 c = SceneAt(uv + Cross[k] * texel);
        float3 ycc = RgbToYCoCg(c);
        m1 += ycc;
        m2 += ycc * ycc;
        lo = min(lo, ycc);
        hi = max(hi, ycc);
        filtered += c * weights[k];
    }
    float3 mean = m1 / 5.0;
    float3 sigma = sqrt(max(m2 / 5.0 - mean * mean, 0.0));

    // 2. Motion of the closest surface in an X pattern (moving silhouettes keep their own motion).
    float depth = tex2Dlod(DepthSampler, float4(uv, 0, 0)).r;
    float closest = depth;
    float2 closestUv = uv;
    float inverseLo = InverseDepthScale / max(depth, 0.1);
    float inverseHi = inverseLo;
    [unroll]
    for (int n = 0; n < 4; n++)
    {
        float2 o = Diagonals[n] * texel;
        float d = tex2Dlod(DepthSampler, float4(uv + o, 0, 0)).r;
        float inverse = InverseDepthScale / max(d, 0.1);
        inverseLo = min(inverseLo, inverse);
        inverseHi = max(inverseHi, inverse);
        if (d < closest)
        {
            closest = d;
            closestUv = uv + o;
        }
    }

    float2 motion = tex2Dlod(MotionSampler, float4(closestUv, 0, 0)).rg;
    float2 previousUv;
    bool checkDepth = false;
    float expectedInverse = 0.0;
    if (motion.x < NoMotionThreshold)
    {
        previousUv = uv - motion;
    }
    else
    {
        // Static surface (or sky) seen through this pixel's unjittered ray at the closest depth.
        float2 ndc = float2(uv.x * 2.0 - 1.0, 1.0 - uv.y * 2.0);
        float3 ray = CameraForward + ndc.x * TanHalfFov.x * CameraRight + ndc.y * TanHalfFov.y * CameraUp;
        bool sky = closest >= SkyDepth;
        float4 p = sky ? float4(ray, 0.0) : float4(ray * closest, 1.0);
        float clipW = dot(p, PrevClipW);
        float2 clipXy = float2(dot(p, PrevClipX), dot(p, PrevClipY));
        previousUv = clipW > 1.0e-6 ? clipXy / clipW * float2(0.5, -0.5) + 0.5 : float2(-1.0, -1.0);
        expectedInverse = sky ? 0.0 : InverseDepthScale / max(clipW, 0.1);
        checkDepth = true;
    }

    // 3. History (a still pixel needs no bicubic resampling: one tap, half the fetch cost).
    float speed = length((uv - previousUv) * TexelSize.zw);
    float historyInverse;
    float3 history;
    [branch]
    if (speed < 0.02)
    {
        float4 h = tex2Dlod(HistorySampler, float4(previousUv, 0, 0));
        history = h.rgb;
        historyInverse = h.a;
    }
    else
    {
        history = SampleHistory(previousUv, historyInverse);
    }
    history = Compress(Expand(history) * ClipParams.y); // pre-exposure changed since last frame
    float currentWeight = lerp(BlendParams.x, BlendParams.y, saturate(speed / BlendParams.z));

    // Variance box. A pixel whose history reprojects to (almost) the same place is static geometry under a
    // still camera: its reprojection is exact and the depth test below guards disocclusion, so the box is
    // widened (ClipParams.w) and not cut to the neighbourhood's min/max. A sub-pixel feature (a runway seen
    // edge-on kilometres away, a roof sliver) is missing from the 5-tap neighbourhood in some jitter frames;
    // the tight box then clipped its accumulated coverage away and it blinked at the jitter rate.
    float still = 1.0 - saturate(speed * 4.0);
    float gamma = ClipParams.x * lerp(1.0, ClipParams.w, still);
    float3 boxMin = lerp(max(lo, mean - gamma * sigma), mean - gamma * sigma, still);
    float3 boxMax = lerp(min(hi, mean + gamma * sigma), mean + gamma * sigma, still);

    bool offScreen = any(previousUv != saturate(previousUv));
    // Disocclusion: the history saw a surface that is not in this pixel's neighbourhood now. The test is a
    // range test, the history's 1/depth against the span of 1/depth around the pixel (plus a relative
    // tolerance): at a silhouette the jittered centre sample alternates between the near and the far surface
    // (hill crest against the sky, roof edge against the terrain), and comparing with the closest surface
    // alone rejected the history every other frame, so static edges shimmered at full aliasing amplitude.
    float tolerance = ClipParams.z * expectedInverse + 1.0e-4;
    bool disoccluded = checkDepth && (historyInverse > inverseHi + tolerance || historyInverse < inverseLo - tolerance);
    float3 clipped = YCoCgToRgb(ClipToBox(RgbToYCoCg(history), boxMin, boxMax));
    // Select rather than lerp to 1: a reset must not let NaN/Inf from stale memory through.
    float3 result = BlendParams.w < 0.5 || offScreen || disoccluded ? filtered : lerp(clipped, filtered, currentWeight);

    ResolveOut o;
    o.History = float4(result, InverseDepthScale / max(depth, 0.1));
    o.Resolved = float4(Expand(result), 1.0);
    return o;
}

technique Resolve
{
    pass P0
    {
        VertexShader = compile VS_SHADERMODEL VS_FullScreen();
        PixelShader = compile PS_SHADERMODEL PS_Resolve();
    }
}
