// Light sources as the eye sees them (Graphics/Lights/LightSpriteRenderer.cs): one camera-facing quad per
// lamp, additive, drawn after the AA resolve with the unjittered projection (an analytic, band-limited splat
// needs no TAA, and a flashing strobe must not leave history behind). Each sprite delivers exactly the lamp's
// illuminance at the eye (I·T/d², pre-exposed), split by the eye's point-spread function (Glare.fxh):
//  - the sharp image (the light not in the halo): a flat lens disc with a Gaussian point-spread edge, so a
//    point at 10 NM and a glowing lens of the right luminance up close; hidden per pixel by the scene depth;
//  - the halo (angular shape of the CIE 146:2002 disability glare, 10/θ³ + 5/θ²; full strength for the eye,
//    a lens's 2 % for the camera: GlareScale), faded to zero where it falls below
//    GlareThreshold of display white at the current exposure (the adapted EV100, read here: MojoShader has no
//    vertex texture fetch, so the quad is sized on the CPU for a bounding exposure and the pixel shader fades
//    within it). The glare forms in the eye, so it is hidden only as far as the lens itself is (five depth
//    taps over the lens), not by what lies in front of the halo.
#include "Common.fxh"
#include "Glare.fxh"

float4x4 ViewProj;    // camera-relative render space -> clip (unjittered)
float2 ScreenSize;    // pixels
float PixelAngle;     // rad per pixel
float PixelSolidAngle; // sr per pixel
float ExposureBias;   // user exposure compensation, stops (PostFinal)
float GlareScale;     // share of the CIE 146 halo drawn: 1 = eye, ≈ 0.07 = camera lens (LightSpriteMath.GlareScale)

texture SceneDepth;   // linear view depth of the scene, metres (HdrTargets.LinearDepth)
sampler SceneDepthSampler = sampler_state
{
    Texture = <SceneDepth>;
    MinFilter = Point; MagFilter = Point; MipFilter = None;
    AddressU = Clamp; AddressV = Clamp;
};

texture AdaptedEv;    // 1×1 R32F: the auto exposure's adapted EV100 (PostExposure.fx), last frame
sampler AdaptedEvSampler = sampler_state
{
    Texture = <AdaptedEv>;
    MinFilter = Point; MagFilter = Point; MipFilter = None;
    AddressU = Clamp; AddressV = Clamp;
};

static const float GlareThreshold = 0.001;   // display white: where the halo fades out (LightSpriteMath.GlareThreshold)

struct VSIn
{
    float4 Position : POSITION0;   // camera-relative lens position (pulled towards the eye)
    float2 Corner   : TEXCOORD0;   // ±1
    float4 Shape    : TEXCOORD1;   // x disc radius (px), y Gaussian sigma (px), z quad half size (px), w core share / kernel area (px⁻²)
    float4 Colour   : TEXCOORD2;   // rgb pre-exposed illuminance / pixel solid angle
};

struct VSOut
{
    float4 Position : POSITION0;
    float2 Offset   : TEXCOORD0;   // pixels from the centre
    float4 Shape    : TEXCOORD1;
    float3 Colour   : TEXCOORD2;
    float4 Centre   : TEXCOORD3;   // xy lens centre uv, z view depth (m), w lens reach (px) for the glare's visibility taps
    float3 Screen   : TEXCOORD4;   // clip x, y, w (screen position for the depth test)
};

// Exposure compensation curve of PostFinal.fx / Photometry.ExposureCompensation.
float NightCompensation(float ev)
{
    float below = 10.0 - ev;
    float stops = below <= 4.0 ? 0.25 * below : 1.0 + 0.15 * (below - 4.0);
    return -clamp(stops, 0.0, 2.5);
}

float LensVisible(float2 uv, float depth)
{
    return tex2Dlod(SceneDepthSampler, float4(uv, 0, 0)).r >= depth ? 1.0 : 0.0;
}

VSOut VS_Sprite(VSIn i)
{
    VSOut o;
    float4 clip = mul(float4(i.Position.xyz, 1.0), ViewProj);
    o.Centre = float4(clip.xy / clip.w * float2(0.5, -0.5) + 0.5, clip.w, i.Shape.x + 0.75);
    clip.xy += i.Corner * i.Shape.z * 2.0 / ScreenSize * clip.w;
    o.Position = clip;
    o.Offset = i.Corner * i.Shape.z;
    o.Shape = i.Shape;
    o.Colour = i.Colour.rgb;
    o.Screen = clip.xyw;
    return o;
}

float4 PS_Sprite(VSOut i) : COLOR0
{
    float r = length(i.Offset);
    float depth = i.Centre.z;
    // Sharp image: hidden per pixel by anything nearer than the lens.
    float2 uv = i.Screen.xy / i.Screen.z * float2(0.5, -0.5) + 0.5;
    float edge = max(r - i.Shape.x, 0.0);
    float core = exp(-edge * edge / (2.0 * i.Shape.y * i.Shape.y)) * i.Shape.w * LensVisible(uv, depth);

    // Glare: its reach at the current display exposure (white = 1), within the quad the CPU sized.
    float ev = tex2Dlod(AdaptedEvSampler, float4(0.5, 0.5, 0, 0)).r;
    float display = exp2(NightCompensation(ev) + ExposureBias) * 1.2566371 / (exp2(ev) * PreExposure);
    float e = dot(i.Colour, float3(0.2126, 0.7152, 0.0722)) * PixelSolidAngle * display * GlareScale;
    float reach = min(GlareRadius(e, GlareThreshold) / (PixelAngle * 57.29578), i.Shape.z);
    float fade = saturate(1.0 - r * r / max(reach * reach, 1e-4));
    float halo = 0.0;
    [branch] if (fade > 0.0 && reach > 1.5)
    {
        float2 texel = i.Centre.w / ScreenSize;
        float visible = 0.2 * (LensVisible(i.Centre.xy, depth) + LensVisible(i.Centre.xy + float2(texel.x, 0), depth)
                      + LensVisible(i.Centre.xy - float2(texel.x, 0), depth) + LensVisible(i.Centre.xy + float2(0, texel.y), depth)
                      + LensVisible(i.Centre.xy - float2(0, texel.y), depth));
        halo = GlareScale * GlarePsf(r * PixelAngle * 57.29578) * PixelSolidAngle * fade * fade * visible;
    }
    return float4(min(i.Colour * (core + halo), 60000.0), 1.0);
}

technique Sprites
{
    pass P0
    {
        VertexShader = compile VS_SHADERMODEL VS_Sprite();
        PixelShader = compile PS_SHADERMODEL PS_Sprite();
    }
}
