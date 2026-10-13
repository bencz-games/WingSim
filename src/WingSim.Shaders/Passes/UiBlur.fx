// Backdrop of the frosted-glass menu panels (Engine/UI/Rendering/UiBackdrop.cs): the displayed frame blurred with the
// dual Kawase filter (Bjørge, "Bandwidth-Efficient Rendering", SIGGRAPH 2015). Three 5-tap downsamples and one 8-tap
// upsample give a wide, smooth blur for a fraction of a millisecond. Copy puts the unblurred frame under the UI.
#include "../Core/Fullscreen.hlsli"

cbuffer UiBlurConstants : register(b0)
{
    float2 TexelSize;   // 1 / source size
    float Offset;       // tap offset in source texels
};

Texture2D<float4> Source : register(t0);
SamplerState SourceSampler : register(s0) = sampler_state { Texture = (Source); MinFilter = Linear; MagFilter = Linear; MipFilter = None; AddressU = Clamp; AddressV = Clamp; };

float3 Tap(float2 uv)
{
    return Source.SampleLevel(SourceSampler, uv, 0).rgb;
}

float4 PS_Down(FullscreenOut i) : SV_Target0
{
    float2 o = TexelSize * Offset;
    float3 c = Tap(i.Uv) * 4.0;
    c += Tap(i.Uv + float2(-o.x, -o.y));
    c += Tap(i.Uv + float2(o.x, -o.y));
    c += Tap(i.Uv + float2(-o.x, o.y));
    c += Tap(i.Uv + float2(o.x, o.y));
    return float4(c / 8.0, 1.0);
}

float4 PS_Up(FullscreenOut i) : SV_Target0
{
    float2 o = TexelSize * Offset;
    float3 c = Tap(i.Uv + float2(-2.0 * o.x, 0.0));
    c += Tap(i.Uv + float2(2.0 * o.x, 0.0));
    c += Tap(i.Uv + float2(0.0, -2.0 * o.y));
    c += Tap(i.Uv + float2(0.0, 2.0 * o.y));
    c += Tap(i.Uv + float2(-o.x, -o.y)) * 2.0;
    c += Tap(i.Uv + float2(o.x, -o.y)) * 2.0;
    c += Tap(i.Uv + float2(-o.x, o.y)) * 2.0;
    c += Tap(i.Uv + float2(o.x, o.y)) * 2.0;
    return float4(c / 12.0, 1.0);
}

float4 PS_Copy(FullscreenOut i) : SV_Target0
{
    return float4(Tap(i.Uv), 1.0);
}

technique Down { pass P0 { VertexShader = compile vs_6_0 VS_Fullscreen(); PixelShader = compile ps_6_0 PS_Down(); } }
technique Up { pass P0 { VertexShader = compile vs_6_0 VS_Fullscreen(); PixelShader = compile ps_6_0 PS_Up(); } }
technique Copy { pass P0 { VertexShader = compile vs_6_0 VS_Fullscreen(); PixelShader = compile ps_6_0 PS_Copy(); } }
