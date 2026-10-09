// Aircraft and scene meshes: PBR lighting, optional skinning (flexible wings), logarithmic depth.
#include "Common.fxh"

float4x4 World;      // model space -> camera-relative render space
float4x4 ViewProj;   // camera-relative render space -> clip
float4x4 Bones[32];  // skin palette, model space (inverse bind * joint world)

float4 BaseColor;
float Metallic;
float Roughness;
float3 Emissive;

// Procedural ground detail (until the terrain renderer): world-anchored pattern so motion is visible.
float GridAmount;     // 0 = off
float3 GridOrigin;    // camera position modulo the pattern period (computed in double on the CPU)

// Planar shadows: geometry is flattened onto the ground by the World matrix; output a constant colour.
float4 ShadowColor;

struct VSStatic
{
    float4 Position : POSITION0;
    float3 Normal   : NORMAL0;
};

struct VSSkinned
{
    float4 Position : POSITION0;
    float3 Normal   : NORMAL0;
    float4 Indices  : BLENDINDICES0;
    float4 Weights  : BLENDWEIGHT0;
};

struct VSOut
{
    float4 Position : POSITION0;
    float3 WorldPos : TEXCOORD0;
    float3 Normal   : TEXCOORD1;
    float  Depth    : TEXCOORD2;
};

struct PSOut
{
    float4 Color : COLOR0;
    float  Depth : DEPTH0;
};

VSOut Transform(float4 modelPos, float3 modelNormal)
{
    VSOut o;
    float4 world = mul(modelPos, World);
    o.Position = mul(world, ViewProj);
    o.WorldPos = world.xyz;
    o.Normal = mul(modelNormal, (float3x3)World);
    o.Depth = o.Position.w;
    return o;
}

VSOut VS_Static(VSStatic i)
{
    return Transform(i.Position, i.Normal);
}

VSOut VS_Skinned(VSSkinned i)
{
    float4x4 skin = Bones[(int)i.Indices.x] * i.Weights.x
                  + Bones[(int)i.Indices.y] * i.Weights.y
                  + Bones[(int)i.Indices.z] * i.Weights.z
                  + Bones[(int)i.Indices.w] * i.Weights.w;
    return Transform(mul(i.Position, skin), mul(i.Normal, (float3x3)skin));
}

float Hash2(float2 p)
{
    return frac(sin(dot(p, float2(127.1, 311.7))) * 43758.5453);
}

float ValueNoise(float2 p)
{
    float2 i = floor(p);
    float2 f = frac(p);
    f = f * f * (3.0 - 2.0 * f);
    float a = Hash2(i), b = Hash2(i + float2(1, 0)), c = Hash2(i + float2(0, 1)), d = Hash2(i + float2(1, 1));
    return lerp(lerp(a, b, f.x), lerp(c, d, f.x), f.y);
}

float3 GroundDetail(float3 albedo, float3 worldPos)
{
    float2 p = worldPos.xz + GridOrigin.xz;
    float n = ValueNoise(p * 0.02) * 0.5 + ValueNoise(p * 0.11) * 0.3 + ValueNoise(p * 0.6) * 0.2;
    float2 cell = abs(frac(p / 100.0) - 0.5);
    float gridLine = smoothstep(0.4985, 0.5, max(cell.x, cell.y)) * 0.25;
    return albedo * lerp(0.75, 1.2, n) * (1.0 - gridLine);
}

PSOut PS_Lit(VSOut i)
{
    float3 n = normalize(i.Normal);
    float3 v = normalize(-i.WorldPos); // camera at the origin
    float3 albedo = BaseColor.rgb;
    if (GridAmount > 0)
        albedo = lerp(albedo, GroundDetail(albedo, i.WorldPos), GridAmount);
    float3 hdr = ShadePbr(albedo, Metallic, Roughness, n, v) + Emissive;
    hdr = ApplyAtmosphere(hdr, i.WorldPos);

    PSOut o;
    o.Color = float4(ToneMap(hdr), BaseColor.a);
    o.Depth = LogDepth(i.Depth);
    return o;
}

struct ShadowOut
{
    float4 Position : POSITION0;
    float  Depth    : TEXCOORD0;
};

ShadowOut ShadowTransform(float4 modelPos)
{
    ShadowOut o;
    float4 world = mul(modelPos, World);
    o.Position = mul(world, ViewProj);
    o.Depth = o.Position.w;
    return o;
}

ShadowOut VS_ShadowStatic(VSStatic i)
{
    return ShadowTransform(i.Position);
}

ShadowOut VS_ShadowSkinned(VSSkinned i)
{
    float4x4 skin = Bones[(int)i.Indices.x] * i.Weights.x
                  + Bones[(int)i.Indices.y] * i.Weights.y
                  + Bones[(int)i.Indices.z] * i.Weights.z
                  + Bones[(int)i.Indices.w] * i.Weights.w;
    return ShadowTransform(mul(i.Position, skin));
}

PSOut PS_Shadow(ShadowOut i)
{
    PSOut o;
    o.Color = ShadowColor;
    o.Depth = LogDepth(i.Depth);
    return o;
}

technique ShadowStatic
{
    pass P0
    {
        VertexShader = compile VS_SHADERMODEL VS_ShadowStatic();
        PixelShader = compile PS_SHADERMODEL PS_Shadow();
    }
}

technique ShadowSkinned
{
    pass P0
    {
        VertexShader = compile VS_SHADERMODEL VS_ShadowSkinned();
        PixelShader = compile PS_SHADERMODEL PS_Shadow();
    }
}

technique Static
{
    pass P0
    {
        VertexShader = compile VS_SHADERMODEL VS_Static();
        PixelShader = compile PS_SHADERMODEL PS_Lit();
    }
}

technique Skinned
{
    pass P0
    {
        VertexShader = compile VS_SHADERMODEL VS_Skinned();
        PixelShader = compile PS_SHADERMODEL PS_Lit();
    }
}
