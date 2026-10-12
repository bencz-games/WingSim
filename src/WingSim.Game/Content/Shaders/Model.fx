// Aircraft and scene meshes: PBR lighting, optional skinning (flexible wings), logarithmic depth.
// Opaque techniques write HDR radiance (pre-exposed) to COLOR0 and the view depth in metres to COLOR1
// (linear-depth target, read by clouds and post effects). Glass is premultiplied. Shadows, IBL and AO
// come from Lighting.fxh; the shadow-caster and pre-pass techniques feed it.
// Material inputs (glTF metallic-roughness textures, normal mapping, alpha modes) come from Material.fxh.
#define LOCAL_LIGHT_SHADOWS      // the aircraft in its own lamps' and the floodlights' shadow maps (Lighting.fxh)
#include "Lighting.fxh"
#include "Material.fxh"

float4x4 World;      // model space -> camera-relative render space
float4x4 ViewProj;   // camera-relative render space -> clip
float4x4 Bones[32];  // skin palette, model space (inverse bind * joint world)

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

// Which side of a double-sided surface the camera sees: +1 front (the side the glTF vertex normal points
// to), −1 back. Not VFACE: on DesktopGL, gl_FrontFacing follows glFrontFace, which MonoGame sets only
// when a culling RasterizerState is applied (CullMode.None leaves the previous draw's winding). A model
// whose materials are all double-sided (drawn with CullNone throughout) therefore inherited the winding
// of whatever was drawn before it (terrain, pavement, the HUD's SpriteBatch in the previous frame), and
// its front faces were shaded as back faces with inverted normals. Instead: the true face normal from
// screen derivatives, turned towards the camera, compared with the interpolated vertex normal (which
// agrees with the winding in glTF). Needs uniform control flow (called first thing in the pixel shader).
float ViewerFace(float3 position, float3 vertexNormal)
{
    float3 faceNormal = cross(ddx(position), ddy(position));
    faceNormal = dot(faceNormal, position) > 0 ? -faceNormal : faceNormal; // towards the camera at the origin
    return dot(vertexNormal, faceNormal) < 0 ? -1.0 : 1.0;
}

// Clear coat (glTF KHR_materials_clearcoat; Burley 2012 / Filament): a thin dielectric layer (IOR 1.5,
// F0 = 0.04) with its own smooth GGX lobe over the base, on the interpolated normal (the coat levels the
// base's normal-map relief). What the coat reflects (Fresnel, view direction) no longer reaches the base, so
// the base is scaled by 1 − Fc: energy is conserved and a coated livery keeps its colour at normal incidence
// (1 − 0.04) while it turns into a mirror of the sky and clouds towards grazing angles. That is what makes
// gloss paint read glossy rather than chalky: the base paint's own roughness stays as authored.
void AddClearCoat(float3 n, float3 v, float3 geometric, float a, inout float3 diffuse, inout float3 specular)
{
    float nv = max(dot(n, v), 1e-3);
    float roughness = ClearCoat.y;
    float2 dfg = EnvDfg(nv, roughness);
    float coatAlbedo = 0.04 * dfg.x + dfg.y;               // directional albedo of the coat (split sum)
    float fc = ClearCoat.x * (0.04 + 0.96 * pow(1.0 - nv, 5.0));
    // Sun and Moon through the coat (same visibility as the base).
    float3 coatDiffuse = 0, coatSpecular = 0;
    AddDirectLight(SunDirection, SunColor * SurfaceSunVisibility, n, v, 0, 0.04, 0.0, a, coatDiffuse, coatSpecular);
    AddDirectLight(MoonDirection, MoonColor * SurfaceSunVisibility, n, v, 0, 0.04, 0.0, a, coatDiffuse, coatSpecular);
    // Environment: sky, clouds and ground through the prefiltered IBL, with the base's horizon occlusion.
    float3 r = reflect(-v, n);
    float horizon = saturate(1.0 + dot(r, geometric));
    float3 env = IblSpecular(r, roughness) * (coatAlbedo * horizon * horizon);
    float base = 1.0 - fc;
    diffuse *= base;
    specular = specular * base + (coatSpecular + env) * ClearCoat.x;
}

PSOut PS_Lit(VSOut i)
{
    float face = ViewerFace(i.WorldPos, i.Normal);
    float3 v = normalize(-i.WorldPos); // camera at the origin
    Surface s = SampleSurface(i.Uv, i.Normal, i.Tangent, v, face);
    AlphaTest(s.Alpha);
    float3 diffuse, specular, envFresnel;
    // Geometric normal on the same side as the shading normal (SampleSurface already flipped double-sided backs).
    float3 geometric = normalize(i.Normal);
    geometric = dot(geometric, s.Normal) < 0 ? -geometric : geometric;
    SurfaceLighting lighting = MakeSurfaceLighting(i.WorldPos, geometric, i.Depth);
    lighting.Occlusion = s.Occlusion;
    // Coat normal and its specular AA (screen derivatives must be taken in uniform control flow).
    float3 coatNormal = normalize(i.Normal) * (DoubleSided > 0.5 ? face : 1.0);
    float coatAlpha = SpecularAntiAliasedAlpha(coatNormal, max(ClearCoat.y * ClearCoat.y, 0.002));
    ShadeSurface(s.Albedo, s.Metallic, s.Roughness, s.Normal, v, lighting, diffuse, specular, envFresnel);
    [branch]
    if (ClearCoat.x > 0.0 && LightingDebug < 0.5)
        AddClearCoat(coatNormal, v, geometric, coatAlpha, diffuse, specular);
    float3 hdr = ApplyAtmosphere(DebugAerialPerspectiveInput(diffuse + specular + s.Emissive * PreExposure), i.WorldPos);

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

// ---- Motion vectors (temporal anti-aliasing) --------------------------------------------------------
// Moving objects (the aircraft) are drawn again after the opaque pass into the motion target (RG16F with
// its own depth buffer, see HdrTargets.Motion): UV now − UV in the previous frame, both without the TAA
// jitter. The previous position uses the previous model → camera-relative transform (relative to the
// previous camera) and the previous skin palette; static geometry gets its motion from depth in
// PostTemporal.fx instead. The pass depth-tests only against itself (ordinary hardware depth, early-Z),
// and a fragment hidden by other scene geometry is rejected against the scene's linear depth, so it
// never touches the HDR targets. Glass is drawn too, so its reflections follow the aircraft.
float4x4 PrevWorld;          // previous model space -> previous camera-relative render space
float4x4 PrevViewProj;       // previous camera-relative render space -> previous clip (unjittered)
// Both skin palettes as columns 1-3 of each affine bone matrix: [0, 96) this frame, [96, 192) the previous
// frame (32 bones each). One array on purpose: with two relatively addressed arrays in one vs_3_0 shader
// (e.g. Bones and a second palette) MojoShader/MonoGame upload one over the other.
float4 MotionBones[192];
float2 ClipJitter;           // this frame's projection jitter, NDC (removed from the motion)

texture MotionSceneDepth;    // HdrTargets.LinearDepth (view depth, m)
sampler MotionSceneDepthSampler : register(s11) = sampler_state
{
    Texture = <MotionSceneDepth>;
    MinFilter = Point; MagFilter = Point; MipFilter = None;
    AddressU = Clamp; AddressV = Clamp;
};

struct MotionVSOut
{
    float4 Position : POSITION0;
    float4 Current  : TEXCOORD0; // jittered clip position (= Position)
    float4 Previous : TEXCOORD1; // previous clip position, unjittered
    float  Depth    : TEXCOORD2;
    float4 Uv       : TEXCOORD3; // alpha-tested (MASK) materials keep their cut-out
};

// Linear blend skinning with palette `first` (0 = this frame, 96 = previous) of MotionBones.
float4 SkinnedMotion(float4 position, float4 indices, float4 weights, int first)
{
    float3 p = 0;
    [unroll]
    for (int k = 0; k < 4; k++)
    {
        int b = first + (int)indices[k] * 3;
        p += weights[k] * float3(dot(position, MotionBones[b]), dot(position, MotionBones[b + 1]), dot(position, MotionBones[b + 2]));
    }
    return float4(p, 1.0);
}

MotionVSOut MotionTransform(float4 modelPos, float4 previousModelPos, float4 uv)
{
    MotionVSOut o;
    o.Position = mul(mul(modelPos, World), ViewProj);
    o.Current = o.Position;
    o.Previous = mul(mul(previousModelPos, PrevWorld), PrevViewProj);
    o.Depth = o.Position.w;
    o.Uv = uv;
    return o;
}

MotionVSOut VS_MotionStatic(VSStatic i)
{
    return MotionTransform(i.Position, i.Position, float4(i.Uv0, i.Uv1));
}

MotionVSOut VS_MotionSkinned(VSSkinned i)
{
    float4 p = float4(i.Position.xyz, 1.0);
    return MotionTransform(SkinnedMotion(p, i.Indices, i.Weights, 0), SkinnedMotion(p, i.Indices, i.Weights, 96), float4(i.Uv0, i.Uv1));
}

float4 PS_Motion(MotionVSOut i) : COLOR0
{
    if (AlphaCutoff >= 0)
        AlphaTest(SampleBaseColor(i.Uv).a);
    float2 ndc = i.Current.xy / i.Current.w; // jittered, like the scene's raster
    // Hidden by other geometry (terrain, buildings): the scene is nearer than this surface.
    float sceneDepth = tex2Dlod(MotionSceneDepthSampler, float4(ndc * float2(0.5, -0.5) + 0.5, 0, 0)).r;
    clip(sceneDepth * 1.01 + 0.05 - i.Depth);
    float2 current = ndc - ClipJitter;
    // Behind the previous camera: no usable history, send the lookup off-screen.
    float2 previous = i.Previous.w > 1e-4 ? i.Previous.xy / i.Previous.w : current - 4.0;
    return float4((current - previous) * float2(0.5, -0.5), 0, 1);
}

technique MotionStatic
{
    pass P0
    {
        VertexShader = compile VS_SHADERMODEL VS_MotionStatic();
        PixelShader = compile PS_SHADERMODEL PS_Motion();
    }
}

technique MotionSkinned
{
    pass P0
    {
        VertexShader = compile VS_SHADERMODEL VS_MotionSkinned();
        PixelShader = compile PS_SHADERMODEL PS_Motion();
    }
}
// ---- End of motion vectors ----------------------------------------------------------------------------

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
