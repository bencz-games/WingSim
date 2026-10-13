// BRDF building blocks: GGX microfacet specular with Smith visibility and Schlick Fresnel, Lambert diffuse, and the
// geometric specular anti-aliasing that widens the lobe by the screen-space variance of the normal.
#ifndef WINGSIM_LIGHTING_BRDF
#define WINGSIM_LIGHTING_BRDF

#include "../Core/Common.hlsli"

float D_GGX(float nh, float a)
{
    float a2 = a * a;
    float d = nh * nh * (a2 - 1.0) + 1.0;
    return a2 / (PI * d * d);
}

float V_SmithGGX(float nv, float nl, float a)
{
    float k = a * 0.5;
    return 0.25 / ((nv * (1.0 - k) + k) * (nl * (1.0 - k) + k));
}

float3 F_Schlick(float3 f0, float vh)
{
    return f0 + (1.0 - f0) * pow(1.0 - vh, 5.0);
}

// Geometric specular anti-aliasing (Kaplanyan 2016; Tokuyoshi & Kaplanyan 2019): widen the GGX lobe by the screen-space
// variance of the normal so sharp highlights do not sparkle without MSAA. Needs uniform control flow (derivatives).
float SpecularAntiAliasedAlpha(float3 n, float a)
{
    float3 dndu = ddx(n);
    float3 dndv = ddy(n);
    float variance = 0.25 * (dot(dndu, dndu) + dot(dndv, dndv));
    float kernel = min(2.0 * variance, 0.18);
    return sqrt(saturate(a * a + kernel));
}

void AddDirectLight(float3 l, float3 illuminance, float3 n, float3 v, float3 albedo, float3 f0, float metallic, float a,
                    inout float3 diffuse, inout float3 specular)
{
    float nl = saturate(dot(n, l));
    float3 h = normalize(l + v);
    float nv = max(dot(n, v), 1e-3);
    float nh = saturate(dot(n, h));
    float vh = saturate(dot(v, h));
    float3 F = F_Schlick(f0, vh);
    specular += D_GGX(nh, a) * V_SmithGGX(nv, nl, a) * F * illuminance * nl;
    diffuse += (1.0 - F) * (1.0 - metallic) * albedo / PI * illuminance * nl;
}

#endif
