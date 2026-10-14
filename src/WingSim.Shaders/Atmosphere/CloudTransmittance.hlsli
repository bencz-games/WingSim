// Transmittance of the volumetric clouds from the camera to a point on screen (Passes/Clouds: the composite's
// T = exp(−σ̄·d_near) · T_far), for light sources drawn after the anti-aliasing resolve (Passes/AirportLights), where the
// cloud composite no longer covers them. The far clouds count only when their transmittance-weighted distance lies in
// front of the point: a lamp in front of a cloud is not dimmed by it.
// Requires CloudTransmittanceDecl.hlsli (constants and resources).
#ifndef WINGSIM_ATMOSPHERE_CLOUDTRANSMITTANCE
#define WINGSIM_ATMOSPHERE_CLOUDTRANSMITTANCE

// uv: the point's screen position; dist: its distance from the camera along the view ray, m.
float CloudTransmittanceTo(float2 uv, float dist)
{
    if (CloudTransmittanceParams.y < 0.5)
        return 1.0;
    float nearDistance = CloudTransmittanceParams.x;
    float sigma = CloudNearTexture.SampleLevel(CloudNearSampler, uv, 0).a;
    float t = exp(-sigma * min(dist, nearDistance));
    if (dist > nearDistance)
    {
        float farT = CloudFarTexture.SampleLevel(CloudFarSampler, uv, 0).a;
        float cloudDistance = CloudFarDepthTexture.SampleLevel(CloudFarDepthSampler, uv, 0).r;
        t *= cloudDistance < dist ? farT : 1.0;
    }
    return saturate(t);
}

#endif
