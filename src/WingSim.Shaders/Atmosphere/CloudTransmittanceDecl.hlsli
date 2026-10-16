// Declarations of the clouds' transmittance towards a point (Atmosphere/CloudTransmittance.hlsli): CLOUD_TRANSMITTANCE_CONSTANTS
// inside the effect's cbuffer, CLOUD_TRANSMITTANCE_RESOURCES(color, nodes, span) at file scope, then include
// CloudTransmittance.hlsli. Set by CloudRenderer.ApplyTransmittanceParameters (this frame's reconstruction).
#ifndef WINGSIM_ATMOSPHERE_CLOUDTRANSMITTANCE_DECL
#define WINGSIM_ATMOSPHERE_CLOUDTRANSMITTANCE_DECL

#define CLOUD_TRANSMITTANCE_CONSTANTS \
    float4 CloudTransmittanceParams;   /* x enabled (0/1) */

// The clouds' half-resolution history (Clouds.fx CloudTexel): a total transmittance, the node distances, the span.
#define CLOUD_TRANSMITTANCE_RESOURCES(colorSlot, nodesSlot, spanSlot) \
    Texture2D<float4> CloudTransmittanceColor : register(t##colorSlot); \
    Texture2D<float4> CloudTransmittanceNodes : register(t##nodesSlot); \
    Texture2D<float4> CloudTransmittanceSpan : register(t##spanSlot); \
    SamplerState CloudTransmittanceColorSampler : register(s##colorSlot) = sampler_state { Texture = (CloudTransmittanceColor); \
        MinFilter = Point; MagFilter = Point; MipFilter = None; AddressU = Clamp; AddressV = Clamp; }; \
    SamplerState CloudTransmittanceNodesSampler : register(s##nodesSlot) = sampler_state { Texture = (CloudTransmittanceNodes); \
        MinFilter = Point; MagFilter = Point; MipFilter = None; AddressU = Clamp; AddressV = Clamp; }; \
    SamplerState CloudTransmittanceSpanSampler : register(s##spanSlot) = sampler_state { Texture = (CloudTransmittanceSpan); \
        MinFilter = Point; MagFilter = Point; MipFilter = None; AddressU = Clamp; AddressV = Clamp; };

#endif
