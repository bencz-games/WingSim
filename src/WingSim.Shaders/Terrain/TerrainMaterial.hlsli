// The globe terrain's procedural material, for tiles without the data layers (Terrain/TerrainLayers): the land cover of
// Ground/LandCover, bare rock on steep slopes, alpine ground and snow up high, lying snow from the weather, and a basic
// ocean (Fresnel sky reflection through ShadeSurface, colour from the bathymetric depth).
// Requires: Terrain/TerrainShading.hlsli, Ground/LandCover.hlsli, Ground/GrassDetail.hlsli, and WeatherSnowCover
// (AtmosphericMedium.SnowCover, 0..1) in the pixel cbuffer.
#ifndef WINGSIM_TERRAIN_MATERIAL
#define WINGSIM_TERRAIN_MATERIAL

TerrainSurface EvaluateTerrainMaterial(TerrainMaterialInput m, NoTile t)
{
    TerrainSurface s;
    float2 p = m.World.xy;
    float2 q = m.World.zw;
    float edge = m.Airport.x;

    // ---- Ocean: seabed through shallow water, a dark blue-green body in deep water, wind ripples as a normal ----
    float wet = saturate(m.WaterDepth - 0.5);
    float3 waterBody = lerp(Palette(11), Palette(12), exp(-m.WaterDepth / 6.0));
    // Two value-noise lattices rotated by atan(3/4) and atan(4/3) (both periodic over the 16 384 m pattern wrap): an
    // axis-aligned lattice made the glitter a grid of bright squares. The rest of the sea's roughness is in the BRDF.
    float2 slope = (Noise4(float2(4.0 * p.x + 3.0 * p.y, 4.0 * p.y - 3.0 * p.x) / 64.0).xy
                  + Noise4(float2(3.0 * p.x + 4.0 * p.y, 3.0 * p.y - 4.0 * p.x) / 64.0).zw - 1.0) * 0.08;
    float3 waterNormal = normalize(m.Normal + float3(slope.x, 0.0, slope.y));

    // ---- Land: the cover, rock where steep, alpine and snow up high ----
    float inAirport;
    LandCover cover = BlendedCover(m.Position.xz, m.Position.y, p, q, m.PixelSize, m.Airport.y, m.Airport.z, inAirport);
    // Above ~2.5 km the fields give way to bare rock (rock wherever steep), snow above ~4.8 km; lying snow from the
    // weather on gentle slopes, in drifts that leave the steepest and most exposed patches bare.
    float4 large = Noise4(q / 1024.0);
    float rocky = max(saturate((0.8 - m.Normal.y) * 5.0), saturate((m.Height - 2500.0) / 1000.0)) * (1.0 - inAirport);
    float snow = saturate((m.Height - 4800.0 + large.w * 500.0) / 400.0) * saturate((m.Normal.y - 0.6) * 5.0);
    snow = max(snow, saturate(WeatherSnowCover * 1.6 - 0.6 + (large.z - 0.5) * 0.8) * saturate((m.Normal.y - 0.55) * 6.0) * (1.0 - wet));
    cover.Albedo = lerp(cover.Albedo, Palette(9) * (0.8 + 0.4 * large.y), rocky);
    cover.Canopy *= 1.0 - rocky;
    cover.Albedo = lerp(cover.Albedo, Palette(10), snow);

    // Worn verges along the pavement edges.
    float verge = 1.0 - smoothstep(0.0, 2.0 + 2.5 * Noise4(p / 2.0).y, max(edge, 0.0));
    cover.Weights = lerp(cover.Weights, float2(0.2, 1.0), verge);
    cover.Albedo = lerp(cover.Albedo, Palette(7), verge * 0.6);

    // Unpaved runways: the paler tone of dry, closely mown grass.
    float onUnpaved = saturate(-m.Airport.w);
    cover.Albedo = lerp(cover.Albedo, Palette(6), onUnpaved * 0.6);

    // Photoscan detail near the camera.
    float near = (1.0 - smoothstep(100.0, 250.0, m.Distance)) * (1.0 - cover.Canopy) * (1.0 - max(rocky, snow)) * (1.0 - wet);
    float3 detail = float3(1.0, 1.0, 1.0);
    float3 n = m.Normal;
    float ao = 1.0;
    [branch] if (near > 0.0)
    {
        GrassDetail d = SampleGrassDetail(t, cover, near, Palette(13), Palette(14));
        detail = d.Ratio;
        n = PerturbNormal(m.Normal, d.TangentNormal, 0.6 * near);
        ao = d.Occlusion;
    }
    s.Albedo = lerp(cover.Albedo * detail, waterBody, wet);
    s.Roughness = lerp(lerp(0.95, 0.55, snow), 0.42, wet);
    s.Normal = normalize(lerp(n, waterNormal, wet));
    s.Occlusion = lerp(ao, 1.0, wet);
    return s;
}

#endif
