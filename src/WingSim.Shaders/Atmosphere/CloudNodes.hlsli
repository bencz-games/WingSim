// The clouds' transmittance along a view ray as the march stores it (research 14 N1 decision 6; Clouds.fx PS_March): the
// distances of the first and the last cloud and the distances at which the transmittance falls to 0.75, 0.5, 0.25 and
// 0.05, the "deep shadow map" idea of Lokovic & Veach (2000) with four fixed nodes per ray. The optical depth at any
// distance is linear between the nodes, so a screen pixel takes the clouds in front of its own depth from a texel marched
// for its whole block: the composite has no depth matching and no edge march, and a lamp after the TAA resolve
// (CloudTransmittance.hlsli) is dimmed only by the clouds in front of it.
#ifndef WINGSIM_ATMOSPHERE_CLOUDNODES
#define WINGSIM_ATMOSPHERE_CLOUDNODES

static const float4 CloudNodeTaus = float4(0.28768207, 0.69314718, 1.38629436, 2.99573227);   // −ln 0.75, 0.5, 0.25, 0.05

// Stored in half precision (8 bytes each: the history's bandwidth): the span in kilometres (half floats keep 11 bits of
// mantissa: 2 cm at 50 m, 25 m at 50 km) and the nodes as fractions of it. The farthest surface (span.w) is capped at
// CloudSkyKm for the sky (half floats end at 65 504).
static const float CloudSkyKm = 60000.0;

// The nodes and the span in metres from their stored form.
void CloudNodesDecode(float4 storedNodes, float4 storedSpan, out float4 nodes, out float4 span)
{
    span = storedSpan * 1000.0;
    nodes = span.x + storedNodes * max(span.y - span.x, 0.0);
}

// The stored form of nodes and a span in metres.
void CloudNodesEncode(float4 nodes, float4 span, out float4 storedNodes, out float4 storedSpan)
{
    storedNodes = saturate((nodes - span.x) / max(span.y - span.x, 1e-3));
    storedSpan = min(span * 0.001, CloudSkyKm);
}

// Optical depth of the clouds from the camera to distance d along the ray: `nodes` the node distances (a node never
// reached holds the last cloud's distance), `span` the first and the last cloud, `tauTotal` the ray's whole optical depth.
float CloudTauAt(float4 nodes, float2 span, float tauTotal, float d)
{
    if (d <= span.x)
        return 0.0;
    if (d >= span.y)
        return tauTotal;
    float previousT = span.x;
    float previousTau = 0.0;
    [unroll] for (uint k = 0; k < 4; k++)
    {
        float tauK = min(CloudNodeTaus[k], tauTotal);
        float tK = clamp(nodes[k], previousT, span.y);
        if (d <= tK)
            return lerp(previousTau, tauK, saturate((d - previousT) / max(tK - previousT, 1e-3)));
        previousT = tK;
        previousTau = tauK;
    }
    return lerp(previousTau, tauTotal, saturate((d - previousT) / max(span.y - previousT, 1e-3)));
}

#endif
