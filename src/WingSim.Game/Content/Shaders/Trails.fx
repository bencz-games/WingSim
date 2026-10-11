// Contrails and smoke (Graphics/Particles/TrailRenderer): geometry expanded on the CPU (camera-facing ribbons
// for the trails, billboards for the puffs), lit here, drawn after the AA resolve with the unjittered
// projection and a manual depth test against the scene's linear depth. Premultiplied alpha.
//
// Both are thin participating media: a column of optical depth τ in front of the background scatters
// (1 − e^−τ)·S, S the single-scattering source. Ice crystals of a contrail scatter strongly forward (the trail
// glows white towards the sun, HG g ≈ 0.75); smoke is a darker, more isotropic aerosol with its own albedo.
#include "Common.fxh"

float4x4 ViewProj;      // camera-relative render space -> clip (unjittered)

texture SceneDepth;
sampler SceneDepthSampler = sampler_state
{
    Texture = <SceneDepth>;
    MinFilter = Point; MagFilter = Point; MipFilter = None;
    AddressU = Clamp; AddressV = Clamp;
};

struct VSIn
{
    float4 Position : POSITION0;   // xyz camera-relative, w unused
    float4 Shape    : TEXCOORD0;   // x across (−1..1), y along / v (−1..1 for puffs), z optical depth, w kind (0 trail, 1 puff)
    float4 Albedo   : TEXCOORD1;   // rgb single-scattering albedo, a phase asymmetry g
};

struct VSOut
{
    float4 Position : POSITION0;
    float4 Shape    : TEXCOORD0;
    float4 Albedo   : TEXCOORD1;
    float3 Screen   : TEXCOORD2;   // clip x, y, w
    float3 View     : TEXCOORD3;   // camera-relative position
};

VSOut VS_Trail(VSIn i)
{
    VSOut o;
    float4 clip = mul(float4(i.Position.xyz, 1.0), ViewProj);
    o.Position = clip;
    o.Shape = i.Shape;
    o.Albedo = i.Albedo;
    o.Screen = clip.xyw;
    o.View = i.Position.xyz;
    return o;
}

float HG(float mu, float g)
{
    float k = 1.55 * g - 0.55 * g * g * g;
    float d = 1.0 - k * mu;
    return (1.0 - k * k) / (4.0 * PI * d * d);
}

float4 PS_Trail(VSOut i) : COLOR0
{
    float2 uv = i.Screen.xy / i.Screen.z * float2(0.5, -0.5) + 0.5;
    clip(tex2Dlod(SceneDepthSampler, float4(uv, 0, 0)).r - i.Screen.z);
    // Cross-section: Gaussian across a trail; round, soft-edged for a puff.
    float r2 = i.Shape.w > 0.5 ? dot(i.Shape.xy, i.Shape.xy) : i.Shape.x * i.Shape.x;
    float profile = exp(-r2 * 3.0) * saturate((1.0 - r2) * 4.0);
    float tau = i.Shape.z * profile;
    float alpha = 1.0 - exp(-tau);
    float3 dir = normalize(i.View);
    float mu = dot(dir, SunDirection);
    // Single scattering of the sun plus the sky from above and the ground from below; a thick puff shades itself.
    float selfShadow = exp(-0.5 * i.Shape.z);
    // Ice crystals and smoke: a forward lobe plus the near-isotropic share that side scattering by facets and
    // multiple scattering in the dense core leave (a contrail stays white seen away from the sun).
    // In an optically thick core most light is scattered many times: it leaves as a diffuse radiance of about
    // E·R/π with R → ~0.5, which is what keeps a young contrail brilliant white from any angle.
    float multiple = 0.5 / PI * saturate(i.Shape.z * 0.15);
    float phase = lerp(1.0 / (4.0 * PI), HG(mu, i.Albedo.a), 0.6) + multiple;
    float3 source = SunColor * phase * lerp(1.0, selfShadow, i.Shape.w) + SkyAmbient * 0.8 + GroundAmbient * 0.4;
    float3 radiance = source * i.Albedo.rgb;
    return min(float4(radiance * alpha, alpha), 60000.0);
}

technique Trails
{
    pass P0
    {
        VertexShader = compile VS_SHADERMODEL VS_Trail();
        PixelShader = compile PS_SHADERMODEL PS_Trail();
    }
}
