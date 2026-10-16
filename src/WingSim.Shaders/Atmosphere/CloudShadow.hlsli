// Cloud shadow map lookup for any pass that lights terrain or aircraft. The map is a "Beer shadow map" (Hillaire,
// "Physically Based and Scalable Atmospheres in Unreal Engine", SIGGRAPH 2020 course): an orthographic view along the
// sun storing, per texel, the distance to the first cloud (km), the mean extinction behind it (1/km) and the maximum
// optical depth, so receivers inside or above a layer are shadowed correctly. Parameters are set by
// CloudRenderer.ApplyShadowParameters(effect) (camera-relative render space).
//
// Use: include CloudShadowDecl.hlsli first, put CLOUD_SHADOW_CONSTANTS inside the effect's cbuffer and
// CLOUD_SHADOW_RESOURCES(slot) at file scope, then include this file.
#ifndef WINGSIM_ATMOSPHERE_CLOUDSHADOW
#define WINGSIM_ATMOSPHERE_CLOUDSHADOW

// Radius of the spherical Earth of the cloud layers (Clouds.fx EarthRadius).
static const float CloudShadowEarthRadius = 6360000.0;

// Length of the ray from radius r with direction cosine mu (to the local vertical) inside the sphere of radius rr,
// counted from the start (t >= 0).
float CloudShadowInside(float r, float mu, float rr)
{
    float disc = r * r * (mu * mu - 1.0) + rr * rr;
    if (disc <= 0.0)
        return 0.0;
    float root = sqrt(disc);
    float t1 = -r * mu - root, t2 = -r * mu + root;
    return max(0.0, t2 - max(t1, 0.0));
}

// Expected transmittance of sunlight from camera-relative position p through the cloud layers, analytically: along the
// sun ray each layer's slab (spherical shell) is crossed for a length L, and a share `coverage` of such paths runs
// through cloud of mean extinction σ̄: T = Π [(1 − c) + c·e^(−σ̄·L)] (independent cells). This is the shadow beyond the
// Beer shadow map's reach, where the map fades out: without it the far ground, the far cloud bases and the clouds' own
// light were unshadowed, so under an overcast with a low sun the horizon, the cloud bases there and the environment
// lighting made of them took the full sun (research 14 FECHA 4.12). Grazing sun rays cross tens of kilometres of a
// deck, Earth's curvature included.
float CloudShadowAnalytic(float3 p)
{
    uint count = (uint)min(CloudShadowParams.w, 4.0);
    if (count == 0)
        return 1.0;
    float3 c = p + float3(0.0, CloudShadowEarthRadius + CloudShadowSunNow.w, 0.0);
    float r = length(c);
    float mu = dot(c, CloudShadowSunNow.xyz) / r;
    float t = 1.0;
    [loop] for (uint i = 0; i < count; i++)
    {
        float4 l = CloudShadowLayer[i];
        float path = CloudShadowInside(r, mu, CloudShadowEarthRadius + l.y) - CloudShadowInside(r, mu, CloudShadowEarthRadius + l.x);
        t *= 1.0 - l.w + l.w * exp(-l.z * max(path, 0.0));
    }
    return t;
}

// Transmittance of direct sunlight through the clouds at camera-relative position p (1 = no cloud): the Beer shadow map
// where it reaches, the analytic layers beyond it (and when it is not built: sun too low, first frame).
float CloudShadow(float3 p)
{
    float3 d = p - CloudShadowCenter;
    float2 uv = float2(dot(d, CloudShadowRight), dot(d, CloudShadowUp)) * CloudShadowParams.x + 0.5;
    float depth = (CloudShadowParams.y - dot(d, CloudShadowSun)) * 0.001; // km, as stored
    float4 s = CloudShadowTexture.SampleLevel(CloudShadowSampler, uv, 0);
    float opticalDepth = min(s.b, s.g * max(0.0, depth - s.r));
    float2 edge = saturate((0.5 - abs(uv - 0.5)) * 5.0); // fade out over the outer 20 % of the map
    float weight = edge.x * edge.y * CloudShadowParams.z;
    float map = exp(-opticalDepth);
    return weight >= 1.0 ? map : lerp(CloudShadowAnalytic(p), map, weight);
}

#endif
