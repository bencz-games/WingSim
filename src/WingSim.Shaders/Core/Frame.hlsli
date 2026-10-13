// The frame block: per-frame constants shared by the scene effects, uploaded by Engine/Graphics/SceneUniforms into
// every effect that declares them. Put FRAME_CONSTANTS first in the effect's cbuffer so it has the same layout in every
// effect (ready to become a cbuffer of its own when MonoGame's Vulkan effects support several, issue #9083).
// Lights and radiances arrive multiplied by PreExposure (Core/Common.hlsli).
#ifndef WINGSIM_CORE_FRAME
#define WINGSIM_CORE_FRAME

#define FRAME_CONSTANTS \
    float PreExposure;      /* pre-exposure of this frame (SkyLighting); only absolute emitters use it directly */ \
    float LogDepthFactor;   /* 1 / log2(far + 1) */ \
    float3 SunDirection;    /* unit vector towards the sun */ \
    float3 SunColor;        /* solar illuminance after atmospheric extinction, lux · PreExposure */ \
    float3 MoonDirection;   /* unit vector towards the moon */ \
    float3 MoonColor;       /* lunar illuminance after extinction, lux · PreExposure */ \
    float3 SkyAmbient;      /* cosine-weighted mean sky radiance (E_sky / π), cd/m² · PreExposure */ \
    float3 GroundAmbient;   /* radiance of the ground seen from above, cd/m² · PreExposure */

#endif
