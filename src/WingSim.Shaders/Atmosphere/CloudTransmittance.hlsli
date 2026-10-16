// Transmittance of the volumetric clouds from the camera to a point on screen: the transmittance function the march
// stored for the texel (CloudNodes.hlsli) at the point's own distance. For light sources drawn after the anti-aliasing
// resolve (Passes/AirportLights), where the cloud composite no longer covers them, so a lamp in front of a cloud is not
// dimmed by it and one inside fog is dimmed by the fog in front of it only; and for the weather medium (Passes/Atmosphere),
// whose fog, rain and haze shadows behind a cloud are hidden by it.
// Requires CloudTransmittanceDecl.hlsli (constants and resources).
#ifndef WINGSIM_ATMOSPHERE_CLOUDTRANSMITTANCE
#define WINGSIM_ATMOSPHERE_CLOUDTRANSMITTANCE

#include "CloudNodes.hlsli"

// The transmittance function of one view ray, read once and evaluated at many distances (CloudRayTransmittance).
struct CloudRay
{
    float4 Nodes;     // node distances, m
    float2 Span;      // first and last cloud, m
    float TauTotal;   // the ray's whole optical depth (0: no clouds)
};

// The function stored for the texel at screen position uv.
CloudRay CloudRayAt(float2 uv)
{
    CloudRay r;
    r.Nodes = 0.0;
    r.Span = float2(1e9, 1e9);
    r.TauTotal = 0.0;
    [branch] if (CloudTransmittanceParams.x > 0.5)
    {
        float total = CloudTransmittanceColor.SampleLevel(CloudTransmittanceColorSampler, uv, 0).a;
        float4 span;
        CloudNodesDecode(CloudTransmittanceNodes.SampleLevel(CloudTransmittanceNodesSampler, uv, 0),
                         CloudTransmittanceSpan.SampleLevel(CloudTransmittanceSpanSampler, uv, 0), r.Nodes, span);
        r.Span = span.xy;
        r.TauTotal = -log(max(total, 1e-9));
    }
    return r;
}

// The clouds' transmittance from the camera to distance dist (m) along the ray.
float CloudRayTransmittance(CloudRay r, float dist)
{
    return exp(-CloudTauAt(r.Nodes, r.Span, r.TauTotal, dist));
}

// uv: the point's screen position; dist: its distance from the camera along the view ray, m.
float CloudTransmittanceTo(float2 uv, float dist)
{
    return CloudRayTransmittance(CloudRayAt(uv), dist);
}

#endif
