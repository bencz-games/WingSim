// Render-scale resampling of the HDR scene to the output resolution (Graphics/Post/HdrResampler.cs), one axis per
// pass. Downsampling (supersampling, scale > 1) uses the Mitchell-Netravali filter (B = C = 1/3, Mitchell & Netravali
// 1988) stretched over the source footprint; upsampling (scale < 1) uses Catmull-Rom (B = 0, C = 1/2). Filtering
// happens in the reversible tonemapped space c / (1 + Y), so bright HDR edges neither alias nor ring.
#include "../Core/Common.hlsli"
#include "../Core/Fullscreen.hlsli"

cbuffer PostResampleConstants : register(b0)
{
    float4 SourceSize;    // xy = 1 / size, zw = size
    float2 Axis;          // (1, 0) horizontal pass, (0, 1) vertical pass
    float4 KernelParams;  // x = kernel stretch (source pixels per kernel unit, >= 1), y = B, z = C
};

Texture2D<float4> Source : register(t0);
SamplerState SourceSampler : register(s0) = sampler_state { Texture = (Source); MinFilter = Point; MagFilter = Point; MipFilter = None; AddressU = Clamp; AddressV = Clamp; };

// Taps per output pixel: 8 cover the support (±2 kernel units) up to a stretch of 2 (downsampling); an unstretched
// kernel (upsampling, render scale < 1) needs only 4.
static const uint DownTaps = 8;
static const uint UpTaps = 4;

float3 Compress(float3 c)
{
    return c / (1.0 + Luminance(c));
}

float3 Expand(float3 c)
{
    return c / max(1.0 - Luminance(c), 1.0e-4);
}

// Mitchell-Netravali family, support |x| < 2.
float Kernel(float x)
{
    float B = KernelParams.y, C = KernelParams.z;
    x = abs(x);
    float x2 = x * x, x3 = x2 * x;
    if (x < 1.0)
        return ((12.0 - 9.0 * B - 6.0 * C) * x3 + (-18.0 + 12.0 * B + 6.0 * C) * x2 + (6.0 - 2.0 * B)) / 6.0;
    if (x < 2.0)
        return ((-B - 6.0 * C) * x3 + (6.0 * B + 30.0 * C) * x2 + (-12.0 * B - 48.0 * C) * x + (8.0 * B + 24.0 * C)) / 6.0;
    return 0.0;
}

float4 Resample(float2 uv, uint taps)
{
    float size = dot(SourceSize.zw, Axis);
    float texel = dot(SourceSize.xy, Axis);
    float centre = dot(uv, Axis) * size;               // output pixel centre, source pixel units
    float stretch = KernelParams.x;
    float first = floor(centre - 2.0 * stretch + 0.5);  // first source pixel inside the support
    float3 sum = 0.0;
    float weightSum = 0.0;
    [unroll] for (uint k = 0; k < taps; k++)
    {
        float p = first + k + 0.5;                       // tap centre
        float w = Kernel((p - centre) / stretch);
        float2 tapUv = uv * (1.0 - Axis) + Axis * (p * texel);
        sum += Compress(clamp(Source.SampleLevel(SourceSampler, tapUv, 0).rgb, 0.0, 65000.0)) * w;
        weightSum += w;
    }
    return float4(Expand(max(sum / weightSum, 0.0)), 1.0);
}

float4 PS_Resample(FullscreenOut i) : SV_Target0
{
    return Resample(i.Uv, DownTaps);
}

float4 PS_Upsample(FullscreenOut i) : SV_Target0
{
    return Resample(i.Uv, UpTaps);
}

// Point copy at the same size (HdrResampler.Copy): the opaque linear depth kept for passes after the AA resolve, before
// the clouds lower it to their own depth for the TAA (FrameRenderer).
float4 PS_Copy(FullscreenOut i) : SV_Target0
{
    return Source.SampleLevel(SourceSampler, i.Uv, 0);
}

technique Resample { pass P0 { VertexShader = compile vs_6_0 VS_Fullscreen(); PixelShader = compile ps_6_0 PS_Resample(); } }
technique Upsample { pass P0 { VertexShader = compile vs_6_0 VS_Fullscreen(); PixelShader = compile ps_6_0 PS_Upsample(); } }
technique Copy { pass P0 { VertexShader = compile vs_6_0 VS_Fullscreen(); PixelShader = compile ps_6_0 PS_Copy(); } }
