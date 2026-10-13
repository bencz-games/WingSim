// Cloud shadow map lookup for any pass that lights terrain or aircraft. The map is a "Beer shadow map" (Hillaire,
// "Physically Based and Scalable Atmospheres in Unreal Engine", SIGGRAPH 2020 course): an orthographic view along the
// sun storing, per texel, the distance to the first cloud (km), the mean extinction behind it (1/km) and the maximum
// optical depth, so receivers inside or above a layer are shadowed correctly. Parameters are set by
// CloudRenderer.ApplyShadowParameters(effect) (camera-relative render space).
//
// Use: include CloudShadowDecl.hlsli first, put CLOUD_SHADOW_CONSTANTS inside the effect's cbuffer and
// CLOUD_SHADOW_RESOURCES(slot) at file scope, then include this file.
#ifndef WINGSIM_ATMOSPHERE_CLOUDSHADOW
#define WINGSIM_ATMOSPHERE_CLOUDSHADOW

// Transmittance of direct sunlight through the clouds at camera-relative position p (1 = no cloud).
float CloudShadow(float3 p)
{
    float3 d = p - CloudShadowCenter;
    float2 uv = float2(dot(d, CloudShadowRight), dot(d, CloudShadowUp)) * CloudShadowParams.x + 0.5;
    float depth = (CloudShadowParams.y - dot(d, CloudShadowSun)) * 0.001; // km, as stored
    float4 s = CloudShadowTexture.SampleLevel(CloudShadowSampler, uv, 0);
    float opticalDepth = min(s.b, s.g * max(0.0, depth - s.r));
    float2 edge = saturate((0.5 - abs(uv - 0.5)) * 5.0); // fade out over the outer 20 % of the map
    return lerp(1.0, exp(-opticalDepth), edge.x * edge.y * CloudShadowParams.z);
}

#endif
