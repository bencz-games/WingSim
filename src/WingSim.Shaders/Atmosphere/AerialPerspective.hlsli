// Aerial perspective: the same air as the sky tables. Extinction is aerosol (grey, FogDensity at sea level, scale height
// FogHeight) plus Rayleigh (per channel, scale height 8 km), integrated analytically along the ray, so a clear day
// turns distant terrain blue before it fades and the contrast loss follows Koschmieder (3.912 / V). The in-scattered
// light is the sky model's own march along the ray out to the surface's distance (Sky.hlsli, AerialInScatter: slices of
// the sky texture built with the tables, Engine/Graphics/SkyLighting): a hill above the sea horizon and the sea just
// below it get the air between them and the camera, with no step where the sky table's rays switch from space to the
// ground (R-FIX item 9). The night sky's glow adds its (1 − T) share.
// The in-scatter is the clear sky's, relit by the light at the camera like the incident exposure (HazeLight): the diffuse
// light there (under a deck, what its base sends down, not the clear sky's) plus the direct sun as far as the clouds let
// it through (FECHA 4.12, 4.14: under an overcast the haze was lit by the clear sky's diffuse light and washed the scene
// out grey).
// Requires Sky.hlsli and CloudShadow.hlsli (and their declarations).
#ifndef WINGSIM_ATMOSPHERE_AERIAL
#define WINGSIM_ATMOSPHERE_AERIAL

#include "Sky.hlsli"
#include "Transmittance.hlsli"

static const float EarthRadius = 6360000.0;

float3 ApplyAtmosphere(float3 color, float3 cameraRelativePos)
{
    float dist = length(cameraRelativePos);
    float3 dir = cameraRelativePos / max(dist, 1e-3);
    float3 transmittance = exp(-AerialOpticalDepth(dir, dist, max(CameraAltitude, 0.0)));
    float3 haze = AerialInScatter(dir, dist) + NightSkyRadiance * NightSkyGradient(dir.y) * (1.0 - transmittance);
    haze *= HazeLight.x + HazeLight.y * CloudShadow(0.0);
    return color * transmittance + haze;
}

#endif
