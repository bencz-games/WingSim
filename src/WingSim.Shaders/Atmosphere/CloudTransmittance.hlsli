// Transmittance of the volumetric clouds from the camera to a point on screen, for light sources drawn after the
// anti-aliasing resolve (Passes/AirportLights), where the cloud composite no longer covers them: the transmittance
// function the march stored for the texel (CloudNodes.hlsli) at the point's own distance, so a lamp in front of a cloud is
// not dimmed by it and one inside fog is dimmed by the fog in front of it only.
// Requires CloudTransmittanceDecl.hlsli (constants and resources).
#ifndef WINGSIM_ATMOSPHERE_CLOUDTRANSMITTANCE
#define WINGSIM_ATMOSPHERE_CLOUDTRANSMITTANCE

#include "CloudNodes.hlsli"

// uv: the point's screen position; dist: its distance from the camera along the view ray, m.
float CloudTransmittanceTo(float2 uv, float dist)
{
    if (CloudTransmittanceParams.x < 0.5)
        return 1.0;
    float total = CloudTransmittanceColor.SampleLevel(CloudTransmittanceColorSampler, uv, 0).a;
    float4 nodes, span;
    CloudNodesDecode(CloudTransmittanceNodes.SampleLevel(CloudTransmittanceNodesSampler, uv, 0),
                     CloudTransmittanceSpan.SampleLevel(CloudTransmittanceSpanSampler, uv, 0), nodes, span);
    return exp(-CloudTauAt(nodes, span.xy, -log(max(total, 1e-9)), dist));
}

#endif
