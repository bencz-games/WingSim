// Sky radiance from the physically based sky-view tables (Engine/Graphics/SkyLighting; Hillaire 2020) and the dark-sky
// gradient. Requires FRAME_CONSTANTS + SKY_CONSTANTS in the cbuffer and SKY_RESOURCES at file scope (SkyDecl.hlsli).
#ifndef WINGSIM_ATMOSPHERE_SKY
#define WINGSIM_ATMOSPHERE_SKY

#include "../Core/Common.hlsli"

// Cornette-Shanks phase of the aerosol, g = AtmosphericScattering.MieAsymmetry.
float MiePhase(float c)
{
    const float g = 0.8;
    const float g2 = g * g;
    return 3.0 / (8.0 * PI) * (1.0 - g2) * (1.0 + c * c) / ((2.0 + g2) * pow(abs(1.0 + g2 - 2.0 * g * c), 1.5));
}

// Table coordinates in one table's texels (centres from 0.5 to size − 0.5): u = azimuth from the sun / π, v = zenith
// angle mapped non-linearly around the geometric horizon.
float2 SkyLutTexel(float3 dir)
{
    float theta = acos(clamp(dir.y, -1.0, 1.0));
    float v = theta < SkyHorizonZenith
        ? 0.5 * (1.0 - sqrt(saturate(1.0 - theta / SkyHorizonZenith)))
        : 0.5 + 0.5 * sqrt(saturate((theta - SkyHorizonZenith) / (PI - SkyHorizonZenith)));
    float2 flatDir = dir.xz;
    float2 flatSun = SunDirection.xz;
    float cosPhi = dot(flatDir, flatSun) * rsqrt(max(dot(flatDir, flatDir) * dot(flatSun, flatSun), 1e-6));
    float u = acos(clamp(cosPhi, -1.0, 1.0)) / PI;
    return float2(u, v) * (SkyLutSize - 1.0) + 0.5;
}

// Dark-sky brightening towards the horizon relative to the zenith (airglow van Rhijn effect with extinction,
// Krisciunas & Schaefer 1991): X · 10^(−0.4 k (X − 1)), X = (1 − 0.96 sin² z)^−½, k = 0.172. Same function as
// Photometry.NightSkyGradient (1 at the zenith, 2.65 at the horizon).
float NightSkyGradient(float cosZenith)
{
    float mu = saturate(cosZenith);
    float airMass = rsqrt(1.0 - 0.96 * (1.0 - mu * mu));
    return airMass * exp2(-0.4 * 0.172 * 3.3219281 * (airMass - 1.0));
}

// Sky radiance (cd/m² · PreExposure) along a unit direction, without the solar disc.
float3 SkySample(float3 dir)
{
    // Each half is sampled within its own texel centres, so the bilinear filter never mixes the two tables.
    float2 t = SkyLutTexel(dir);
    float2 scale = 1.0 / float2(2.0 * SkyLutSize.x, SkyLutSize.y);
    float3 rayleigh = SkyLut.SampleLevel(SkyLutSampler, t * scale, 0).rgb * SkyRayleighScale;
    float3 mie = SkyLut.SampleLevel(SkyLutSampler, (t + float2(SkyLutSize.x, 0.0)) * scale, 0).rgb * SkyMieScale;
    return rayleigh + mie * MiePhase(dot(dir, SunDirection)) + NightSkyRadiance * NightSkyGradient(dir.y);
}

#endif
