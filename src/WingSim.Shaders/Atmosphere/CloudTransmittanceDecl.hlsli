// Declarations of the clouds' transmittance towards a point (Atmosphere/CloudTransmittance.hlsli): CLOUD_TRANSMITTANCE_CONSTANTS
// inside the effect's cbuffer, CLOUD_TRANSMITTANCE_RESOURCES(far, farDepth, near) at file scope, then include
// CloudTransmittance.hlsli. Set by CloudRenderer.ApplyTransmittanceParameters (this frame's reconstruction).
#ifndef WINGSIM_ATMOSPHERE_CLOUDTRANSMITTANCE_DECL
#define WINGSIM_ATMOSPHERE_CLOUDTRANSMITTANCE_DECL

#define CLOUD_TRANSMITTANCE_CONSTANTS \
    float4 CloudTransmittanceParams;   /* x near-segment length (m), y enabled (0/1) */

// Half-resolution reconstruction of the far clouds (a: transmittance up to the scene), its depths (r: cloud distance, m)
// and the near segment as a medium (a: mean extinction σ̄, 1/m).
#define CLOUD_TRANSMITTANCE_RESOURCES(farSlot, farDepthSlot, nearSlot) \
    Texture2D<float4> CloudFarTexture : register(t##farSlot); \
    Texture2D<float4> CloudFarDepthTexture : register(t##farDepthSlot); \
    Texture2D<float4> CloudNearTexture : register(t##nearSlot); \
    SamplerState CloudFarSampler : register(s##farSlot) = sampler_state { Texture = (CloudFarTexture); \
        MinFilter = Point; MagFilter = Point; MipFilter = None; AddressU = Clamp; AddressV = Clamp; }; \
    SamplerState CloudFarDepthSampler : register(s##farDepthSlot) = sampler_state { Texture = (CloudFarDepthTexture); \
        MinFilter = Point; MagFilter = Point; MipFilter = None; AddressU = Clamp; AddressV = Clamp; }; \
    SamplerState CloudNearSampler : register(s##nearSlot) = sampler_state { Texture = (CloudNearTexture); \
        MinFilter = Point; MagFilter = Point; MipFilter = None; AddressU = Clamp; AddressV = Clamp; };

#endif
