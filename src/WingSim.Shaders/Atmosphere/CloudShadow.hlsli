// The clouds' transmittance of the sun's beam to any point (research 14 N1 §3.1; Engine/Graphics/Clouds/CloudShadowCascades):
// two cascades of "Beer shadow maps" (Hillaire, "Physically Based and Scalable Atmospheres in Unreal Engine", SIGGRAPH
// 2020 course) along the sun, centred on the camera, one map per cloud layer (a single front distance cannot hold two
// layers). Each texel's line towards the sun enters the layer stack where it crosses the top of the highest layer, at
// any sun elevation: a grazing sun crosses tens of kilometres of a deck and the map holds all of them (the former map
// started inside the deck below 5.7° of sun and ended at ±25 km, FECHA 4.12 and research 16 §2). The optical depth of a
// point is the sum over the layers of min(τmax, σ̄·max(0, depth − front)); beyond the near cascade the far one, ±400 km
// (past the horizon from 12 km; clamped at its edge beyond). Parameters set by CloudShadowCascades.Apply.
//
// Use: include CloudShadowDecl.hlsli first, put CLOUD_SHADOW_CONSTANTS inside the effect's cbuffer and
// CLOUD_SHADOW_RESOURCES(slot) at file scope, then include this file.
#ifndef WINGSIM_ATMOSPHERE_CLOUDSHADOW
#define WINGSIM_ATMOSPHERE_CLOUDSHADOW

#define CLOUD_SHADOW_LAYERS 4   /* CloudLayers.MaxVolumetricLayers */

// Optical depth from one cascade (0 near, 1 far) at camera-relative p; `inside` = how far p lies within the cascade's
// width (1 well inside, 0 at its edge).
float CloudShadowCascadeDepth(uint cascade, float3 p, out float inside)
{
    float4 c = cascade == 0 ? CloudShadowNear : CloudShadowFar;
    float n = cascade == 0 ? CloudShadowParams.x : CloudShadowParams.y;
    float2 atlas = float2(4.0 * CloudShadowParams.x, CloudShadowParams.x + CloudShadowParams.y);
    float3 d = p - c.xyz;
    float2 uv = float2(dot(d, CloudShadowRight), dot(d, CloudShadowUp)) * c.w + 0.5;
    float2 edge = saturate((0.5 - abs(uv - 0.5)) * 10.0);
    inside = edge.x * edge.y;
    float2 texel = clamp(uv * n, 0.5, n - 0.5);
    float along = dot(d, CloudShadowSun) * 0.001;   // km towards the sun from the cascade's centre plane
    float od = 0.0;
    uint count = (uint)min(CloudShadowParams.w, (float)CLOUD_SHADOW_LAYERS);
    [loop] for (uint k = 0; k < count; k++)
    {
        float2 t = texel + float2(k * n, cascade == 0 ? 0.0 : CloudShadowParams.x);
        float4 m = CloudShadowTexture.SampleLevel(CloudShadowSampler, t / atlas, 0);
        float depth = m.w - along;                  // km from the line's entry into the stack down to p
        od += min(m.z, m.y * max(0.0, depth - m.x));
    }
    return od;
}

// Optical depth of the clouds between camera-relative p and the sun.
float CloudShadowOpticalDepth(float3 p)
{
    float insideNear, insideFar;
    float near = CloudShadowCascadeDepth(0, p, insideNear);
    [branch] if (insideNear >= 1.0)
        return near;
    float far = CloudShadowCascadeDepth(1, p, insideFar);
    return lerp(far, near, insideNear);
}

// Transmittance of direct sunlight through the clouds at camera-relative position p (1 = no cloud, or no valid map).
float CloudShadow(float3 p)
{
    [branch] if (CloudShadowParams.z < 0.5)
        return 1.0;
    return exp(-CloudShadowOpticalDepth(p));
}

#endif
