// Wave slopes of the two water cascades, synthesised on the GPU each frame into a 128² mip-mapped target
// (Graphics/Terrain/OceanWaves.cs, Environment/Ocean/OceanWaveComponents.cs): per cascade, 64 sine components
// of the wind-sea spectrum with integer wavevectors (the target tiles seamlessly) and frequencies periodic over
// 120 s. Output: slope u, v of cascade A (rg) and of cascade B (ba), in each cascade's own rotated frame.
// No per-frame upload: only WaveTime changes (an effect parameter, not a texture).
#if OPENGL
    #define VS_SHADERMODEL vs_3_0
    #define PS_SHADERMODEL ps_3_0
#else
    #define VS_SHADERMODEL vs_4_0
    #define PS_SHADERMODEL ps_4_0
#endif

// 64 × 4 texels: row 0 cascade A (n.u, n.v, slope amplitude, ω), row 1 its phases; rows 2–3 cascade B.
texture ComponentTexture;
sampler ComponentSampler = sampler_state
{
    Texture = <ComponentTexture>;
    MinFilter = Point; MagFilter = Point; MipFilter = None;
    AddressU = Clamp; AddressV = Clamp;
};

float WaveTime;   // s, modulo the 120 s loop

struct VSOut
{
    float4 Position : POSITION0;
    float2 Uv       : TEXCOORD0;
};

VSOut VS_Quad(float4 position : POSITION0, float2 uv : TEXCOORD0)
{
    VSOut o;
    o.Position = position;
    o.Uv = uv;
    return o;
}

float2 CascadeSlope(float2 uv, float row)
{
    float2 slope = 0;
    [loop]
    for (int i = 0; i < 64; i++)
    {
        float u = (i + 0.5) / 64.0;
        float4 c = tex2Dlod(ComponentSampler, float4(u, (row + 0.5) * 0.25, 0, 0));
        float phase = tex2Dlod(ComponentSampler, float4(u, (row + 1.5) * 0.25, 0, 0)).x;
        float theta = 6.2831853 * dot(c.xy, uv) + phase - c.w * WaveTime;
        slope -= c.xy * (c.z * sin(theta) / max(length(c.xy), 0.5));
    }
    return slope;
}

float4 PS_Waves(VSOut i) : COLOR0
{
    return float4(CascadeSlope(i.Uv, 0.0), CascadeSlope(i.Uv, 2.0));
}

technique OceanWaves
{
    pass P0
    {
        VertexShader = compile VS_SHADERMODEL VS_Quad();
        PixelShader = compile PS_SHADERMODEL PS_Waves();
    }
}
