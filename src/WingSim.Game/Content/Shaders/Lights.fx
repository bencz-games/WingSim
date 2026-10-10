// Light sources as the eye sees them (Graphics/Lights/LightSpriteRenderer.cs): one camera-facing quad per
// lamp, additive, depth-tested per pixel against the scene's linear depth. They are drawn after the AA
// resolve with the unjittered projection (an analytic, band-limited splat needs no TAA, and a flashing
// strobe must not leave history behind), so the test reads the depth texture instead of a depth buffer. The
// kernel is a flat lens disc with a Gaussian point-spread edge, normalised on the CPU so the sprite
// delivers exactly the lamp's illuminance at the eye (I·T/d², pre-exposed): a point at 10 NM, a glowing
// lens of the right luminance up close. Glare comes from the bloom.
#include "Common.fxh"

float4x4 ViewProj;    // camera-relative render space -> clip (unjittered)
float2 ScreenSize;    // pixels

texture SceneDepth;   // linear view depth of the scene, metres (HdrTargets.LinearDepth)
sampler SceneDepthSampler = sampler_state
{
    Texture = <SceneDepth>;
    MinFilter = Point; MagFilter = Point; MipFilter = None;
    AddressU = Clamp; AddressV = Clamp;
};

struct VSIn
{
    float4 Position : POSITION0;   // camera-relative lens position (pulled towards the eye)
    float2 Corner   : TEXCOORD0;   // ±1
    float4 Shape    : TEXCOORD1;   // x disc radius (px), y Gaussian sigma (px), z quad half size (px), w 1 / kernel area (px⁻²)
    float4 Colour   : TEXCOORD2;   // rgb pre-exposed illuminance / pixel solid angle
};

struct VSOut
{
    float4 Position : POSITION0;
    float2 Offset   : TEXCOORD0;   // pixels from the centre
    float4 Shape    : TEXCOORD1;
    float3 Colour   : TEXCOORD2;
    float  Depth    : TEXCOORD3;   // view depth, m
    float3 Screen   : TEXCOORD4;   // clip x, y, w (screen position for the depth test)
};

VSOut VS_Sprite(VSIn i)
{
    VSOut o;
    float4 clip = mul(float4(i.Position.xyz, 1.0), ViewProj);
    clip.xy += i.Corner * i.Shape.z * 2.0 / ScreenSize * clip.w;
    o.Position = clip;
    o.Offset = i.Corner * i.Shape.z;
    o.Shape = i.Shape;
    o.Colour = i.Colour.rgb;
    o.Depth = clip.w;
    o.Screen = clip.xyw;
    return o;
}

float4 PS_Sprite(VSOut i) : COLOR0
{
    float2 uv = i.Screen.xy / i.Screen.z * float2(0.5, -0.5) + 0.5;
    clip(tex2Dlod(SceneDepthSampler, float4(uv, 0, 0)).r - i.Depth);
    float edge = max(length(i.Offset) - i.Shape.x, 0.0);
    float kernel = exp(-edge * edge / (2.0 * i.Shape.y * i.Shape.y));
    return float4(min(i.Colour * (kernel * i.Shape.w), 60000.0), 1.0);
}

technique Sprites
{
    pass P0
    {
        VertexShader = compile VS_SHADERMODEL VS_Sprite();
        PixelShader = compile PS_SHADERMODEL PS_Sprite();
    }
}
