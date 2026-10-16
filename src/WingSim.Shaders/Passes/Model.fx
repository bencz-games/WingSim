// Aircraft and scene meshes (Engine/Graphics/ModelRenderer.cs): PBR lighting, optional skinning (flexible wings),
// logarithmic depth. Opaque techniques write HDR radiance (pre-exposed) to SV_Target0 and the view depth in metres to
// SV_Target1 (linear-depth target, read by clouds and post effects). Glass is premultiplied. Shadows, IBL and AO come
// from Lighting/Shading; the shadow-caster and pre-pass techniques feed it. Material inputs (glTF metallic-roughness
// textures, normal mapping, alpha modes) come from Materials/Material.
#define LOCAL_LIGHT_SHADOWS      // the aircraft in its own lamps' and the floodlights' shadow maps
#include "../Core/Common.hlsli"
#include "../Core/Frame.hlsli"
#include "../Atmosphere/SkyDecl.hlsli"
#include "../Atmosphere/CloudShadowDecl.hlsli"
#include "../Lighting/LightingDecl.hlsli"
#include "../Materials/MaterialDecl.hlsli"

static const uint MaxBones = 32;   // ModelRenderer.MaxBones

// Vertex stage: transforms and skin palettes.
cbuffer ModelVertexConstants : register(b0)
{
    float4x4 World;                  // model space → camera-relative render space
    float4x4 ViewProj;               // camera-relative render space → clip
    float4x4 Bones[MaxBones];        // skin palette, model space (inverse bind · joint world)
    float4x4 ShadowViewProj;         // camera-relative render space → light clip (sun shadow casters)
    // Motion vectors: the previous model → camera-relative transform (relative to the previous camera), the previous
    // skin palette and the previous unjittered ViewProj.
    float4x4 PrevWorld;
    float4x4 PrevViewProj;
    float4x4 PreviousBones[MaxBones];
};

// Batched rigid nodes (ModelRenderer.DrawBatches, research 14 E1 §3.2): every rigid primitive of a part that shares a
// material is one draw; each vertex names its node in the part's palette, a float texture read by the vertex stage
// (MonoGame's Vulkan effects allow one constant buffer per stage, which changes every draw): texels 3n..3n+2 of row 0 are
// the three affine columns of node n's transform into model space this frame, row 1 the previous frame's (motion
// vectors). Written once per part and frame. A hidden node has a zero transform (its triangles collapse).
static const uint MaxBatchNodes = 1024;   // ModelRenderer.MaxBatchNodes
Texture2D<float4> NodePalette : register(t0);
SamplerState NodePaletteSampler : register(s0) = sampler_state { Texture = (NodePalette); MinFilter = Point; MagFilter = Point; MipFilter = None; AddressU = Clamp; AddressV = Clamp; };

// Cockpit lamps by light ID (vertex attribute _LIGHTID; Engine/Graphics/Cockpit/CockpitLamps.cs), in AuxMap (t11) during
// the lit passes: rgb = luminance at full white, cd/m², a > 0.5 while the lamp shows. Light ID 0 is "not a lamp".
static const uint MaxLamps = 512;         // CockpitLamps.MaxLamps
static const float CabinMapSize = 64.0;   // CabinVisibility.MapSize: rows 1 to 64 of AuxMap in the lit passes
static const float AuxRows = 1.0 + CabinMapSize;

// Pixel stage: frame, sky, lighting, material.
cbuffer ModelPixelConstants : register(b0)
{
    FRAME_CONSTANTS
    SKY_CONSTANTS
    CLOUD_SHADOW_CONSTANTS
    LIGHTING_CONSTANTS
    LOCAL_SHADOW_CONSTANTS
    MATERIAL_CONSTANTS
    float2 ClipJitter;               // this frame's projection jitter, NDC (removed from the motion vectors)
    float InteriorPart;              // ModelPart.Interior: 0 outside the hull; 1 inside; 2 inside with the cabin map (CabinVisibility)
    float4 CabinSh[3];               // cosine-weighted visibility of the outdoors around a model-space normal, L2 SH; [2].y its mean, [2].z toward the sun
    float4 CabinFrame[3];            // render → model rotation rows (model component i = dot(CabinFrame[i].xyz, v))
};

// Sixteen pixel texture slots, all used: material 0–5 (ModelRenderer sets their sampler states), lighting 6–10, slot 11
// (AuxMap: the motion pass's scene depth, the lit passes' cockpit lamp states), local shadows 12, cloud shadow 13, sky
// tables 14–15. The vertex stage has its own slots (the batch palette, t0).
MATERIAL_RESOURCES
LIGHTING_RESOURCES(6, 7, 8, 9, 10, 15)
Texture2D<float4> AuxMap : register(t11);   // motion pass: HdrTargets.LinearDepth (view depth, m); lit passes: lamps (MaxLamps × 1)
SamplerState AuxMapSampler : register(s11) = sampler_state { Texture = (AuxMap); MinFilter = Point; MagFilter = Point; MipFilter = None; AddressU = Clamp; AddressV = Clamp; };
LOCAL_SHADOW_RESOURCES(12)
CLOUD_SHADOW_RESOURCES(13)
SKY_RESOURCES(14)

// ---- Cabin visibility (Graphics/Models/CabinVisibility): what an interior surface sees of the outdoors ----------------
#define CABIN_VISIBILITY
#include "../Lighting/Octahedral.hlsli"

float3 CabinDirection(float3 v)
{
    return normalize(float3(dot(CabinFrame[0].xyz, v), dot(CabinFrame[1].xyz, v), dot(CabinFrame[2].xyz, v)));
}

// One texel of the octahedral cabin map (rows 1 to 64 of AuxMap, point sampled).
float4 CabinTexel(float2 texel)
{
    texel = clamp(texel, 0.0, CabinMapSize - 1.0);
    return AuxMap.SampleLevel(AuxMapSampler, (texel + float2(0.5, 1.5)) / float2(MaxLamps, AuxRows), 0);
}

// Share of the specular lobe about render-space r that leaves through a window: the map's blur level for the roughness
// (cones of 2°, 8°, 25°), bilinear.
float CabinSpecularVisibility(float3 r, float roughness)
{
    // Rough surfaces read the 25° level, smooth across texels: one point sample.
    [branch] if (roughness >= 0.67)
        return CabinTexel(floor(OctEncode(CabinDirection(r)) * CabinMapSize)).z;
    float2 p = OctEncode(CabinDirection(r)) * CabinMapSize - 0.5;
    float2 f = frac(p);
    float2 i = floor(p);
    float4 a = lerp(CabinTexel(i), CabinTexel(i + float2(1, 0)), f.x);
    float4 b = lerp(CabinTexel(i + float2(0, 1)), CabinTexel(i + float2(1, 1)), f.x);
    float4 v = lerp(a, b, f.y);
    float level = saturate(roughness) * 3.0;
    return level < 1.0 ? lerp(v.x, v.y, level) : lerp(v.y, v.z, saturate(level - 1.0));
}

// Cosine-weighted share of the outdoors around render-space normal n, and the mean over the sphere.
float CabinDiffuseVisibility(float3 n)
{
    float3 m = CabinDirection(n);
    float v = CabinSh[0].x * 0.282095 + CabinSh[0].y * (0.488603 * m.y) + CabinSh[0].z * (0.488603 * m.z) + CabinSh[0].w * (0.488603 * m.x)
            + CabinSh[1].x * (1.092548 * m.x * m.y) + CabinSh[1].y * (1.092548 * m.y * m.z) + CabinSh[1].z * (0.315392 * (3.0 * m.z * m.z - 1.0))
            + CabinSh[1].w * (1.092548 * m.x * m.z) + CabinSh[2].x * (0.546274 * (m.x * m.x - m.y * m.y));
    return saturate(v);
}

float CabinMeanVisibility()
{
    return CabinSh[2].y;
}

// Share of the directions about the sun's (25°) that are windows: how much sunlight enters (ModelRenderer.ApplyCabin).
float CabinSunVisibility()
{
    return CabinSh[2].z;
}

// The map at the texel of render-space direction d, 8° level (one point sample: the lamps' coarse test).
float CabinCoarseVisibility(float3 d)
{
    return CabinTexel(floor(OctEncode(CabinDirection(d)) * CabinMapSize)).y;
}

#include "../Atmosphere/CloudShadow.hlsli"
#include "../Atmosphere/AerialPerspective.hlsli"
#include "../Lighting/Shading.hlsli"
#include "../Materials/Material.hlsli"

// Procedural geometry (ground, runway): position + normal only (VertexPositionNormalPacked).
struct VSFlat
{
    float4 Position : POSITION0;
    float3 Normal : NORMAL0;
};

// glTF meshes (VertexModel / VertexModelSkinned).
struct VSStatic
{
    float4 Position : POSITION0;
    float3 Normal : NORMAL0;
    float4 Tangent : TANGENT0;
    float2 Uv0 : TEXCOORD0;
    float2 Uv1 : TEXCOORD1;
};

struct VSSkinned
{
    float4 Position : POSITION0;
    float3 Normal : NORMAL0;
    float4 Tangent : TANGENT0;
    float2 Uv0 : TEXCOORD0;
    float2 Uv1 : TEXCOORD1;
    float4 Indices : BLENDINDICES0;
    float4 Weights : BLENDWEIGHT0;
};

// Depth-only passes (shadow casters, motion vectors) read only position and texture coordinates. Each vertex shader
// declares exactly the inputs it reads: the official MonoGame Vulkan runtime gives the i-th reflected attribute
// location i, so an unread input in the middle of a struct would shift every attribute after it (WingSim's runtime
// fork matches by semantic, monogame/runtime/README.md).
struct VSPositionUv
{
    float4 Position : POSITION0;
    float2 Uv0 : TEXCOORD0;
    float2 Uv1 : TEXCOORD1;
};

struct VSPositionUvSkinned
{
    float4 Position : POSITION0;
    float2 Uv0 : TEXCOORD0;
    float2 Uv1 : TEXCOORD1;
    float4 Indices : BLENDINDICES0;
    float4 Weights : BLENDWEIGHT0;
};

// Batched rigid nodes (VertexModelBatched): x = palette index of the node, y = light ID.
struct VSBatched
{
    float4 Position : POSITION0;
    float3 Normal : NORMAL0;
    float4 Tangent : TANGENT0;
    float2 Uv0 : TEXCOORD0;
    float2 Uv1 : TEXCOORD1;
    float2 NodeLight : TEXCOORD2;
};

struct VSPositionUvBatched
{
    float4 Position : POSITION0;
    float2 Uv0 : TEXCOORD0;
    float2 Uv1 : TEXCOORD1;
    float2 NodeLight : TEXCOORD2;
};

struct VSOut
{
    float4 Position : SV_Position;
    float3 WorldPos : TEXCOORD0;
    float3 Normal : TEXCOORD1;
    float Depth : TEXCOORD2;
    float4 Tangent : TEXCOORD3; // xyz render space, w = bitangent sign
    float4 Uv : TEXCOORD4;      // TEXCOORD_0, TEXCOORD_1
    nointerpolation float LightId : TEXCOORD5; // cockpit lamp (0 = none)
};

struct PSOut
{
    float4 Color : SV_Target0;
    float4 LinearDepth : SV_Target1;
    float Depth : SV_Depth;
};

struct PSOutColor
{
    float4 Color : SV_Target0;
    float Depth : SV_Depth;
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
    o.LightId = 0;
    return o;
}

// Column k (0..2) of a node's transform in the palette texture (row 0 this frame, row 1 the previous frame).
float4 NodeColumn(uint node, uint k, bool previous)
{
    float u = (3.0 * min(node, MaxBatchNodes - 1) + k + 0.5) / (3.0 * MaxBatchNodes);
    return NodePalette.SampleLevel(NodePaletteSampler, float2(u, previous ? 0.75 : 0.25), 0);
}

// Node → model transform of a batched vertex (this frame's palette, or the previous one for motion vectors).
float3 NodePoint(uint node, float3 p, bool previous)
{
    float4 q = float4(p, 1.0);
    return float3(dot(q, NodeColumn(node, 0, previous)), dot(q, NodeColumn(node, 1, previous)), dot(q, NodeColumn(node, 2, previous)));
}

float3 NodeVector(uint node, float3 v)
{
    return float3(dot(v, NodeColumn(node, 0, false).xyz), dot(v, NodeColumn(node, 1, false).xyz), dot(v, NodeColumn(node, 2, false).xyz));
}

float4 Lamp(float lightId)
{
    float u = (min(lightId, MaxLamps - 1.0) + 0.5) / MaxLamps;
    return AuxMap.SampleLevel(AuxMapSampler, float2(u, 0.5 / AuxRows), 0);
}

// A cockpit lamp shows only while its condition holds (lamp.a), as FlightGear's lamp selects swapped the geometry in
// and out; lit, it emits its texture's colour at the lamp's luminance.
void ClipLamp(float lightId)
{
    [branch] if (lightId > 0.5)
        clip(Lamp(lightId).a - 0.5);
}

void ApplyLamp(float lightId, inout Surface s)
{
    [branch] if (lightId > 0.5)
        s.Emissive += s.Albedo * Lamp(lightId).rgb;
}

// Linear blend skinning with this frame's palette (Bones) or the previous frame's (PreviousBones, motion vectors).
float4x4 SkinMatrix(float4 indices, float4 weights, bool previous)
{
    uint4 b = (uint4)indices;
    if (previous)
        return PreviousBones[b.x] * weights.x + PreviousBones[b.y] * weights.y + PreviousBones[b.z] * weights.z + PreviousBones[b.w] * weights.w;
    return Bones[b.x] * weights.x + Bones[b.y] * weights.y + Bones[b.z] * weights.z + Bones[b.w] * weights.w;
}

VSOut VS_Flat(VSFlat i)
{
    return Transform(i.Position, i.Normal, float4(1, 0, 0, 1), 0.0);
}

VSOut VS_Static(VSStatic i)
{
    return Transform(i.Position, i.Normal, i.Tangent, float4(i.Uv0, i.Uv1));
}

VSOut VS_Skinned(VSSkinned i)
{
    float4x4 skin = SkinMatrix(i.Indices, i.Weights, false);
    float3x3 skin3 = (float3x3)skin;
    return Transform(mul(i.Position, skin), mul(i.Normal, skin3), float4(mul(i.Tangent.xyz, skin3), i.Tangent.w), float4(i.Uv0, i.Uv1));
}

VSOut VS_Batched(VSBatched i)
{
    uint node = (uint)(i.NodeLight.x + 0.5);
    VSOut o = Transform(float4(NodePoint(node, i.Position.xyz, false), 1.0), NodeVector(node, i.Normal),
                        float4(NodeVector(node, i.Tangent.xyz), i.Tangent.w), float4(i.Uv0, i.Uv1));
    o.LightId = i.NodeLight.y;
    return o;
}

// Which side of a double-sided surface the camera sees: +1 front (the side the glTF vertex normal points to), −1 back:
// the true face normal from screen derivatives, turned towards the camera, compared with the interpolated vertex
// normal (which agrees with the winding in glTF). Independent of the rasteriser's winding state; needs uniform control
// flow (called first thing in the pixel shader).
float ViewerFace(float3 position, float3 vertexNormal)
{
    float3 faceNormal = cross(ddx(position), ddy(position));
    faceNormal = dot(faceNormal, position) > 0 ? -faceNormal : faceNormal; // towards the camera at the origin
    return dot(vertexNormal, faceNormal) < 0 ? -1.0 : 1.0;
}

// Clear coat (glTF KHR_materials_clearcoat; Burley 2012 / Filament): a thin dielectric layer (IOR 1.5, F0 = 0.04) with
// its own smooth GGX lobe over the base, on the interpolated normal. What the coat reflects no longer reaches the base,
// so the base is scaled by 1 − Fc: energy is conserved and a coated livery keeps its colour at normal incidence while it
// turns into a mirror of the sky and clouds towards grazing angles.
void AddClearCoat(float3 n, float3 v, float3 geometric, float a, float sunVisibility, inout ShadingResult r)
{
    float nv = max(dot(n, v), 1e-3);
    float roughness = ClearCoat.y;
    float2 dfg = EnvDfg(nv, roughness);
    float coatAlbedo = 0.04 * dfg.x + dfg.y;               // directional albedo of the coat (split sum)
    float fc = ClearCoat.x * (0.04 + 0.96 * pow(1.0 - nv, 5.0));
    // Sun and Moon through the coat (same visibility as the base).
    float3 coatDiffuse = 0, coatSpecular = 0;
    AddDirectLight(SunDirection, SunColor * sunVisibility, n, v, 0, 0.04, 0.0, a, coatDiffuse, coatSpecular);
    AddDirectLight(MoonDirection, MoonColor * sunVisibility, n, v, 0, 0.04, 0.0, a, coatDiffuse, coatSpecular);
    // Environment: sky, clouds and ground through the prefiltered IBL, with the base's horizon occlusion.
    float3 refl = reflect(-v, n);
    float horizon = saturate(1.0 + dot(refl, geometric));
    float3 env = IblSpecular(refl, roughness) * (coatAlbedo * horizon * horizon);
    float base = 1.0 - fc;
    r.Diffuse *= base;
    r.Specular = r.Specular * base + (coatSpecular + env) * ClearCoat.x;
}

// Hidden behind a surface the half-resolution depth pre-pass (the GTAO pre-pass, which draws the aircraft too) saw
// clearly nearer at all four surrounding samples. The lit pass writes SV_Depth (logarithmic depth), so the GPU cannot
// reject hidden fragments before shading them: on the A320 flight deck every layer behind the panels (structure, the
// shell, the backs of instruments) was lit in full, 8.6 ms at 1920×1002 on the GTX 1050 Ti. A fragment more than 3 %
// + 3 cm behind the farthest of the four samples is discarded before the lighting. Silhouettes and gaps keep a far
// sample among the four, so they are never culled.
bool ModelHiddenByPrepass(float3 rel, float depth)
{
    [branch] if (AoEnabled < 0.1)
        return false;
    float2 t = ScreenUv(rel) * AoParams.xy - 0.5;
    float2 base = (floor(t) + 0.5) * AoParams.zw;
    float d00 = AoMap.SampleLevel(AoSampler, base, 0).y;
    float d10 = AoMap.SampleLevel(AoSampler, base + float2(AoParams.z, 0.0), 0).y;
    float d01 = AoMap.SampleLevel(AoSampler, base + float2(0.0, AoParams.w), 0).y;
    float d11 = AoMap.SampleLevel(AoSampler, base + AoParams.zw, 0).y;
    return depth > max(max(d00, d10), max(d01, d11)) * 1.03 + 0.03;
}

PSOut PS_Lit(VSOut i)
{
    float face = ViewerFace(i.WorldPos, i.Normal);
    float3 v = normalize(-i.WorldPos); // camera at the origin
    Surface s = SampleSurface(i.Uv, i.Normal, i.Tangent, v, face);
    AlphaTest(s.Alpha);
    ClipLamp(i.LightId);
    ApplyLamp(i.LightId, s);
    // Geometric normal on the same side as the shading normal (SampleSurface already flipped double-sided backs).
    float3 geometric = normalize(i.Normal);
    geometric = dot(geometric, s.Normal) < 0 ? -geometric : geometric;
    SurfaceLighting lighting = MakeSurfaceLighting(i.WorldPos, geometric, i.Depth);
    lighting.Occlusion = s.Occlusion;
    lighting.Interior = InteriorPart > 0.5;
    lighting.Cabin = InteriorPart > 1.5;
    // Coat normal and its specular AA (screen derivatives in uniform control flow).
    float3 coatNormal = normalize(i.Normal) * (DoubleSided > 0.5 ? face : 1.0);
    float coatAlpha = SpecularAntiAliasedAlpha(coatNormal, max(ClearCoat.y * ClearCoat.y, 0.002));
    float baseAlpha = SpecularAntiAliasedAlpha(s.Normal, max(s.Roughness * s.Roughness, 0.002));
    // Every screen-space derivative is taken above (uniform control flow); the lighting below has none.
    [branch] if (ModelHiddenByPrepass(i.WorldPos, i.Depth))
        discard;
    ShadingResult r = ShadeSurfaceWithAlpha(s.Albedo, s.Metallic, s.Roughness, baseAlpha, s.Normal, v, lighting);
    [branch] if (ClearCoat.x > 0.0 && LightingDebug < 0.5)
        AddClearCoat(coatNormal, v, geometric, coatAlpha, r.SunVisibility, r);
    float3 hdr = ApplyAtmosphere(DebugAerialPerspectiveInput(r.Diffuse + r.Specular + s.Emissive * PreExposure), i.WorldPos);

    PSOut o;
    o.Color = float4(hdr, 1.0);
    o.LinearDepth = float4(i.Depth, 0, 0, 1);
    o.Depth = LogDepth(i.Depth);
    return o;
}

// Glass, premultiplied ("over" with One / InverseSourceAlpha): the reflection is not attenuated by the coverage, and
// coverage grows with Fresnel at grazing angles. BaseColor.a is the opacity of the tinted pane (the unmodelled dark
// interior behind it); transmission = 1 − a. glTF BLEND materials land here with their textures.
// Weather on the glass (rain film, droplets, ice, fog on the inner face): the hook of workstreams C (icing) and weather,
// which will change the surface (roughness, coverage, a water layer's own Fresnel term) from their inputs. Today a
// pass-through: clean or dirty glass only (the roughness map of tools/blender/fgconvert/stage_glass.py).
void ApplyGlassWeather(inout Surface s, float3 worldPos)
{
}

PSOutColor PS_Glass(VSOut i)
{
    float3 v = normalize(-i.WorldPos);
    // Panes are often single-sided sheets seen from both sides: face the geometric normal to the viewer.
    float face = dot(i.Normal, v) < 0 ? -1.0 : 1.0;
    Surface s = SampleSurface(i.Uv, i.Normal * face, i.Tangent, v, 1.0);
    ApplyGlassWeather(s, i.WorldPos);
    ClipLamp(i.LightId);
    ApplyLamp(i.LightId, s);
    SurfaceLighting lighting = MakeSurfaceLighting(i.WorldPos, normalize(i.Normal) * face, i.Depth);
    lighting.Occlusion = s.Occlusion;
    lighting.ScreenSpace = false; // the AO pre-pass only sees opaque geometry
    // A pane seen from its back is seen from inside the hull: the lamps outside light its other face.
    lighting.Interior = InteriorPart > 0.5 || face < 0.0;
    lighting.Cabin = InteriorPart > 1.5 || (face < 0.0 && CabinMeanVisibility() > 0.0);
    ShadingResult r = ShadeSurface(s.Albedo, 0.0, s.Roughness, s.Normal, v, lighting);
    float opacity = s.Alpha;
    float fresnel = saturate(Luminance(r.EnvFresnel));
    float coverage = 1.0 - (1.0 - opacity) * (1.0 - fresnel);
    float3 premultiplied = r.Diffuse * opacity + r.Specular + s.Emissive * PreExposure;

    // Aerial perspective on a premultiplied colour: attenuate, then add the in-scatter for the covered part.
    float3 fogged = ApplyAtmosphere(premultiplied / max(coverage, 1e-4), i.WorldPos) * coverage;

    PSOutColor o;
    o.Color = float4(fogged, coverage);
    o.Depth = LogDepth(i.Depth);
    return o;
}

// ---- Shadow casters and the depth/normal pre-pass -----------------------------------------------------------------
struct CasterVSOut
{
    float4 Position : SV_Position;
    float Depth : TEXCOORD0;
    float4 Uv : TEXCOORD1;   // alpha-tested (MASK) materials cast cut-out shadows
};

CasterVSOut CasterTransform(float4 modelPos, float4 uv)
{
    CasterVSOut o;
    o.Position = mul(mul(modelPos, World), ShadowViewProj);
    o.Depth = o.Position.z;
    o.Uv = uv;
    return o;
}

CasterVSOut VS_CasterStatic(VSPositionUv i)
{
    return CasterTransform(i.Position, float4(i.Uv0, i.Uv1));
}

CasterVSOut VS_CasterSkinned(VSPositionUvSkinned i)
{
    return CasterTransform(mul(i.Position, SkinMatrix(i.Indices, i.Weights, false)), float4(i.Uv0, i.Uv1));
}

CasterVSOut VS_CasterBatched(VSPositionUvBatched i)
{
    return CasterTransform(float4(NodePoint((uint)(i.NodeLight.x + 0.5), i.Position.xyz, false), 1.0), float4(i.Uv0, i.Uv1));
}

float4 PS_Caster(CasterVSOut i) : SV_Target0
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
    ClipLamp(i.LightId);
    return MakePrepassOutput(i.Depth, i.Normal);
}

PrepassOutput PS_PrepassFlat(VSOut i)
{
    return MakePrepassOutput(i.Depth, i.Normal);
}

// ---- Motion vectors (temporal anti-aliasing) ----------------------------------------------------------------------
// Moving objects (the aircraft) are drawn again after the opaque pass into the motion target (RG16F with its own depth
// buffer, HdrTargets.Motion): UV now − UV in the previous frame, both without the TAA jitter. The previous position uses
// the previous model → camera-relative transform (relative to the previous camera) and the previous skin palette;
// static geometry gets its motion from depth in PostTemporal instead. A fragment hidden by other scene geometry is
// rejected against the scene's linear depth, so it never touches the HDR targets.
struct MotionVSOut
{
    float4 Position : SV_Position;
    float4 Current : TEXCOORD0;    // jittered clip position (= Position)
    float4 Previous : TEXCOORD1;   // previous clip position, unjittered
    float Depth : TEXCOORD2;
    float4 Uv : TEXCOORD3;         // alpha-tested (MASK) materials keep their cut-out
};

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

MotionVSOut VS_MotionStatic(VSPositionUv i)
{
    return MotionTransform(i.Position, i.Position, float4(i.Uv0, i.Uv1));
}

MotionVSOut VS_MotionSkinned(VSPositionUvSkinned i)
{
    float4 p = float4(i.Position.xyz, 1.0);
    return MotionTransform(mul(p, SkinMatrix(i.Indices, i.Weights, false)), mul(p, SkinMatrix(i.Indices, i.Weights, true)),
                           float4(i.Uv0, i.Uv1));
}

MotionVSOut VS_MotionBatched(VSPositionUvBatched i)
{
    uint node = (uint)(i.NodeLight.x + 0.5);
    return MotionTransform(float4(NodePoint(node, i.Position.xyz, false), 1.0), float4(NodePoint(node, i.Position.xyz, true), 1.0),
                           float4(i.Uv0, i.Uv1));
}

float4 PS_Motion(MotionVSOut i) : SV_Target0
{
    if (AlphaCutoff >= 0)
        AlphaTest(SampleBaseColor(i.Uv).a);
    float2 ndc = i.Current.xy / i.Current.w; // jittered, like the scene's raster
    // Hidden by other geometry (terrain, buildings): the scene is nearer than this surface.
    float sceneDepth = AuxMap.SampleLevel(AuxMapSampler, ndc * float2(0.5, -0.5) + 0.5, 0).r;
    clip(sceneDepth * 1.01 + 0.05 - i.Depth);
    float2 current = ndc - ClipJitter;
    // Behind the previous camera: no usable history, send the lookup off-screen.
    float2 previous = i.Previous.w > 1e-4 ? i.Previous.xy / i.Previous.w : current - 4.0;
    return float4((current - previous) * float2(0.5, -0.5), 0, 1);
}

#define MODEL_TECHNIQUE(name, vs, ps) technique name { pass P0 { VertexShader = compile vs_6_0 vs(); PixelShader = compile ps_6_0 ps(); } }
MODEL_TECHNIQUE(ShadowCasterStatic, VS_CasterStatic, PS_Caster)
MODEL_TECHNIQUE(ShadowCasterSkinned, VS_CasterSkinned, PS_Caster)
MODEL_TECHNIQUE(PrepassFlat, VS_Flat, PS_PrepassFlat)
MODEL_TECHNIQUE(PrepassStatic, VS_Static, PS_Prepass)
MODEL_TECHNIQUE(PrepassSkinned, VS_Skinned, PS_Prepass)
MODEL_TECHNIQUE(MotionStatic, VS_MotionStatic, PS_Motion)
MODEL_TECHNIQUE(MotionSkinned, VS_MotionSkinned, PS_Motion)
MODEL_TECHNIQUE(Flat, VS_Flat, PS_Lit)
MODEL_TECHNIQUE(Static, VS_Static, PS_Lit)
MODEL_TECHNIQUE(Skinned, VS_Skinned, PS_Lit)
MODEL_TECHNIQUE(GlassStatic, VS_Static, PS_Glass)
MODEL_TECHNIQUE(GlassSkinned, VS_Skinned, PS_Glass)
MODEL_TECHNIQUE(Batched, VS_Batched, PS_Lit)
MODEL_TECHNIQUE(GlassBatched, VS_Batched, PS_Glass)
MODEL_TECHNIQUE(PrepassBatched, VS_Batched, PS_Prepass)
MODEL_TECHNIQUE(ShadowCasterBatched, VS_CasterBatched, PS_Caster)
MODEL_TECHNIQUE(MotionBatched, VS_MotionBatched, PS_Motion)
