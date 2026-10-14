// Declarations of the weather medium's extinction (Atmosphere/Medium.hlsli): MEDIUM_CONSTANTS inside the effect's cbuffer
// (with SKY_CONSTANTS, which hold CameraAltitude), then include Medium.hlsli. Set by AtmosphereRenderer.
#ifndef WINGSIM_ATMOSPHERE_MEDIUM_DECL
#define WINGSIM_ATMOSPHERE_MEDIUM_DECL

#define MEDIUM_CONSTANTS \
    float4 FogParams;      /* x sigma at the ground (1/m), y knee altitude (m MSL), z 1 / scale height above the knee (1/m), w patchiness */ \
    float4 PrecipParams;   /* x sigma below the base (1/m), y base (m MSL), z 1 = showers (shafts only), w ground (m MSL) */

#endif
