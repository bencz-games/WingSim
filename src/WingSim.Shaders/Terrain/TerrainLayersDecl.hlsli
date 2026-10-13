// Declarations of the layered terrain material (Terrain/TerrainLayers.hlsli): TERRAIN_LAYER_RESOURCES(...) at file
// scope, then include TerrainLayers.hlsli after the lighting.
#ifndef WINGSIM_TERRAIN_LAYERS_DECL
#define WINGSIM_TERRAIN_LAYERS_DECL

// Anisotropic wrap, declared: these registers also serve the procedural material's textures, and MonoGame keeps a
// slot's sampler state from the last pass that declared one.
#define LAYER_TEXTURE(name, slot) \
    Texture2D<float4> name##Texture : register(t##slot); \
    SamplerState name##Sampler : register(s##slot) = sampler_state { Texture = (name##Texture); \
        MinFilter = Anisotropic; MagFilter = Linear; MipFilter = Linear; MaxAnisotropy = 4; AddressU = Wrap; AddressV = Wrap; };

// Imagery: 1024², BC1, sRGB-encoded linear albedo (Sentinel-2 L2A). Surface: 512² (1024² at level 11) RGBA8: water
// distance, class × 20 + sea, streets, night lights (SurfaceTile.cs). Detail maps: normal xy, AO, luminance ratio / 2
// (DetailTextures.cs). Wave: 128², slopes of cascade A (rg, 409.6 m) and B (ba, 78.8 m) in rotated frames (OceanWaves).
#define TERRAIN_LAYER_RESOURCES(imagery, surface, detailGrass, detailSoil, wave) \
    LAYER_TEXTURE(Imagery, imagery) \
    LAYER_TEXTURE(Surface, surface) \
    LAYER_TEXTURE(DetailGrass, detailGrass) \
    LAYER_TEXTURE(DetailSoil, detailSoil) \
    LAYER_TEXTURE(Wave, wave)

#endif
