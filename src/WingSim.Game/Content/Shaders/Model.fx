// Aircraft and scene meshes: PBR lighting, optional skinning (flexible wings), logarithmic depth.
// Opaque techniques write HDR radiance (pre-exposed) to COLOR0 and the view depth in metres to COLOR1
// (linear-depth target, read by clouds and post effects). Glass is premultiplied; planar shadows are
// a multiplicative pass that removes only the direct sunlight.
#include "Common.fxh"

float4x4 World;      // model space -> camera-relative render space
float4x4 ViewProj;   // camera-relative render space -> clip
float4x4 Bones[32];  // skin palette, model space (inverse bind * joint world)

float4 BaseColor;
float Metallic;
float Roughness;
float3 Emissive;     // emitted luminance, cd/m² (multiplied by PreExposure here)

// Procedural ground detail (until the terrain renderer): world-anchored pattern so motion is visible.
float GridAmount;     // 0 = off
float3 GridOrigin;    // camera position modulo the pattern period (computed in double on the CPU)

// Planar shadows: fraction of the lit-ground radiance that remains in the shadow, per channel:
// k = E_sky / (E_sky + E_sun cos θ), computed on the CPU (SkyLighting.ShadowFactor).
float3 ShadowFactor;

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
    float4 Color       : COLOR0;
    float4 LinearDepth : COLOR1;
    float  Depth       : DEPTH0;
};

struct PSOutColor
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

float4x4 SkinMatrix(float4 indices, float4 weights)
{
    return Bones[(int)indices.x] * weights.x
         + Bones[(int)indices.y] * weights.y
         + Bones[(int)indices.z] * weights.z
         + Bones[(int)indices.w] * weights.w;
}

VSOut VS_Static(VSStatic i)
{
    return Transform(i.Position, i.Normal);
}

VSOut VS_Skinned(VSSkinned i)
{
    float4x4 skin = SkinMatrix(i.Indices, i.Weights);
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

float3 SurfaceAlbedo(float3 worldPos)
{
    float3 albedo = BaseColor.rgb;
    if (GridAmount > 0)
        albedo = lerp(albedo, GroundDetail(albedo, worldPos), GridAmount);
    return albedo;
}

PSOut PS_Lit(VSOut i)
{
    float3 n = normalize(i.Normal);
    float3 v = normalize(-i.WorldPos); // camera at the origin
    float3 diffuse, specular, envFresnel;
    ShadeSurface(SurfaceAlbedo(i.WorldPos), Metallic, Roughness, n, v, diffuse, specular, envFresnel);
    float3 hdr = ApplyAtmosphere(diffuse + specular + Emissive * PreExposure, i.WorldPos);

    PSOut o;
    o.Color = float4(hdr, 1.0);
    o.LinearDepth = float4(i.Depth, 0, 0, 1);
    o.Depth = LogDepth(i.Depth);
    return o;
}

// Glass, premultiplied ("over" with One / InverseSourceAlpha): the reflection is not attenuated by the
// coverage, and coverage grows with Fresnel at grazing angles. BaseColor.a is the opacity of the tinted
// pane (the unmodelled dark interior behind it); transmission = 1 − a.
PSOutColor PS_Glass(VSOut i)
{
    float3 n = normalize(i.Normal);
    float3 v = normalize(-i.WorldPos);
    if (dot(n, v) < 0)
        n = -n; // panes are often single-sided sheets seen from both sides
    float3 diffuse, specular, envFresnel;
    ShadeSurface(BaseColor.rgb, 0.0, Roughness, n, v, diffuse, specular, envFresnel);
    float opacity = BaseColor.a;
    float fresnel = saturate(dot(envFresnel, float3(0.2126, 0.7152, 0.0722)));
    float coverage = 1.0 - (1.0 - opacity) * (1.0 - fresnel);
    float3 premultiplied = diffuse * opacity + specular + Emissive * PreExposure;

    // Aerial perspective on a premultiplied colour: attenuate, then add the in-scatter for the covered part.
    float3 fogged = ApplyAtmosphere(premultiplied / max(coverage, 1e-4), i.WorldPos) * coverage;

    PSOutColor o;
    o.Color = float4(fogged, coverage);
    o.Depth = LogDepth(i.Depth);
    return o;
}

struct ShadowVSOut
{
    float4 Position : POSITION0;
    float  Depth    : TEXCOORD0;
};

ShadowVSOut ShadowTransform(float4 modelPos)
{
    ShadowVSOut o;
    // World includes Matrix.CreateShadow, a homogeneous projection (w = N·L ≈ sin of the sun elevation):
    // dehomogenise before the view transform, or clip w — and so the log depth — is scaled by w and the
    // flattened shadow lands in front of the aircraft that casts it.
    float4 world = mul(modelPos, World);
    world = float4(world.xyz / world.w, 1.0);
    o.Position = mul(world, ViewProj);
    o.Depth = o.Position.w;
    return o;
}

ShadowVSOut VS_ShadowStatic(VSStatic i)
{
    return ShadowTransform(i.Position);
}

ShadowVSOut VS_ShadowSkinned(VSSkinned i)
{
    return ShadowTransform(mul(i.Position, SkinMatrix(i.Indices, i.Weights)));
}

// Multiplied into the lit ground (blend Zero / SourceColor): only the direct sunlight is removed.
PSOutColor PS_Shadow(ShadowVSOut i)
{
    PSOutColor o;
    o.Color = float4(ShadowFactor, 1.0);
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

technique GlassStatic
{
    pass P0
    {
        VertexShader = compile VS_SHADERMODEL VS_Static();
        PixelShader = compile PS_SHADERMODEL PS_Glass();
    }
}

technique GlassSkinned
{
    pass P0
    {
        VertexShader = compile VS_SHADERMODEL VS_Skinned();
        PixelShader = compile PS_SHADERMODEL PS_Glass();
    }
}
