// Light sources as the eye sees them (Engine/Graphics/Lights/LightSpriteRenderer.cs): one camera-facing quad per lamp,
// additive, drawn after the AA resolve with the unjittered projection (an analytic, band-limited splat needs no TAA,
// and a flashing strobe must not leave history behind). Each sprite delivers exactly the lamp's illuminance at the eye
// (I·T/d², pre-exposed), split by the eye's point-spread function (Lighting/Glare):
//  - the sharp image (the light not in the halo): a flat lens disc with a Gaussian point-spread edge, so a point at
//    10 NM and a glowing lens of the right luminance up close;
//  - the halo (CIE 146:2002 disability glare; full strength for the eye, a lens's share for the camera: GlareScale),
//    faded to zero where it falls below GlareThreshold of display white at the adapted exposure.
// Both are hidden as much as the lens is: the lamp's occlusion history (Lighting/LampVisibility), measured by the
// Visibility technique each frame against the jittered scene depth and averaged over the jitter cycle, so a lamp beside
// a silhouette neither blinks nor pops. The glare forms in the eye, so it follows the lens's visibility, not what lies in
// front of the halo.
// The adapted exposure is read once per sprite in the vertex shader; the quad keeps the size the CPU gave it for a
// bounding exposure (it also has to hold the lens's point-spread tail).
#include "../Core/Common.hlsli"
#include "../Core/Frame.hlsli"
#include "../Lighting/Glare.hlsli"
#include "../Lighting/LampVisibilityDecl.hlsli"

// One cbuffer, read by both stages.
cbuffer LightsConstants : register(b0)
{
    FRAME_CONSTANTS
    float4x4 ViewProj;       // camera-relative render space → clip (unjittered)
    float2 ScreenSize;       // pixels of the target drawn into
    float PixelAngle;        // rad per target pixel
    float PixelSolidAngle;   // sr per target pixel
    float ExposureBias;      // user exposure compensation, stops (PostFinal)
    float GlareScale;        // share of the CIE 146 halo drawn: 1 = eye, ≈ 0.07 = camera lens (LightSpriteMath.GlareScale)
    LAMP_VISIBILITY_CONSTANTS
};


// 1×1 R32F: the auto exposure's adapted EV100 (PostExposure), last frame. Read by the vertex shader.
Texture2D<float4> AdaptedEv : register(t0);
SamplerState AdaptedEvSampler : register(s0) = sampler_state { Texture = (AdaptedEv); MinFilter = Point; MagFilter = Point; MipFilter = None; AddressU = Clamp; AddressV = Clamp; };
// Linear view depth of the scene, m (HdrTargets.LinearDepth), rasterised with the TAA jitter.
Texture2D<float4> SceneDepth : register(t1);
SamplerState SceneDepthSampler : register(s1) = sampler_state { Texture = (SceneDepth); MinFilter = Point; MagFilter = Point; MipFilter = None; AddressU = Clamp; AddressV = Clamp; };
LAMP_VISIBILITY_RESOURCES(2)

#include "../Lighting/LampVisibility.hlsli"

static const float GlareThreshold = 0.001;   // display white: where the halo fades out (LightSpriteMath.GlareThreshold)

struct SpriteIn
{
    float4 Position : POSITION0;   // camera-relative lens position (pulled towards the eye)
    float2 Corner : TEXCOORD0;     // ±1
    float4 Shape : TEXCOORD1;      // x disc radius (px), y Gaussian sigma (px), z quad half size (px), w core share / kernel area (px⁻²)
    float4 Colour : TEXCOORD2;     // rgb pre-exposed illuminance / pixel solid angle, a the lamp's slot in the occlusion history
};

struct SpriteOut
{
    float4 Position : SV_Position;
    float2 Offset : TEXCOORD0;                     // pixels from the centre
    nointerpolation float4 Shape : TEXCOORD1;      // disc radius, sigma, core share / kernel area, view depth (m)
    nointerpolation float3 Colour : TEXCOORD2;
    nointerpolation float4 Centre : TEXCOORD3;     // xy lens centre (target px), zw occlusion (LampHistoryRead: mean, this frame)
    nointerpolation float Reach : TEXCOORD4;       // halo radius at the adapted exposure, px (≤ 1.5: none)
};

// Exposure compensation curve of PostFinal / Photometry.ExposureCompensation.
float NightCompensation(float ev)
{
    float below = 10.0 - ev;
    float stops = below <= 4.0 ? 0.25 * below : 1.0 + 0.15 * (below - 4.0);
    return -clamp(stops, 0.0, 2.5);
}

// Lens centre in target pixels (y down) and view depth.
float3 LensCentre(float3 position)
{
    float4 clip = mul(float4(position, 1.0), ViewProj);
    return float3((clip.xy / clip.w * float2(0.5, -0.5) + 0.5) * ScreenSize, clip.w);
}

SpriteOut VS_Sprite(SpriteIn i)
{
    SpriteOut o;
    float4 clip = mul(float4(i.Position.xyz, 1.0), ViewProj);
    o.Centre = float4((clip.xy / clip.w * float2(0.5, -0.5) + 0.5) * ScreenSize, LampHistoryRead(LampHistoryAt(i.Colour.a)));
    clip.xy += i.Corner * i.Shape.z * 2.0 / ScreenSize * clip.w;
    o.Position = clip;
    o.Offset = i.Corner * i.Shape.z;
    o.Shape = float4(i.Shape.xyw, clip.w);
    o.Colour = i.Colour.rgb;
    // The halo's reach at the current display exposure (white = 1), within the quad the CPU sized.
    float ev = AdaptedEv.SampleLevel(AdaptedEvSampler, float2(0.5, 0.5), 0).r;
    float display = exp2(NightCompensation(ev) + ExposureBias) * 1.2566371 / (exp2(ev) * PreExposure);
    float e = Luminance(i.Colour.rgb) * PixelSolidAngle * display * GlareScale;
    o.Reach = min(GlareRadius(e, GlareThreshold) / (PixelAngle * DegreesPerRadian), i.Shape.z);
    return o;
}

float4 PS_Sprite(SpriteOut i) : SV_Target0
{
    float r = length(i.Offset);
    // Sharp image: the lens's visibility (mean over the jitter cycle), shaped per pixel when the lens covers pixels.
    float visible = LampDrawnVisibility(SceneDepth, SceneDepthSampler, i.Centre.zw, i.Centre.xy, i.Offset, i.Shape.x, i.Shape.w);
    float core = LampKernel(r, i.Shape.x, i.Shape.y) * i.Shape.z * visible;

    float fade = saturate(1.0 - r * r / max(i.Reach * i.Reach, 1e-4));
    float halo = 0.0;
    [branch] if (fade > 0.0 && i.Reach > 1.5)
        halo = GlareScale * GlarePsf(r * PixelAngle * DegreesPerRadian) * PixelSolidAngle * fade * fade * i.Centre.z;
    return float4(min(i.Colour * (core + halo), HdrCap), 1.0);
}

// ---- Occlusion history (Lighting/LampVisibility): one texel per lamp, LampHistory = the previous frame's atlas --------
struct VisibilityOut
{
    float4 Position : SV_Position;
    nointerpolation float4 Lens : TEXCOORD0;   // xy centre (target px), z disc radius (px), w sigma (px)
    nointerpolation float2 Lamp : TEXCOORD1;   // x view depth (m), y slot
};

VisibilityOut VS_Visibility(SpriteIn i)
{
    VisibilityOut o;
    float3 centre = LensCentre(i.Position.xyz);
    o.Position = LampSlotPosition(i.Colour.a, i.Corner);
    o.Lens = float4(centre.xy, i.Shape.xy);
    o.Lamp = float2(centre.z, i.Colour.a);
    return o;
}

float4 PS_Visibility(VisibilityOut i) : SV_Target0
{
    // The lens is pulled towards the eye off its housing: anything nearer than it hides it.
    float now = LampFootprintVisibility(SceneDepth, SceneDepthSampler, i.Lens.xy, i.Lens.z, i.Lens.w, i.Lamp.x);
    return LampHistoryUpdate(LampHistoryAt(i.Lamp.y), now);
}

technique Sprites { pass P0 { VertexShader = compile vs_6_0 VS_Sprite(); PixelShader = compile ps_6_0 PS_Sprite(); } }
technique Visibility { pass P0 { VertexShader = compile vs_6_0 VS_Visibility(); PixelShader = compile ps_6_0 PS_Visibility(); } }
