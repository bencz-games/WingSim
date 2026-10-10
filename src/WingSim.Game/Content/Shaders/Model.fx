// Aircraft and scene meshes: PBR lighting, optional skinning (flexible wings), logarithmic depth.
// Opaque techniques write HDR radiance (pre-exposed) to COLOR0 and the view depth in metres to COLOR1
// (linear-depth target, read by clouds and post effects). Glass is premultiplied. Shadows, IBL and AO
// come from Lighting.fxh; the shadow-caster and pre-pass techniques feed it.
// Material inputs (glTF metallic-roughness textures, normal mapping, alpha modes) come from Material.fxh.
#include "Lighting.fxh"
#include "Material.fxh"

float4x4 World;      // model space -> camera-relative render space
float4x4 ViewProj;   // camera-relative render space -> clip
float4x4 Bones[32];  // skin palette, model space (inverse bind * joint world)

// Procedural ground detail (until the terrain renderer): world-anchored pattern so motion is visible.
float GridAmount;     // 0 = off
float3 GridOrigin;    // camera position modulo the pattern period (computed in double on the CPU)

// Procedural geometry (ground, runway): position + normal only (VertexPositionNormalPacked).
struct VSFlat
{
    float4 Position : POSITION0;
    float3 Normal   : NORMAL0;
};

// glTF meshes (VertexModel / VertexModelSkinned).
struct VSStatic
{
    float4 Position : POSITION0;
    float3 Normal   : NORMAL0;
    float4 Tangent  : TANGENT0;
    float2 Uv0      : TEXCOORD0;
    float2 Uv1      : TEXCOORD1;
};

struct VSSkinned
{
    float4 Position : POSITION0;
    float3 Normal   : NORMAL0;
    float4 Tangent  : TANGENT0;
    float2 Uv0      : TEXCOORD0;
    float2 Uv1      : TEXCOORD1;
    float4 Indices  : BLENDINDICES0;
    float4 Weights  : BLENDWEIGHT0;
};

struct VSOut
{
    float4 Position : POSITION0;
    float3 WorldPos : TEXCOORD0;
    float3 Normal   : TEXCOORD1;
    float  Depth    : TEXCOORD2;
    float4 Tangent  : TEXCOORD3; // xyz render space, w = bitangent sign
    float4 Uv       : TEXCOORD4; // TEXCOORD_0, TEXCOORD_1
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

VSOut Transform(float4 modelPos, float3 modelNormal, float4 modelTangent, float4 uv)
{
    VSOut o;
    float4 world = mul(modelPos, World);
    o.Position = mul(world, ViewProj);
    o.WorldPos = world.xyz;
    o.Normal = mul(modelNormal, (float3x3)World);
    o.Depth = o.Position.w;
    o.Tangent = float4(mul(modelTangent.xyz, (float3x3)World), modelTangent.w);
    o.Uv = uv;
    return o;
}

float4x4 SkinMatrix(float4 indices, float4 weights)
{
    return Bones[(int)indices.x] * weights.x
         + Bones[(int)indices.y] * weights.y
         + Bones[(int)indices.z] * weights.z
         + Bones[(int)indices.w] * weights.w;
}

VSOut VS_Flat(VSFlat i)
{
    return Transform(i.Position, i.Normal, float4(1, 0, 0, 1), float4(0, 0, 0, 0));
}

VSOut VS_Static(VSStatic i)
{
    return Transform(i.Position, i.Normal, i.Tangent, float4(i.Uv0, i.Uv1));
}

VSOut VS_Skinned(VSSkinned i)
{
    float4x4 skin = SkinMatrix(i.Indices, i.Weights);
    float3x3 skin3 = (float3x3)skin;
    return Transform(mul(i.Position, skin), mul(i.Normal, skin3), float4(mul(i.Tangent.xyz, skin3), i.Tangent.w), float4(i.Uv0, i.Uv1));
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

// VFACE is +1 on the faces the rasterizer treats as front. MonoGame culls clockwise as back faces while
// glTF fronts are counter-clockwise, so glTF front faces arrive with VFACE < 0.
float GltfFace(float vface)
{
    return vface < 0 ? 1.0 : -1.0;
}

PSOut PS_Lit(VSOut i, float vface : VFACE)
{
    float3 v = normalize(-i.WorldPos); // camera at the origin
    Surface s = SampleSurface(i.Uv, i.Normal, i.Tangent, v, GltfFace(vface));
    AlphaTest(s.Alpha);
    if (GridAmount > 0)
        s.Albedo = lerp(s.Albedo, GroundDetail(s.Albedo, i.WorldPos), GridAmount);
    float3 diffuse, specular, envFresnel;
    // Geometric normal on the same side as the shading normal (SampleSurface already flipped double-sided backs).
    float3 geometric = normalize(i.Normal);
    geometric = dot(geometric, s.Normal) < 0 ? -geometric : geometric;
    SurfaceLighting lighting = MakeSurfaceLighting(i.WorldPos, geometric, i.Depth);
    lighting.Occlusion = s.Occlusion;
    ShadeSurface(s.Albedo, s.Metallic, s.Roughness, s.Normal, v, lighting, diffuse, specular, envFresnel);
    float3 hdr = ApplyAtmosphere(diffuse + specular + s.Emissive * PreExposure, i.WorldPos);

    PSOut o;
    o.Color = float4(hdr, 1.0);
    o.LinearDepth = float4(i.Depth, 0, 0, 1);
    o.Depth = LogDepth(i.Depth);
    return o;
}

// Glass, premultiplied ("over" with One / InverseSourceAlpha): the reflection is not attenuated by the
// coverage, and coverage grows with Fresnel at grazing angles. BaseColor.a is the opacity of the tinted
// pane (the unmodelled dark interior behind it); transmission = 1 − a. glTF BLEND materials land here
// with their textures (base colour × alpha, roughness, normal map, emissive).
PSOutColor PS_Glass(VSOut i)
{
    float3 v = normalize(-i.WorldPos);
    // Panes are often single-sided sheets seen from both sides: face the geometric normal to the viewer.
    float face = dot(i.Normal, v) < 0 ? -1.0 : 1.0;
    Surface s = SampleSurface(i.Uv, i.Normal * face, i.Tangent, v, 1.0);
    float3 diffuse, specular, envFresnel;
    SurfaceLighting lighting = MakeSurfaceLighting(i.WorldPos, normalize(i.Normal) * face, i.Depth);
    lighting.Occlusion = s.Occlusion;
    lighting.ScreenSpace = 0.0; // the AO pre-pass only sees opaque geometry
    ShadeSurface(s.Albedo, 0.0, s.Roughness, s.Normal, v, lighting, diffuse, specular, envFresnel);
    float opacity = s.Alpha;
    float fresnel = saturate(dot(envFresnel, float3(0.2126, 0.7152, 0.0722)));
    float coverage = 1.0 - (1.0 - opacity) * (1.0 - fresnel);
    float3 premultiplied = diffuse * opacity + specular + s.Emissive * PreExposure;

    // Aerial perspective on a premultiplied colour: attenuate, then add the in-scatter for the covered part.
    float3 fogged = ApplyAtmosphere(premultiplied / max(coverage, 1e-4), i.WorldPos) * coverage;

    PSOutColor o;
    o.Color = float4(fogged, coverage);
    o.Depth = LogDepth(i.Depth);
    return o;
}

// ---- Lighting passes (workstream R2: shadow casters, depth/normal pre-pass) -------------------------
// Sun shadow maps: light-space depth 0..1 (orthographic clip z) as colour, see Lighting.fxh.
float4x4 ShadowViewProj;   // camera-relative render space -> light clip

struct CasterVSOut
{
    float4 Position : POSITION0;
    float  Depth    : TEXCOORD0;
    float4 Uv       : TEXCOORD1; // alpha-tested (MASK) materials cast cut-out shadows
};

CasterVSOut CasterTransform(float4 modelPos, float4 uv)
{
    CasterVSOut o;
    o.Position = mul(mul(modelPos, World), ShadowViewProj);
    o.Depth = o.Position.z;
    o.Uv = uv;
    return o;
}

CasterVSOut VS_CasterStatic(VSStatic i)
{
    return CasterTransform(i.Position, float4(i.Uv0, i.Uv1));
}

CasterVSOut VS_CasterSkinned(VSSkinned i)
{
    return CasterTransform(mul(i.Position, SkinMatrix(i.Indices, i.Weights)), float4(i.Uv0, i.Uv1));
}

float4 PS_Caster(CasterVSOut i) : COLOR0
{
    if (AlphaCutoff >= 0)
        AlphaTest(SampleBaseColor(i.Uv).a);
    return ShadowCasterColor(i.Depth);
}

// Half-resolution depth + normal for GTAO.
PrepassOutput PS_Prepass(VSOut i)
{
    if (AlphaCutoff >= 0)
        AlphaTest(SampleBaseColor(i.Uv).a);
    return MakePrepassOutput(i.Depth, i.Normal);
}

PrepassOutput PS_PrepassFlat(VSOut i)
{
    return MakePrepassOutput(i.Depth, i.Normal);
}

technique ShadowCasterStatic
{
    pass P0
    {
        VertexShader = compile VS_SHADERMODEL VS_CasterStatic();
        PixelShader = compile PS_SHADERMODEL PS_Caster();
    }
}

technique ShadowCasterSkinned
{
    pass P0
    {
        VertexShader = compile VS_SHADERMODEL VS_CasterSkinned();
        PixelShader = compile PS_SHADERMODEL PS_Caster();
    }
}

technique PrepassFlat
{
    pass P0
    {
        VertexShader = compile VS_SHADERMODEL VS_Flat();
        PixelShader = compile PS_SHADERMODEL PS_PrepassFlat();
    }
}

technique PrepassStatic
{
    pass P0
    {
        VertexShader = compile VS_SHADERMODEL VS_Static();
        PixelShader = compile PS_SHADERMODEL PS_Prepass();
    }
}

technique PrepassSkinned
{
    pass P0
    {
        VertexShader = compile VS_SHADERMODEL VS_Skinned();
        PixelShader = compile PS_SHADERMODEL PS_Prepass();
    }
}
// ---- End of lighting passes ---------------------------------------------------------------------------

technique Flat
{
    pass P0
    {
        VertexShader = compile VS_SHADERMODEL VS_Flat();
        PixelShader = compile PS_SHADERMODEL PS_Lit();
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
