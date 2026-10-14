// The weather medium's closed-form extinction (Engine/Graphics/Atmosphere/AtmosphereRenderer.cs): a fog layer, uniform up
// to its knee and exponential above, plus uniform precipitation below the cloud base. The same as the physics
// (AtmosphericMedium.OpticalDepth), so runway lights fade out at the RVR the weather reports. Used by the medium pass
// (Passes/Atmosphere) and by the airport lights drawn after the anti-aliasing resolve (Passes/AirportLights), which the
// medium pass no longer covers. Requires MEDIUM_CONSTANTS and SKY_CONSTANTS (Atmosphere/MediumDecl, SkyDecl).
#ifndef WINGSIM_ATMOSPHERE_MEDIUM
#define WINGSIM_ATMOSPHERE_MEDIUM

// Fog density at height h relative to the ground value.
float FogProfile(float h)
{
    return h <= FogParams.y ? 1.0 : exp(-(h - FogParams.y) * FogParams.z);
}

// Closed-form optical depth of fog + uniform precipitation along a straight ray from the camera (AtmosphericMedium.OpticalDepth).
float MediumOpticalDepth(float3 dir, float dist)
{
    float h0 = CameraAltitude;
    float h1 = CameraAltitude + dir.y * dist;
    float lo = min(h0, h1), hi = max(h0, h1);
    float dh = hi - lo;
    float od = 0.0;
    if (FogParams.x > 0.0)
    {
        if (dh < 0.01)
            od += FogParams.x * FogProfile(lo) * dist;
        else
        {
            float knee = FogParams.y;
            float below = clamp(knee, lo, hi) - lo;
            float a = max(lo, knee);
            float above = hi > a ? (exp(-(a - knee) * FogParams.z) - exp(-(hi - knee) * FogParams.z)) / FogParams.z : 0.0;
            od += FogParams.x * (dist / dh) * (below + above);
        }
    }
    if (PrecipParams.x > 0.0 && PrecipParams.z < 0.5)
    {
        float fraction = dh < 0.01 ? (lo <= PrecipParams.y ? 1.0 : 0.0) : saturate((PrecipParams.y - lo) / dh);
        od += PrecipParams.x * dist * fraction;
    }
    return od;
}

#endif
