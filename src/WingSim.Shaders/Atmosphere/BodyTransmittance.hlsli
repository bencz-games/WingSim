// The clouds' transmittance from the camera towards the sun's and the Moon's discs (research 14 N1 decision 11): one ray
// per disc through every cloud layer at full detail and fp32 (Clouds.fx PS_BodySlices, in BODY_SLICES slices summed here
// by the disc's own pixels), so a disc behind a storm is gone instead of showing through the march's 1 % floor (FECHA
// 4.12). The discs are drawn after the cloud composite, over the sky only (FrameRenderer), and multiplied by it.
//
// Use: include BodyTransmittanceDecl.hlsli, put BODY_TRANSMITTANCE_RESOURCES(slot) at file scope, then include this file.
#ifndef WINGSIM_ATMOSPHERE_BODYTRANSMITTANCE
#define WINGSIM_ATMOSPHERE_BODYTRANSMITTANCE

#define BODY_SUN 0
#define BODY_MOON 1

// Transmittance of the clouds towards a body (BODY_SUN or BODY_MOON).
float BodyTransmittance(uint body)
{
    float od = 0.0;
    [loop] for (uint k = 0; k < BODY_SLICES; k++)
        od += BodyOpticalDepthTexture.SampleLevel(BodyOpticalDepthSampler, float2((k + 0.5) / BODY_SLICES, (body + 0.5) * 0.5), 0).r;
    return exp(-od);
}

#endif
