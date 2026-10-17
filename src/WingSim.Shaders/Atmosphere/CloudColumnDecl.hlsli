// Declarations of the cloud column map (Atmosphere/CloudColumn.hlsli; Engine/Graphics/Clouds/CloudColumn.cs; N1 §3.2):
// CLOUD_COLUMN_CONSTANTS goes inside the effect's cbuffer, CLOUD_COLUMN_RESOURCES(a, b, c) at file scope with three free
// texture registers; include CloudColumn.hlsli after both (and after Atmosphere/Sky.hlsli, for the haze colour).
#ifndef WINGSIM_ATMOSPHERE_CLOUDCOLUMN_DECL
#define WINGSIM_ATMOSPHERE_CLOUDCOLUMN_DECL

#define CLOUD_COLUMN_LAYERS 4   /* CloudLayers.MaxVolumetricLayers */

#define CLOUD_COLUMN_CONSTANTS \
    float4 ColumnLayerGeom[CLOUD_COLUMN_LAYERS]; /* x base, y top (m MSL), z cloudy vertical optical depth, w cloud size (m) */ \
    float4 ColumnLayerTint[CLOUD_COLUMN_LAYERS]; /* rgb colour of the cloudy part's diffuse transmission (CloudColumnTransport.TransmissionTint) */ \
    float4 ColumnParams;   /* x 1/cell size (1/m), y cells per side, z layer bands of the map, w layer count */ \
    float4 ColumnOrigin;   /* xy camera-relative render x/z of the centre of cell (0, 0) (m), z 1 = map valid */

#define CLOUD_COLUMN_RESOURCES(down, up, base) \
    Texture2D<float4> ColumnDownTexture : register(t##down); \
    Texture2D<float4> ColumnUpTexture : register(t##up); \
    Texture2D<float4> ColumnBaseTexture : register(t##base); \
    SamplerState ColumnDownSampler : register(s##down) = sampler_state { Texture = (ColumnDownTexture); \
        MinFilter = Linear; MagFilter = Linear; MipFilter = None; AddressU = Clamp; AddressV = Clamp; }; \
    SamplerState ColumnUpSampler : register(s##up) = sampler_state { Texture = (ColumnUpTexture); \
        MinFilter = Linear; MagFilter = Linear; MipFilter = None; AddressU = Clamp; AddressV = Clamp; }; \
    SamplerState ColumnBaseSampler : register(s##base) = sampler_state { Texture = (ColumnBaseTexture); \
        MinFilter = Linear; MagFilter = Linear; MipFilter = None; AddressU = Clamp; AddressV = Clamp; };

#endif
