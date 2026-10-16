// Sky radiance from the physically based sky-view tables (Engine/Graphics/SkyLighting; Hillaire 2020) and the dark-sky
// gradient. Requires FRAME_CONSTANTS + SKY_CONSTANTS in the cbuffer and SKY_RESOURCES at file scope (SkyDecl.hlsli).
#ifndef WINGSIM_ATMOSPHERE_SKY
#define WINGSIM_ATMOSPHERE_SKY

#include "../Core/Common.hlsli"

// Aerial-perspective slices after the sky tables (Engine/Graphics/SkyLighting: AerialSlices, AerialFirstDistance).
static const float AerialSlices = 11.0;
static const float AerialFirstDistance = 250.0;   // m; slice k covers the first 250·2^k m
static const float SkyLutTables = 2.0 * (1.0 + AerialSlices);   // tables across the texture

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
    float2 scale = 1.0 / float2(SkyLutTables * SkyLutSize.x, SkyLutSize.y);
    float3 rayleigh = SkyLut.SampleLevel(SkyLutSampler, t * scale, 0).rgb * SkyRayleighScale;
    float3 mie = SkyLut.SampleLevel(SkyLutSampler, (t + float2(SkyLutSize.x, 0.0)) * scale, 0).rgb * SkyMieScale;
    return rayleigh + mie * MiePhase(dot(dir, SunDirection)) + NightSkyRadiance * NightSkyGradient(dir.y);
}

// Aerial slice k at table texel t (cd/m² · PreExposure, without the night sky).
float3 AerialSlice(float2 t, float k, float phase)
{
    float2 scale = 1.0 / float2(SkyLutTables * SkyLutSize.x, SkyLutSize.y);
    float x = 2.0 * (1.0 + k) * SkyLutSize.x;
    float3 rayleigh = SkyLut.SampleLevel(SkyLutSampler, (t + float2(x, 0.0)) * scale, 0).rgb * SkyRayleighScale;
    float3 mie = SkyLut.SampleLevel(SkyLutSampler, (t + float2(x + SkyLutSize.x, 0.0)) * scale, 0).rgb * SkyMieScale;
    return rayleigh + mie * phase;
}

float3 AerialInScatter(float3 dir, float dist);

// The air's in-scatter along dir up to dist under the light at the camera (research 14 N1 §3.2): the clear in-scatter
// split into its diffusely lit part and the rest, the sun's. Air in a diffuse field scatters towards the eye the mean of
// the radiance around it: the sky above and the ground below, half each along a level view whatever the phase function,
// so the diffusely lit part is ≈ (1 − T)·(sky + ground)/2, the clear one's (HazeClearAmbient) taken out and the light at
// the camera's put in (SkyAmbient and GroundAmbient: under a deck, the grey light its base sends down and the dark
// ground under it, not the clear sky's; the haze under an overcast at sunrise was the sunrise's colour, FECHA 4.12). The
// sun's part is lit as far as the beam reaches (`beam`: the cloud shadow at the camera, or the column's beam). In clear
// air it is the clear in-scatter unchanged. With the sky alone as the field the haze under a storm deck came out at its
// base's brightness, a distant mountain lighter than the sky behind it and a wet runway mirroring an environment three
// times the sky in view (FECHA 4.14, 4.12). `transmittance`: the air's along the path.
float3 RelitInScatter(float3 dir, float dist, float3 transmittance, float beam)
{
    float3 clear = AerialInScatter(dir, dist);
    float3 skyLit = min((1.0 - transmittance) * HazeClearAmbient, clear);
    return (clear - skyLit) * beam + (1.0 - transmittance) * (0.5 * (SkyAmbient + GroundAmbient));
}

// Light the air scatters towards the camera along the first `dist` metres of unit direction dir (the sun's light,
// cd/m² · PreExposure): the aerial slices interpolated linearly in distance between 250·2^k m and twice that, and in
// proportion below the first. Past the last slice (256 km) its value.
float3 AerialInScatter(float3 dir, float dist)
{
    float2 t = SkyLutTexel(dir);
    float phase = MiePhase(dot(dir, SunDirection));
    float s = log2(max(dist, 1.0) / AerialFirstDistance);
    [branch] if (s <= 0.0)
        return AerialSlice(t, 0.0, phase) * (dist / AerialFirstDistance);
    float k = floor(s);
    [branch] if (k >= AerialSlices - 1.0)
        return AerialSlice(t, AerialSlices - 1.0, phase);
    float f = saturate(exp2(s - k) - 1.0);   // (d − D_k) / (D_{k+1} − D_k), D_{k+1} = 2 D_k
    return lerp(AerialSlice(t, k, phase), AerialSlice(t, k + 1.0, phase), f);
}

#endif
