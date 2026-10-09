// Automatic exposure on the GPU, without CPU read-back: centre-weighted log-average luminance of a
// small bloom level, reduced to 1×1, then a 1×1 adaptation step in EV100 with asymmetric time
// constants (light adaptation fast, dark adaptation slow). Lagarde & de Rousiers 2014 §4.
#include "Post.fxh"

texture Source;
sampler SourceSampler = sampler_state
{
    Texture = <Source>;
    MinFilter = Linear; MagFilter = Linear; MipFilter = None;
    AddressU = Clamp; AddressV = Clamp;
};

texture Previous;
sampler PreviousSampler = sampler_state
{
    Texture = <Previous>;
    MinFilter = Point; MagFilter = Point; MipFilter = None;
    AddressU = Clamp; AddressV = Clamp;
};

float2 SourceTexel;
float PreExposure;
float AspectRatio;
float DeltaTime;
float Snap;            // 1 = jump straight to the target (first frame, time jumps)
float TauBrighter;     // s, adaptation to more light
float TauDarker;       // s, adaptation to less light
float MinEv;
float MaxEv;

// rg = (Σ w·log2 L, Σ w) in absolute cd/m².
float4 PS_LogLuminance(PostVSOut i) : COLOR0
{
    float3 c = tex2Dlod(SourceSampler, float4(i.Uv + SourceTexel * float2(-0.5, -0.5), 0, 0)).rgb;
    c += tex2Dlod(SourceSampler, float4(i.Uv + SourceTexel * float2(0.5, -0.5), 0, 0)).rgb;
    c += tex2Dlod(SourceSampler, float4(i.Uv + SourceTexel * float2(-0.5, 0.5), 0, 0)).rgb;
    c += tex2Dlod(SourceSampler, float4(i.Uv + SourceTexel * float2(0.5, 0.5), 0, 0)).rgb;
    float L = Luminance(c * 0.25) / PreExposure;
    // Centre-weighted metering: Gaussian, σ = 0.35 of the screen height.
    float2 d = (i.Uv - 0.5) * float2(AspectRatio, 1.0);
    float w = exp(-dot(d, d) / (2.0 * 0.35 * 0.35));
    return float4(w * log2(max(L, 1e-7)), w, 0.0, 1.0);
}

// Average of a 4×4 texel block (four bilinear taps on 2×2 corners).
float4 PS_Reduce(PostVSOut i) : COLOR0
{
    float4 s = tex2Dlod(SourceSampler, float4(i.Uv + SourceTexel * float2(-1, -1), 0, 0));
    s += tex2Dlod(SourceSampler, float4(i.Uv + SourceTexel * float2(1, -1), 0, 0));
    s += tex2Dlod(SourceSampler, float4(i.Uv + SourceTexel * float2(-1, 1), 0, 0));
    s += tex2Dlod(SourceSampler, float4(i.Uv + SourceTexel * float2(1, 1), 0, 0));
    return s * 0.25;
}

// Output: adapted EV100 (metered, before exposure compensation).
float4 PS_Adapt(PostVSOut i) : COLOR0
{
    float4 s = tex2Dlod(SourceSampler, float4(0.5, 0.5, 0, 0));
    float meanLog2 = s.r / max(s.g, 1e-6);
    // EV100 = log2(L_avg · S / K) = log2(L_avg) + log2(100 / 12.5)
    float target = clamp(meanLog2 + 3.0, MinEv, MaxEv);
    float previous = tex2Dlod(PreviousSampler, float4(0.5, 0.5, 0, 0)).r;
    float tau = target > previous ? TauBrighter : TauDarker;
    float k = Snap > 0.5 ? 1.0 : 1.0 - exp(-DeltaTime / tau);
    float ev = previous + (target - previous) * k;
    return float4(ev, ev, ev, 1.0);
}

technique LogLuminance
{
    pass P0
    {
        VertexShader = compile VS_SHADERMODEL VS_FullScreen();
        PixelShader = compile PS_SHADERMODEL PS_LogLuminance();
    }
}

technique Reduce
{
    pass P0
    {
        VertexShader = compile VS_SHADERMODEL VS_FullScreen();
        PixelShader = compile PS_SHADERMODEL PS_Reduce();
    }
}

technique Adapt
{
    pass P0
    {
        VertexShader = compile VS_SHADERMODEL VS_FullScreen();
        PixelShader = compile PS_SHADERMODEL PS_Adapt();
    }
}
