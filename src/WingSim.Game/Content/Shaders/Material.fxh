// glTF 2.0 metallic-roughness material inputs (workstream R1). SampleSurface() turns the interpolated
// vertex attributes and the material textures into a Surface; lighting (Common.fxh) consumes it.
//
// Every slot is always bound: untextured materials get neutral 1x1 textures (white; flat normal with
// NormalScale = 0), so the same code path reproduces factor-only materials exactly.
// DesktopGL has no sRGB texture formats: baseColor and emissive are decoded here with the exact
// IEC 61966-2-1 curve. Mip chains are built on the CPU (MipChainBuilder.cs): colour mips are averaged in
// linear light, and the normal map's alpha carries the per-mip roughness widening (Toksvig).
//
// Samplers have fixed registers so ModelRenderer can apply each texture's glTF wrap mode and the
// anisotropic filter after EffectPass.Apply (MaterialSamplerSlot* in ModelRenderer.cs must match).
#ifndef MATERIAL_FXH
#define MATERIAL_FXH

// ---- Factors ------------------------------------------------------------------------------------
float4 BaseColor;          // linear RGB factor, A = opacity
float Metallic;
float Roughness;           // perceptual roughness factor (alpha = roughness^2)
float3 Emissive;           // emitted luminance, cd/m² (the shader multiplies by PreExposure)
float NormalScale;         // glTF normalTexture.scale (0 = no normal map)
float OcclusionStrength;   // glTF occlusionTexture.strength
float AlphaCutoff;         // MASK: discard below this alpha; < 0 = no alpha test
float DoubleSided;         // 1 = back faces are shaded with the flipped normal
float4 TexCoordSets;       // UV set (0/1) of baseColor, metallicRoughness, normal, occlusion
float EmissiveTexCoordSet; // UV set of the emissive texture

// Must equal MipChainBuilder.NormalVarianceRange: alpha² widening encoded by a normal-map alpha of 1.
static const float NormalVarianceRange = 0.25;

// ---- Textures -----------------------------------------------------------------------------------
texture BaseColorMap;
sampler2D BaseColorSampler : register(s0) = sampler_state { Texture = <BaseColorMap>; };
texture MetallicRoughnessMap;
sampler2D MetallicRoughnessSampler : register(s1) = sampler_state { Texture = <MetallicRoughnessMap>; };
texture NormalMap;
sampler2D NormalSampler : register(s2) = sampler_state { Texture = <NormalMap>; };
texture OcclusionMap;
sampler2D OcclusionSampler : register(s3) = sampler_state { Texture = <OcclusionMap>; };
texture EmissiveMap;
sampler2D EmissiveSampler : register(s4) = sampler_state { Texture = <EmissiveMap>; };

struct Surface
{
    float3 Albedo;     // linear base colour
    float  Alpha;      // opacity (BLEND) / coverage (MASK)
    float  Metallic;
    float  Roughness;  // perceptual, already widened by the normal-map variance
    float3 Normal;     // shading normal, render space, unit length, facing the viewer's side
    float  Occlusion;  // ambient occlusion for indirect light only (ambient / IBL), 1 = unoccluded
    float3 Emissive;   // cd/m², not pre-exposed
};

// Exact sRGB decoding (IEC 61966-2-1), per component.
float3 SrgbToLinear(float3 c)
{
    float3 lo = c / 12.92;
    float3 hi = pow(max((c + 0.055) / 1.055, 1e-6), 2.4);
    return lerp(hi, lo, step(c, 0.04045));
}

float2 MaterialUv(float4 uv, float set)
{
    return set > 0.5 ? uv.zw : uv.xy;
}

// Base colour and alpha only (shadow pass, alpha test).
float4 SampleBaseColor(float4 uv)
{
    float4 texel = tex2D(BaseColorSampler, MaterialUv(uv, TexCoordSets.x));
    return BaseColor * float4(SrgbToLinear(texel.rgb), texel.a);
}

// MASK: discard fragments below the cutoff (AlphaCutoff < 0 disables the test).
void AlphaTest(float alpha)
{
    if (AlphaCutoff >= 0)
        clip(alpha - AlphaCutoff);
}

// uv = (TEXCOORD_0, TEXCOORD_1); normal and tangent are interpolated in render space (tangent.w = bitangent
// sign); face = +1 for front faces, −1 for back faces of double-sided materials.
Surface SampleSurface(float4 uv, float3 normal, float4 tangent, float face)
{
    Surface s;
    float4 baseColor = SampleBaseColor(uv);
    s.Albedo = baseColor.rgb;
    s.Alpha = baseColor.a;

    float4 mr = tex2D(MetallicRoughnessSampler, MaterialUv(uv, TexCoordSets.y));
    s.Metallic = saturate(Metallic * mr.b);
    float roughness = saturate(Roughness * mr.g);

    // Tangent-space normal map: n = normalize(T·x·scale + B·y·scale + N·z), B = cross(N, T)·w.
    float4 nTex = tex2D(NormalSampler, MaterialUv(uv, TexCoordSets.z));
    float3 tn = nTex.xyz * 2.0 - 1.0;
    tn.xy *= NormalScale;
    float3 n = normalize(normal);
    float3 t = tangent.xyz - n * dot(n, tangent.xyz);
    t *= rsqrt(max(dot(t, t), 1e-12));
    float3 b = cross(n, t) * (tangent.w < 0.0 ? -1.0 : 1.0);
    float3 mapped = t * tn.x + b * tn.y + n * max(tn.z, 1e-3);
    // Back faces of double-sided materials: the whole frame flips (glTF reference viewer convention).
    s.Normal = normalize(mapped) * (DoubleSided > 0.5 ? face : 1.0);

    // Normal-map specular anti-aliasing (Toksvig): the variance of the normals averaged into this mip
    // widens the GGX lobe, alpha'^2 = alpha^2 + var (scaled by the normal scale², as the slopes are).
    // The geometric (screen-space) term in ShadeSurface then acts on the mapped normal.
    float a2 = roughness * roughness * roughness * roughness
             + nTex.a * NormalVarianceRange * NormalScale * NormalScale;
    s.Roughness = sqrt(sqrt(saturate(a2)));

    float ao = tex2D(OcclusionSampler, MaterialUv(uv, TexCoordSets.w)).r;
    s.Occlusion = 1.0 + OcclusionStrength * (ao - 1.0);

    float3 emissive = tex2D(EmissiveSampler, MaterialUv(uv, EmissiveTexCoordSet)).rgb;
    s.Emissive = Emissive * SrgbToLinear(emissive);
    return s;
}

#endif
