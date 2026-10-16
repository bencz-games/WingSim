// Temporal anti-aliasing resolve (Graphics/Post/TemporalAntiAliasing.cs), in HDR before bloom and tonemap.
// After Karis, "High Quality Temporal Supersampling" (SIGGRAPH 2014), Pedersen, "Temporal Reprojection Anti-Aliasing
// in INSIDE" (GDC 2016) and Salvi, "An excursion in temporal supersampling" (GDC 2016):
//  - current sample: Gaussian reconstruction around the unjittered pixel centre from the 5-tap cross (centre + 4
//    neighbours), which also gives the variance box (the pass is bound by fp16 fetches on a GTX 1050 Ti: the 4
//    diagonal taps of a 3×3 cost 0.19 ms for little visible gain). The reconstruction sums linear HDR, then compresses:
//    summed in the compressed space, a lamp of a pixel or two (Y ≫ 1, compressed ≈ 1) averaged with its dark neighbours
//    came out at Y ≈ 1.5 whatever its brightness, and the airport lights lost their cores (research 08 §9.1, cause 3);
//  - motion: the closest depth of an X pattern (dilates silhouettes); moving objects carry their own motion
//    (HdrTargets.Motion), and so do the clouds (tagged, Clouds.fx CloudMotion; moving ones take at least
//    CloudCurrentWeight of this frame, their reconstruction having averaged them already); everything else is
//    reprojected from depth with the camera motion;
//  - history: Catmull-Rom (5 bilinear taps; one tap for still pixels), clipped towards the YCoCg variance box;
//  - disocclusion: the history stores 1000 / view depth in alpha (linear in screen space on planes, so bilinear
//    lookups stay exact on the ground); a mismatch with the expected depth drops the history;
//  - blending in the reversible tonemapped space c / (1 + Y) (Karis), which keeps HDR fireflies from dominating; the
//    feedback grows with the motion speed to limit resampling blur;
//  - trust: the frames since the pixel's history was last disturbed (rejected, or the neighbourhood straddled a depth
//    edge in relative motion: an occluder sliding over the background by parallax or a moving object over the clouds),
//    reprojected with the history. The rest treatment of still pixels (wide box, longer memory, kept thin features)
//    assumes nothing can uncover them; it waits until the history has been undisturbed for a whole jitter cycle. The
//    history a camera cut rebuilds from the current frame alone is trusted at once.
// Outputs: SV_Target0 = new history (tonemapped space, alpha = 1000 / depth), SV_Target1 = resolved linear HDR,
// SV_Target2 = trust (0 just disturbed … 1 undisturbed for TrustFrames frames or since a camera cut).
#include "../Core/Common.hlsli"
#include "../Core/Fullscreen.hlsli"

cbuffer PostTemporalConstants : register(b0)
{
    float4 TexelSize;      // xy = 1 / size, zw = size (render resolution: scene, depth, motion)
    float4 OutputSize;     // xy = 1 / size, zw = size of the resolve (history, output): the render size or larger
    // x, y: this frame's jitter in render pixels (the sample of render pixel p lies at p − jitter); z: Gaussian
    // sharpness of the reconstruction (per output pixel²); w: 1 when upsampling (render size < output size).
    float4 JitterParams;
    float3 CameraRight;    // render-space camera basis of this frame (camera at the origin)
    float3 CameraUp;
    float3 CameraForward;
    float2 TanHalfFov;     // tan(fov_x / 2), tan(fov_y / 2)
    float4x4 CurrentToPreviousClip;   // Translation(c − c') · previous unjittered ViewProj (TemporalMath)
    float4 BlendParams;    // x current-frame weight at rest, y weight when moving fast, z speed (px/frame) for y, w history valid
    float4 ClipParams;     // x variance-box gamma, y pre-exposure ratio (now / previous), z relative depth tolerance, w still gamma scale
};

Texture2D<float4> Scene : register(t0);
Texture2D<float4> SceneDepth : register(t1);
Texture2D<float4> Motion : register(t2);
Texture2D<float4> History : register(t3);
Texture2D<float4> HistoryTrust : register(t4);
SamplerState SceneSampler : register(s0) = sampler_state { Texture = (Scene); MinFilter = Point; MagFilter = Point; MipFilter = None; AddressU = Clamp; AddressV = Clamp; };
SamplerState DepthSampler : register(s1) = sampler_state { Texture = (SceneDepth); MinFilter = Point; MagFilter = Point; MipFilter = None; AddressU = Clamp; AddressV = Clamp; };
SamplerState MotionSampler : register(s2) = sampler_state { Texture = (Motion); MinFilter = Point; MagFilter = Point; MipFilter = None; AddressU = Clamp; AddressV = Clamp; };
SamplerState HistorySampler : register(s3) = sampler_state { Texture = (History); MinFilter = Linear; MagFilter = Linear; MipFilter = None; AddressU = Clamp; AddressV = Clamp; };
SamplerState HistoryTrustSampler : register(s4) = sampler_state { Texture = (HistoryTrust); MinFilter = Point; MagFilter = Point; MipFilter = None; AddressU = Clamp; AddressV = Clamp; };

static const float SkyDepth = 1.0e8;          // linear depth at or above this is sky (written as 1e9)
static const float NoMotionThreshold = 3.0;   // HdrTargets.NoMotionThreshold
static const float CloudMotionTag = 16.0;     // added to y by the clouds' motion (Clouds.fx CloudMotion)
static const float InverseDepthScale = 1000.0;
static const float CloudCurrentWeight = 0.4;  // least weight of this frame on cloud pixels moving 0.05 px/frame or more
static const float FarRestScale = 0.5;      // current-frame weight scale for far static pixels at rest (see the resolve)
static const float TrustFrames = 8.0;       // one cycle of the Halton jitter (TemporalMath.DefaultSampleCount)
static const float ParallaxThreshold = 0.05; // px/frame of relative motion across a depth edge that disturbs the history
static const float EdgeDepthRatio = 1.05;   // 1/depth ratio across the X neighbourhood that counts as a depth edge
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

// Linear HDR of this frame. fp16 can hold Inf after additive passes; keep it (and the tonemap) finite.
float3 SceneAt(float2 uv)
{
    return clamp(Scene.SampleLevel(SceneSampler, uv, 0).rgb, 0.0, 65000.0);
}

float4 HistoryAt(float2 uv)
{
    return History.SampleLevel(HistorySampler, uv, 0);
}

// Catmull-Rom history lookup with 5 bilinear taps (the 4 corner taps of the 9-tap version dropped; Jimenez 2016).
// Returns the filtered colour; centreInverseDepth is the bilinear 1000/depth near uv.
float3 SampleHistory(float2 uv, out float centreInverseDepth)
{
    float2 samplePos = uv * OutputSize.zw;
    float2 texPos1 = floor(samplePos - 0.5) + 0.5;
    float2 f = samplePos - texPos1;
    float2 w0 = f * (-0.5 + f * (1.0 - 0.5 * f));
    float2 w1 = 1.0 + f * f * (-2.5 + 1.5 * f);
    float2 w2 = f * (0.5 + f * (2.0 - 1.5 * f));
    float2 w3 = f * f * (-0.5 + 0.5 * f);
    float2 w12 = w1 + w2;
    float2 texPos0 = (texPos1 - 1.0) * OutputSize.xy;
    float2 texPos3 = (texPos1 + 2.0) * OutputSize.xy;
    float2 texPos12 = (texPos1 + w2 / w12) * OutputSize.xy;

    float4 centre = HistoryAt(texPos12);
    float3 result = centre.rgb * (w12.x * w12.y);
    result += HistoryAt(float2(texPos12.x, texPos0.y)).rgb * (w12.x * w0.y);
    result += HistoryAt(float2(texPos0.x, texPos12.y)).rgb * (w0.x * w12.y);
    result += HistoryAt(float2(texPos3.x, texPos12.y)).rgb * (w3.x * w12.y);
    result += HistoryAt(float2(texPos12.x, texPos3.y)).rgb * (w12.x * w3.y);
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
    float4 History : SV_Target0;
    float4 Resolved : SV_Target1;
    float4 Trust : SV_Target2;
};

// Where the static world seen through this pixel's unjittered ray at view depth d was last frame (uv), and its depth
// there; the sky (d ≥ SkyDepth) reprojects as a direction.
float2 StaticPreviousUv(float2 uv, float d, out float previousDepth)
{
    float2 ndc = float2(uv.x * 2.0 - 1.0, 1.0 - uv.y * 2.0);
    float3 ray = CameraForward + ndc.x * TanHalfFov.x * CameraRight + ndc.y * TanHalfFov.y * CameraUp;
    bool sky = d >= SkyDepth;
    float4 p = sky ? float4(ray, 0.0) : float4(ray * d, 1.0);
    float4 clip = mul(p, CurrentToPreviousClip);
    previousDepth = sky ? SkyDepth : clip.w;
    return clip.w > 1.0e-6 ? clip.xy / clip.w * float2(0.5, -0.5) + 0.5 : float2(-1.0, -1.0);
}

// Screen motion (uv, current − previous) of the static world at uv and depth d, as the camera carries it: the parallax
// that slides a near static surface over a far one. The clouds count as static here: their wind drift, a tenth of a pixel
// per frame at most, would deny a still horizon its rest treatment (flicker), and the camera's parallax against them is
// what uncovers anything. False for a moving object, whose own history handling (strict box, its trail rejected) already
// covers what it uncovers.
bool StaticMotionAt(float2 uv, float d, out float2 motion)
{
    float2 m = Motion.SampleLevel(MotionSampler, uv, 0).rg;
    float unused;
    motion = uv - StaticPreviousUv(uv, d, unused);
    return !(m.x < NoMotionThreshold && m.y < CloudMotionTag * 0.5);
}

ResolveOut PS_Resolve(FullscreenOut i)
{
    float2 uv = i.Uv;
    float2 texel = TexelSize.xy;

    // 1. Neighbourhood: reconstruction of this output pixel's centre and the variance box (YCoCg). The output pixel
    // lies at renderPos in render pixels; the render texel containing it and its 4 neighbours carry the jittered
    // samples (render pixel p's sample sits at p + ½ − jitter). Gaussian weights by the distance to them in output
    // pixels: at render scale 1 this is the jitter-aware TAA reconstruction; below 1 it is temporal upsampling, and
    // how close the nearest sample came sets how much of this frame to trust.
    // How long this pixel's history has been undisturbed (0 … 1 = TrustFrames frames), read where the pixel is rather
    // than where it was: the trust only matters below a pixel of motion per frame (the rest treatment fades with the
    // speed), and a lookup independent of the reprojection keeps its latency hidden (at the reprojected position it
    // cost 0.2 ms at 1600×900 on a GTX 1050 Ti).
    float trust = HistoryTrust.SampleLevel(HistoryTrustSampler, uv, 0).r;
    float2 renderPos = uv * TexelSize.zw;
    float2 centreTexel = floor(renderPos);
    float2 centreUv = (centreTexel + 0.5) * texel;
    float outputPerRender = OutputSize.z * TexelSize.x;
    float3 filtered = 0.0;
    float weightSum = 0.0, weightMax = 0.0;
    float3 m1 = 0.0, m2 = 0.0;
    float3 lo = 1.0e9, hi = -1.0e9;
    [unroll] for (uint k = 0; k < 5; k++)
    {
        float3 raw = SceneAt(centreUv + Cross[k] * texel);
        float3 c = Compress(raw);
        float3 ycc = RgbToYCoCg(c);
        m1 += ycc;
        m2 += ycc * ycc;
        lo = min(lo, ycc);
        hi = max(hi, ycc);
        float2 d = (centreTexel + 0.5 + Cross[k] - JitterParams.xy - renderPos) * outputPerRender;
        float w = exp(-JitterParams.z * dot(d, d));
        filtered += raw * w;
        weightSum += w;
        weightMax = max(weightMax, w);
    }
    filtered = Compress(filtered / weightSum);
    float3 mean = m1 / 5.0;
    float3 sigma = sqrt(max(m2 / 5.0 - mean * mean, 0.0));

    // 2. Motion of the closest surface in an X pattern (moving silhouettes keep their own motion).
    float depth = SceneDepth.SampleLevel(DepthSampler, uv, 0).r;
    float closest = depth, farthest = depth;
    float2 closestUv = uv, farthestUv = uv;
    float inverseLo = InverseDepthScale / max(depth, 0.1);
    float inverseHi = inverseLo;
    [unroll] for (uint n = 0; n < 4; n++)
    {
        float2 o = Diagonals[n] * texel;
        float d = SceneDepth.SampleLevel(DepthSampler, uv + o, 0).r;
        float inverse = InverseDepthScale / max(d, 0.1);
        inverseLo = min(inverseLo, inverse);
        inverseHi = max(inverseHi, inverse);
        if (d < closest)
        {
            closest = d;
            closestUv = uv + o;
        }
        if (d > farthest)
        {
            farthest = d;
            farthestUv = uv + o;
        }
    }

    float2 motion = Motion.SampleLevel(MotionSampler, closestUv, 0).rg;
    // The clouds' own motion (camera and wind drift): exact like the static world's reprojection, so these pixels keep
    // the wide box of still pixels (a strict box let the clouds' reconstruction noise through near the horizon), but
    // they skip the depth test and are not moving objects for the history.
    bool cloud = motion.y > CloudMotionTag * 0.5;
    motion.y -= cloud ? CloudMotionTag : 0.0;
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
        float previousDepth;
        previousUv = StaticPreviousUv(uv, closest, previousDepth);
        expectedInverse = closest >= SkyDepth ? 0.0 : InverseDepthScale / max(previousDepth, 0.1);
        checkDepth = true;
    }
    // A depth edge of the static world in relative motion: the near and the far side of the neighbourhood move apart on
    // screen (the parallax of a hill over the sea as the camera flies past), so this pixel is being covered or uncovered,
    // and whatever its history holds may belong to the other side. Only depth edges pay for the two reprojections.
    bool sliding = false;
    [branch] if (inverseHi > inverseLo * EdgeDepthRatio + 1.0e-4)
    {
        float2 near, far;
        bool bothStatic = StaticMotionAt(closestUv, closest, near) && StaticMotionAt(farthestUv, farthest, far);
        float2 relative = (near - far) * OutputSize.zw;
        sliding = bothStatic && dot(relative, relative) > ParallaxThreshold * ParallaxThreshold;
    }

    // 3. History (a still pixel needs no bicubic resampling: one tap, half the fetch cost).
    float speed = length((uv - previousUv) * OutputSize.zw);
    float historyInverse;
    float3 history;
    [branch] if (speed < 0.02)
    {
        float4 h = HistoryAt(previousUv);
        history = h.rgb;
        historyInverse = h.a;
    }
    else
    {
        history = SampleHistory(previousUv, historyInverse);
    }
    history = Compress(Expand(history) * ClipParams.y); // pre-exposure changed since last frame
    float currentWeight = lerp(BlendParams.x, BlendParams.y, saturate(speed / BlendParams.z));
    // Clouds that move on screen lean on this frame: their reconstruction (Clouds.fx PS_Temporal) has already averaged
    // them over time, and their TAA depth is a transmittance-weighted guess, so the reprojection drifts by a small
    // fraction of a pixel per frame. Over the 25 frames of the rest weight that drift became a lag that blurred and
    // displaced the cruise's cloud deck (edge error against the supersampled reference 15.0, with SMAA 8.5; research 12).
    // From 0.05 px/frame: the still sky keeps the rest weight (at 0.5 there a cumulus field's frame-to-frame noise rose
    // from 0.77 to 0.79 levels). Fading out from 1 to 3 px/frame: faster, the reconstruction itself is young and noisy
    // (new sky every frame), and the resolve's own weight already grows with the speed; kept up there, the fog orbit's
    // ghost check rose (ghosts-fog mean 1.6, max 21, against 0.9 and 8). 0.4: at 0.5 the approach's cloud edges came out
    // 0.1 px wider (less of the history's sharpening), at 0.3 the cruise's edge error was 9.9 instead of 9.3.
    float cloudWeight = CloudCurrentWeight * saturate(speed * 20.0) * saturate(1.5 - 0.5 * speed);
    currentWeight = cloud ? max(currentWeight, cloudWeight) : currentWeight;
    // Upsampling: an output pixel far from every jittered sample this frame takes less of it.
    currentWeight *= lerp(1.0, saturate(weightMax), JitterParams.w);

    // Variance box. A sub-pixel feature (a taxiway seen edge-on kilometres away, a roof line, a mast) is missing from
    // the neighbourhood in some jitter frames; a box cut to the neighbourhood clips its accumulated coverage away and
    // it blinks at the jitter rate. Where the reprojection is exact (static geometry, verified by the depth test) the
    // box is widened (ClipParams.w) and not cut to the neighbourhood's min/max, fading with the screen speed:
    // 1 / (1 + (v / 1.5 px)²). A pixel reprojected with a moving object's motion keeps the strict ramp, gone at ¼ px,
    // or the aircraft's colour survives in the wide box and trails behind a rolling wing.
    float still = checkDepth || cloud ? 1.0 / (1.0 + speed * speed * 0.444) : 1.0 - saturate(speed * 4.0);
    // ...but only once nothing has disturbed the history for a jitter cycle: a background uncovered by a sliding
    // occluder keeps the occluder's colour in its history, and the wide box would let it linger as a translucent trail
    // (the hatched "curtain" beside a hill seen from a passing aircraft, the blocky ghost of the aircraft on clouds).
    bool trusted = trust > 0.99 && !sliding;
    still = trusted ? still : 0.0;
    float gamma = ClipParams.x * lerp(1.0, ClipParams.w, still);
    // Far static geometry at rest: a sub-pixel feature at the same depth as its surroundings is absent from the whole
    // neighbourhood in the frames that miss it, so the spread is ~0 and any box erases its accumulated coverage.
    // Beyond a few hundred metres the box gets a floor of a quarter of the luminance, scaled by stillness. Not the sky.
    float far = checkDepth && depth < SkyDepth ? saturate((depth - 150.0) / 350.0) : 0.0;
    sigma = max(sigma, (0.1 * still * still * far) * abs(mean.x));
    // The same pixels average twice as many frames (50 instead of 25 at rest): the jittered samples of a sub-pixel
    // feature cycle with the 8-frame jitter, and the exponential history keeps a ripple of α × their spread, which made
    // a thin roof line 1 km away blink by more than 8 levels. Static, exactly reprojected and far: lighting on such
    // pixels changes slowly (cloud shadows move a fraction of a pixel per frame there), so the longer memory costs no
    // visible lag, and a disocclusion or a moving object still takes the current frame.
    currentWeight *= lerp(1.0, FarRestScale, still * still * far);
    float3 boxMin = lerp(max(lo, mean - gamma * sigma), mean - gamma * sigma, still);
    float3 boxMax = lerp(min(hi, mean + gamma * sigma), mean + gamma * sigma, still);

    bool offScreen = any(previousUv != saturate(previousUv));
    // Disocclusion: the history's 1/depth against the span of 1/depth around the pixel (plus a relative tolerance):
    // at a silhouette the jittered centre sample alternates between the near and the far surface, and comparing
    // with the closest surface alone rejected the history every other frame.
    float tolerance = ClipParams.z * expectedInverse + 1.0e-4;
    // The history stores −(1 + 1000/depth) on pixels of moving objects, so their trail is told apart even where the
    // depth is the sky's. A static-world pixel never inherits a moving object's history.
    bool historyMoving = historyInverse < -0.5;
    historyInverse = historyMoving ? max(-historyInverse - 1.0, 0.0) : max(historyInverse, 0.0);
    bool disoccluded = checkDepth && (historyMoving || historyInverse > inverseHi + tolerance || historyInverse < inverseLo - tolerance);
    // The clouds skip the depth test (their TAA depth is a transmittance-weighted guess), but a moving object's history
    // is never theirs: the aircraft rolling in front of a cloud base left its colour on the cloud pixels it uncovered.
    disoccluded = disoccluded || (cloud && historyMoving);
    // A thin static feature nearer than everything sampled around the pixel this frame was missed by this frame's
    // jitter: at under a pixel per frame the static world cannot uncover anything. Its history is kept unclipped and
    // refreshed slowly; dropping it made masts blink at the jitter rate.
    bool missedThin = !sliding && disoccluded && !historyMoving && speed < 1.0 && historyInverse > inverseHi;
    float3 clipped = YCoCgToRgb(ClipToBox(RgbToYCoCg(history), boxMin, boxMax));
    // Select rather than lerp to 1: a reset must not let NaN/Inf from stale memory through.
    float3 result = BlendParams.w < 0.5 || offScreen ? filtered
                  : missedThin ? lerp(history, filtered, currentWeight * 0.5)
                  : disoccluded ? filtered : lerp(clipped, filtered, currentWeight);

    ResolveOut o;
    bool moving = motion.x < NoMotionThreshold && !cloud;
    float inverseDepth = InverseDepthScale / max(depth, 0.1);
    // In the compressed space the luminance is below 1 but a saturated channel is not: a sodium-lit night sky has a red
    // channel several times its luminance (pre-exposed R ≈ 5, Y ≈ 1.8 gives a compressed R of 1.8). A resolve that
    // clamps every channel to 0.999 (the first one did), which cut that red and, through Expand, the luminance with it: the TAA
    // image at night was about half as bright as with SMAA at the same exposure and shifted towards olive. The guard
    // bounds the luminance instead, which is what keeps Expand finite.
    result = max(result, 0.0);
    result *= min(1.0, 0.999 / max(Luminance(result), 1.0e-6));
    float4 written = Finite(float4(result, moving ? -1.0 - inverseDepth : inverseDepth),
                            float4(0.0, 0.0, 0.0, -1.0e4), float4(1.0e4, 1.0e4, 1.0e4, 1.0e4));
    o.History = written;
    o.Resolved = float4(Expand(written.rgb), 1.0);
    // After a camera cut the history is this frame alone and holds nothing of another surface: it is trusted at once,
    // or the rest treatment would wait a jitter cycle and the sub-pixel city lights seen from altitude would keep the
    // coverage they lost meanwhile for many frames (night-colour check: 2873 K, median code 7 -> 2429 K, code 5 after 8
    // frames; still 2734 K after 60). A disturbed history (reprojected from off screen, a static edge sliding by
    // parallax, a moving object's colour on the clouds) starts the count again: trusting the off-screen case at once too
    // raised the cloud ghosts (mean 74.8 over five runs -> 77.1 over two).
    bool fresh = BlendParams.w < 0.5;
    bool disturbed = !fresh && (offScreen || sliding || (cloud && historyMoving));
    o.Trust = float4(fresh ? 1.0 : disturbed ? 0.0 : saturate(trust + 1.0 / TrustFrames), 0.0, 0.0, 1.0);
    return o;
}

technique Resolve { pass P0 { VertexShader = compile vs_6_0 VS_Fullscreen(); PixelShader = compile ps_6_0 PS_Resolve(); } }
