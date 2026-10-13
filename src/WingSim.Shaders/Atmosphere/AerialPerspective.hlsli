// Aerial perspective: the same air as the sky tables. Extinction is aerosol (grey, FogDensity at sea level, scale height
// FogHeight) plus Rayleigh (per channel, scale height 8 km), integrated analytically along the ray, so a clear day
// turns distant terrain blue before it fades and the contrast loss follows Koschmieder (3.912 / V). In-scattered light:
//  - rays that reach the ground in the sky table (below the horizon dip): the table holds the light scattered between
//    the camera and the sea-level ground along that direction; a point at distance d receives the share
//    (1 − T(d)) / (1 − T(ground)) of it, per channel (looking down from altitude the haze is the blue-grey of the air
//    column, not the bright horizon);
//  - other rays: the horizon sky radiance is the asymptote of a long horizontal path, L·(1 − T(d)).
// Under cloud shadow the air loses its direct-sun share of the in-scatter and keeps the sky-lit share
// (HazeDiffuseShare), looked up at the camera like the incident exposure.
// Requires Sky.hlsli and CloudShadow.hlsli (and their declarations).
#ifndef WINGSIM_ATMOSPHERE_AERIAL
#define WINGSIM_ATMOSPHERE_AERIAL

#include "Sky.hlsli"

static const float EarthRadius = 6360000.0;
static const float RayleighScaleHeight = 8000.0;
// Rayleigh scattering at sea level, 1/m (AtmosphericScattering.RayleighScattering).
static const float3 RayleighExtinction = float3(5.802e-6, 13.558e-6, 33.1e-6);

float3 AerialOpticalDepth(float3 dir, float dist, float h0)
{
    float dyM = dir.y * dist / FogHeight;
    float dyR = dir.y * dist / RayleighScaleHeight;
    float pathM = abs(dyM) > 1e-4 ? dist * (1.0 - exp(-dyM)) / dyM : dist;
    float pathR = abs(dyR) > 1e-4 ? dist * (1.0 - exp(-dyR)) / dyR : dist;
    return FogDensity * exp(-h0 / FogHeight) * pathM + RayleighExtinction * (exp(-h0 / RayleighScaleHeight) * pathR);
}

float3 ApplyAtmosphere(float3 color, float3 cameraRelativePos)
{
    float dist = length(cameraRelativePos);
    float3 dir = cameraRelativePos / max(dist, 1e-3);
    float h0 = max(CameraAltitude, 0.0);
    float3 transmittance = exp(-AerialOpticalDepth(dir, dist, h0));
    // Distance to the sea-level sphere (the sky table's ground, radius R) along dir, exact: from radius r = R + h0, a
    // ray with s = −dir.y meets it at r·(s − √(s² − c²)), where c = −cos(SkyHorizonZenith) = √(1 − (R/r)²) is the sine
    // of the horizon dip; rays above the dip (disc < 0) miss it.
    float s = -dir.y;
    float c = cos(SkyHorizonZenith);
    float disc = s * s - c * c;
    float3 haze;
    [branch] if (s > 0.0 && disc > 0.0)
    {
        float groundDist = (EarthRadius + h0) * (s - sqrt(disc));
        float3 groundT = exp(-AerialOpticalDepth(dir, groundDist, h0));
        haze = SkySample(dir) * saturate((1.0 - transmittance) / max(1.0 - groundT, 1e-4));
    }
    else
    {
        haze = SkySample(normalize(float3(dir.x, max(dir.y, -0.02), dir.z))) * (1.0 - transmittance);
    }
    haze *= lerp(HazeDiffuseShare, 1.0, CloudShadow(0.0));
    return color * transmittance + haze;
}

#endif
