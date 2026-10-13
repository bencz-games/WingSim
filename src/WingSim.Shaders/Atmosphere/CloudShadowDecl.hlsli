// Declarations of the cloud shadow map (Atmosphere/CloudShadow.hlsli): CLOUD_SHADOW_CONSTANTS goes inside the effect's
// cbuffer, CLOUD_SHADOW_RESOURCES(slot) at file scope; include CloudShadow.hlsli after both.
#ifndef WINGSIM_ATMOSPHERE_CLOUDSHADOW_DECL
#define WINGSIM_ATMOSPHERE_CLOUDSHADOW_DECL

#define CLOUD_SHADOW_CONSTANTS \
    float3 CloudShadowCenter;  /* map centre, camera-relative, m */ \
    float3 CloudShadowRight;   /* map axes (unit, perpendicular to the sun) */ \
    float3 CloudShadowUp; \
    float3 CloudShadowSun;     /* sun direction the map was built for */ \
    float4 CloudShadowParams;  /* x 1 / extent (m), y start distance along the sun (m), z enabled (0/1) */

#define CLOUD_SHADOW_RESOURCES(slot) \
    Texture2D<float4> CloudShadowTexture : register(t##slot); \
    SamplerState CloudShadowSampler : register(s##slot) = sampler_state { Texture = (CloudShadowTexture); \
        MinFilter = Linear; MagFilter = Linear; MipFilter = None; AddressU = Clamp; AddressV = Clamp; };

#endif
