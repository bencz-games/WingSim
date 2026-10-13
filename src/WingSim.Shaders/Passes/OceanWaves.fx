// Wave slopes of the two water cascades, synthesised on the GPU each frame into a 128² mip-mapped target
// (Engine/Graphics/Terrain/OceanWaves.cs, Environment/Ocean/OceanWaveComponents.cs): per cascade, 64 sine components of
// the wind-sea spectrum with integer wavevectors (the target tiles seamlessly) and frequencies periodic over 120 s.
// Output: slope u, v of cascade A (rg) and of cascade B (ba), each in its cascade's rotated frame. The component table
// is uploaded when the sea state changes; per frame only WaveTime changes.

cbuffer OceanWaveConstants : register(b0)
{
    float WaveTime;                  // s, modulo the 120 s loop
    // 64 components per row: row 0 cascade A (n.u, n.v, slope amplitude, ω), row 1 its phases (x); rows 2–3 cascade B.
    float4 WaveComponents[256];
};

static const uint ComponentsPerCascade = 64;

struct QuadIn
{
    float4 Position : POSITION0;
    float2 Uv : TEXCOORD0;
};

struct QuadOut
{
    float4 Position : SV_Position;
    float2 Uv : TEXCOORD0;
};

QuadOut VS_Quad(QuadIn i)
{
    QuadOut o;
    o.Position = i.Position;
    o.Uv = i.Uv;
    return o;
}

// Slope of one cascade (first table row `row`) at uv (0..1 across the tile).
float2 CascadeSlope(float2 uv, uint row)
{
    float2 slope = 0.0;
    [loop] for (uint i = 0; i < ComponentsPerCascade; i++)
    {
        float4 c = WaveComponents[row * ComponentsPerCascade + i];
        float phase = WaveComponents[(row + 1) * ComponentsPerCascade + i].x;
        float theta = 6.28318530718 * dot(c.xy, uv) + phase - c.w * WaveTime;
        slope -= c.xy * (c.z * sin(theta) / max(length(c.xy), 0.5));
    }
    return slope;
}

float4 PS_Waves(QuadOut i) : SV_Target0
{
    return float4(CascadeSlope(i.Uv, 0), CascadeSlope(i.Uv, 2));
}

technique OceanWaves { pass P0 { VertexShader = compile vs_6_0 VS_Quad(); PixelShader = compile ps_6_0 PS_Waves(); } }
