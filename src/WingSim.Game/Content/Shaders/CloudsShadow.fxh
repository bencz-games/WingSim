// Cloud shadow map lookup, for any shader that lights terrain or aircraft. The map is a "Beer shadow map" (Hillaire, "Physically Based and Scalable Atmospheres in
// Unreal Engine", SIGGRAPH 2020 course): an orthographic view along the sun storing, per texel, the
// distance to the first cloud (km), the mean extinction behind it (1/km) and the maximum optical depth, so receivers
// inside or above a layer are shadowed correctly and not just everything below the map plane.
// Parameters are set by CloudRenderer.ApplyShadowParameters(effect) (camera-relative render space).

#ifndef CLOUDS_SHADOW_FXH
#define CLOUDS_SHADOW_FXH

texture CloudShadowTexture;
sampler CloudShadowSampler = sampler_state
{
    Texture = <CloudShadowTexture>;
    MinFilter = Linear; MagFilter = Linear; MipFilter = None;
    AddressU = Clamp; AddressV = Clamp;
};

float3 CloudShadowCenter;  // map centre, camera-relative, m
float3 CloudShadowRight;   // map axes (unit, perpendicular to the sun)
float3 CloudShadowUp;
float3 CloudShadowSun;     // sun direction the map was built for
float4 CloudShadowParams;  // x: 1 / extent (m), y: start distance along the sun (m), z: enabled (0/1)

// Transmittance of direct sunlight through the clouds at camera-relative position p (1 = no cloud).
float CloudShadow(float3 p)
{
    float3 d = p - CloudShadowCenter;
    float2 uv = float2(dot(d, CloudShadowRight), dot(d, CloudShadowUp)) * CloudShadowParams.x + 0.5;
    float depth = (CloudShadowParams.y - dot(d, CloudShadowSun)) * 0.001; // km, as stored
    float4 s = tex2Dlod(CloudShadowSampler, float4(uv, 0, 0));
    float opticalDepth = min(s.b, s.g * max(0.0, depth - s.r));
    float2 edge = saturate((0.5 - abs(uv - 0.5)) * 5.0); // fade out over the outer 20 % of the map
    return lerp(1.0, exp(-opticalDepth), edge.x * edge.y * CloudShadowParams.z);
}

#endif
