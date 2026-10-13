// Workstream W2: the layered globe-terrain pixel shader (docs/WORLD_DATA.md §8.6), included twice by Terrain.fx:
// LAYERED_PS names the function, LAYERED_DEBUG adds the debug views (TerrainLayerTextures.DebugView). The views get
// a variant of their own because their constants do not fit next to the full material in ps_3_0's 224 registers.
// No include guard on purpose.

PSOut LAYERED_PS(GlobeLayeredVSOut i)
{
    float3 rel = i.RelDepth.xyz;
    float depth = i.RelDepth.w;
    [branch]
    if (HiddenByPrepass(rel, depth))
    {
        clip(-1.0);
        return (PSOut)0;
    }
    float dist = length(rel);
    float3 v = rel / -dist;
    float3 ng = normalize(i.NormalWater.xyz);
    float4 map = tex2Dlod(AirportMapSampler, float4(AirportMapUv(rel.xz), 0, 0));
    float edge = map.r * 40.0 - 8.0;
    clip(edge + 3.0);

    TerrainMaterialInput m;
    m.Position = rel;
    m.Distance = dist;
    m.View = v;
    m.Normal = ng;
    m.WaterDepth = i.NormalWater.w;
    m.TileUv = i.Uv;
    m.World = i.World;
    m.PixelSize = dist * PixelAngleGround / max(abs(dot(v, ng)), 0.05);
    m.Height = TerrainCameraAltitude + rel.y + dot(rel.xz, rel.xz) * TerrainCurvature;
    m.AirportMap = float4(edge, map.g * 128.0 - 64.0, map.b * 128.0 - 64.0, map.a * 128.0 - 64.0);

    // Every implicit-gradient read and derivative in uniform control flow, before the branches.
    float2 uvI = i.LayerUv.xy, uvS = i.LayerUv.zw;
    float2 fI = abs(ddx(uvI)) + abs(ddy(uvI));
    float2 fS = abs(ddx(uvS)) + abs(ddy(uvS));
    float2 uvImagery = ClampToTexture(uvI, fI, 1024.0);
    float3 imagery = SrgbToLinearFast(tex2D(ImagerySampler, uvImagery).rgb);
    // The same imagery 8 texels wide (mip 3: ~80 m at 10 m texels): the low-frequency tint near the camera.
    float4 p6 = TerrainParam(6.0);   // magnification fade (start, end) near the camera and on aerodrome grass, low-tint mip width
    float4 p7 = TerrainParam(7.0);   // Rec.709 luminance weights, dryness offset
    float3 imageryLow = SrgbToLinearFast(tex2Dgrad(ImagerySampler, uvImagery, float2(p6.w, 0.0), float2(0.0, p6.w)).rgb);
    float surfaceTexels = i.Frame.y;   // 512, or 1024 at level 11 (SurfaceTile.SizeFor)
    float4 surface = tex2D(SurfaceSampler, ClampToTexture(uvS, fS, surfaceTexels));
    // Pattern gradients from the view geometry, not ddx/ddy: in this long shader the compiler rematerialises
    // derivative instructions inside the branches, where they come back garbage (see GroundCommon.fxh) and the
    // explicit-gradient reads fell to their coarsest mip. Footprint along east and south, in pattern units
    // (Mercator metres: ground metres × sec(latitude), TerrainParam(3).w).
    float4 p0 = TerrainParam(0.0);
    float4 p2 = TerrainParam(2.0);
    float4 p3 = TerrainParam(3.0);   // cd/m² per nW cm⁻² sr⁻¹ × night × PreExposure, night, debug view, sec(latitude)
    float2 footprint = GroundFootprint(rel, dist, float2(1.0, 0.0), float2(0.0, 1.0)) * p3.w;
    float2 detailUv = i.World.xy / 3.2;
    NoTile t = MakeNoTile(detailUv, Noise4(i.World.xy / 32.0).z, float2(footprint.x / 3.2, 0.0), float2(0.0, footprint.y / 3.2));
    float2 midUv = i.World.xy / 41.0;   // the same photos at ~13× scale: texture between 100 m and 3 km
    NoTile tm = MakeNoTile(midUv, Noise4(i.World.xy / 512.0).w, float2(footprint.x / 41.0, 0.0), float2(0.0, footprint.y / 41.0));
    // Wave cascades on rotated lattices (OceanWaves.PatternPeriodB): A = (4, 3)/5 at 1/2048, B = (12, 5)/13 at 1/1024.
    float2 waveUv = float2(4.0 * i.World.x + 3.0 * i.World.y, 4.0 * i.World.y - 3.0 * i.World.x) * p2.x;
    float2 waveDx = float2(4.0, -3.0) * (footprint.x * p2.x), waveDy = float2(3.0, 4.0) * (footprint.y * p2.x);
    float2 waveUvB = float2(12.0 * i.World.x + 5.0 * i.World.y, 12.0 * i.World.y - 5.0 * i.World.x) * p2.y;
    float2 waveDxB = float2(12.0, -5.0) * (footprint.x * p2.y), waveDyB = float2(5.0, 12.0) * (footprint.y * p2.y);

    // Land class of the four nearest texels of the surface layer; their materials blend bilinearly (a class
    // read at one texel would step the roughness and detail at every 19 m class boundary).
    float hasSurface = i.Info.y < 5000.0 ? 1.0 : 0.0;
    float2 st = saturate(uvS) * surfaceTexels - 0.5;
    float2 sf = frac(st);
    float texelUv = 1.0 / surfaceTexels;
    float2 s0 = (floor(st) + 0.5) * texelUv;
    // G = class · 20, + 10 on sea texels (SurfaceTile.EncodeClass): the class is G / 20 rounded down, the sea its half step.
    float4 classCodes = float4(tex2Dlod(SurfaceSampler, float4(s0, 0, 0)).g, tex2Dlod(SurfaceSampler, float4(s0 + float2(texelUv, 0), 0, 0)).g,
                               tex2Dlod(SurfaceSampler, float4(s0 + float2(0, texelUv), 0, 0)).g, tex2Dlod(SurfaceSampler, float4(s0 + texelUv, 0, 0)).g) * 12.75;
    float4 classes = floor(classCodes + 0.02);
    float4 bw = float4((1.0 - sf.x) * (1.0 - sf.y), sf.x * (1.0 - sf.y), (1.0 - sf.x) * sf.y, sf.x * sf.y);
    float4 m00 = TerrainParam(8.0 + classes.x), m10 = TerrainParam(8.0 + classes.y), m01 = TerrainParam(8.0 + classes.z), m11 = TerrainParam(8.0 + classes.w);
    float4 material = m00 * bw.x + m10 * bw.y + m01 * bw.z + m11 * bw.w;   // roughness, (kind), detail strength, macro variation
    float4 kinds = float4(m00.y, m10.y, m01.y, m11.y);
    float grassWeight = dot(bw, step(kinds, 0.5));
    float soilWeight = dot(bw, step(abs(kinds - 1.0), 0.5));
    float canopyWeight = dot(bw, step(abs(kinds - 2.0), 0.5));
    float landClass = classes.x;

    // Imagery texels magnified on screen are a blur, never a foreground: within a few texels of the camera
    // (60–190 m for 10 m imagery) the imagery's low-frequency colour tints the class's detail materials instead.
    // Aerodrome grounds (the airport map's mown grass, feathered over ~80 m): seen from a distance (pixels over
    // ~2 m) they are the satellite's own grass — its mowing patterns, dry and green patches, drainage lines — like
    // the land around them; only up close (pixels under ~1 m) the mown-grass material, the imagery then a clamped
    // dryness and brightness tint. Within ~30 m of pavement the imagery's 10 m pixels mix in concrete, so there it
    // keeps only its brightness, clamped, on the grass's chroma.
    float4 p24 = TerrainParam(24.0);   // 1 / feather (1/m), mown-grass pixel sizes (m) full .y → none .z, pavement guard (m)
    float magnified = 1.0 - smoothstep(p6.x * i.Info.x, p6.y * i.Info.x, dist);   // within ~6–20 imagery texels of the camera
    float grounds = saturate(0.5 - m.AirportMap.y * p24.x);
    float mownWeight = grounds * (1.0 - smoothstep(p24.y, p24.z, m.PixelSize));
    material = lerp(material, TerrainParam(11.0), mownWeight);   // the grass class material (LandClass.Grass = 3)
    grassWeight = lerp(grassWeight, 1.0, mownWeight);
    soilWeight *= 1.0 - mownWeight;
    canopyWeight *= 1.0 - mownWeight;

    // Water: the shore from the signed distance (sub-texel), anti-aliased over the pixel footprint; without a
    // surface layer, the elevation tile's bathymetry.
    float shoreMetres = (surface.r * 255.0 - 128.0) / 16.0 * i.Info.y;
    float water = hasSurface > 0.5 ? saturate(shoreMetres / max(m.PixelSize, 0.5) + 0.5) : saturate(m.WaterDepth - 0.5);
    float sea = hasSurface > 0.5 ? dot(bw, step(0.25, classCodes - classes)) : 1.0;
    // Never water on an aerodrome's grounds (a coarse surface tile can smear a nearby river over it while finer
    // tiles stream in).
    water *= smoothstep(-15.0, 15.0, m.AirportMap.y);

    // ---- Land: imagery albedo; mid-range variation breaks the 10 m texels, photo detail up close ----
    float3 n = ng;
    float ao = 1.0;
    float4 nz = Noise4(i.World.xy / 24.0);
    float3 albedo = imagery * (1.0 + material.w * (nz.x + nz.y - 1.0) * (1.0 - smoothstep(1500.0, 4000.0, dist)));
#if !LAYERED_DEBUG   // (land detail is not what the debug views show; ps_3_0 temp registers)
    // Pavement guard on the grounds: the imagery's brightness, within 0.7–1.4 of mown grass, on mown grass's chroma.
    float3 grassColour = Palette(5.0);
    float grassY = dot(grassColour, p7.rgb);
    float guard = grounds * (1.0 - smoothstep(p24.w * 0.5, p24.w, edge));
    albedo = lerp(albedo, grassColour * clamp(dot(albedo, p7.rgb) / grassY, 0.7, 1.4), guard);
#if LAYERED_FAR < 2
    // LAYERED_FAR: 0 every term (near nodes), 1 mid nodes (beyond ~1.4 km: no magnified tint or 3.2 m detail, which
    // are zero there), 2 far nodes (beyond ~4 km: no photo detail at all).
#if LAYERED_FAR < 1
    albedo = lerp(albedo, imageryLow * albedo / max(imagery, 0.0015), magnified * (1.0 - mownWeight));
#endif
    [branch]
    if (mownWeight > 0.0)
    {
        // AirportGrass's colours and yellowed patches (without its mowing stripes: constant registers). The
        // imagery's dryness (red over green, ~0.6 for green grass, ~1.1 for straw) yellows it at most half way,
        // its brightness moves it ±10 %; neither within ~30 m of pavement, whose grey would leak in.
        float dry = saturate(imageryLow.r / max(imageryLow.g, 0.0015) * 2.0 - p7.w) * 0.5;
        float tintWeight = smoothstep(15.0, 40.0, edge);
        float3 mown = lerp(Palette(5.0), Palette(6.0), saturate(saturate(nz.z * 1.4 - 0.5) * 0.7 + dry * tintWeight));
        float brightness = clamp(dot(imageryLow, p7.rgb) / dot(mown, p7.rgb), 0.9, 1.1);
        albedo = lerp(albedo, mown * lerp(1.0, brightness, tintWeight), mownWeight);
    }
    // Photo detail by land class in two octaves: 3.2 m (relief, AO) within ~400 m, ~40 m (brightness only)
    // from ~100 m to ~3 km, where the 10 m imagery alone would look soft.
    float mid = smoothstep(40.0, 160.0, dist) * (1.0 - smoothstep(1800.0, 3500.0, dist));
#if LAYERED_FAR < 1
    float near = 1.0 - smoothstep(150.0, 450.0, dist);
#else
    float near = 0.0;
#endif
    [branch]
    if ((near > 0.0 || mid > 0.0) && water < 1.0)
    {
        float strength = material.z;
        float3 none = ng;
        float noAo = 1.0;
        [branch]
        if (grassWeight > 0.0)
        {
#if LAYERED_FAR < 1
            albedo *= DetailRatio(DetailGrassSampler, t, n, ao, ng, strength * grassWeight * near);
#endif
            albedo *= DetailRatio(DetailGrassSampler, tm, none, noAo, ng, 0.8 * strength * grassWeight * mid);
        }
        [branch]
        if (soilWeight > 0.0)
        {
#if LAYERED_FAR < 1
            albedo *= DetailRatio(DetailSoilSampler, t, n, ao, ng, strength * soilWeight * near);
#endif
            albedo *= DetailRatio(DetailSoilSampler, tm, none, noAo, ng, 0.8 * strength * soilWeight * mid);
        }
        [branch]
        if (canopyWeight > 0.0)
        {
            // Canopy: crowns of a few metres in light and shade.
            float crowns = 0.7 + 0.6 * Noise4(i.World.xy / 5.0).w;
            albedo *= lerp(1.0, crowns, canopyWeight * max(near, 0.5 * mid));
            ao = lerp(ao, 0.85, canopyWeight * near);
        }
    }
#endif
#endif
    float verge = 1.0 - smoothstep(0.0, 2.0 + 2.5 * Noise4(i.World.xy / 2.0).y, max(edge, 0.0));
    albedo = lerp(albedo, Palette(7.0), verge * 0.6);
    // Lying snow from the weather (WeatherSnowCover) on the less steep ground.
    float snowCover = WeatherSnowCover * saturate((ng.y - 0.6) * 5.0);
    albedo = lerp(albedo, Palette(10.0), snowCover);

    TerrainSurface s;
    s.Albedo = albedo;
    s.Roughness = material.x;
    s.Normal = n;
    s.Occlusion = ao;
    float alpha = SpecularAntiAliasedAlpha(n, max(s.Roughness * s.Roughness, 0.002));

    float3 radiance = 0;
    [branch]
    if (water < 1.0)
    {
#if LAYERED_FAR
        // Beyond FarShadingDistance only the distant model (ShadeTerrain's own choice there, except on glossy
        // wetland or snow, whose full-lighting specular is sub-pixel at that range).
        radiance = ShadeDistantGround(s, ng, v, rel);
#else
#if LAYERED_UNLIT
        radiance = ShadeTerrain(s, alpha, ng, v, rel, depth, 0.0);
#else
        radiance = ShadeTerrain(s, alpha, ng, v, rel, depth, LocalLightCount);
#endif
#endif
    }

    // ---- Water ----
    [branch]
    if (water > 0.0)
    {
        // Slopes stored as unorm16: (t − ½) · 4 (OceanWaves.SlopeRange).
        float2 slopeA = tex2Dgrad(WaveSampler, waveUv, waveDx, waveDy).xy;
        float2 slopeB = tex2Dgrad(WaveSampler, waveUvB, waveDxB, waveDyB).zw;
        // Back from each cascade's frame to east/south.
        float2 waves = slopeA.x * float2(0.8, 0.6) + slopeA.y * float2(-0.6, 0.8)
                     + slopeB.x * float2(0.923077, 0.384615) + slopeB.y * float2(-0.384615, 0.923077);
        float4 foamNoise = Noise4(i.World.xy / 9.0 + p0.xy * (i.Frame.x * 0.15));
        // The water colour from the imagery's low frequencies (ships, wakes and glint averaged out), trusted where
        // the imagery is Sentinel-2 (≤ 40 m texels), not the base map; capped so residual glint cannot whiten it.
        WaterSurface w = EvaluateWater(m, waves, i.Frame.x, sea, max(shoreMetres, 0.0), min(imageryLow, 0.04),
                                       1.0 - smoothstep(40.0, 160.0, i.Info.x), foamNoise);
        // The aircraft's shadow on the water: shadow cascades within the focus range only.
        float visibility = 1.0;
        [branch]
        if (depth < 600.0)
        {
            float nl = dot(ng, ShadowLightDirection);
            visibility = nl > 0.0 ? LightVisibility(rel, ng, nl, depth, ScreenUv(rel) * LightScreenSize) : 0.0;
        }
        radiance = lerp(radiance, ShadeWater(w, ng, v, rel, visibility), water);
    }

    // ---- Night lights: radiance of the VIIRS composite on the built-up texels, as luminance ----
    // Only in the night variant (LAYERED_NIGHT, technique GlobeTerrainLayeredNight): the lamp-point code, even behind a
    // branch that daylight never takes, raised the register count of the whole shader and cost ~0.9 ms of terrain by day.
#if LAYERED_NIGHT
    [branch]
    if (p3.y > 0.0 && i.Info.w > 0.5)
    {
        // Radiance (SurfaceTile.DecodeLight, 255 / 24): of the lit road surface where the tile has streets (level 0;
        // B: signed distance to the nearest road surface, 16 per texel around 128, 255 = none), the area mean elsewhere
        // and in every mip.
        float viirs = exp2(surface.a * 10.625) - 1.0;
        float streetCode = surface.b * 255.0;
        // Lamps: high-pressure sodium (~2000 K, xy 0.52, 0.42) or 4000 K LED (xy 0.38, 0.38; São Paulo re-lamped most
        // streets in 2019–2022), by district; both on the blackbody locus, unit luminance in linear Rec.709.
        float4 lampSodium = TerrainParam(20.0);   // sodium rgb, lamp cell (m)
        float4 lampLed = TerrainParam(21.0);      // LED rgb, cell area (m²)
        float4 lampRange = TerrainParam(22.0);    // pixel sizes (m): points from .x–.y, the mean from .z–.w
        float4 lampPool = TerrainParam(23.0);     // LED share gain and offset, pool radius (m), pool area (m²)
        float ledShare = saturate(Noise4(i.World.xy / 512.0).w * lampPool.x - lampPool.y);
        float3 sodium = lampSodium.rgb, led = lampLed.rgb;
        // Near (pixels under ~3 m): the lit road surface itself, in pools under lamps ~30 m apart.
        float roadMetres = (streetCode - 128.0) / 16.0 * i.Info.y;
        float pools = 0.5 + Noise4(i.World.xy / 9.0).z;
        float3 emitted = (streetCode < 254.5 ? viirs * saturate(0.5 - roadMetres / max(m.PixelSize, 1.0)) * pools : viirs)
                       * lerp(sodium, led, ledShare);
        // Farther: the light gathered into lamp points (LampPoints). The cell grows with the pixel in octaves of 25 m
        // (a lamp per ~2.5 pixels), the two nearest octaves blended, so points stay sparse and bright to the horizon;
        // only beyond ~150–300 m pixels does the area mean take over.
        float far = smoothstep(lampRange.z, lampRange.w, m.PixelSize);
        float mid = smoothstep(lampRange.x, lampRange.y, m.PixelSize) * (1.0 - far);
        [branch]
        if (mid > 0.0)
        {
            float octave = max(log2(m.PixelSize * 2.5 / lampSodium.w), 0.0);
            float cellA = lampSodium.w * exp2(floor(octave));
            float3 pointsA = LampPoints(i.World.xy, uvS, surfaceTexels, i.Info.y, p3.w, m.PixelSize, cellA, ledShare, sodium, led, lampPool.z, lampPool.w);
            float3 pointsB = LampPoints(i.World.xy, uvS, surfaceTexels, i.Info.y, p3.w, m.PixelSize, cellA * 2.0, ledShare, sodium, led, lampPool.z, lampPool.w);
            emitted = lerp(emitted, lerp(pointsA, pointsB, frac(octave)), mid);
        }
        emitted = lerp(emitted, viirs * lerp(sodium, led, ledShare), far);
        // Not inside a loaded airport's grounds (W3): there the satellite sees the apron floodlights, which the airport
        // draws itself (pavement illuminance per vertex, lamp sprites, local lights); as emission it lit the infield
        // grass uniformly, cut sharp by the pavement.
        float outsideAirport = smoothstep(-15.0, 15.0, m.AirportMap.y);
        radiance += emitted * (p3.x * PreExposure * (1.0 - water) * outsideAirport);
    }
#endif

    // Debug views (TerrainLayerTextures.DebugView): 1 water, sea, surface layer; 2 land class; 3 shore distance;
    // 4 imagery albedo; 5 wave slopes; 6 wave pattern uv and footprint.
    float3 shown = ApplyAtmosphereCurved(DebugAerialPerspectiveInput(radiance), rel);
#if LAYERED_DEBUG
    [branch]
    if (p3.z > 0.5)
    {
        float3 debug = p3.z < 1.5 ? float3(water, sea, hasSurface)
                     : p3.z < 2.5 ? float3(landClass / 11.0, frac(landClass * 0.37), material.x)
                     : p3.z < 3.5 ? float3(saturate(shoreMetres / 200.0), saturate(-shoreMetres / 200.0), i.Info.y / 100.0)
                     : p3.z < 4.5 ? imagery * 4.0
                     : p3.z < 5.5 ? saturate(tex2Dgrad(WaveSampler, waveUv, waveDx, waveDy).xyx * 4.0 + 0.5)
                     : float3(frac(waveUv), saturate(footprint.x * p2.x * 128.0));
        shown = debug * SkyAmbient.g * 3.0;
    }
#endif
    PSOut o;
    o.Color = float4(shown, 1.0);
    o.LinearDepth = float4(depth, 0, 0, 1);
    // Inside the pavement outline the terrain loses the depth test to the pavement (W3, as in PS_Globe).
    o.Depth = LogDepth(depth * (1.0 + saturate(-edge) * 0.01));
    return o;
}
