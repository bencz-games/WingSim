// Declarations of the lamps' occlusion history (Lighting/LampVisibility.hlsli, Engine/Graphics/Lights/LampVisibility.cs):
// LAMP_VISIBILITY_CONSTANTS inside the effect's cbuffer, LAMP_VISIBILITY_RESOURCES(slot) at file scope, then include
// LampVisibility.hlsli. Set by LampVisibility.Apply.
#ifndef WINGSIM_LIGHTING_LAMPVISIBILITY_DECL
#define WINGSIM_LIGHTING_LAMPVISIBILITY_DECL

#define LAMP_VISIBILITY_CONSTANTS \
    float4 LampAtlas;      /* x atlas width, y atlas height (texels), z this frame's stamp, w the ring slot written (0–7) */ \
    float4 LampDepthMap;   /* xy TAA jitter (depth-map px, x right, y down), z depth-map px per target px, w last frame's stamp */

// The history: one RGBA32F texel per lamp (the previous frame's while it is updated, this frame's while lamps are drawn).
#define LAMP_VISIBILITY_RESOURCES(slot) \
    Texture2D<float4> LampHistory : register(t##slot); \
    SamplerState LampHistorySampler : register(s##slot) = sampler_state { Texture = (LampHistory); \
        MinFilter = Point; MagFilter = Point; MipFilter = None; AddressU = Clamp; AddressV = Clamp; };

#endif
