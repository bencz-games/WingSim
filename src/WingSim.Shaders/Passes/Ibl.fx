// Image-based lighting from the live sky (Engine/Graphics/Lighting/EnvironmentLighting.cs).
//  Environment: the sky-view tables (without the solar disc: the sun is a shadowed direct light) and, below the horizon,
//               the lit ground through the haze, with the cloud layers in front of them (the column map's light, N1 §3.2:
//               the bases lit by what the layers above transmit, the tops by what they reflect), into an octahedral map. At night the ground also carries the pools of
//               the brightest local lights (apron floodlights, the aircraft's landing and taxi lamps), and the airport's
//               lights are splatted on top (AirportLights.fx, Environment).
//  Prefilter:   GGX-prefiltered radiance for one roughness level, by filtered importance sampling of the mip-mapped
//               octahedral source (Křivánek & Colbert 2008; Karis 2013, split sum with n = v = r), on a Fibonacci set.
#include "../Core/Common.hlsli"
#include "../Core/Fullscreen.hlsli"
#include "../Core/Frame.hlsli"
#include "../Atmosphere/SkyDecl.hlsli"
#include "../Atmosphere/CloudColumnDecl.hlsli"
#include "../Atmosphere/CloudShadowDecl.hlsli"
#include "../Atmosphere/MediumDecl.hlsli"
#include "../Atmosphere/WeatherFieldDecl.hlsli"

// Pools of light on the ground around the probe (EnvironmentLighting.SelectGroundLights): the local lights that shine
// on the ground, in the local-light form of Lighting/Shading, positions relative to the probe. A Lambertian ground of
// albedo EnvGroundLightAlbedo turns their illuminance into radiance (shadows of the aircraft ignored).
#define ENV_GROUND_LIGHTS 8

cbuffer IblConstants : register(b0)
{
    FRAME_CONSTANTS
    SKY_CONSTANTS
    CLOUD_COLUMN_CONSTANTS
    CLOUD_SHADOW_CONSTANTS
    MEDIUM_CONSTANTS
    WEATHER_FIELD_CONSTANTS
    float3 EnvGround;        // radiance of the lit ground seen from above (GroundAmbient), pre-exposed
    float EnvProbeHeight;    // height of the probe above the ground, m
    float EnvRoughness;      // perceptual roughness of the level being prefiltered
    float EnvSourceSize;     // texels across the octahedral source (mip 0)
    float4 EnvGroundLightPosition[ENV_GROUND_LIGHTS];   // xyz relative to the probe (m), w source radius² (m²)
    float4 EnvGroundLightColor[ENV_GROUND_LIGHTS];      // rgb peak intensity × albedo/π × PreExposure, w cos(cutoff)
    float4 EnvGroundLightAxis[ENV_GROUND_LIGHTS];       // xyz unit lobe axis, w core sharpness
    float4 EnvGroundLightLobe[ENV_GROUND_LIGHTS];       // x core weight, y spill sharpness, z spill weight, w cutoff fade
    float EnvGroundLightCount;
};

SKY_RESOURCES(0)
CLOUD_COLUMN_RESOURCES(2, 4, 5)
CLOUD_SHADOW_RESOURCES(6)
WEATHER_FIELD_RESOURCES(7, 8)
Texture2D<float4> EnvSource : register(t3);
SamplerState EnvSourceSampler : register(s3) = sampler_state { Texture = (EnvSource); MinFilter = Linear; MagFilter = Linear; MipFilter = Linear; AddressU = Clamp; AddressV = Clamp; };

#include "../Atmosphere/Sky.hlsli"
#include "../Atmosphere/Transmittance.hlsli"
#include "../Atmosphere/CloudShadow.hlsli"
#include "../Atmosphere/CloudColumn.hlsli"
#include "../Atmosphere/Medium.hlsli"
#include "../Atmosphere/WeatherField.hlsli"
#include "../Lighting/Brdf.hlsli"
#include "../Lighting/Octahedral.hlsli"

float3 GroundPools(float3 q)
{
    float3 radiance = 0;
    uint count = (uint)min(EnvGroundLightCount, (float)ENV_GROUND_LIGHTS);
    [loop] for (uint i = 0; i < count; i++)
    {
        float3 toLight = EnvGroundLightPosition[i].xyz - q;
        float d2 = dot(toLight, toLight);
        float3 l = toLight * rsqrt(max(d2, 1e-6));
        float4 axis = EnvGroundLightAxis[i];
        float4 lobe = EnvGroundLightLobe[i];
        float c = -dot(l, axis.xyz);
        float shape = lobe.x * exp(axis.w * (c - 1.0)) + lobe.z * exp(lobe.y * (c - 1.0));
        shape *= saturate((c - EnvGroundLightColor[i].w) * lobe.w);
        radiance += EnvGroundLightColor[i].rgb * (shape * saturate(l.y) / max(d2, EnvGroundLightPosition[i].w));
    }
    return radiance;
}

// Ground below the horizon, attenuated by the same exponential haze as the aerial perspective.
float3 EnvRadiance(float3 d)
{
    if (d.y >= 0.0)
        return SkySample(d);
    float dist = min(max(EnvProbeHeight, 0.5) / max(-d.y, 1e-4), 1e6);
    float k = FogDensity * exp(-max(CameraAltitude, 0.0) / FogHeight);
    float dy = d.y * dist / FogHeight;
    float opticalDepth = abs(dy) > 1e-4 ? k * dist * (1.0 - exp(-dy)) / dy : k * dist;
    float t = exp(-opticalDepth);
    float3 haze = SkySample(normalize(float3(d.x, max(d.y, -0.02), d.z)));
    float3 ground = EnvGround + GroundPools(d * min(dist, 3000.0));
    return ground * t + haze * (1.0 - t);
}

// The weather medium between the probe and what direction d meets (the field of the medium pass, WeatherField.hlsli):
// fog, rain below the base and the shafts under the cells, each sample lit as in the frame, out to the medium's top, the
// ground or 60 km (the shafts' reach). Without it a wet runway mirrored the sky behind the rain: under a storm at low
// sun, three times the sky the frame showed (FECHA 4.12).
float3 ThroughMedium(float3 d, float3 radiance)
{
    if (FogParams.x <= 0.0 && PrecipParams.x <= 0.0 && ShaftLayer.w < 0.5)
        return radiance;
    float top = MediumTop();
    if (CameraAltitude >= top && d.y >= -1e-4)
        return radiance;
    float tEnd = d.y < -1e-4 ? min(max(EnvProbeHeight, 0.5) / -d.y, 60000.0) : 60000.0;
    if (d.y > 1e-4 && CameraAltitude < top)
        tEnd = min(tEnd, (top - CameraAltitude) / d.y);
    float tStart = CameraAltitude > top && d.y < -1e-4 ? (CameraAltitude - top) / -d.y : 0.0;
    // Beyond an optical depth of ~7 of the uniform medium nothing shows (as in the medium pass).
    float sigmaUniform = FogParams.x + (PrecipParams.z < 0.5 ? PrecipParams.x : 0.0);
    if (sigmaUniform > 0.0 && ShaftLayer.w < 0.5)
        tEnd = min(tEnd, tStart + 7.0 / sigmaUniform);
    if (tEnd <= tStart)
        return radiance;
    float sunUp = max(SunDirection.y, 0.03);
    float fogPhase = FogPhase(dot(d, SunDirection));
    float3 ambient = MediumAmbient(d);
    const uint Steps = 24;
    float span = tEnd - tStart;
    float3 L = 0.0;
    float od = 0.0;
    float tPrev = tStart;
    [loop] for (uint n = 0; n < Steps; n++)
    {
        // Quadratic spacing: dense near the probe, coarse far away (deterministic: the map is filtered, not accumulated).
        float x = (n + 0.5) / Steps;
        float t = tStart + span * x * x;
        float xn = (n + 1.0) / Steps;
        float tNext = tStart + span * xn * xn;
        float ds = tNext - tPrev;
        tPrev = tNext;
        float3 p = d * t;
        MediumPoint m = MediumAt(p, CameraAltitude + p.y, fogPhase, sunUp, ambient);
        [branch] if (m.Sigma > 0.0)
        {
            L += m.Source * (exp(-od) * MediumLight.w * (1.0 - exp(-m.Sigma * ds)));
            od += m.Sigma * ds;
        }
    }
    return radiance * exp(-od) + L;
}

float4 PS_Environment(FullscreenOut i) : SV_Target0
{
    float3 d = OctDecode(i.Uv);
    float transmittance;
    float3 nearClear;
    float3 clouds = CloudColumnEnvironment(d, CloudShadow(0.0), transmittance, nearClear);
    float3 radiance = ThroughMedium(d, clouds + max(EnvRadiance(d) - nearClear, 0.0) * transmittance);
    return float4(min(radiance, HdrCap), 1.0);
}

static const uint PrefilterSamples = 64;

float4 PS_Prefilter(FullscreenOut i) : SV_Target0
{
    float3 n = OctDecode(i.Uv);
    float a = max(EnvRoughness * EnvRoughness, 1e-3);
    float3 up = abs(n.y) < 0.999 ? float3(0, 1, 0) : float3(1, 0, 0);
    float3 t = normalize(cross(up, n));
    float3 b = cross(n, t);
    float texelSolidAngle = 4.0 * PI / (EnvSourceSize * EnvSourceSize);
    float3 sum = 0;
    float weight = 0;
    [loop] for (uint s = 0; s < PrefilterSamples; s++)
    {
        // Fibonacci set (u1 stratified, u2 = s·φ⁻¹ mod 1): low discrepancy, deterministic (no temporal noise).
        float u1 = (s + 0.5) / PrefilterSamples;
        float u2 = frac(s * 0.61803398875);
        float cosTheta = sqrt((1.0 - u1) / (1.0 + (a * a - 1.0) * u1));
        float sinTheta = sqrt(1.0 - cosTheta * cosTheta);
        float phi = 2.0 * PI * u2;
        float3 h = t * (sinTheta * cos(phi)) + b * (sinTheta * sin(phi)) + n * cosTheta;
        float3 l = 2.0 * dot(n, h) * h - n;
        float nl = dot(n, l);
        if (nl > 0.0)
        {
            // pdf(l) = D(h)·(n·h) / (4 v·h) = D / 4 with n = v; footprint of one sample vs one texel.
            float pdf = D_GGX(cosTheta, a) * 0.25;
            float sampleSolidAngle = 1.0 / (PrefilterSamples * pdf + 1e-6);
            float lod = max(0.5 * log2(sampleSolidAngle / texelSolidAngle) + 1.0, 0.0);
            sum += EnvSource.SampleLevel(EnvSourceSampler, OctEncode(l), lod).rgb * nl;
            weight += nl;
        }
    }
    return float4(sum / max(weight, 1e-6), 1.0);
}

technique Environment { pass P0 { VertexShader = compile vs_6_0 VS_Fullscreen(); PixelShader = compile ps_6_0 PS_Environment(); } }
technique Prefilter { pass P0 { VertexShader = compile vs_6_0 VS_Fullscreen(); PixelShader = compile ps_6_0 PS_Prefilter(); } }
