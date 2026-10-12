// The globe terrain's material function: what the ground is made of at a point. This is the hook for
// workstream W2 (imagery, land cover, water): replace EvaluateTerrainMaterial, sampling per-tile layers with
// input.TileUv (bound per tile by ITerrainMaterialLayers on the C# side). Until then it is R3's procedural
// land cover (GroundCover.fxh) plus bare rock on steep slopes, alpine ground and snow up high, and a basic
// physically plausible ocean (Fresnel sky reflection through ShadeSurface, colour from the bathymetric depth).
//
// Requires before inclusion: GroundCommon.fxh, GroundCover.fxh and the grass detail samplers (see Terrain.fx).
// Palette slots 9–12 are this file's colours, 13–14 the detail textures' mean colours (GlobeTerrainRenderer.ExtraPalette).

#ifndef TERRAIN_MATERIAL_FXH
#define TERRAIN_MATERIAL_FXH

// Lying snow from the weather (AtmosphericMedium.SnowCover, 0..1): on gentle slopes, in drifts that leave the
// steepest and most exposed patches bare. GlobeTerrainRenderer.WeatherSnowCover, packed in Terrain.fx's
// TerrainParams.z (the includer must define WeatherSnowCover).

struct TerrainMaterialInput
{
    float3 Position;      // camera-relative render position, m
    float Distance;       // to the camera, m
    float3 View;          // unit vector towards the camera
    float3 Normal;        // geometric (mesh) normal, render space, unit
    float WaterDepth;     // depth of water below the surface, m (0 on land)
    float2 TileUv;        // 0..1 across the data tile (north-west origin): per-tile layers
    float4 World;         // world-anchored pattern coordinates (Mercator m, x east, y south): detail xy, macro zw
    float PixelSize;      // pixel footprint on the ground, m
    float Height;         // approximate height of the point above the ellipsoid, m
    float4 AirportMap;    // signed distances (m): pavement edge, airport grounds, runway strip, unpaved runway
};

struct TerrainSurface
{
    float3 Albedo;
    float Roughness;
    float3 Normal;        // shading normal, render space
    float Occlusion;      // material ambient occlusion
};

// Perturbs the geometric normal by a tangent-space detail normal (u east = +X, v south = +Z).
float3 PerturbNormal(float3 n, float3 nTs, float strength)
{
    return normalize(n + float3(nTs.x, 0.0, -nTs.y) * strength);
}

TerrainSurface EvaluateTerrainMaterial(TerrainMaterialInput m, NoTile t)
{
    TerrainSurface s;
    float2 p = m.World.xy;
    float2 q = m.World.zw;
    float edge = m.AirportMap.x;

    // ---- Ocean -------------------------------------------------------------------------------------
    // Seabed showing through shallow water, deep water a dark blue-green body; wind ripples as a normal.
    float wet = saturate(m.WaterDepth - 0.5);
    float3 waterBody = lerp(Palette(11.0), Palette(12.0), exp(-m.WaterDepth / 6.0));
    // Two value-noise lattices rotated by atan(3/4) and atan(4/3) (both periodic over the 16 384 m pattern wrap):
    // an axis-aligned lattice made the glitter a grid of bright squares. The rest of the sea's roughness is in the
    // BRDF (Cox–Munk at a moderate breeze, σ² ≈ 0.03), not in point-sampled highlights. (Literals shared on
    // purpose: this pixel shader sits at the 224-constant limit.)
    float2 slope = (Noise4(float2(4.0 * p.x + 3.0 * p.y, 4.0 * p.y - 3.0 * p.x) / 64.0).xy
                  + Noise4(float2(3.0 * p.x + 4.0 * p.y, 3.0 * p.y - 4.0 * p.x) / 64.0).zw - 1.0) * 0.08;
    float3 waterNormal = normalize(m.Normal + float3(slope.x, 0.0, slope.y));

    // ---- Land: R3's cover, rock where steep, alpine and snow up high ------------------------------------
    float inAirport = 1.0 - smoothstep(-15.0, 15.0, m.AirportMap.y);
    LandCover cover = AirportGrass(m.Position.xz, m.Position.y, p, m.AirportMap.z);
    if (inAirport < 1.0)
    {
        LandCover rural = RuralCover(q, m.PixelSize);
        cover.Albedo = lerp(rural.Albedo, cover.Albedo, inAirport);
        cover.Weights = lerp(rural.Weights, cover.Weights, inAirport);
        cover.Canopy = rural.Canopy * (1.0 - inAirport);
    }
    // Above ~2.5 km the fields give way to bare rock (rock wherever steep), snow above ~4.8 km.
    float4 large = Noise4(q / 1024.0);
    float rocky = max(saturate((0.8 - m.Normal.y) * 5.0), saturate((m.Height - 2500.0) / 1000.0)) * (1.0 - inAirport);
    float snow = saturate((m.Height - 4800.0 + large.w * 500.0) / 400.0) * saturate((m.Normal.y - 0.6) * 5.0);
    snow = max(snow, saturate(WeatherSnowCover * 1.6 - 0.6 + (large.z - 0.5) * 0.8) * saturate((m.Normal.y - 0.55) * 6.0) * (1.0 - wet));
    cover.Albedo = lerp(cover.Albedo, Palette(9.0) * (0.8 + 0.4 * large.y), rocky);
    cover.Canopy *= 1.0 - rocky;
    cover.Albedo = lerp(cover.Albedo, Palette(10.0), snow);

    // Worn verges along the pavement edges.
    float verge = 1.0 - smoothstep(0.0, 2.0 + 2.5 * Noise4(p / 2.0).y, max(edge, 0.0));
    cover.Weights = lerp(cover.Weights, float2(0.2, 1.0), verge);
    cover.Albedo = lerp(cover.Albedo, Palette(7.0), verge * 0.6);

    // Unpaved runways (W3): the paler tone of dry, closely mown grass (gravel and dirt strips too: Terrain.fx
    // is at the ps_3_0 constant limit, so this uses only existing literals; Ground.fx tells them apart).
    float onUnpaved = saturate(-m.AirportMap.w);
    cover.Albedo = lerp(cover.Albedo, Palette(6.0), onUnpaved * 0.6);

    // Photoscan detail near the camera (stochastic tiling), as ratios to the textures' mean colour.
    float near = (1.0 - smoothstep(100.0, 250.0, m.Distance)) * (1.0 - cover.Canopy) * (1.0 - max(rocky, snow)) * (1.0 - wet);
    float3 detail = float3(1, 1, 1);
    float3 n = m.Normal;
    float ao = 1.0;
    [branch]
    if (near > 0.0)
    {
        float3 gA = SrgbToLinearFast(SampleA(GrassAlbedoSampler, t).rgb);
        float3 gB = SrgbToLinearFast(SampleB(GrassAlbedoSampler, t).rgb);
        float wg = NoTileWeight(t, gA, gB);
        float3 grass = lerp(gA, gB, wg) / Palette(13.0);
        float3 mixed = SrgbToLinearFast(lerp(SampleA(GrassDirtAlbedoSampler, t).rgb, SampleB(GrassDirtAlbedoSampler, t).rgb, wg)) / Palette(14.0);
        bool useB = wg > 0.5;
        float3 orhGrass = useB ? SampleB(GrassOrhSampler, t).rgb : SampleA(GrassOrhSampler, t).rgb;
        float hMix = useB ? SampleB(GrassDirtOrhSampler, t).b : SampleA(GrassDirtOrhSampler, t).b;
        float wMix = saturate((cover.Weights.y * 1.2 - cover.Weights.x * 0.6 + (hMix - orhGrass.b) * 0.8 + 0.2) / 0.3);
        detail = lerp(float3(1, 1, 1), lerp(grass, mixed, wMix), near);
        float3 nTs = UnpackNormal(useB ? SampleB(GrassNormalSampler, t).rgb : SampleA(GrassNormalSampler, t).rgb);
        n = PerturbNormal(m.Normal, nTs, 0.6 * near);
        ao = lerp(1.0, lerp(orhGrass.r, saturate(0.6 + hMix * 0.8), wMix), near);
    }
    s.Albedo = lerp(cover.Albedo * detail, waterBody, wet);
    s.Roughness = lerp(lerp(0.95, 0.55, snow), 0.42, wet);
    s.Normal = normalize(lerp(n, waterNormal, wet));
    s.Occlusion = lerp(ao, 1.0, wet);
    return s;
}

#endif
