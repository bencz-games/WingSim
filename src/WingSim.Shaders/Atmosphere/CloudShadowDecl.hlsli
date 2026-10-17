// Declarations of the clouds' sun transmittance (Atmosphere/CloudShadow.hlsli; Engine/Graphics/Clouds/CloudShadowCascades.cs;
// research 14 N1 §3.1): CLOUD_SHADOW_CONSTANTS goes inside the effect's cbuffer, CLOUD_SHADOW_RESOURCES(slot) at file
// scope; include CloudShadow.hlsli after both.
#ifndef WINGSIM_ATMOSPHERE_CLOUDSHADOW_DECL
#define WINGSIM_ATMOSPHERE_CLOUDSHADOW_DECL

#define CLOUD_SHADOW_CONSTANTS \
    float3 CloudShadowRight;    /* the cascades' axes across the sun (unit) */ \
    float3 CloudShadowUp; \
    float3 CloudShadowSun;      /* towards the sun the cascades were built for */ \
    float4 CloudShadowNear;     /* xyz near cascade's centre, camera-relative (m), w 1 / its width (m) */ \
    float4 CloudShadowFar;      /* xyz far cascade's centre, camera-relative (m), w 1 / its width (m) */ \
    float4 CloudShadowParams;   /* x near texels per side, y far texels per side, z 1 = valid, w layer count */

// One atlas: the near cascade's per-layer maps side by side in the top rows, the far cascade's below them. A texel
// holds, along its line towards the sun, x the distance from the line's entry into the layer stack (the top sphere) to
// the layer's first cloud, y the mean extinction behind it, z the layer's optical depth along the line (km, 1/km, —),
// w where the line enters the stack, measured along the sun from the cascade's centre (km).
#define CLOUD_SHADOW_RESOURCES(slot) \
    Texture2D<float4> CloudShadowTexture : register(t##slot); \
    SamplerState CloudShadowSampler : register(s##slot) = sampler_state { Texture = (CloudShadowTexture); \
        MinFilter = Linear; MagFilter = Linear; MipFilter = None; AddressU = Clamp; AddressV = Clamp; };

#endif
