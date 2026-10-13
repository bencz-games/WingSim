// Photoscan detail of the grass and grass/soil ground near the camera (CC0 scans, stochastic tiling), shared by the
// flat-world ground (Passes/Ground) and the globe terrain's procedural material (Terrain/TerrainMaterial). Colours are
// ratios to each texture's mean colour, so near and far agree; the soil of the mix shows where it lies higher than
// the grass canopy, weighted by the land cover (more soil on worn verges and bare fields).
// Requires: Ground/GroundCommon.hlsli, Ground/LandCover.hlsli and five GROUND_TEXTUREs: GrassAlbedo, GrassNormal,
// GrassOrh (occlusion, roughness, height), GrassDirtAlbedo, GrassDirtOrh.
#ifndef WINGSIM_GROUND_GRASSDETAIL
#define WINGSIM_GROUND_GRASSDETAIL

struct GrassDetail
{
    float3 Ratio;           // albedo multiplier (1 = the macro colour)
    float3 TangentNormal;   // detail normal, tangent space (u east, v south)
    float Occlusion;
};

// near: 0..1 weight of the detail; grassMean, mixMean: the textures' mean linear colours.
GrassDetail SampleGrassDetail(NoTile t, LandCover cover, float near, float3 grassMean, float3 mixMean)
{
    GrassDetail d;
    float3 gA = SrgbToLinearFast(SampleA(GrassAlbedoTexture, GrassAlbedoSampler, t).rgb);
    float3 gB = SrgbToLinearFast(SampleB(GrassAlbedoTexture, GrassAlbedoSampler, t).rgb);
    float wg = NoTileWeight(t, gA, gB);
    float3 grass = lerp(gA, gB, wg) / grassMean;
    float3 mixed = SrgbToLinearFast(lerp(SampleA(GrassDirtAlbedoTexture, GrassDirtAlbedoSampler, t).rgb,
                                         SampleB(GrassDirtAlbedoTexture, GrassDirtAlbedoSampler, t).rgb, wg)) / mixMean;
    // Normal and ORH from the dominant read only (a blended normal map adds little on grass).
    bool useB = wg > 0.5;
    float3 orhGrass = useB ? SampleB(GrassOrhTexture, GrassOrhSampler, t).rgb : SampleA(GrassOrhTexture, GrassOrhSampler, t).rgb;
    float hMix = useB ? SampleB(GrassDirtOrhTexture, GrassDirtOrhSampler, t).b : SampleA(GrassDirtOrhTexture, GrassDirtOrhSampler, t).b;
    float wMix = saturate((cover.Weights.y * 1.2 - cover.Weights.x * 0.6 + (hMix - orhGrass.b) * 0.8 + 0.2) / 0.3);
    d.Ratio = lerp(float3(1.0, 1.0, 1.0), lerp(grass, mixed, wMix), near);
    d.TangentNormal = UnpackNormal(useB ? SampleB(GrassNormalTexture, GrassNormalSampler, t).rgb
                                        : SampleA(GrassNormalTexture, GrassNormalSampler, t).rgb);
    d.Occlusion = lerp(1.0, lerp(orhGrass.r, saturate(0.6 + hMix * 0.8), wMix), near);
    return d;
}

#endif
