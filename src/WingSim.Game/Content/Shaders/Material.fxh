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
// anisotropic filter after EffectPass.Apply (MaterialSamplerSlots in ModelRenderer.cs must match).
#ifndef MATERIAL_FXH
#define MATERIAL_FXH

// ---- Factors ------------------------------------------------------------------------------------
float4 BaseColor;          // linear RGB factor, A = opacity
float Metallic;
float Roughness;           // perceptual roughness factor (alpha = roughness^2)
float3 Emissive;           // emitted luminance, cd/m² (the shader multiplies by PreExposure)
float NormalScale;         // glTF normalTexture.scale (0 = no normal map)
float OcclusionStrength;   // glTF occlusionTexture.strength
float OcclusionInMr;       // 1 = occlusion is the R channel of the metallic-roughness sample (ORM)
float AlphaCutoff;         // MASK: discard below this alpha; < 0 = no alpha test
float DoubleSided;         // 1 = back faces are shaded with the flipped normal
float4 Parallax;           // x = relief depth (UV units, 0 = off), y = steps, zw = height map size (texels)
float2 ClearCoat;          // KHR_materials_clearcoat: x = coat factor (0 = none), y = coat perceptual roughness

// Per texture slot (0 baseColor, 1 metallicRoughness, 2 normal, 3 occlusion, 4 emissive, 5 height):
// KHR_texture_transform rows, u' = dot(U.xyz, (u, v, 1)), v' = dot(V.xyz, (u, v, 1)); U.w = UV set (0/1).
// Separate uniforms, not arrays: the compiler trims an array to the elements a shader reads, and MonoGame
// then overflows the trimmed constant buffer when it uploads the whole array (shadow pass reads slot 0 only).
float4 UvU0, UvU1, UvU2, UvU3, UvU4, UvU5;
float4 UvV0, UvV1, UvV2, UvV3, UvV4, UvV5;

// Must equal MipChainBuilder.NormalVarianceRange: alpha² widening encoded by a normal-map alpha of 1.
static const float NormalVarianceRange = 0.25;

#ifndef MATERIAL_NO_SAMPLERS
// MATERIAL_NO_SAMPLERS: effects that only need the shared helpers (parallax, sRGB) and cannot spare six
// sampler registers (Pavement.fx) define it before including this header.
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
texture HeightMap;
sampler2D HeightSampler : register(s5) = sampler_state { Texture = <HeightMap>; };

#endif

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

// UV of a texture slot: its UV set (rowU.w), then its KHR_texture_transform rows.
float2 SlotUv(float4 uv, float4 rowU, float4 rowV)
{
    float3 p = float3(rowU.w > 0.5 ? uv.zw : uv.xy, 1.0);
    return float2(dot(rowU.xyz, p), dot(rowV.xyz, p));
}

#ifndef MATERIAL_NO_SAMPLERS
// Base colour and alpha only (shadow pass, alpha test).
float4 SampleBaseColor(float4 uv)
{
    float4 texel = tex2D(BaseColorSampler, SlotUv(uv, UvU0, UvV0));
    return BaseColor * float4(SrgbToLinear(texel.rgb), texel.a);
}

#endif

// MASK: discard fragments below the cutoff (AlphaCutoff < 0 disables the test).
void AlphaTest(float alpha)
{
    if (AlphaCutoff >= 0)
        clip(alpha - AlphaCutoff);
}

// ---- Parallax occlusion mapping (shared: also meant for ground surfaces) -------------------------
// Tatarchuk 2006. The height field is heightMap.r: 1 = the polygon surface, 0 = `depth` below it.
// maxOffset: UV displacement of the view ray when it reaches the bottom of the relief, in the height
// map's UV space (ParallaxMaxOffset builds it). Marches `steps` layers (up to twice as many at grazing
// incidence, cosTheta = N·V), then intersects the last segment linearly. Explicit LOD keeps the loop free
// of gradient instructions. Returns the displaced UV.
// `channel` selects the height channel (dot product with the texel): packed maps keep height elsewhere
// than in red (the ground's ORH maps: occlusion, roughness, height).
float2 ParallaxOcclusionUvChannel(sampler2D heightMap, float2 uv, float2 maxOffset, float cosTheta, float steps, float lod, float4 channel)
{
    float layers = clamp(lerp(steps * 2.0, steps, saturate(cosTheta)), 2.0, 64.0);
    float layer = 1.0 / layers;
    float2 delta = maxOffset * layer;
    float2 cur = uv;
    float depth = 0.0;
    float mapDepth = 1.0 - dot(tex2Dlod(heightMap, float4(cur, 0, lod)), channel);
    float2 prev = cur;
    float prevGap = mapDepth;
    [loop]
    for (int i = 0; i < 64; i++)
    {
        if (i >= layers || depth >= mapDepth)
            break;
        prev = cur;
        prevGap = mapDepth - depth;
        cur += delta;
        depth += layer;
        mapDepth = 1.0 - dot(tex2Dlod(heightMap, float4(cur, 0, lod)), channel);
    }
    float gap = mapDepth - depth; // <= 0 once the ray is below the surface
    float w = gap / min(gap - prevGap, -1e-5);
    return lerp(cur, prev, saturate(w));
}

float2 ParallaxOcclusionUv(sampler2D heightMap, float2 uv, float2 maxOffset, float cosTheta, float steps, float lod)
{
    return ParallaxOcclusionUvChannel(heightMap, uv, maxOffset, cosTheta, steps, lod, float4(1, 0, 0, 0));
}

// UV offset at full relief depth for a unit view vector `viewUv` = (V·dP/du, V·dP/dv, V·N) (directions
// normalised; for glTF tangents dP/dv = −bitangent, since v grows down the image). The relief flattens
// towards grazing incidence and silhouettes (the "silhouette-safe" fallback: no smearing, no holes)
// and with distance (fadeLod mips beyond which the relief is sub-pixel).
float2 ParallaxMaxOffset(float3 viewUv, float depth, float lod, float fadeLod)
{
    float fade = saturate(viewUv.z * 4.0 - 0.2) * saturate(fadeLod + 1.0 - lod);
    return -viewUv.xy / max(viewUv.z, 0.25) * depth * fade;
}

// Mip level of a texture of `size` texels for UV gradients.
float TextureLod(float2 dx, float2 dy, float2 size)
{
    float2 a = dx * size, b = dy * size;
    return 0.5 * log2(max(max(dot(a, a), dot(b, b)), 1e-6));
}

#ifndef MATERIAL_NO_SAMPLERS
// uv = (TEXCOORD_0, TEXCOORD_1); normal and tangent are interpolated in render space (tangent.w = bitangent
// sign); view = unit vector to the eye; face = +1 for front faces, −1 for back faces of double-sided
// materials.
Surface SampleSurface(float4 uv, float3 normal, float4 tangent, float3 view, float face)
{
    Surface s;

    // Tangent frame: T along +u, B along +y of the normal map (towards the top of the image: −v).
    // Back faces of double-sided materials flip the whole frame (glTF reference viewer convention).
    float3 n = normalize(normal);
    float3 t = tangent.xyz - n * dot(n, tangent.xyz);
    t *= rsqrt(max(dot(t, t), 1e-6));
    float3 b = cross(n, t) * (tangent.w < 0.0 ? -1.0 : 1.0);
    float flip = DoubleSided > 0.5 ? face : 1.0;
    n *= flip;
    t *= flip;
    b *= flip;

    // Parallax occlusion: displace the UV set the height map uses (all slots on that set follow).
    float2 heightUv = SlotUv(uv, UvU5, UvV5);
    float lod = TextureLod(ddx(heightUv), ddy(heightUv), Parallax.zw);
    if (Parallax.x > 0)
    {
        float3 viewRaw = float3(dot(view, t), -dot(view, b), dot(view, n));
        // Ray offset in raw UV units, then through the slot transform's linear part.
        float2 raw = ParallaxMaxOffset(viewRaw, Parallax.x, lod, 4.0);
        float2 offset = float2(dot(UvU5.xy, raw), dot(UvV5.xy, raw));
        float2 displaced = ParallaxOcclusionUv(HeightSampler, heightUv, offset, viewRaw.z, Parallax.y, max(lod, 0));
        // Back to raw UVs: inverse of the 2×2 linear part.
        float2x2 m = float2x2(UvU5.xy, UvV5.xy);
        float det = m[0][0] * m[1][1] - m[0][1] * m[1][0];
        float2 d = displaced - heightUv;
        float2 rawDelta = float2(m[1][1] * d.x - m[0][1] * d.y, -m[1][0] * d.x + m[0][0] * d.y) / (abs(det) > 1e-6 ? det : 1.0);
        if (UvU5.w > 0.5)
            uv.zw += rawDelta;
        else
            uv.xy += rawDelta;
    }

    float4 baseColor = SampleBaseColor(uv);
    s.Albedo = baseColor.rgb;
    s.Alpha = baseColor.a;

    float4 mr = tex2D(MetallicRoughnessSampler, SlotUv(uv, UvU1, UvV1));
    s.Metallic = saturate(Metallic * mr.b);
    float roughness = saturate(Roughness * mr.g);

    // Tangent-space normal map: n = normalize(T·x·scale + B·y·scale + N·z).
    float4 nTex = tex2D(NormalSampler, SlotUv(uv, UvU2, UvV2));
    float3 tn = nTex.xyz * 2.0 - 1.0;
    tn.xy *= NormalScale;
    s.Normal = normalize(t * tn.x + b * tn.y + n * max(tn.z, 1e-3));

    // Normal-map specular anti-aliasing (Toksvig): the variance of the normals averaged into this mip
    // widens the GGX lobe, alpha'^2 = alpha^2 + var (scaled by the normal scale², as the slopes are).
    // The geometric (screen-space) term in ShadeSurface then acts on the mapped normal.
    float a2 = roughness * roughness * roughness * roughness
             + nTex.a * NormalVarianceRange * NormalScale * NormalScale;
    s.Roughness = sqrt(sqrt(saturate(a2)));

    float ao = OcclusionInMr > 0.5 ? mr.r : tex2D(OcclusionSampler, SlotUv(uv, UvU3, UvV3)).r;
    s.Occlusion = 1.0 + OcclusionStrength * (ao - 1.0);

    float3 emissive = tex2D(EmissiveSampler, SlotUv(uv, UvU4, UvV4)).rgb;
    s.Emissive = Emissive * SrgbToLinear(emissive);
    return s;
}

#endif // MATERIAL_NO_SAMPLERS

#endif
