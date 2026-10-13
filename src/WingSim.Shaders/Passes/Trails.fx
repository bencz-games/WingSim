// Contrails and smoke (Engine/Graphics/Particles/TrailRenderer.cs): geometry expanded on the CPU (camera-facing ribbons
// for the trails, billboards for the puffs), lit here, drawn after the AA resolve with the unjittered projection and a
// manual depth test against the scene's linear depth. Premultiplied alpha.
//
// Both are thin participating media: a column of optical depth τ in front of the background scatters (1 − e^−τ)·S, S
// the single-scattering source. Ice crystals of a contrail scatter strongly forward (the trail glows white towards the
// sun, HG g ≈ 0.75); smoke is a darker, more isotropic aerosol with its own albedo.
#include "../Core/Common.hlsli"
#include "../Core/Frame.hlsli"

// One cbuffer, read by both stages.
cbuffer TrailConstants : register(b0)
{
    FRAME_CONSTANTS
    float4x4 ViewProj;   // camera-relative render space → clip (unjittered)
};

Texture2D<float4> SceneDepth : register(t0);   // linear view depth, m
SamplerState SceneDepthSampler : register(s0) = sampler_state { Texture = (SceneDepth); MinFilter = Point; MagFilter = Point; MipFilter = None; AddressU = Clamp; AddressV = Clamp; };

struct TrailIn
{
    float4 Position : POSITION0;   // xyz camera-relative, w unused
    float4 Shape : TEXCOORD0;      // x across (−1..1), y along / v (−1..1 for puffs), z optical depth, w kind (0 trail, 1 puff)
    float4 Albedo : TEXCOORD1;     // rgb single-scattering albedo, a phase asymmetry g
};

struct TrailOut
{
    float4 Position : SV_Position;
    float4 Shape : TEXCOORD0;
    float4 Albedo : TEXCOORD1;
    float3 Screen : TEXCOORD2;     // clip x, y, w
    float3 View : TEXCOORD3;       // camera-relative position
};

TrailOut VS_Trail(TrailIn i)
{
    TrailOut o;
    float4 clip = mul(float4(i.Position.xyz, 1.0), ViewProj);
    o.Position = clip;
    o.Shape = i.Shape;
    o.Albedo = i.Albedo;
    o.Screen = clip.xyw;
    o.View = i.Position.xyz;
    return o;
}

// Henyey-Greenstein through the Schlick approximation.
float PhaseSchlick(float mu, float g)
{
    float k = 1.55 * g - 0.55 * g * g * g;
    float d = 1.0 - k * mu;
    return (1.0 - k * k) / (4.0 * PI * d * d);
}

float4 PS_Trail(TrailOut i) : SV_Target0
{
    float2 uv = i.Screen.xy / i.Screen.z * float2(0.5, -0.5) + 0.5;
    clip(SceneDepth.SampleLevel(SceneDepthSampler, uv, 0).r - i.Screen.z);
    // Cross-section: Gaussian across a trail; round, soft-edged for a puff.
    bool puff = i.Shape.w > 0.5;
    float r2 = puff ? dot(i.Shape.xy, i.Shape.xy) : i.Shape.x * i.Shape.x;
    float profile = exp(-r2 * 3.0) * saturate((1.0 - r2) * 4.0);
    float alpha = 1.0 - exp(-i.Shape.z * profile);
    float mu = dot(normalize(i.View), SunDirection);
    // Single scattering of the sun plus the sky from above and the ground from below; a thick puff shades itself.
    float selfShadow = exp(-0.5 * i.Shape.z);
    // A forward lobe plus the near-isotropic share that side scattering by facets and multiple scattering in the dense
    // core leave: an optically thick core returns about E·R/π with R → ~0.5, which keeps a young contrail white from
    // any angle.
    float multiple = 0.5 / PI * saturate(i.Shape.z * 0.15);
    float phase = lerp(1.0 / (4.0 * PI), PhaseSchlick(mu, i.Albedo.a), 0.6) + multiple;
    float3 source = SunColor * phase * lerp(1.0, selfShadow, i.Shape.w) + SkyAmbient * 0.8 + GroundAmbient * 0.4;
    return min(float4(source * i.Albedo.rgb * alpha, alpha), HdrCap);
}

technique Trails { pass P0 { VertexShader = compile vs_6_0 VS_Trail(); PixelShader = compile ps_6_0 PS_Trail(); } }
