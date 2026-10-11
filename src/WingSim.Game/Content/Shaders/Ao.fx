// Ground-truth ambient occlusion (Jimenez et al. 2016, "Practical Real-Time Strategies for Accurate
// Indirect Occlusion"; structure after Intel's XeGTAO) at half resolution, from the depth/normal
// pre-pass (Graphics/Lighting/AmbientOcclusion.cs). Two slices × 2 × 4 horizon steps per pixel with a
// 4×4 interleaved rotation/jitter pattern, then a 4×4 depth-aware box blur that integrates exactly one
// full pattern period: 32 effective slices without temporal accumulation (no ghosting on a fast
// aircraft). Positions and normals are in camera-relative render space; the view basis comes in as
// vectors (no matrices: see the MojoShader note in Lighting.fxh).
#include "Common.fxh"

texture AoDepthMap;      // R32F view depth, m (SkyLinearDepth = sky)
sampler AoDepthSampler = sampler_state
{
    Texture = <AoDepthMap>;
    MinFilter = Point; MagFilter = Point; MipFilter = None;
    AddressU = Clamp; AddressV = Clamp;
};
texture AoNormalMap;     // RGBA8 render-space normal * 0.5 + 0.5
sampler AoNormalSampler = sampler_state
{
    Texture = <AoNormalMap>;
    MinFilter = Point; MagFilter = Point; MipFilter = None;
    AddressU = Clamp; AddressV = Clamp;
};
texture AoInput;         // RG32F (visibility, depth) for the blur
sampler AoInputSampler = sampler_state
{
    Texture = <AoInput>;
    MinFilter = Point; MagFilter = Point; MipFilter = None;
    AddressU = Clamp; AddressV = Clamp;
};

float4 AoSize;           // xy: size in pixels, zw: 1 / size
float4 AoProjection;     // x: tan(half fov x), y: tan(half fov y), z: pixels per metre at 1 m depth
float4 AoRadius;         // x: world radius (m), y: falloff fraction of the radius, z: max radius (pixels)
float3 AoCameraRight;
float3 AoCameraUp;
float3 AoCameraForward;

struct VSIn
{
    float4 Position : POSITION0;
    float2 Uv       : TEXCOORD0;
};

struct VSOut
{
    float4 Position : POSITION0;
    float2 Uv       : TEXCOORD0;
};

VSOut VS_FullScreen(VSIn i)
{
    VSOut o;
    o.Position = float4(i.Position.xy, 0.0, 1.0);
    o.Uv = i.Uv;
    return o;
}

float3 ViewRay(float2 uv)
{
    return AoCameraForward + (uv.x * 2.0 - 1.0) * AoProjection.x * AoCameraRight + (1.0 - uv.y * 2.0) * AoProjection.y * AoCameraUp;
}

// Ordered 4×4 Bayer value 0..15 without integer ops.
float Bayer4(float2 p)
{
    float2 a = fmod(p, 2.0);
    float2 b = fmod(floor(p * 0.5), 2.0);
    float low = 2.0 * abs(a.x - a.y) + a.y;
    float high = 2.0 * abs(b.x - b.y) + b.y;
    return low * 4.0 + high;
}

static const float SliceCount = 2.0;
static const int StepCount = 4;

float4 PS_Gtao(VSOut i) : COLOR0
{
    float2 pixel = floor(i.Uv * AoSize.xy);
    float2 uv = (pixel + 0.5) * AoSize.zw;
    float depth = tex2Dlod(AoDepthSampler, float4(uv, 0, 0)).r;
    if (depth > 1.0e8)
        return float4(1.0, depth, 0, 1);
    float3 p = ViewRay(uv) * depth;
    float3 v = normalize(-p);
    float3 n = normalize(tex2Dlod(AoNormalSampler, float4(uv, 0, 0)).xyz * 2.0 - 1.0);

    float radiusPixels = AoRadius.x * AoProjection.z / depth;
    if (radiusPixels < 1.0)
        return float4(1.0, depth, 0, 1);
    radiusPixels = min(radiusPixels, AoRadius.z);
    float falloffRange = AoRadius.y * AoRadius.x;
    float falloffMul = -1.0 / falloffRange;
    float falloffAdd = (AoRadius.x - falloffRange) / falloffRange + 1.0;

    float2 cell = fmod(pixel, 4.0);
    float sliceJitter = (Bayer4(cell) + 0.5) / 16.0;
    float stepJitter = (Bayer4(cell.yx * float2(1.0, 3.0)) + 0.5) / 16.0;

    float visibility = 0.0;
    [unroll] for (int slice = 0; slice < 2; slice++)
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

        [unroll] for (int s = 0; s < StepCount; s++)
        {
            float t = (s + stepJitter) / StepCount;
            float offset = t * t * radiusPixels + 1.0;
            float2 uv0 = (floor(pixel + stepUv * offset) + 0.5) * AoSize.zw;
            float2 uv1 = (floor(pixel - stepUv * offset) + 0.5) * AoSize.zw;
            float3 d0 = ViewRay(uv0) * tex2Dlod(AoDepthSampler, float4(uv0, 0, 0)).r - p;
            float3 d1 = ViewRay(uv1) * tex2Dlod(AoDepthSampler, float4(uv1, 0, 0)).r - p;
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
float4 PS_Blur(VSOut i) : COLOR0
{
    float2 pixel = floor(i.Uv * AoSize.xy);
    float2 center = tex2Dlod(AoInputSampler, float4((pixel + 0.5) * AoSize.zw, 0, 0)).rg;
    if (center.y > 1.0e8)
        return float4(1.0, center.y, 0, 1);
    float sum = 0.0, weight = 0.0;
    [unroll] for (int y = -2; y < 2; y++)
    {
        [unroll] for (int x = -2; x < 2; x++)
        {
            float2 s = tex2Dlod(AoInputSampler, float4((pixel + float2(x, y) + 0.5) * AoSize.zw, 0, 0)).rg;
            float w = saturate(1.0 - abs(s.y - center.y) / (0.05 * center.y)) + 1e-4;
            sum += s.x * w;
            weight += w;
        }
    }
    return float4(sum / weight, center.y, 0, 1);
}

// AO switched off: the pre-pass still runs (the terrain uses its depth to skip hidden fragments, see
// Terrain.fx HiddenByPrepass, which saves more than the pre-pass costs); copy its depth with no occlusion.
float4 PS_DepthOnly(VSOut i) : COLOR0
{
    float2 pixel = floor(i.Uv * AoSize.xy);
    return float4(1.0, tex2Dlod(AoDepthSampler, float4((pixel + 0.5) * AoSize.zw, 0, 0)).r, 0, 1);
}

technique DepthOnly
{
    pass P0
    {
        VertexShader = compile VS_SHADERMODEL VS_FullScreen();
        PixelShader = compile PS_SHADERMODEL PS_DepthOnly();
    }
}

technique Gtao
{
    pass P0
    {
        VertexShader = compile VS_SHADERMODEL VS_FullScreen();
        PixelShader = compile PS_SHADERMODEL PS_Gtao();
    }
}

technique Blur
{
    pass P0
    {
        VertexShader = compile VS_SHADERMODEL VS_FullScreen();
        PixelShader = compile PS_SHADERMODEL PS_Blur();
    }
}
