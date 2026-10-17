// Declarations of the sky and aerial-perspective model (Atmosphere/Sky.hlsli): SKY_CONSTANTS inside the effect's
// cbuffer (after FRAME_CONSTANTS), SKY_RESOURCES(slot) at file scope; include Sky.hlsli after both.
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
    float3 HazeClearAmbient;  /* the clear sky's and ground's mean radiance, (E_diffuse / π + ground) / 2, cd/m² · PreExposure: the diffusely lit */ \
                              /* part of the clear in-scatter that RelitInScatter replaces by (SkyAmbient + GroundAmbient) / 2 under the clouds */

// Two tables side by side in one texture (one slot per effect): the first, Rayleigh single scattering (with phase)
// + multiple scattering; the second, Mie single scattering without phase, multiplied per pixel by the Cornette-Shanks
// phase so the narrow aureole stays sharp. Then the same pair for each aerial-perspective slice: the in-scatter of the
// first AerialFirstDistance·2^k metres along every table direction (SkyLighting.AerialSlices). SkyLutSize is one table's
// size.
#define SKY_RESOURCES(slot) \
    Texture2D<float4> SkyLut : register(t##slot); \
    SamplerState SkyLutSampler : register(s##slot) = sampler_state { Texture = (SkyLut); \
        MinFilter = Linear; MagFilter = Linear; MipFilter = None; AddressU = Clamp; AddressV = Clamp; };

#endif
