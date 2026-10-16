// Declaration of the clouds' transmittance towards the sun's and the Moon's discs (Atmosphere/BodyTransmittance.hlsli;
// research 14 N1 decision 11): BODY_TRANSMITTANCE_RESOURCES(slot) at file scope, then include BodyTransmittance.hlsli.
#ifndef WINGSIM_ATMOSPHERE_BODYTRANSMITTANCE_DECL
#define WINGSIM_ATMOSPHERE_BODYTRANSMITTANCE_DECL

// BODY_SLICES × 2: row 0 the sun, row 1 the Moon; r = the clouds' optical depth of one slice of the path (Clouds.fx
// PS_BodySlices, or 0 without clouds).
#define BODY_SLICES 64   /* CloudRenderer.BodySlices */
// Read with Load (no sampler: monogame/issues/010).
#define BODY_TRANSMITTANCE_RESOURCES(slot) \
    Texture2D<float4> BodyOpticalDepthTexture : register(t##slot);

#endif
