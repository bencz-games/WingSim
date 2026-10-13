// Declarations of the sky and aerial-perspective model (Atmosphere/Sky.hlsli): SKY_CONSTANTS inside the effect's
// cbuffer (after FRAME_CONSTANTS), SKY_RESOURCES(rayleighSlot, mieSlot) at file scope; include Sky.hlsli after both.
// Set by Engine/Graphics/SceneUniforms.
#ifndef WINGSIM_ATMOSPHERE_SKY_DECL
#define WINGSIM_ATMOSPHERE_SKY_DECL

#define SKY_CONSTANTS \
    float2 SkyLutSize;        /* texels of the sky-view tables */ \
    float SkyRayleighScale;   /* E_sun · PreExposure / normalisation of table A */ \
    float SkyMieScale;        /* same for table B */ \
    float SkyHorizonZenith;   /* zenith angle of the geometric horizon at the camera altitude, rad (> π/2) */ \
    float3 NightSkyRadiance;  /* airglow + unresolved starlight at the zenith, cd/m² · PreExposure */ \
    float FogDensity;         /* aerosol extinction at sea level, 1/m (grey) */ \
    float FogHeight;          /* its scale height, m */ \
    float CameraAltitude;     /* m MSL */ \
    float HazeDiffuseShare;   /* share of the clear-sky in-scatter not lit by the direct sun (diffuse / global) */

// Table A = Rayleigh single scattering (with phase) + multiple scattering; table B = Mie single scattering without
// phase, multiplied per pixel by the Cornette-Shanks phase so the narrow aureole stays sharp.
#define SKY_RESOURCES(rayleighSlot, mieSlot) \
    Texture2D<float4> SkyLutRayleigh : register(t##rayleighSlot); \
    Texture2D<float4> SkyLutMie : register(t##mieSlot); \
    SamplerState SkyLutRayleighSampler : register(s##rayleighSlot) = sampler_state { Texture = (SkyLutRayleigh); \
        MinFilter = Linear; MagFilter = Linear; MipFilter = None; AddressU = Clamp; AddressV = Clamp; }; \
    SamplerState SkyLutMieSampler : register(s##mieSlot) = sampler_state { Texture = (SkyLutMie); \
        MinFilter = Linear; MagFilter = Linear; MipFilter = None; AddressU = Clamp; AddressV = Clamp; };

#endif
