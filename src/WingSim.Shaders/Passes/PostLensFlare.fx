// Lens flare of the external ("spotter") cameras. Sun visibility is measured on the GPU by sampling the HDR scene
// over the solar disc: anything drawn in front of it (aircraft, terrain, clouds composited before this pass) lowers
// the visible fraction. The result lives in a 1×1 target blended over time (no CPU read-back, no occlusion-query
// latency). Ghosts and the glare sprite read it in the pixel shader, and their intensity follows the extincted sun
// (E_sun · T · PreExposure), so they vanish at night, in haze and behind clouds.
#include "../Core/Common.hlsli"
#include "../Core/Fullscreen.hlsli"

cbuffer PostLensFlareConstants : register(b0)
{
    float2 SunUv;            // sun centre on screen (0..1, y down)
    float2 SunRadiusUv;      // disc radius in uv units (x, y)
    float Threshold;         // pre-exposed luminance that counts as "sun visible"
    float OnScreen;          // 0 when the sun is behind the camera
    float BlendAlpha;        // temporal smoothing weight of this frame
    float3 FlareScale;       // E_sun · T · PreExposure (lux), common to all sprites
};

Texture2D<float4> Scene : register(t0);
Texture2D<float4> Visibility : register(t1);
SamplerState SceneSampler : register(s0) = sampler_state { Texture = (Scene); MinFilter = Point; MagFilter = Point; MipFilter = None; AddressU = Clamp; AddressV = Clamp; };
SamplerState VisibilitySampler : register(s1) = sampler_state { Texture = (Visibility); MinFilter = Point; MagFilter = Point; MipFilter = None; AddressU = Clamp; AddressV = Clamp; };

static const float2 DiscSamples[12] =
{
    float2(0.0, 0.0), float2(0.5, 0.0), float2(-0.5, 0.0), float2(0.0, 0.5), float2(0.0, -0.5),
    float2(0.35, 0.35), float2(-0.35, 0.35), float2(0.35, -0.35), float2(-0.35, -0.35),
    float2(0.6, 0.2), float2(-0.2, 0.6), float2(-0.6, -0.2)
};

float4 PS_Visibility(FullscreenOut i) : SV_Target0
{
    uint visible = 0;
    [unroll] for (uint k = 0; k < 12; k++)
    {
        float2 uv = SunUv + DiscSamples[k] * SunRadiusUv;
        bool inside = all(uv == saturate(uv));
        float L = Luminance(Scene.SampleLevel(SceneSampler, uv, 0).rgb);
        visible += (inside && L >= Threshold) ? 1u : 0u;
    }
    float v = visible / 12.0 * OnScreen;
    return float4(v, v, v, BlendAlpha);
}

// ---- Flare sprites ------------------------------------------------------------------------------------------------
struct FlareIn
{
    float4 Position : POSITION0;  // clip xy
    float4 Local : TEXCOORD0;     // xy: quad coordinate (−1..1), z: shape, w: unused
    float4 Tint : TEXCOORD1;      // rgb: fraction of FlareScale, per sprite
};

struct FlareOut
{
    float4 Position : SV_Position;
    float2 Local : TEXCOORD0;
    nointerpolation uint Shape : TEXCOORD1;
    nointerpolation float3 Tint : TEXCOORD2;
};

FlareOut VS_Flare(FlareIn i)
{
    FlareOut o;
    o.Position = float4(i.Position.xy, 0.0, 1.0);
    o.Local = i.Local.xy;
    o.Shape = (uint)(i.Local.z + 0.5);
    o.Tint = i.Tint.rgb;
    return o;
}

float4 PS_Flare(FlareOut i) : SV_Target0
{
    float vis = Visibility.SampleLevel(VisibilitySampler, 0.5.xx, 0).r;
    float2 p = i.Local;
    float r = length(p);
    float shape;
    switch (i.Shape)
    {
        case 0:   // soft aperture ghost (iris image)
            shape = smoothstep(1.0, 0.8, r) * (0.6 + 0.4 * r * r);
            break;
        case 1:   // ring ghost
            shape = smoothstep(0.15, 0.0, abs(r - 0.85)) * 0.8;
            break;
        case 2:   // hexagonal ghost (six-blade aperture)
        {
            float2 q = abs(p);
            float hex = max(q.x * 0.866025 + q.y * 0.5, q.y);
            shape = smoothstep(1.0, 0.9, hex) * 0.7;
            break;
        }
        default:  // glare around the sun: veiling halo plus a six-spike diffraction star
        {
            float angle = atan2(p.y, p.x);
            float spikes = pow(abs(cos(angle * 3.0)), 60.0) * saturate(1.0 - r);
            float halo = exp(-r * 6.0);
            shape = (halo * 0.6 + spikes * 0.8) * saturate(1.0 - r);
            break;
        }
    }
    return float4(FlareScale * i.Tint * shape * vis, 1.0);
}

technique Visibility { pass P0 { VertexShader = compile vs_6_0 VS_Fullscreen(); PixelShader = compile ps_6_0 PS_Visibility(); } }
technique Flare { pass P0 { VertexShader = compile vs_6_0 VS_Flare(); PixelShader = compile ps_6_0 PS_Flare(); } }
