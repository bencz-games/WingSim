// User interface (Engine/UI/Rendering/UiBatch.cs): every widget, text glyph, image and frosted-glass panel in one
// shader, so a whole menu draws in a handful of batches. Geometry is in design units (1/900 of the screen height times
// the user's scale); Scale converts to physical pixels for an exact one-pixel anti-aliased edge at any resolution.
// Output is premultiplied alpha (BlendState.AlphaBlend).
//
// Modes (Style.x, constant per quad):
//   0 shape  rounded rectangle (Inigo Quilez's box SDF): fill, border (Box.w > 0) or soft shadow (Style.y > 0)
//   1 text   signed distance field glyph in one atlas channel (Style.y); Style.z = screen pixels per atlas texel
//   2 image  ImageTexture (thumbnail atlas) × colour, masked by the rounded rectangle
//   3 glass  blurred scene backdrop tinted towards the colour by Style.y, masked by the rounded rectangle
#include "../Core/Common.hlsli"

cbuffer UiConstants : register(b0)
{
    float4x4 Transform;   // design units -> clip space
    float Scale;          // physical pixels per design unit
    float DistanceRange;  // atlas texels per unit of normalised SDF distance
};

Texture2D<float4> MainTexture : register(t0);     // SDF font atlas
Texture2D<float4> Backdrop : register(t1);        // blurred frame under the menus
Texture2D<float4> ImageTexture : register(t2);    // thumbnails
SamplerState MainSampler : register(s0) = sampler_state { Texture = (MainTexture); MinFilter = Linear; MagFilter = Linear; MipFilter = None; AddressU = Clamp; AddressV = Clamp; };
SamplerState BackdropSampler : register(s1) = sampler_state { Texture = (Backdrop); MinFilter = Linear; MagFilter = Linear; MipFilter = None; AddressU = Clamp; AddressV = Clamp; };
SamplerState ImageSampler : register(s2) = sampler_state { Texture = (ImageTexture); MinFilter = Linear; MagFilter = Linear; MipFilter = None; AddressU = Clamp; AddressV = Clamp; };

struct VSIn
{
    float4 Position : POSITION0;  // design units
    float4 Color : COLOR0;
    float4 UvLocal : TEXCOORD0;   // xy = texture uv, zw = position relative to the shape centre (design units)
    float4 Box : TEXCOORD1;       // xy = half size, z = corner radius, w = border width (0 = filled)
    float4 Style : TEXCOORD2;     // x = mode, y/z/w = mode parameters
    float4 Clip : TEXCOORD3;      // clip rectangle (x0, y0, x1, y1), design units
};

struct VSOut
{
    float4 Position : SV_Position;
    float4 Color : COLOR0;
    float4 UvLocal : TEXCOORD0;
    nointerpolation float4 Box : TEXCOORD1;
    nointerpolation float4 Style : TEXCOORD2;
    nointerpolation float4 Clip : TEXCOORD3;
    float4 Screen : TEXCOORD4;    // xy = design position, zw = backdrop uv
};

VSOut VS(VSIn i)
{
    VSOut o;
    float4 clip = mul(float4(i.Position.xy, 0.0, 1.0), Transform);
    o.Position = clip;
    o.Color = i.Color;
    o.UvLocal = i.UvLocal;
    o.Box = i.Box;
    o.Style = i.Style;
    o.Clip = i.Clip;
    o.Screen = float4(i.Position.xy, clip.x * 0.5 + 0.5, 0.5 - clip.y * 0.5);
    return o;
}

float RoundBox(float2 p, float2 halfSize, float radius)
{
    float2 q = abs(p) - halfSize + radius;
    return min(max(q.x, q.y), 0.0) + length(max(q, 0.0)) - radius;
}

// Coverage of the rounded rectangle: one-pixel anti-aliased edge, optional border ring and soft (shadow) edge.
float ShapeCoverage(float4 uvLocal, float4 box, float softness)
{
    float d = RoundBox(uvLocal.zw, box.xy, box.z);
    if (softness > 0.0)
        return 1.0 - smoothstep(-softness, softness, d);
    float px = d * Scale;
    float a = saturate(0.5 - px);
    if (box.w > 0.0)
        a *= saturate(0.5 + px + box.w * Scale);
    return a;
}

// Interleaved gradient noise (Jimenez 2014): ±½ LSB dither against banding in dark gradients and glass.
float Dither(float2 p)
{
    return (frac(52.9829189 * frac(dot(p, float2(0.06711056, 0.00583715)))) - 0.5) / 255.0;
}

float4 PS(VSOut i) : SV_Target0
{
    float2 pos = i.Screen.xy;
    bool inside = all(pos >= i.Clip.xy) && all(pos <= i.Clip.zw);
    uint mode = (uint)(i.Style.x + 0.5);
    float4 c = i.Color;
    float alpha;
    float3 rgb;
    switch (mode)
    {
        case 0:
            alpha = c.a * ShapeCoverage(i.UvLocal, i.Box, i.Style.y);
            rgb = c.rgb;
            break;
        case 1:
        {
            float4 s = MainTexture.Sample(MainSampler, i.UvLocal.xy);
            float dist = s[min((uint)(i.Style.y + 0.5), 3u)];
            alpha = c.a * saturate((dist - 0.5) * DistanceRange * i.Style.z + 0.5 + i.Style.w);
            rgb = c.rgb;
            break;
        }
        case 2:
        {
            float4 t = ImageTexture.Sample(ImageSampler, i.UvLocal.xy);
            alpha = t.a * c.a * ShapeCoverage(i.UvLocal, i.Box, 0.0);
            rgb = t.rgb * c.rgb;
            break;
        }
        default:
        {
            float3 back = Backdrop.Sample(BackdropSampler, i.Screen.zw).rgb;
            rgb = lerp(back, c.rgb, i.Style.y);
            alpha = c.a * ShapeCoverage(i.UvLocal, i.Box, 0.0);
            break;
        }
    }
    alpha = inside ? alpha : 0.0;
    rgb += Dither(pos * Scale);
    return float4(rgb * alpha, alpha);
}

technique Ui
{
    pass P0
    {
        VertexShader = compile vs_6_0 VS();
        PixelShader = compile ps_6_0 PS();
    }
}
