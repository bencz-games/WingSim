// Lens flare of the external ("spotter") cameras. Sun visibility is measured on the GPU by sampling the
// HDR scene over the solar disc: anything drawn in front of it (aircraft, terrain, clouds composited
// before this pass) lowers the visible fraction. The result lives in a 1×1 target that is blended over
// time (no CPU read-back, no occlusion-query latency). Ghosts and the glare sprite read it in the pixel
// shader, and their intensity follows the extincted sun (E_sun · T · PreExposure), so they vanish at
// night, in haze and behind clouds.
#include "Post.fxh"

texture Scene;
sampler SceneSampler = sampler_state
{
    Texture = <Scene>;
    MinFilter = Point; MagFilter = Point; MipFilter = None;
    AddressU = Clamp; AddressV = Clamp;
};

texture Visibility;
sampler VisibilitySampler = sampler_state
{
    Texture = <Visibility>;
    MinFilter = Point; MagFilter = Point; MipFilter = None;
    AddressU = Clamp; AddressV = Clamp;
};

float2 SunUv;            // sun centre on screen (0..1, y down)
float2 SunRadiusUv;      // disc radius in uv units (x, y)
float Threshold;         // pre-exposed luminance that counts as "sun visible"
float OnScreen;          // 0 when the sun is behind the camera
float BlendAlpha;        // temporal smoothing weight of this frame

static const float2 DiscSamples[12] =
{
    float2(0.0, 0.0), float2(0.5, 0.0), float2(-0.5, 0.0), float2(0.0, 0.5), float2(0.0, -0.5),
    float2(0.35, 0.35), float2(-0.35, 0.35), float2(0.35, -0.35), float2(-0.35, -0.35),
    float2(0.6, 0.2), float2(-0.2, 0.6), float2(-0.6, -0.2)
};

float4 PS_Visibility(PostVSOut i) : COLOR0
{
    float visible = 0.0;
    [unroll]
    for (int k = 0; k < 12; k++)
    {
        float2 uv = SunUv + DiscSamples[k] * SunRadiusUv;
        float inside = all(uv == saturate(uv)) ? 1.0 : 0.0;
        float L = Luminance(tex2Dlod(SceneSampler, float4(uv, 0, 0)).rgb);
        visible += (L >= Threshold ? 1.0 : 0.0) * inside;
    }
    float v = visible / 12.0 * OnScreen;
    return float4(v, v, v, BlendAlpha);
}

// ---- Flare sprites --------------------------------------------------------------------------------
struct FlareIn
{
    float4 Position : POSITION0;  // clip xy
    float4 Local    : TEXCOORD0;  // xy: quad coordinate (−1..1), z: shape, w: unused
    float4 Tint     : TEXCOORD1;  // rgb: fraction of FlareScale, per sprite
};

struct FlareOut
{
    float4 Position : POSITION0;
    float4 Local    : TEXCOORD0;
    float3 Tint     : TEXCOORD1;
};

float3 FlareScale;   // E_sun · T · PreExposure (lux), common to all sprites

FlareOut VS_Flare(FlareIn i)
{
    FlareOut o;
    o.Position = float4(i.Position.xy, 0.0, 1.0);
    o.Local = i.Local;
    o.Tint = i.Tint.rgb;
    return o;
}

float4 PS_Flare(FlareOut i) : COLOR0
{
    float vis = tex2Dlod(VisibilitySampler, float4(0.5, 0.5, 0, 0)).r;
    float2 p = i.Local.xy;
    float r = length(p);
    float shape;
    if (i.Local.z < 0.5)
    {
        // Soft aperture ghost (iris image).
        shape = smoothstep(1.0, 0.8, r) * (0.6 + 0.4 * r * r);
    }
    else if (i.Local.z < 1.5)
    {
        // Ring ghost.
        shape = smoothstep(0.15, 0.0, abs(r - 0.85)) * 0.8;
    }
    else if (i.Local.z < 2.5)
    {
        // Hexagonal ghost (six-blade aperture).
        float2 q = abs(p);
        float hex = max(q.x * 0.866025 + q.y * 0.5, q.y);
        shape = smoothstep(1.0, 0.9, hex) * 0.7;
    }
    else
    {
        // Glare around the sun: veiling halo plus a six-spike diffraction star.
        float angle = atan2(p.y, p.x);
        float spikes = pow(abs(cos(angle * 3.0)), 60.0) * saturate(1.0 - r);
        float halo = exp(-r * 6.0);
        shape = (halo * 0.6 + spikes * 0.8) * saturate(1.0 - r);
    }
    return float4(FlareScale * i.Tint * shape * vis, 1.0);
}

technique Visibility
{
    pass P0
    {
        VertexShader = compile VS_SHADERMODEL VS_FullScreen();
        PixelShader = compile PS_SHADERMODEL PS_Visibility();
    }
}

technique Flare
{
    pass P0
    {
        VertexShader = compile VS_SHADERMODEL VS_Flare();
        PixelShader = compile PS_SHADERMODEL PS_Flare();
    }
}
