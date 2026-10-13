// glTF 2.0 metallic-roughness material inputs. SampleSurface() turns the interpolated vertex attributes and the material
// textures into a Surface for Lighting/Shading. Base colour and emissive are decoded with the exact sRGB curve. Mip
// chains are built on the CPU (MipChainBuilder.cs): colour mips averaged in linear light, and the normal map's alpha
// carries the per-mip roughness widening (Toksvig). Requires MATERIAL_CONSTANTS and MATERIAL_RESOURCES.
#ifndef WINGSIM_MATERIALS_MATERIAL
#define WINGSIM_MATERIALS_MATERIAL

#include "../Core/Color.hlsli"
#include "Parallax.hlsli"

// Must equal MipChainBuilder.NormalVarianceRange: alpha² widening encoded by a normal-map alpha of 1.
static const float NormalVarianceRange = 0.25;

struct Surface
{
    float3 Albedo;     // linear base colour
    float Alpha;       // opacity (BLEND) / coverage (MASK)
    float Metallic;
    float Roughness;   // perceptual, already widened by the normal-map variance
    float3 Normal;     // shading normal, render space, unit length, facing the viewer's side
    float Occlusion;   // ambient occlusion for indirect light only (ambient / IBL), 1 = unoccluded
    float3 Emissive;   // cd/m², not pre-exposed
};

// UV of a texture slot: its UV set (UvU.w), then its KHR_texture_transform rows.
float2 SlotUv(float4 uv, uint slot)
{
    float3 p = float3(UvU[slot].w > 0.5 ? uv.zw : uv.xy, 1.0);
    return float2(dot(UvU[slot].xyz, p), dot(UvV[slot].xyz, p));
}

// Base colour and alpha only (shadow pass, alpha test).
float4 SampleBaseColor(float4 uv)
{
    float4 texel = BaseColorMap.Sample(BaseColorSampler, SlotUv(uv, 0));
    return BaseColor * float4(SrgbToLinear(texel.rgb), texel.a);
}

// MASK: discard fragments below the cutoff (AlphaCutoff < 0 disables the test).
void AlphaTest(float alpha)
{
    if (AlphaCutoff >= 0)
        clip(alpha - AlphaCutoff);
}

// uv = (TEXCOORD_0, TEXCOORD_1); normal and tangent are interpolated in render space (tangent.w = bitangent sign);
// view = unit vector to the eye; face = +1 for front faces, −1 for back faces of double-sided materials.
Surface SampleSurface(float4 uv, float3 normal, float4 tangent, float3 view, float face)
{
    Surface s;

    // Tangent frame: T along +u, B along +y of the normal map (towards the top of the image: −v). Back faces of
    // double-sided materials flip the whole frame (glTF reference viewer convention).
    float3 n = normalize(normal);
    float3 t = tangent.xyz - n * dot(n, tangent.xyz);
    t *= rsqrt(max(dot(t, t), 1e-6));
    float3 b = cross(n, t) * (tangent.w < 0.0 ? -1.0 : 1.0);
    float flip = DoubleSided > 0.5 ? face : 1.0;
    n *= flip;
    t *= flip;
    b *= flip;

    // Parallax occlusion: displace the UV set the height map uses (all slots on that set follow).
    float2 heightUv = SlotUv(uv, 5);
    float lod = TextureLod(ddx(heightUv), ddy(heightUv), Parallax.zw);
    if (Parallax.x > 0)
    {
        float3 viewRaw = float3(dot(view, t), -dot(view, b), dot(view, n));
        // Ray offset in raw UV units, then through the slot transform's linear part.
        float2 raw = ParallaxMaxOffset(viewRaw, Parallax.x, lod, 4.0);
        float2 offset = float2(dot(UvU[5].xy, raw), dot(UvV[5].xy, raw));
        float2 displaced = ParallaxOcclusionUv(HeightMap, HeightSampler, heightUv, offset, viewRaw.z, Parallax.y, max(lod, 0), float4(1, 0, 0, 0));
        // Back to raw UVs: inverse of the 2×2 linear part.
        float2x2 m = float2x2(UvU[5].xy, UvV[5].xy);
        float det = determinant(m);
        float2 d = displaced - heightUv;
        float2 rawDelta = float2(m[1][1] * d.x - m[0][1] * d.y, -m[1][0] * d.x + m[0][0] * d.y) / (abs(det) > 1e-6 ? det : 1.0);
        if (UvU[5].w > 0.5)
            uv.zw += rawDelta;
        else
            uv.xy += rawDelta;
    }

    float4 baseColor = SampleBaseColor(uv);
    s.Albedo = baseColor.rgb;
    s.Alpha = baseColor.a;

    float4 mr = MetallicRoughnessMap.Sample(MetallicRoughnessSampler, SlotUv(uv, 1));
    s.Metallic = saturate(Metallic * mr.b);
    float roughness = saturate(Roughness * mr.g);

    // Tangent-space normal map: n = normalize(T·x·scale + B·y·scale + N·z).
    float4 nTex = NormalMap.Sample(NormalSampler, SlotUv(uv, 2));
    float3 tn = nTex.xyz * 2.0 - 1.0;
    tn.xy *= NormalScale;
    s.Normal = normalize(t * tn.x + b * tn.y + n * max(tn.z, 1e-3));

    // Normal-map specular anti-aliasing (Toksvig): the variance of the normals averaged into this mip widens the GGX
    // lobe, alpha'² = alpha² + var (scaled by the normal scale², as the slopes are). The geometric (screen-space) term
    // in ShadeSurface then acts on the mapped normal.
    float a2 = roughness * roughness * roughness * roughness + nTex.a * NormalVarianceRange * NormalScale * NormalScale;
    s.Roughness = sqrt(sqrt(saturate(a2)));

    float ao = OcclusionInMr > 0.5 ? mr.r : OcclusionMap.Sample(OcclusionSampler, SlotUv(uv, 3)).r;
    s.Occlusion = 1.0 + OcclusionStrength * (ao - 1.0);

    float3 emissive = EmissiveMap.Sample(EmissiveSampler, SlotUv(uv, 4)).rgb;
    s.Emissive = Emissive * SrgbToLinear(emissive);
    return s;
}

#endif
