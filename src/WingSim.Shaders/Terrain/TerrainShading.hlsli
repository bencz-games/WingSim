// Lighting and output of the globe terrain (Passes/Terrain): the material's input and output structs, the aerial
// perspective along the curved Earth, the depth pre-pass rejection, and the choice between full lighting and the
// distant-ground model.
// Requires: Ground/GroundCommon.hlsli (and what it requires), and in the pixel cbuffer TerrainCameraAltitude,
// TerrainCurvature and LocalLightReach.
#ifndef WINGSIM_TERRAIN_SHADING
#define WINGSIM_TERRAIN_SHADING

struct TerrainMaterialInput
{
    float3 Position;      // camera-relative render position, m
    float Distance;       // to the camera, m
    float3 View;          // unit vector towards the camera
    float3 Normal;        // geometric (mesh) normal, render space, unit
    float WaterDepth;     // depth of water below the surface, m (0 on land)
    float2 TileUv;        // 0..1 across the data tile (north-west origin)
    float4 World;         // world-anchored pattern coordinates (Mercator m, x east, y south): detail xy, macro zw
    float PixelSize;      // pixel footprint on the ground, m
    float Height;         // approximate height of the point above the ellipsoid, m
    float4 Airport;       // signed distances (m): pavement edge, airport grounds, runway strip, unpaved runway
};

struct TerrainSurface
{
    float3 Albedo;
    float Roughness;
    float3 Normal;        // shading normal, render space
    float Occlusion;      // material ambient occlusion
};

// Aerial perspective along the curved Earth: the aerosol's and the air's (Rayleigh, per channel) exponential extinction
// with the altitude change along the ray taken from the true height of the end point (render y plus the curvature drop
// d²/2R) instead of the flat-Earth y, so the terrain towards a 400 km horizon is not drowned in sea-level haze; and the
// in-scatter relit by the light at the camera like the rest of the scene (AerialPerspective.hlsli, Sky.hlsli
// RelitInScatter). The terrain alone used to take the clear sky's in-scatter and the aerosol's grey extinction: under a
// sunrise overcast its hills wore the sunlit haze of a clear sunrise, lighter than the deck behind them, and distant
// ground did not turn blue (FECHA 4.14; research 16 §2 item 14).
float3 ApplyAtmosphereCurved(float3 color, float3 rel)
{
    float dist = length(rel);
    float3 dir = rel / max(dist, 1e-3);
    float rise = rel.y + dot(rel.xz, rel.xz) * TerrainCurvature;
    float h0 = max(CameraAltitude, 0.0);
    float dyM = rise / FogHeight;
    float dyR = rise / RayleighScaleHeight;
    float pathM = abs(dyM) > 1e-4 ? dist * (1.0 - exp(-dyM)) / dyM : dist;
    float pathR = abs(dyR) > 1e-4 ? dist * (1.0 - exp(-dyR)) / dyR : dist;
    float3 transmittance = exp(-(FogDensity * exp(-h0 / FogHeight) * pathM + RayleighExtinction * (exp(-h0 / RayleighScaleHeight) * pathR)));
    // The air's light along the true ray (curvature included), not the sky beyond it: no line at the sea horizon on
    // the hills that rise above it (R-FIX item 9).
    float3 haze = RelitInScatter(dir, dist, transmittance, CloudShadow(0.0))
                  + NightSkyRadiance * NightSkyGradient(dir.y) * (1.0 - transmittance);
    return color * transmittance + haze;
}

// True when the half-resolution depth pre-pass (the AO map's y) shows something nearer at all four texels around this
// pixel: the fragment is hidden behind a hill or the aircraft. The per-pixel log depth defeats the early depth test, so
// without this every layer of overlapping relief would be shaded in full. The max of four keeps silhouettes intact.
bool HiddenByPrepass(float3 rel, float depth)
{
    float2 t = ScreenUv(rel) * AoParams.xy - 0.5;
    float2 base = (floor(t) + 0.5) * AoParams.zw;
    float d00 = AoMap.SampleLevel(AoSampler, base, 0).y;
    float d10 = AoMap.SampleLevel(AoSampler, base + float2(AoParams.z, 0.0), 0).y;
    float d01 = AoMap.SampleLevel(AoSampler, base + float2(0.0, AoParams.w), 0).y;
    float d11 = AoMap.SampleLevel(AoSampler, base + AoParams.zw, 0).y;
    return AoEnabled > 0.1 && depth > max(max(d00, d10), max(d01, d11)) * 1.03 + 3.0;
}

// Beyond this view depth rough land away from the aircraft is lit by ShadeDistantGround (m): about where GTAO's
// half-resolution texels stop resolving ground detail.
static const float FullShadingDistance = 600.0;

// Rough ground away from the camera and the aircraft: the terms of ShadeSurface that still matter there, without what
// cannot reach it (the aircraft's shadow outside the focus cascade, its lamps, screen-space AO), and with the environment
// specular of a roughness ≥ 0.5 lobe taken from the irradiance SH, which is as blurry as that lobe.
float3 ShadeDistantGround(TerrainSurface s, float3 ng, float3 v, float3 rel)
{
    float3 n = s.Normal;
    float nv = max(dot(n, v), 1e-3);
    float2 dfg = EnvDfg(nv, s.Roughness);
    float3 fss = 0.04 * dfg.x + dfg.y;
    float3 kD = s.Albedo * (1.0 - fss);
    float sun = saturate(dot(n, SunDirection)) * step(0.0, dot(ng, SunDirection));
    float3 direct = SunColor * (sun * CloudShadow(rel)) + MoonColor * saturate(dot(n, MoonDirection));
    float3 irradiance = max(SkyIrradiance(n) + GroundIrradiance(n), 0.0);
    float3 r = reflect(-v, n);
    float3 reflected = max(SkyIrradiance(r) + GroundIrradiance(r), 0.0);
    return kD / PI * (direct + irradiance * s.Occlusion) + fss * reflected / PI;
}

// Full lighting only where its extra terms can matter: near the camera (screen-space AO, prefiltered specular), on
// glossy surfaces, inside the aircraft's focus shadow cascade (its shadow on the ground at any distance) and within
// reach of its lamps; the distant model elsewhere, cross-faded over FullShadingDistance … 1.5 × (a hard switch drew a
// line across the ground). lamps: LocalLightCount, or a literal 0 where no lamp can reach, which compiles the loop out.
float3 ShadeTerrain(TerrainSurface s, float alpha, float3 ng, float3 v, float3 rel, float depth, float lamps)
{
    float3 toLights = rel - LocalLightReach.xyz;
    bool inLampReach = dot(toLights, toLights) < LocalLightReach.w * LocalLightReach.w;
    float2 focusUv = mul(float4(rel, 1.0), CsmFocusTransform).xy;
    bool inFocusShadow = CsmFocusParams.w > 0.5 && all(abs(focusUv - 0.5) < 0.5);
    float far = (s.Roughness < 0.5 || inFocusShadow || inLampReach) ? 0.0
              : saturate((depth - FullShadingDistance) / (0.5 * FullShadingDistance));
    float3 radiance = 0.0;
    [branch] if (far < 1.0)
    {
        SurfaceLighting lighting = MakeSurfaceLighting(rel, ng, depth);
        lighting.Occlusion = s.Occlusion;
        lighting.LocalLights = inLampReach ? lamps : 0.0;
        ShadingResult r = ShadeSurfaceWithAlpha(s.Albedo, 0.0, s.Roughness, alpha, s.Normal, v, lighting);
        radiance = r.Diffuse + r.Specular;
    }
    [branch] if (far > 0.0)
        radiance = lerp(radiance, ShadeDistantGround(s, ng, v, rel), far);
    return radiance;
}

// The terrain fragment, written with the curved-Earth air. Inside the pavement outline (edge < 0) the terrain loses the
// depth test to the pavement drawn before it: up to 1 % of the distance farther (1 m at 100 m), which covers the
// terrain mesh rising above the shoulders.
GroundOutput FinishTerrain(float3 shown, float depth, float edge)
{
    return MakeGroundOutput(shown, depth, 1.0 + saturate(-edge) * 0.01);
}

#endif
