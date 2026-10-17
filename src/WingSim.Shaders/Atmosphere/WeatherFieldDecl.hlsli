// Declarations of the weather medium's field (Atmosphere/WeatherField.hlsli): WEATHER_FIELD_CONSTANTS inside the effect's
// cbuffer (with FRAME_CONSTANTS, SKY_CONSTANTS, CLOUD_SHADOW_CONSTANTS and MEDIUM_CONSTANTS), WEATHER_FIELD_RESOURCES(noise,
// weather) at file scope, then include WeatherField.hlsli after CloudShadow.hlsli and Medium.hlsli. Set by
// AtmosphereRenderer (its own pass, and IVolumetricRenderer.ApplyMediumParameters for the environment).
#ifndef WINGSIM_ATMOSPHERE_WEATHERFIELD_DECL
#define WINGSIM_ATMOSPHERE_WEATHERFIELD_DECL

#define WEATHER_FIELD_CONSTANTS \
    float4 FogPatch;      /* xy drift offset of the patch field (tile units), z 1 / patch tile (1/m), w mist (1) / fog (0) */ \
    float4 ShaftLayer;    /* weather-map mapping of the precipitating convective layer: x 1/tile, y median, z gain, w enabled */ \
    float4 ShaftUv;       /* xy small-scale uv at the camera, zw large-scale uv at the camera */ \
    float4 ShaftShape;    /* x cellularity, y coverage, z shaft sigma (1/m), w layer base (m MSL) */ \
    float4 MediumLight;   /* x ambient scale, y fog phase asymmetry g, z unused, w single-scattering albedo */

#define WEATHER_FIELD_RESOURCES(noiseSlot, weatherSlot) \
    Texture2D<float4> NoiseTexture : register(t##noiseSlot); \
    Texture2D<float4> WeatherTexture : register(t##weatherSlot); \
    SamplerState NoiseSampler : register(s##noiseSlot) = sampler_state { Texture = (NoiseTexture); \
        MinFilter = Linear; MagFilter = Linear; MipFilter = None; AddressU = Wrap; AddressV = Wrap; }; \
    SamplerState WeatherSampler : register(s##weatherSlot) = sampler_state { Texture = (WeatherTexture); \
        MinFilter = Linear; MagFilter = Linear; MipFilter = None; AddressU = Wrap; AddressV = Wrap; };

#endif
