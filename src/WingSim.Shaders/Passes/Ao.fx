// Ground-truth ambient occlusion (Jimenez et al. 2016, "Practical Real-Time Strategies for Accurate Indirect
// Occlusion"; structure after Intel's XeGTAO) at half resolution, from the depth/normal pre-pass
// (Engine/Graphics/Lighting/AmbientOcclusion.cs). Two slices × 2 × 4 horizon steps per pixel with a 4×4 interleaved
// rotation/jitter pattern, then a 4×4 depth-aware box blur that integrates exactly one full pattern period: 32
// effective slices without temporal accumulation (no ghosting on a fast aircraft). Positions and normals are in
// camera-relative render space.
#include "../Core/Common.hlsli"
#include "../Core/Fullscreen.hlsli"

cbuffer AoConstants : register(b0)
{
    float4 AoSize;           // xy size in pixels, zw 1 / size
    float4 AoProjection;     // x tan(half fov x), y tan(half fov y), z pixels per metre at 1 m depth
    float4 AoRadius;         // x world radius (m), y falloff fraction of the radius, z max radius (pixels)
    float3 AoCameraRight;    // render-space camera basis
    float3 AoCameraUp;
    float3 AoCameraForward;
};

Texture2D<float4> AoDepthMap : register(t0);    // R32F view depth, m (SkyLinearDepth = sky)
Texture2D<float4> AoNormalMap : register(t1);   // RGBA8 render-space normal · 0.5 + 0.5
Texture2D<float4> AoInput : register(t2);       // RG32F (visibility, depth) for the blur
SamplerState AoDepthSampler : register(s0) = sampler_state { Texture = (AoDepthMap); MinFilter = Point; MagFilter = Point; MipFilter = None; AddressU = Clamp; AddressV = Clamp; };
SamplerState AoNormalSampler : register(s1) = sampler_state { Texture = (AoNormalMap); MinFilter = Point; MagFilter = Point; MipFilter = None; AddressU = Clamp; AddressV = Clamp; };
SamplerState AoInputSampler : register(s2) = sampler_state { Texture = (AoInput); MinFilter = Point; MagFilter = Point; MipFilter = None; AddressU = Clamp; AddressV = Clamp; };

float3 ViewRay(float2 uv)
{
    return AoCameraForward + (uv.x * 2.0 - 1.0) * AoProjection.x * AoCameraRight + (1.0 - uv.y * 2.0) * AoProjection.y * AoCameraUp;
}

float DepthAt(float2 uv)
{
    return AoDepthMap.SampleLevel(AoDepthSampler, uv, 0).r;
}

// Ordered 4×4 Bayer value 0..15.
uint Bayer4(uint2 p)
{
    uint low = 2 * ((p.x ^ p.y) & 1) + (p.y & 1);
    uint high = 2 * (((p.x >> 1) ^ (p.y >> 1)) & 1) + ((p.y >> 1) & 1);
    return low * 4 + high;
}

static const uint SliceCount = 2;
static const uint StepCount = 4;

float4 PS_Gtao(FullscreenOut i) : SV_Target0
{
    float2 pixel = floor(i.Uv * AoSize.xy);
    float2 uv = (pixel + 0.5) * AoSize.zw;
    float depth = DepthAt(uv);
    if (depth > 1.0e8)
        return float4(1.0, depth, 0, 1);
    float3 p = ViewRay(uv) * depth;
    float3 v = normalize(-p);
    float3 n = normalize(AoNormalMap.SampleLevel(AoNormalSampler, uv, 0).xyz * 2.0 - 1.0);

    float radiusPixels = AoRadius.x * AoProjection.z / depth;
    if (radiusPixels < 1.0)
        return float4(1.0, depth, 0, 1);
    radiusPixels = min(radiusPixels, AoRadius.z);
    float falloffRange = AoRadius.y * AoRadius.x;
    float falloffMul = -1.0 / falloffRange;
    float falloffAdd = (AoRadius.x - falloffRange) / falloffRange + 1.0;

    uint2 cell = (uint2)pixel & 3;
    float sliceJitter = (Bayer4(cell) + 0.5) / 16.0;
    float stepJitter = (Bayer4(uint2(cell.y, cell.x * 3)) + 0.5) / 16.0;

    float visibility = 0.0;
    [unroll] for (uint slice = 0; slice < SliceCount; slice++)
    {
        float phi = (slice + sliceJitter) * PI / SliceCount;
        float2 omega = float2(cos(phi), sin(phi));               // screen direction, y up
        float2 stepUv = float2(omega.x, -omega.y);               // uv direction (v down)
        float3 direction = AoCameraRight * omega.x + AoCameraUp * omega.y;
        float3 orthoDirection = direction - dot(direction, v) * v;
        float3 axis = normalize(cross(orthoDirection, v));
        float3 projectedNormal = n - axis * dot(n, axis);
        float projectedLength = length(projectedNormal);
        float signN = dot(orthoDirection, projectedNormal) >= 0.0 ? 1.0 : -1.0;
        float cosN = saturate(dot(projectedNormal, v) / max(projectedLength, 1e-4));
        float angleN = signN * acos(cosN);
        float low0 = cos(angleN + PI * 0.5);
        float low1 = cos(angleN - PI * 0.5);
        float horizon0 = low0, horizon1 = low1;

        [unroll] for (uint s = 0; s < StepCount; s++)
        {
            float t = (s + stepJitter) / StepCount;
            float offset = t * t * radiusPixels + 1.0;
            float2 uv0 = (floor(pixel + stepUv * offset) + 0.5) * AoSize.zw;
            float2 uv1 = (floor(pixel - stepUv * offset) + 0.5) * AoSize.zw;
            float3 d0 = ViewRay(uv0) * DepthAt(uv0) - p;
            float3 d1 = ViewRay(uv1) * DepthAt(uv1) - p;
            float l0 = length(d0), l1 = length(d1);
            float c0 = dot(d0, v) / l0, c1 = dot(d1, v) / l1;
            c0 = lerp(low0, c0, saturate(l0 * falloffMul + falloffAdd));
            c1 = lerp(low1, c1, saturate(l1 * falloffMul + falloffAdd));
            horizon0 = max(horizon0, c0);
            horizon1 = max(horizon1, c1);
        }

        // Cosine-weighted visibility of the arc between the two horizons, clamped to the hemisphere.
        float h0 = -acos(clamp(horizon1, -1.0, 1.0));
        float h1 = acos(clamp(horizon0, -1.0, 1.0));
        h0 = angleN + clamp(h0 - angleN, -PI * 0.5, PI * 0.5);
        h1 = angleN + clamp(h1 - angleN, -PI * 0.5, PI * 0.5);
        float sinN = sin(angleN);
        float arc0 = (cosN + 2.0 * h0 * sinN - cos(2.0 * h0 - angleN)) * 0.25;
        float arc1 = (cosN + 2.0 * h1 * sinN - cos(2.0 * h1 - angleN)) * 0.25;
        visibility += projectedLength * (arc0 + arc1);
    }
    visibility = saturate(visibility / SliceCount);
    return float4(visibility, depth, 0, 1);
}

// 4×4 depth-aware box: covers each cell of the interleaved pattern exactly once.
float4 PS_Blur(FullscreenOut i) : SV_Target0
{
    float2 pixel = floor(i.Uv * AoSize.xy);
    float2 center = AoInput.SampleLevel(AoInputSampler, (pixel + 0.5) * AoSize.zw, 0).rg;
    if (center.y > 1.0e8)
        return float4(1.0, center.y, 0, 1);
    float sum = 0.0, weight = 0.0;
    [unroll] for (int y = -2; y < 2; y++)
    {
        [unroll] for (int x = -2; x < 2; x++)
        {
            float2 s = AoInput.SampleLevel(AoInputSampler, (pixel + float2(x, y) + 0.5) * AoSize.zw, 0).rg;
            float w = saturate(1.0 - abs(s.y - center.y) / (0.05 * center.y)) + 1e-4;
            sum += s.x * w;
            weight += w;
        }
    }
    return float4(sum / weight, center.y, 0, 1);
}

// AO switched off: the pre-pass still runs (the terrain uses its depth to skip hidden fragments, which saves more than
// the pre-pass costs); copy its depth with no occlusion.
float4 PS_DepthOnly(FullscreenOut i) : SV_Target0
{
    float2 pixel = floor(i.Uv * AoSize.xy);
    return float4(1.0, DepthAt((pixel + 0.5) * AoSize.zw), 0, 1);
}

technique DepthOnly { pass P0 { VertexShader = compile vs_6_0 VS_Fullscreen(); PixelShader = compile ps_6_0 PS_DepthOnly(); } }
technique Gtao { pass P0 { VertexShader = compile vs_6_0 VS_Fullscreen(); PixelShader = compile ps_6_0 PS_Gtao(); } }
technique Blur { pass P0 { VertexShader = compile vs_6_0 VS_Fullscreen(); PixelShader = compile ps_6_0 PS_Blur(); } }
