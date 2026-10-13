// Weather medium in front of the scene (Engine/Graphics/Atmosphere/AtmosphereRenderer.cs): fog and mist layers, falling
// precipitation (uniform or in shafts under Cb/TCu/Ns), crepuscular rays through cloud gaps and landing-light beams.
//
//  1. March (half resolution): along each view ray, up to the scene depth (which already includes the clouds'
//     representative depth), integrate the in-scattered light of the medium (sun through the cloud shadow map, sky and
//     ground ambient, the brightest local lights) and the haze's sun light that the clouds take away (the scene shaders'
//     aerial perspective assumes an unshadowed sun: under a cloud deck the haze is darker, and the lit gaps between
//     shadows are the god rays). Output: rgb additive radiance (pre-exposed), a optical depth of the medium.
//  2. Blur: a depth-aware 5×5 Gaussian at the march resolution (the march is jittered per pixel with blue noise).
//  3. Composite (full resolution): the medium's transmittance is recomputed per pixel in closed form at the pixel's own
//     depth (crisp silhouettes in fog), scaled by the march's measured/analytic ratio (patches, shafts); the radiance
//     is upsampled with depth-aware weights. Blend: scene · T + L.
//
// The same extinctions are used by the physics (AtmosphericMedium, Koschmieder/Allard): the runway lights fade out at the
// RVR the weather reports. References: Wronski 2014 (volumetric fog), Hillaire 2015/2020 (energy-conserving integration,
// cloud shadow), Jendersie & d'Eon 2023 (fog droplet phase).
#include "../Core/Common.hlsli"
#include "../Core/Frame.hlsli"
#include "../Atmosphere/SkyDecl.hlsli"
#include "../Atmosphere/CloudShadowDecl.hlsli"

static const float LargeScale = 0.1731;          // CloudWeatherMap.LargeScale
static const float LargeScaleAmplitude = 0.35;   // CloudWeatherMap.LargeScaleAmplitude
static const uint MaxBeams = 4;                   // AtmosphereRenderer.MaxBeams

// One cbuffer, read by both stages.
cbuffer AtmosphereConstants : register(b0)
{
    FRAME_CONSTANTS
    SKY_CONSTANTS
    CLOUD_SHADOW_CONSTANTS
    float3 CornerTopLeft;        // view rays through the screen corners (render space, unit forward depth)
    float ShadowTop;             // highest cloud top, m MSL (no cloud shadow above it)
    float3 CornerTopRight;
    float MediumStart;           // m: no medium closer to the camera (the inside of the cockpit is not raining)
    float3 CornerBottomLeft;
    float3 CornerBottomRight;
    float4 FogParams;            // x sigma at the ground (1/m), y knee altitude (m MSL), z 1 / scale height above the knee (1/m), w patchiness
    float4 FogPatch;             // xy drift offset of the patch field (tile units), z 1 / patch tile (1/m), w mist (1) / fog (0)
    float4 PrecipParams;         // x sigma below the base (1/m), y base (m MSL), z 1 = showers (shafts only), w ground (m MSL)
    float4 ShaftLayer;           // weather-map mapping of the precipitating convective layer: x 1/tile, y median, z gain, w enabled
    float4 ShaftUv;              // xy small-scale uv at the camera, zw large-scale uv at the camera
    float4 ShaftShape;           // x cellularity, y coverage, z shaft sigma (1/m), w layer base (m MSL)
    float4 MarchParams;          // x steps, y max distance (m), z temporal jitter offset, w haze shadowing strength
    float4 LightParams;          // x ambient scale (overcast), y fog phase g, z local light count, w medium single-scattering albedo
    float2 BlueNoiseScale;       // target size / 64
    float4 TargetSize;           // half-res target: xy size, zw 1/size
    // Local lights (pre-exposed cd): position and source radius (m); axis and cos(cutoff); colour and cutoff fade; core
    // sharpness, core weight, spill sharpness, spill weight.
    float4 BeamPosition[MaxBeams];
    float4 BeamAxis[MaxBeams];
    float4 BeamColor[MaxBeams];
    float4 BeamLobe[MaxBeams];
};

Texture2D<float4> SceneDepthTexture : register(t0);
Texture2D<float4> MarchTexture : register(t1);
Texture2D<float4> MarchDepthTexture : register(t2);
Texture2D<float4> NoiseTexture : register(t3);
Texture2D<float4> WeatherTexture : register(t4);
Texture2D<float4> BlueNoiseTexture : register(t5);
SamplerState SceneDepthSampler : register(s0) = sampler_state { Texture = (SceneDepthTexture); MinFilter = Point; MagFilter = Point; MipFilter = None; AddressU = Clamp; AddressV = Clamp; };
SamplerState MarchSampler : register(s1) = sampler_state { Texture = (MarchTexture); MinFilter = Point; MagFilter = Point; MipFilter = None; AddressU = Clamp; AddressV = Clamp; };
SamplerState MarchDepthSampler : register(s2) = sampler_state { Texture = (MarchDepthTexture); MinFilter = Point; MagFilter = Point; MipFilter = None; AddressU = Clamp; AddressV = Clamp; };
SamplerState NoiseSampler : register(s3) = sampler_state { Texture = (NoiseTexture); MinFilter = Linear; MagFilter = Linear; MipFilter = None; AddressU = Wrap; AddressV = Wrap; };
SamplerState WeatherSampler : register(s4) = sampler_state { Texture = (WeatherTexture); MinFilter = Linear; MagFilter = Linear; MipFilter = None; AddressU = Wrap; AddressV = Wrap; };
SamplerState BlueNoiseSampler : register(s5) = sampler_state { Texture = (BlueNoiseTexture); MinFilter = Point; MagFilter = Point; MipFilter = None; AddressU = Wrap; AddressV = Wrap; };
CLOUD_SHADOW_RESOURCES(6)
SKY_RESOURCES(7, 8)

#include "../Atmosphere/Sky.hlsli"
#include "../Atmosphere/CloudShadow.hlsli"

struct RayIn
{
    float4 Position : POSITION0;
    float2 Uv : TEXCOORD0;
};

struct RayOut
{
    float4 Position : SV_Position;
    float2 Uv : TEXCOORD0;
    float3 Ray : TEXCOORD1;   // view ray (unit forward depth): view depth × |ray| = distance
};

RayOut VS_Ray(RayIn i)
{
    RayOut o;
    o.Position = float4(i.Position.xy, 0.0, 1.0);
    o.Uv = i.Uv;
    o.Ray = lerp(lerp(CornerTopLeft, CornerTopRight, i.Uv.x), lerp(CornerBottomLeft, CornerBottomRight, i.Uv.x), i.Uv.y);
    return o;
}

// Schlick's approximation of Henyey-Greenstein: k = 1.55g − 0.55g³.
float PhaseSchlick(float mu, float g)
{
    float k = 1.55 * g - 0.55 * g * g * g;
    float d = 1.0 - k * mu;
    return (1.0 - k * k) / (4.0 * PI * d * d);
}

// Fog droplets: forward lobe plus the isotropic part that multiple scattering leaves in a dense medium.
float FogPhase(float mu)
{
    return lerp(1.0 / (4.0 * PI), PhaseSchlick(mu, LightParams.y), 0.6);
}

// ---- The medium ---------------------------------------------------------------------------------------------------
float FogProfile(float h)
{
    return h <= FogParams.y ? 1.0 : exp(-(h - FogParams.y) * FogParams.z);
}

// Fog optical depth above height h, per unit area (sun through the fog over the point).
float FogAbove(float h)
{
    return FogParams.x * (h <= FogParams.y ? (FogParams.y - h) + 1.0 / FogParams.z
                                           : exp(-(h - FogParams.y) * FogParams.z) / FogParams.z);
}

// 2D patch field: 0.25…1.75 around 1 for patchiness 1; advection fog adds a bank edge along the drift.
float FogPatches(float3 p)
{
    float2 uv = float2(p.x, -p.z) * FogPatch.z + FogPatch.xy;
    float n = NoiseTexture.SampleLevel(NoiseSampler, uv, 0).r * 0.65 + NoiseTexture.SampleLevel(NoiseSampler, uv * 3.7 + 0.31, 0).g * 0.35;
    return saturate(1.0 + FogParams.w * (n - 0.5) * 3.0);
}

// Local cover of the precipitating layer (CloudLayers.LocalCoverage): shafts fall where the cells are.
float ShaftCover(float3 p)
{
    float2 xy = float2(p.x, -p.z) * ShaftLayer.x;
    float2 rg = WeatherTexture.SampleLevel(WeatherSampler, xy + ShaftUv.xy, 0).rg;
    float large = WeatherTexture.SampleLevel(WeatherSampler, xy * LargeScale + ShaftUv.zw, 0).b;
    float field = lerp(rg.r, rg.g, ShaftShape.x) + (large - 0.5) * LargeScaleAmplitude;
    return saturate(ShaftShape.y + (field - ShaftLayer.y) * ShaftLayer.z);
}

// Closed-form optical depth of fog + uniform precipitation along a straight ray (AtmosphericMedium.OpticalDepth).
float MediumOpticalDepth(float3 dir, float dist)
{
    float h0 = CameraAltitude;
    float h1 = CameraAltitude + dir.y * dist;
    float lo = min(h0, h1), hi = max(h0, h1);
    float dh = hi - lo;
    float od = 0.0;
    if (FogParams.x > 0.0)
    {
        if (dh < 0.01)
            od += FogParams.x * FogProfile(lo) * dist;
        else
        {
            float knee = FogParams.y;
            float below = clamp(knee, lo, hi) - lo;
            float a = max(lo, knee);
            float above = hi > a ? (exp(-(a - knee) * FogParams.z) - exp(-(hi - knee) * FogParams.z)) / FogParams.z : 0.0;
            od += FogParams.x * (dist / dh) * (below + above);
        }
    }
    if (PrecipParams.x > 0.0 && PrecipParams.z < 0.5)
    {
        float fraction = dh < 0.01 ? (lo <= PrecipParams.y ? 1.0 : 0.0) : saturate((PrecipParams.y - lo) / dh);
        od += PrecipParams.x * dist * fraction;
    }
    return od;
}

// Height of the medium's top: no fog or precipitation above it.
float MediumTop()
{
    float top = -1e6;
    if (FogParams.x > 0.0)
        top = FogParams.y + 4.0 / FogParams.z;
    if (PrecipParams.x > 0.0 || ShaftLayer.w > 0.5)
        top = max(top, max(PrecipParams.y, ShaftShape.w));
    return top;
}

// ---- Local lights -------------------------------------------------------------------------------------------------
float3 BeamAt(float3 p, float3 rd, uint k)
{
    float3 l = p - BeamPosition[k].xyz;
    // Within ~2 m of the lamp the sparse march would alias the 1/d² peak into blobs; the beam only forms beyond the
    // lamp's housing anyway.
    float d2 = max(dot(l, l), max(BeamPosition[k].w * BeamPosition[k].w, 4.0));
    float3 ld = l * rsqrt(d2);
    float c = dot(ld, BeamAxis[k].xyz);
    float4 lobe = BeamLobe[k];
    float shape = (lobe.y * exp(lobe.x * (c - 1.0)) + lobe.w * exp(lobe.z * (c - 1.0))) * saturate((c - BeamAxis[k].w) * BeamColor[k].w);
    // Scattering angle: light travelling along ld, scattered towards the camera (−rd).
    return BeamColor[k].rgb * (shape / d2) * FogPhase(dot(ld, -rd));
}

float3 LocalLights(float3 p, float3 rd)
{
    float3 sum = 0.0;
    uint count = (uint)min(LightParams.z, (float)MaxBeams);
    [loop] for (uint k = 0; k < count; k++)
        sum += BeamAt(p, rd, k);
    return sum;
}

// ---- Pass 1: march ------------------------------------------------------------------------------------------------
struct MarchOutput
{
    float4 Color : SV_Target0;   // rgb additive radiance, a medium optical depth along the ray
    float4 Depth : SV_Target1;   // r scene view depth the ray stopped at
};

MarchOutput PS_March(RayOut i)
{
    float rayLength = length(i.Ray);
    float3 rd = i.Ray / rayLength;
    float viewDepth = SceneDepthTexture.SampleLevel(SceneDepthSampler, i.Uv, 0).r;
    float sceneDist = viewDepth * rayLength;

    // Extent: the medium (below its top) and, for the god rays, the shadowed haze up to MarchParams.y.
    float top = MediumTop();
    float mediumEnd = min(sceneDist, MarchParams.y);
    if (rd.y > 1e-4 && CameraAltitude < top)
        mediumEnd = min(mediumEnd, (top - CameraAltitude) / rd.y);
    if (CameraAltitude >= top && rd.y >= -1e-4)
        mediumEnd = 0.0;
    float hazeEnd = MarchParams.w > 0.0 ? min(sceneDist, MarchParams.y) : 0.0;
    // Above the highest cloud top the haze is lit everywhere: the shadowing only needs the part of the ray below it.
    if (hazeEnd > 0.0 && rd.y > 1e-3)
        hazeEnd = min(hazeEnd, max(ShadowTop - CameraAltitude, 0.0) / rd.y);
    // Above the medium looking down, start where the ray enters it (unless the haze needs the whole ray).
    float tStart = CameraAltitude > top && rd.y < -1e-4 && hazeEnd <= 0.0 ? min((CameraAltitude - top) / -rd.y, mediumEnd) : 0.0;
    tStart = max(tStart, min(MediumStart, sceneDist));
    // Nothing beyond an optical depth of ~7 of the uniform medium contributes (e^-7 < 0.1 %): cap the segment there so
    // the samples land where the light comes from. Shafts and patches are not uniform, so only the uniform extinction.
    float sigmaUniform = FogParams.x + (PrecipParams.z < 0.5 ? PrecipParams.x : 0.0);
    if (sigmaUniform > 0.0 && ShaftLayer.w < 0.5)
        mediumEnd = min(mediumEnd, tStart + 7.0 / sigmaUniform);
    float tEnd = max(mediumEnd, hazeEnd);

    MarchOutput o;
    o.Depth = float4(viewDepth, 0.0, 0.0, 1.0);
    if (tEnd <= 0.0)
    {
        o.Color = 0.0;
        return o;
    }

    float jitter = frac(BlueNoiseTexture.SampleLevel(BlueNoiseSampler, i.Uv * BlueNoiseScale, 0).r + MarchParams.z);
    float mu = dot(rd, SunDirection);
    float sunUp = max(SunDirection.y, 0.03);
    float fogPhase = FogPhase(mu);
    float hazePhase = MiePhase(mu);
    float3 ambient = (SkyAmbient * 0.85 + GroundAmbient * 0.35) * LightParams.x;

    // Quadratic spacing: dense near the camera (beams, near fog), coarse far away (shafts, haze shadows).
    uint steps = (uint)MarchParams.x;
    float3 L = 0.0;
    // ∫ T σ_h (V_cam − V) along the ray: the scene shaders light the haze as the camera is lit; where the ray runs
    // through other shadows (or gaps) the difference is removed (or added): the dark and bright shafts.
    float hazeShadow = 0.0;
    float vCam = CloudShadowParams.z > 0.5 ? CloudShadow(0.0) : 1.0;
    float od = 0.0;           // medium optical depth (fog + precipitation)
    float hazeOd = 0.0;
    float span = tEnd - tStart;
    float tPrev = tStart;
    [loop] for (uint n = 0; n < 48 && n < steps; n++)
    {
        float x = (n + jitter) / steps;
        float t = tStart + span * x * x;
        float xn = (n + 1.0) / steps;
        float tNext = tStart + span * xn * xn;
        float ds = tNext - tPrev;
        tPrev = tNext;
        float3 p = rd * t;
        float h = CameraAltitude + p.y;

        float sigmaFog = 0.0;
        float fogAbove = 0.0;
        [branch] if (FogParams.x > 0.0)
        {
            sigmaFog = FogParams.x * FogProfile(h);
            [branch] if (FogParams.w > 0.01 && sigmaFog > FogParams.x * 0.01)
                sigmaFog *= FogPatches(p);
            fogAbove = FogAbove(h);
        }
        float sigmaRain = h < PrecipParams.y && PrecipParams.z < 0.5 ? PrecipParams.x : 0.0;
        float shaft = 0.0;
        [branch] if (ShaftLayer.w > 0.5 && h < ShaftShape.w)
        {
            shaft = smoothstep(0.45, 0.9, ShaftCover(p));
            // Shafts thin towards the ground (evaporation) and blend into the cell's base over ~400 m.
            float hn = saturate((h - PrecipParams.w) / max(ShaftShape.w - PrecipParams.w, 1.0));
            float fadeTop = 1.0 - 0.6 * smoothstep(ShaftShape.w - 400.0, ShaftShape.w, h);
            sigmaRain += ShaftShape.z * shaft * lerp(0.55, 1.0, hn) * fadeTop;
        }
        float sigmaM = sigmaFog + sigmaRain;
        float sigmaH = FogDensity * exp(-max(h, 0.0) / FogHeight);

        // Sun visibility: clouds (Beer shadow map), the cell above a shaft, and the fog above this point.
        float vCloud = 1.0 - 0.85 * shaft;
        [branch] if (CloudShadowParams.z > 0.5)
            vCloud *= CloudShadow(p);
        float vSun = vCloud * exp(-fogAbove / sunUp);

        float Tm = exp(-od - hazeOd);
        float lightWeight = 0.0;
        [branch] if (t < mediumEnd && sigmaM > 0.0)
        {
            // The sun light the fog above scattered out of the beam diffuses down as a nearly isotropic radiance
            // (≈ E·sinθ·(1 − T)·0.75/π): what makes fog glow white. Under a cell the sky above is its dark base: grey,
            // a third of the open sky's light.
            float3 diffused = SunColor * (vCloud * sunUp * (1.0 - vSun / max(vCloud, 1e-4)) * 0.75 / PI);
            float3 cellAmbient = Luminance(ambient) * 0.6;
            float3 source = SunColor * (vSun * fogPhase) + diffused + lerp(ambient, cellAmbient, shaft);
            // Energy-conserving step (Hillaire 2015): ∫ T σ_s S over the step, albedo LightParams.w.
            float w = Tm * LightParams.w * (1.0 - exp(-sigmaM * ds));
            L += source * w;
            lightWeight = w;
            od += sigmaM * ds;
        }
        // Beams in the clear haze (faint) and the haze's lost sun light behind clouds.
        if (t < hazeEnd)
        {
            lightWeight += Tm * sigmaH * ds;
            hazeShadow += Tm * sigmaH * ds * (vCam - vCloud);
        }
        [branch] if (LightParams.z > 0.5 && lightWeight > 0.0)
            L += LocalLights(p, rd) * lightWeight;
        hazeOd += sigmaH * ds;
    }

    // Haze shadowing, bounded by what the scene shaders' aerial perspective added in the first place.
    float3 hazeSky = SkySample(normalize(float3(rd.x, max(rd.y, -0.02), rd.z)));
    float3 removed = SunColor * hazePhase * hazeShadow * MarchParams.w;
    float3 bound = hazeSky * 0.85 * (1.0 - exp(-hazeOd));
    L -= clamp(removed, -bound, bound);

    o.Color = float4(min(L, HdrCap), od);
    return o;
}

// ---- Pass 2: depth-aware blur at the march resolution (the march is jittered per pixel with blue noise: a 5×5
// bilateral Gaussian turns the residual noise into a smooth field the frame's TAA can hold). --------------------------
float4 PS_Blur(RayOut i) : SV_Target0
{
    float centre = MarchDepthTexture.SampleLevel(MarchDepthSampler, i.Uv, 0).r;
    float4 sum = 0.0;
    float wsum = 0.0;
    [unroll] for (int y = -2; y <= 2; y++)
    {
        [unroll] for (int x = -2; x <= 2; x++)
        {
            float2 uv = i.Uv + float2(x, y) * TargetSize.zw;
            float d = MarchDepthTexture.SampleLevel(MarchDepthSampler, uv, 0).r;
            float rel = abs(d - centre) / max(min(d, centre), 1.0);
            float w = exp(-(x * x + y * y) * 0.25) * exp(-rel * rel * 60.0);
            sum += MarchTexture.SampleLevel(MarchSampler, uv, 0) * w;
            wsum += w;
        }
    }
    return sum / wsum;
}

// ---- Pass 3: composite --------------------------------------------------------------------------------------------
// Short march for silhouette pixels no march texel matches (thin wings, struts, engines in fog or rain): the uniform
// medium only (no patches or shafts), six samples from the camera to the pixel's own depth.
float3 EdgeMarch(float3 rd, float dist)
{
    float sunUp = max(SunDirection.y, 0.03);
    float fogPhase = FogPhase(dot(rd, SunDirection));
    float3 ambient = (SkyAmbient * 0.85 + GroundAmbient * 0.35) * LightParams.x;
    float3 L = 0.0;
    float od = 0.0;
    float ds = dist / 6.0;
    [loop] for (uint n = 0; n < 6; n++)
    {
        float3 p = rd * (MediumStart + (n + 0.5) * ds);
        float h = CameraAltitude + p.y;
        float sigma = (FogParams.x > 0.0 ? FogParams.x * FogProfile(h) : 0.0)
                    + (h < PrecipParams.y && PrecipParams.z < 0.5 ? PrecipParams.x : 0.0);
        float fogAbove = FogParams.x > 0.0 ? FogAbove(h) : 0.0;
        float vCloud = CloudShadowParams.z > 0.5 ? CloudShadow(p) : 1.0;
        float vSun = vCloud * exp(-fogAbove / sunUp);
        float3 diffused = SunColor * (vCloud * sunUp * (1.0 - vSun / max(vCloud, 1e-4)) * 0.75 / PI);
        float3 source = SunColor * (vSun * fogPhase) + diffused + ambient;
        [branch] if (LightParams.z > 0.5)
            source += LocalLights(p, rd);
        L += exp(-od) * source * LightParams.w * (1.0 - exp(-sigma * ds));
        od += sigma * ds;
    }
    return L;
}

float4 PS_Composite(RayOut i) : SV_Target0
{
    float rayLength = length(i.Ray);
    float3 rd = i.Ray / rayLength;
    float viewDepth = SceneDepthTexture.SampleLevel(SceneDepthSampler, i.Uv, 0).r;

    // Depth-aware upsample from the four nearest march texels.
    float2 pos = i.Uv * TargetSize.xy - 0.5;
    float2 base = floor(pos);
    float2 f = pos - base;
    float4 sum = 0.0;
    float wsum = 0.0;
    float odRatio = 0.0;
    float odHere = MediumOpticalDepth(rd, max(min(viewDepth * rayLength, 1e6) - MediumStart, 0.0));
    float nearest = 1e10;
    float closest = 1e10;   // smallest relative depth mismatch of the four texels
    [unroll] for (uint k = 0; k < 4; k++)
    {
        float2 o = float2(k & 1, k >> 1);
        float2 uv = (base + o + 0.5) * TargetSize.zw;
        float4 s = MarchTexture.SampleLevel(MarchSampler, uv, 0);
        float d = MarchDepthTexture.SampleLevel(MarchDepthSampler, uv, 0).r;
        float bil = (o.x > 0.5 ? f.x : 1.0 - f.x) * (o.y > 0.5 ? f.y : 1.0 - f.y);
        float rel = abs(d - viewDepth) / max(min(d, viewDepth), 1.0);
        closest = min(closest, rel);
        nearest = min(nearest, d);
        float w = bil * exp(-rel * rel * 60.0) + 1e-4 * bil;
        // Patches and shafts: measured / closed-form optical depth at that texel's own depth.
        float analytic = MediumOpticalDepth(rd, max(min(d * rayLength, 1e6) - MediumStart, 0.0));
        // A texel that saw farther than this pixel gathered more in-scattered light than this pixel's shorter path
        // can (silhouettes in fog and rain): scale it by the ratio of the two paths' opacity; without a closed form
        // (shafts), by the share of the path.
        float lenRatio = d > viewDepth ? saturate(viewDepth / max(d, 1e-3)) : 1.0;
        float scale = d > viewDepth ? (analytic > 1e-4 ? saturate((1.0 - exp(-odHere)) / max(1.0 - exp(-analytic), 1e-4)) : lenRatio) : 1.0;
        sum += float4(s.rgb * scale, s.a * lenRatio) * w;
        wsum += w;
        odRatio += w * (analytic > 1e-4 ? s.a / analytic : 1.0);
    }
    // No texel at this pixel's depth (wsum is then only the 1e-4 fallback): march the short segment here. Both ways: a
    // foreground silhouette whose texels saw the background, and the background around a silhouette whose texels all
    // saw the aircraft (notches along a lit beam's edge), the latter only near the camera: far background pixels (the
    // horizon behind terrain) keep the texels, which the short march would darken.
    bool edge = wsum < 0.05 && closest > 0.1 && (nearest > viewDepth * 1.1 || viewDepth < 300.0);
    sum /= wsum;
    odRatio /= wsum;
    [branch] if (edge && odHere > 1e-3)
        sum.rgb = EdgeMarch(rd, max(viewDepth * rayLength - MediumStart, 0.0));
    float odPixel = odHere * clamp(odRatio, 0.0, 4.0);
    // Shafts (no closed form) keep the measured value.
    if (ShaftLayer.w > 0.5)
        odPixel = max(odPixel, sum.a);
    return float4(sum.rgb, exp(-odPixel));
}

technique March { pass P0 { VertexShader = compile vs_6_0 VS_Ray(); PixelShader = compile ps_6_0 PS_March(); } }
technique Blur { pass P0 { VertexShader = compile vs_6_0 VS_Ray(); PixelShader = compile ps_6_0 PS_Blur(); } }
technique Composite { pass P0 { VertexShader = compile vs_6_0 VS_Ray(); PixelShader = compile ps_6_0 PS_Composite(); } }
