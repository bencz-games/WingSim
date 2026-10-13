// Parallax occlusion mapping (Tatarchuk 2006), shared by the aircraft materials and the ground surfaces, and the mip
// level of a texture from UV gradients.
#ifndef WINGSIM_MATERIALS_PARALLAX
#define WINGSIM_MATERIALS_PARALLAX

// The height field is dot(heightMap, channel): 1 = the polygon surface, 0 = `depth` below it (packed maps keep height
// elsewhere than in red: the ground's ORH maps, occlusion, roughness, height). maxOffset: UV displacement of the view
// ray when it reaches the bottom of the relief, in the height map's UV space (ParallaxMaxOffset builds it). Marches
// `steps` layers (up to twice as many at grazing incidence, cosTheta = N·V), then intersects the last segment linearly.
// Explicit LOD keeps the loop free of gradient instructions. Returns the displaced UV.
float2 ParallaxOcclusionUv(Texture2D<float4> heightMap, SamplerState heightSampler, float2 uv, float2 maxOffset,
                           float cosTheta, float steps, float lod, float4 channel)
{
    float layers = clamp(lerp(steps * 2.0, steps, saturate(cosTheta)), 2.0, 64.0);
    float layer = 1.0 / layers;
    float2 delta = maxOffset * layer;
    float2 cur = uv;
    float depth = 0.0;
    float mapDepth = 1.0 - dot(heightMap.SampleLevel(heightSampler, cur, lod), channel);
    float2 prev = cur;
    float prevGap = mapDepth;
    [loop] for (uint i = 0; i < 64 && i < layers && depth < mapDepth; i++)
    {
        prev = cur;
        prevGap = mapDepth - depth;
        cur += delta;
        depth += layer;
        mapDepth = 1.0 - dot(heightMap.SampleLevel(heightSampler, cur, lod), channel);
    }
    float gap = mapDepth - depth; // <= 0 once the ray is below the surface
    float w = gap / min(gap - prevGap, -1e-5);
    return lerp(cur, prev, saturate(w));
}

// UV offset at full relief depth for a unit view vector `viewUv` = (V·dP/du, V·dP/dv, V·N) (for glTF tangents
// dP/dv = −bitangent, since v grows down the image). The relief flattens towards grazing incidence and silhouettes (the
// silhouette-safe fallback: no smearing, no holes) and with distance (fadeLod mips beyond which it is sub-pixel).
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

#endif
