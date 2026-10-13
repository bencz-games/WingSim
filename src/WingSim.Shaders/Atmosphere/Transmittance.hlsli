// Extinction along a path through the air of the sky model: aerosol (grey, FogDensity at sea level, scale height
// FogHeight) plus Rayleigh (per channel, scale height 8 km), integrated analytically. Used by the aerial perspective and
// by the light sources seen through the air (Passes/AirportLights). Requires SKY_CONSTANTS (Atmosphere/SkyDecl.hlsli).
#ifndef WINGSIM_ATMOSPHERE_TRANSMITTANCE
#define WINGSIM_ATMOSPHERE_TRANSMITTANCE

static const float RayleighScaleHeight = 8000.0;
// Rayleigh scattering at sea level, 1/m (AtmosphericScattering.RayleighScattering).
static const float3 RayleighExtinction = float3(5.802e-6, 13.558e-6, 33.1e-6);

// Optical depth from height h0 (m) along the unit direction dir over dist (m).
float3 AerialOpticalDepth(float3 dir, float dist, float h0)
{
    float dyM = dir.y * dist / FogHeight;
    float dyR = dir.y * dist / RayleighScaleHeight;
    float pathM = abs(dyM) > 1e-4 ? dist * (1.0 - exp(-dyM)) / dyM : dist;
    float pathR = abs(dyR) > 1e-4 ? dist * (1.0 - exp(-dyR)) / dyR : dist;
    return FogDensity * exp(-h0 / FogHeight) * pathM + RayleighExtinction * (exp(-h0 / RayleighScaleHeight) * pathR);
}

// Transmittance from the camera to a camera-relative point: the haze dims distant lights and Rayleigh reddens them.
float3 PathTransmittance(float3 rel)
{
    float dist = length(rel);
    return exp(-AerialOpticalDepth(rel / max(dist, 1e-3), dist, max(CameraAltitude, 0.0)));
}

#endif
