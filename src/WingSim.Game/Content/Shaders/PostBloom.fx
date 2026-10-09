// Bloom as the point-spread function of the eye/lens: a dual-filter (Bjørge 2015, "Bandwidth-Efficient
// Rendering", SIGGRAPH) pyramid without threshold. The first downsample uses Karis averaging
// (1 / (1 + luma) weights, Karis 2014) to suppress fireflies. Upsampling blends each level into the next
// larger one as a convex combination (alpha blend, dst = (1 − w)·dst + w·tent(src)), so the top level is
// a weighted average of all blur radii: bounded (no fp16 overflow next to the sun) and energy-preserving.
#include "Post.fxh"

texture Source;
sampler SourceSampler = sampler_state
{
    Texture = <Source>;
    MinFilter = Linear; MagFilter = Linear; MipFilter = None;
    AddressU = Clamp; AddressV = Clamp;
};

float2 SourceTexel;   // 1 / source size
float Weight;         // upsample: weight of the wider level in the convex combination

float3 Tap(float2 uv)
{
    return tex2Dlod(SourceSampler, float4(uv, 0, 0)).rgb;
}

float KarisWeight(float3 c)
{
    return 1.0 / (1.0 + Luminance(c));
}

// Five bilinear taps (centre ×4 + diagonal corners): a 4×4 texel footprint around the destination pixel.
float4 PS_Downsample(PostVSOut i) : COLOR0
{
    float3 c = Tap(i.Uv) * 4.0;
    c += Tap(i.Uv + SourceTexel * float2(-1, -1));
    c += Tap(i.Uv + SourceTexel * float2(1, -1));
    c += Tap(i.Uv + SourceTexel * float2(-1, 1));
    c += Tap(i.Uv + SourceTexel * float2(1, 1));
    return float4(c / 8.0, 1.0);
}

float4 PS_DownsampleKaris(PostVSOut i) : COLOR0
{
    float3 a = Tap(i.Uv);
    float3 b = Tap(i.Uv + SourceTexel * float2(-1, -1));
    float3 c = Tap(i.Uv + SourceTexel * float2(1, -1));
    float3 d = Tap(i.Uv + SourceTexel * float2(-1, 1));
    float3 e = Tap(i.Uv + SourceTexel * float2(1, 1));
    float wa = KarisWeight(a) * 4.0, wb = KarisWeight(b), wc = KarisWeight(c), wd = KarisWeight(d), we = KarisWeight(e);
    float3 sum = a * wa + b * wb + c * wc + d * wd + e * we;
    return float4(min(sum / (wa + wb + wc + wd + we), 60000.0), 1.0);
}

// Eight-tap tent from the smaller level, alpha-blended into the larger one with alpha = Weight.
float4 PS_Upsample(PostVSOut i) : COLOR0
{
    float2 h = SourceTexel;
    float3 c = Tap(i.Uv + float2(-2.0 * h.x, 0.0));
    c += Tap(i.Uv + float2(-h.x, h.y)) * 2.0;
    c += Tap(i.Uv + float2(0.0, 2.0 * h.y));
    c += Tap(i.Uv + float2(h.x, h.y)) * 2.0;
    c += Tap(i.Uv + float2(2.0 * h.x, 0.0));
    c += Tap(i.Uv + float2(h.x, -h.y)) * 2.0;
    c += Tap(i.Uv + float2(0.0, -2.0 * h.y));
    c += Tap(i.Uv + float2(-h.x, -h.y)) * 2.0;
    return float4(c / 12.0, Weight);
}

technique DownsampleKaris
{
    pass P0
    {
        VertexShader = compile VS_SHADERMODEL VS_FullScreen();
        PixelShader = compile PS_SHADERMODEL PS_DownsampleKaris();
    }
}

technique Downsample
{
    pass P0
    {
        VertexShader = compile VS_SHADERMODEL VS_FullScreen();
        PixelShader = compile PS_SHADERMODEL PS_Downsample();
    }
}

technique Upsample
{
    pass P0
    {
        VertexShader = compile VS_SHADERMODEL VS_FullScreen();
        PixelShader = compile PS_SHADERMODEL PS_Upsample();
    }
}
