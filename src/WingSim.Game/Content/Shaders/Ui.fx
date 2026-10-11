// User interface (Engine/UI/Rendering/UiBatch.cs): every widget, text glyph, image and frosted-glass panel in one
// shader so a whole menu draws in a handful of batches. Geometry is in design units (1/900 of the screen height
// times the user's scale); Scale converts to physical pixels for exact one-pixel anti-aliasing at any resolution.
//
// Modes (Style.x):
//   0 shape  rounded rectangle (Inigo Quilez's box SDF): fill, border (Box.w > 0) or soft shadow (Style.y > 0)
//   1 text   signed distance field glyph in one atlas channel (Style.y), Style.z = screen pixels per atlas texel
//   2 image  ImageTexture (thumbnail atlas) × colour, masked by the rounded rectangle
//   3 glass  blurred scene backdrop tinted towards the colour by Style.y, masked by the rounded rectangle
// Output is premultiplied alpha (BlendState.AlphaBlend).

#if OPENGL
    #define VS_SHADERMODEL vs_3_0
    #define PS_SHADERMODEL ps_3_0
#else
    #define VS_SHADERMODEL vs_4_0
    #define PS_SHADERMODEL ps_4_0
#endif

float4x4 Transform;      // design units -> clip space
float Scale;             // physical pixels per design unit
float DistanceRange;     // atlas texels per unit of normalised SDF distance

texture MainTexture;
sampler MainSampler = sampler_state
{
    Texture = <MainTexture>;
    MinFilter = Linear; MagFilter = Linear; MipFilter = None;
    AddressU = Clamp; AddressV = Clamp;
};

texture Backdrop;
sampler BackdropSampler = sampler_state
{
    Texture = <Backdrop>;
    MinFilter = Linear; MagFilter = Linear; MipFilter = None;
    AddressU = Clamp; AddressV = Clamp;
};

texture ImageTexture;
sampler ImageSampler = sampler_state
{
    Texture = <ImageTexture>;
    MinFilter = Linear; MagFilter = Linear; MipFilter = None;
    AddressU = Clamp; AddressV = Clamp;
};

struct VSIn
{
    float4 Position : POSITION0;  // design units
    float4 Color    : COLOR0;
    float4 UvLocal  : TEXCOORD0;  // xy = texture uv, zw = position relative to the shape centre (design units)
    float4 Box      : TEXCOORD1;  // xy = half size, z = corner radius, w = border width (0 = filled)
    float4 Style    : TEXCOORD2;  // x = mode, y/z/w = mode parameters
    float4 Clip     : TEXCOORD3;  // clip rectangle (x0, y0, x1, y1), design units
};

struct VSOut
{
    float4 Position : POSITION0;
    float4 Color    : COLOR0;
    float4 UvLocal  : TEXCOORD0;
    float4 Box      : TEXCOORD1;
    float4 Style    : TEXCOORD2;
    float4 Clip     : TEXCOORD3;
    float4 Screen   : TEXCOORD4;  // xy = design position, zw = backdrop uv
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

// Coverage of the rounded rectangle: 1 px anti-aliased edge, optional border ring and soft (shadow) edge.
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

float4 PS(VSOut i) : COLOR0
{
    float2 pos = i.Screen.xy;
    float clipMask = step(i.Clip.x, pos.x) * step(pos.x, i.Clip.z) * step(i.Clip.y, pos.y) * step(pos.y, i.Clip.w);
    float mode = i.Style.x;
    float4 c = i.Color;
    float alpha;
    float3 rgb;
    if (mode < 0.5)
    {
        alpha = c.a * ShapeCoverage(i.UvLocal, i.Box, i.Style.y);
        rgb = c.rgb;
    }
    else if (mode < 1.5)
    {
        float4 s = tex2D(MainSampler, i.UvLocal.xy);
        float4 channel = saturate(1.0 - abs(float4(0.0, 1.0, 2.0, 3.0) - i.Style.y));
        float dist = dot(s, channel);
        alpha = c.a * saturate((dist - 0.5) * DistanceRange * i.Style.z + 0.5 + i.Style.w);
        rgb = c.rgb;
    }
    else if (mode < 2.5)
    {
        float4 t = tex2D(ImageSampler, i.UvLocal.xy);
        alpha = t.a * c.a * ShapeCoverage(i.UvLocal, i.Box, 0.0);
        rgb = t.rgb * c.rgb;
    }
    else
    {
        float3 back = tex2D(BackdropSampler, i.Screen.zw).rgb;
        rgb = lerp(back, c.rgb, i.Style.y);
        alpha = c.a * ShapeCoverage(i.UvLocal, i.Box, 0.0);
    }
    alpha *= clipMask;
    rgb += Dither(pos * Scale);
    return float4(rgb * alpha, alpha);
}

technique Ui
{
    pass P0
    {
        VertexShader = compile VS_SHADERMODEL VS();
        PixelShader = compile PS_SHADERMODEL PS();
    }
}
