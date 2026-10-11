// Backdrop of the frosted-glass menu panels (Engine/UI/Rendering/UiBackdrop.cs): the displayed frame, blurred
// with the dual Kawase filter (Bjørge, "Bandwidth-Efficient Rendering", SIGGRAPH 2015) — three 5-tap
// downsamples and one 8-tap upsample give a wide, smooth blur for a fraction of a millisecond. Copy puts the
// unblurred frame on the back buffer under the UI.
#include "Post.fxh"

texture Source;
sampler SourceSampler = sampler_state
{
    Texture = <Source>;
    MinFilter = Linear; MagFilter = Linear; MipFilter = None;
    AddressU = Clamp; AddressV = Clamp;
};

float2 TexelSize;   // 1 / source size
float Offset;       // tap offset in source texels

float4 PS_Down(PostVSOut i) : COLOR0
{
    float2 o = TexelSize * Offset;
    float3 c = tex2D(SourceSampler, i.Uv).rgb * 4.0;
    c += tex2D(SourceSampler, i.Uv + float2(-o.x, -o.y)).rgb;
    c += tex2D(SourceSampler, i.Uv + float2(o.x, -o.y)).rgb;
    c += tex2D(SourceSampler, i.Uv + float2(-o.x, o.y)).rgb;
    c += tex2D(SourceSampler, i.Uv + float2(o.x, o.y)).rgb;
    return float4(c / 8.0, 1.0);
}

float4 PS_Up(PostVSOut i) : COLOR0
{
    float2 o = TexelSize * Offset;
    float3 c = tex2D(SourceSampler, i.Uv + float2(-2.0 * o.x, 0.0)).rgb;
    c += tex2D(SourceSampler, i.Uv + float2(2.0 * o.x, 0.0)).rgb;
    c += tex2D(SourceSampler, i.Uv + float2(0.0, -2.0 * o.y)).rgb;
    c += tex2D(SourceSampler, i.Uv + float2(0.0, 2.0 * o.y)).rgb;
    c += tex2D(SourceSampler, i.Uv + float2(-o.x, -o.y)).rgb * 2.0;
    c += tex2D(SourceSampler, i.Uv + float2(o.x, -o.y)).rgb * 2.0;
    c += tex2D(SourceSampler, i.Uv + float2(-o.x, o.y)).rgb * 2.0;
    c += tex2D(SourceSampler, i.Uv + float2(o.x, o.y)).rgb * 2.0;
    return float4(c / 12.0, 1.0);
}

float4 PS_Copy(PostVSOut i) : COLOR0
{
    return float4(tex2D(SourceSampler, i.Uv).rgb, 1.0);
}

technique Down
{
    pass P0
    {
        VertexShader = compile VS_SHADERMODEL VS_FullScreen();
        PixelShader = compile PS_SHADERMODEL PS_Down();
    }
}

technique Up
{
    pass P0
    {
        VertexShader = compile VS_SHADERMODEL VS_FullScreen();
        PixelShader = compile PS_SHADERMODEL PS_Up();
    }
}

technique Copy
{
    pass P0
    {
        VertexShader = compile VS_SHADERMODEL VS_FullScreen();
        PixelShader = compile PS_SHADERMODEL PS_Copy();
    }
}
