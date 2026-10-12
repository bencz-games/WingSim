// Workstream W2: the layered globe-terrain material (docs/WORLD_DATA.md §8) — satellite imagery as albedo,
// land class for roughness and close-range detail, water (sea, lakes, rivers) with FFT waves, Cox–Munk glint,
// Fresnel sky reflection, depth absorption and foam, and night lights. Used by Terrain.fx's GlobeTerrainLayered
// technique, a pixel shader of its own (ps_3_0: 224 constants and 16 samplers per shader).
//
// Budget: no new pixel-shader uniforms. Per-tile values come from the vertex shader (LayerUv, LayerInfo);
// per-frame values from palette texels 16+ (TerrainParam, written by TerrainLayerTextures.WriteParameters).
// Samplers declare anisotropic wrap states (LAYER_SAMPLER); the per-tile textures are kept off their edges in the
// shader instead of clamping (ClampToTexture).
//
// Requires before inclusion: GroundCommon.fxh, GroundCover.fxh (palette sampler), TerrainMaterial.fxh (input struct).
#ifndef TERRAIN_LAYERS_FXH
#define TERRAIN_LAYERS_FXH

// Declared sampler states (anisotropic, wrap): these slots also serve other shaders of the effect, and MonoGame
// leaves a slot with the state of the last pass that declared one there — the procedural pixel shader's palette
// sampler (point, clamp) on the wave slot clamped every wave read to one texel.
#define LAYER_SAMPLER(name) texture name##Texture; sampler name##Sampler = sampler_state { Texture = <name##Texture>; MinFilter = Anisotropic; MagFilter = Linear; MipFilter = Linear; MaxAnisotropy = 4; AddressU = Wrap; AddressV = Wrap; };

LAYER_SAMPLER(Imagery)       // 1024², BC1, sRGB-encoded linear albedo (Sentinel-2 L2A)
LAYER_SAMPLER(Surface)       // 512² (1024² at level 11) RGBA8: water distance, class × 20 + sea, streets, night lights (SurfaceTile.cs)
LAYER_SAMPLER(DetailGrass)   // packed photo detail (DetailTextures.cs): normal xy, AO, luminance ratio / 2
LAYER_SAMPLER(DetailSoil)
LAYER_SAMPLER(Wave)          // 128² half, synthesised on the GPU: slopes of cascade A (rg, 409.6 m) and B (ba, 78.8 m), rotated frames

// Palette texels after the 16 land-cover colours (layout: TerrainLayerTextures.WriteParameters).
float4 TerrainParam(float i)
{
    return tex2Dlod(PaletteSampler, float4((i + 16.5) / PALETTE_TEXELS, 0.5, 0, 0));
}

// Keeps a sample's whole footprint inside the texture (no wrap-around at the tile border, no sampler state).
float2 ClampToTexture(float2 uv, float2 footprint, float texels)
{
    float2 margin = 0.5 * footprint + 0.5 / texels;
    return clamp(uv, margin, 1.0 - margin);
}

struct LayeredSurface
{
    float3 Albedo;
    float Roughness;
    float3 Normal;
    float Occlusion;
    float Water;        // 0..1 coverage of the pixel
    float Emission;     // night-light luminance × PreExposure (lamp colour applied by the caller)
};

// ---- Water ------------------------------------------------------------------------------------------------
struct WaterSurface
{
    float3 Normal;
    float Alpha;        // GGX alpha of the unresolved slopes (glint width)
    float3 Body;        // water-leaving reflectance (diffuse albedo of the water column and seabed)
    float Foam;
};

// Mean square slope of the spectrum below the wavenumber k: α/4 · E1(x), x = β ω0⁴ / (g k)², with
// E1(x) ≈ e^-x ln(1 + e^-γ / x) (exact as x → 0, where it matters; OceanSpectrum.ResolvedSlopeVariance).
float ResolvedSlopes(float k, float4 p1, float4 p2)
{
    // (Literals keep ≥ 1e-6: MojoShader writes six decimals.)
    float x = p1.z / max(k * k, 1e-6);
    return p2.w * exp(-x) * log(1.0 + 0.5615 / max(x, 1e-6));
}

// waves: the resolved slope of both cascades (east, south), already filtered to the pixel by the mips.
WaterSurface EvaluateWater(TerrainMaterialInput m, float2 waves, float time, float sea, float shoreMetres,
                           float3 imageryAlbedo, float imageryTrust, float4 noise)
{
    WaterSurface w;
    float4 p0 = TerrainParam(0.0);   // wind dir x, z, speed, time
    float4 p1 = TerrainParam(1.0);   // σ² sea, σ² lake, x coefficient, whitecap coverage
    float4 p2 = TerrainParam(2.0);   // pattern scales, Nyquist of cascade B, α/4
    float4 p4 = TerrainParam(4.0);   // deep-water reflectance, seabed albedo
    float4 p5 = TerrainParam(5.0);   // diffuse attenuation K_d

    // Inland water: fetch-limited, a mirror in calm air. Slopes scale with the square root of the variance.
    float variance = lerp(p1.y, p1.x, sea);
    float amplitude = sqrt(variance / max(p1.x, 1e-6));
    float2 slope = waves * amplitude;
    // What the waves cannot show at this pixel goes into the BRDF (Cox–Munk total minus the resolved part).
    float k = min(PI / max(m.PixelSize, 0.05), p2.z);
    float unresolved = max(variance - ResolvedSlopes(k, p1, p2) * amplitude * amplitude, 1e-4);
    w.Alpha = sqrt(unresolved);
    w.Normal = normalize(m.Normal + float3(-slope.x, 0.0, -slope.y));

    // Water body: semi-infinite water over a sand seabed through the bathymetric depth (two-flow,
    // R = R∞ (1 − e^{−2 K_d H}) + ρ_b e^{−2 K_d H}) for clear ocean; inland water, shallow coasts and every sea
    // the 10 m imagery covers from the imagery itself (imageryTrust: Sentinel-2 sees the real water colour —
    // the green-grey of a turbid bay, plankton, sediment plumes — which the clear-water model turns turquoise
    // over a shallow seabed; ~0.004 of it is skylight reflected at the surface). The coarse base map's flat
    // navy ocean is no water colour, so there the model stays.
    float3 attenuation = exp(-2.0 * p5.rgb * max(m.WaterDepth, 0.0));
    float3 sea3 = p4.rgb * (1.0 - attenuation) + p4.w * float3(1.0, 0.9, 0.72) * attenuation;
    float3 image = max(imageryAlbedo - 0.004, 0.0015);
    w.Body = lerp(image, sea3, sea * saturate(m.WaterDepth / 15.0) * (1.0 - imageryTrust));

    // Foam: the swash band along the coast and whitecaps above ~7 m/s (Monahan's coverage), animated.
    float wind = p0.z;
    float t = time;
    float band = 8.0 + 2.5 * wind;
    float swash = saturate(1.0 - shoreMetres / band) * saturate(wind / 4.0);
    swash *= smoothstep(0.45, 0.75, frac(shoreMetres / band * 0.8 - t * 0.12 + noise.x * 0.6));
    float caps = smoothstep(1.0 - p1.w * 6.0, 1.0 - p1.w * 4.0, noise.y * 0.6 + saturate(length(slope) * 2.0) * 0.4);
    float near = saturate(4.0 / max(m.PixelSize, 0.1));
    // Far away the pattern averages into its coverage (whitecaps brighten the sea seen from altitude).
    w.Foam = sea * lerp(p1.w + swash * 0.3, saturate(swash + caps), near);
    return w;
}

// Night lamps seen from a distance: one lamp per cell (cellGround metres on the ground) at a random place, carrying
// its cell's light — the area-mean radiance at the lamp, read at level 0 (zero off the streets, so lamps line the
// roads; the plain mean where the tile has no streets) times the cell area — shown as its pool of light or in the
// one pixel that holds it. The mean over many cells is the measured radiance, but concentrated into points bright
// enough to keep their colour (the eye loses colour below ~0.1 cd/m², PostFinal's Mesopic). Returns radiance in
// the light channel's units (nW cm⁻² sr⁻¹) times the lamp colour.
// world: pattern coordinates (Mercator m); secLat: Mercator m per ground m; surfaceTexels: texels per side of the
// surface texture; texelMetres: its texel (m).
float3 LampPoints(float2 world, float2 uvSurface, float surfaceTexels, float texelMetres, float secLat, float pixel, float cellGround,
                  float ledShare, float3 sodium, float3 led, float poolRadius, float poolArea)
{
    float cellMerc = cellGround * secLat;
    float2 cell = floor(world / cellMerc);
    float4 h = Cell4(cell + cellGround);   // a different lamp layout per cell size
    float2 lamp = (cell + 0.25 + 0.5 * h.xy) * cellMerc;
    // Clamped to the texture: the samplers wrap (LAYER_SAMPLER), and a lamp past the edge of a tile's own texture
    // read the opposite edge; the edge texel is the nearest data there is (an ancestor texture covers it anyway).
    float2 lampUv = ClampToTexture(uvSurface + (lamp - world) / (secLat * surfaceTexels * texelMetres), float2(0.0, 0.0), surfaceTexels);
    float4 at = tex2Dgrad(SurfaceSampler, lampUv, float2(0.0, 0.0), float2(0.0, 0.0));
    float code = at.b * 255.0;
    float lampMean = (exp2(at.a * 10.625) - 1.0) * (code > 254.5 ? 1.0 : saturate(0.5 - (code - 128.0) / 16.0));
    float offset = length(lamp - world) / secLat;
    float radius = max(0.5 * pixel, poolRadius);
    float inside = saturate(0.5 + (radius - offset) / (0.5 * radius));
    return lampMean * cellGround * cellGround / max(pixel * pixel, poolArea) * inside * (h.z < ledShare ? led : sodium);
}

// All water, near and far, through one function (two paths left a seam where they met): sun glint with the
// Cox–Munk lobe, Fresnel reflection of the prefiltered sky, the light coming out of the water and foam.
// sunVisibility: the shadow cascades near the aircraft (its shadow on the water), 1 beyond.
float3 ShadeWater(WaterSurface w, float3 ng, float3 v, float3 rel, float sunVisibility)
{
    float3 n = w.Normal;
    float roughness = sqrt(w.Alpha);
    float nv = max(dot(n, v), 1e-3);
    float2 dfg = EnvDfg(nv, roughness);
    float3 albedo = lerp(w.Body, float3(0.6, 0.6, 0.6), w.Foam);
    float f0 = lerp(0.02, 0.04, w.Foam);
    float3 diffuse = 0, specular = 0;
    float sun = step(0.0, dot(ng, SunDirection));
    AddDirectLight(SunDirection, SunColor * (sun * sunVisibility * CloudShadow(rel)), n, v, albedo, float3(f0, f0, f0), 0.0, w.Alpha, diffuse, specular);
    AddDirectLight(MoonDirection, MoonColor, n, v, albedo, float3(f0, f0, f0), 0.0, w.Alpha, diffuse, specular);
    float3 r = reflect(-v, n);
    float3 env = IblSpecular(r, roughness);
    float fe = f0 * dfg.x + dfg.y;
    float3 irradiance = max(SkyIrradiance(n) + GroundIrradiance(n), 0.0);
    return diffuse + specular + fe * env + albedo * (1.0 - fe) * irradiance / PI;
}

// ---- Land ---------------------------------------------------------------------------------------------------
float3 DetailRatio(sampler s, NoTile t, inout float3 n, inout float ao, float3 ng, float strength)
{
    float4 a = SampleA(s, t);
    float4 b = SampleB(s, t);
    float wb = NoTileWeight(t, a.aaa, b.aaa);
    float4 d = lerp(a, b, wb);
    float3 nTs = UnpackNormal(float3(d.rg, 0.0));
    n = PerturbNormal(n, nTs, 0.6 * strength);
    ao = lerp(ao, d.b, strength);
    return lerp(1.0, d.a * 2.0, strength);
}

#endif
