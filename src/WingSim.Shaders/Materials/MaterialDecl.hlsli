// Declarations of the glTF 2.0 metallic-roughness material (Materials/Material.hlsli): MATERIAL_CONSTANTS inside the
// pixel cbuffer, MATERIAL_RESOURCES at file scope (always registers t0–t5 / s0–s5: ModelRenderer applies each texture's
// glTF wrap mode and the anisotropic filter to those sampler slots after EffectPass.Apply, MaterialSamplerSlots).
#ifndef WINGSIM_MATERIALS_DECL
#define WINGSIM_MATERIALS_DECL

#define MATERIAL_CONSTANTS \
    float4 BaseColor;          /* linear RGB factor, A = opacity */ \
    float Metallic; \
    float Roughness;           /* perceptual roughness factor (alpha = roughness²) */ \
    float3 Emissive;           /* emitted luminance, cd/m² (the shader multiplies by PreExposure) */ \
    float NormalScale;         /* glTF normalTexture.scale (0 = no normal map) */ \
    float OcclusionStrength;   /* glTF occlusionTexture.strength */ \
    float OcclusionInMr;       /* 1 = occlusion is the R channel of the metallic-roughness sample (ORM) */ \
    float AlphaCutoff;         /* MASK: discard below this alpha; < 0 = no alpha test */ \
    float DoubleSided;         /* 1 = back faces are shaded with the flipped normal */ \
    float4 Parallax;           /* x relief depth (UV units, 0 = off), y steps, zw height map size (texels) */ \
    float2 ClearCoat;          /* KHR_materials_clearcoat: x coat factor (0 = none), y coat perceptual roughness */ \
    /* Per texture slot (0 baseColor, 1 metallicRoughness, 2 normal, 3 occlusion, 4 emissive, 5 height): */ \
    /* KHR_texture_transform rows, u' = dot(UvU.xyz, (u, v, 1)), v' = dot(UvV.xyz, (u, v, 1)); UvU.w = UV set (0/1). */ \
    float4 UvU[6]; \
    float4 UvV[6];

// Every slot is always bound: untextured materials get neutral 1×1 textures (white; flat normal with NormalScale 0),
// so the same code path reproduces factor-only materials exactly.
#define MATERIAL_RESOURCES \
    Texture2D<float4> BaseColorMap : register(t0); \
    Texture2D<float4> MetallicRoughnessMap : register(t1); \
    Texture2D<float4> NormalMap : register(t2); \
    Texture2D<float4> OcclusionMap : register(t3); \
    Texture2D<float4> EmissiveMap : register(t4); \
    Texture2D<float4> HeightMap : register(t5); \
    SamplerState BaseColorSampler : register(s0) = sampler_state { Texture = (BaseColorMap); }; \
    SamplerState MetallicRoughnessSampler : register(s1) = sampler_state { Texture = (MetallicRoughnessMap); }; \
    SamplerState NormalSampler : register(s2) = sampler_state { Texture = (NormalMap); }; \
    SamplerState OcclusionSampler : register(s3) = sampler_state { Texture = (OcclusionMap); }; \
    SamplerState EmissiveSampler : register(s4) = sampler_state { Texture = (EmissiveMap); }; \
    SamplerState HeightSampler : register(s5) = sampler_state { Texture = (HeightMap); };

#endif
