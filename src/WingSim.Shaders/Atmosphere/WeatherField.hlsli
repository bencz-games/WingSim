// The weather medium at a point (Engine/Graphics/Atmosphere/AtmosphereRenderer.cs): fog with its patches, uniform
// precipitation below the cloud base and the shafts under the cells of a Cb or TCu layer, with the light they scatter
// (the sun through the clouds' shadow and the fog above, the sunlight the fog diffuses, the diffuse field of sky and
// ground). One definition for the medium pass (Passes/Atmosphere, PS_March) and the image-based lighting's environment
// (Passes/Ibl), so a wet runway reflects the rain and the shafts the frame shows in front of the sky.
// Requires WeatherFieldDecl.hlsli, Medium.hlsli (FogProfile) and CloudShadow.hlsli.
#ifndef WINGSIM_ATMOSPHERE_WEATHERFIELD
#define WINGSIM_ATMOSPHERE_WEATHERFIELD

static const float LargeScale = 0.1731;          // CloudWeatherMap.LargeScale
static const float LargeScaleAmplitude = 0.35;   // CloudWeatherMap.LargeScaleAmplitude

// Schlick's approximation of Henyey-Greenstein: k = 1.55g − 0.55g³.
float PhaseSchlick(float mu, float g)
{
    float k = 1.55 * g - 0.55 * g * g * g;
    float d = 1.0 - k * mu;
    return (1.0 - k * k) / (4.0 * PI * d * d);
}

// Fog droplets: forward lobe plus the isotropic part that multiple scattering leaves in a dense medium.
float FogPhase(float mu)
{
    return lerp(1.0 / (4.0 * PI), PhaseSchlick(mu, MediumLight.y), 0.6);
}

// Fog optical depth above height h, per unit area (sun through the fog over the point).
float FogAbove(float h)
{
    return FogParams.x * (h <= FogParams.y ? (FogParams.y - h) + 1.0 / FogParams.z
                                           : exp(-(h - FogParams.y) * FogParams.z) / FogParams.z);
}

// 2D patch field: 0.25…1.75 around 1 for patchiness 1; advection fog adds a bank edge along the drift.
float FogPatches(float3 p)
{
    float2 uv = float2(p.x, -p.z) * FogPatch.z + FogPatch.xy;
    float n = NoiseTexture.SampleLevel(NoiseSampler, uv, 0).r * 0.65 + NoiseTexture.SampleLevel(NoiseSampler, uv * 3.7 + 0.31, 0).g * 0.35;
    return saturate(1.0 + FogParams.w * (n - 0.5) * 3.0);
}

// Local cover of the precipitating layer (CloudLayers.LocalCoverage): shafts fall where the cells are.
float ShaftCover(float3 p)
{
    float2 xy = float2(p.x, -p.z) * ShaftLayer.x;
    float2 rg = WeatherTexture.SampleLevel(WeatherSampler, xy + ShaftUv.xy, 0).rg;
    float large = WeatherTexture.SampleLevel(WeatherSampler, xy * LargeScale + ShaftUv.zw, 0).b;
    float field = lerp(rg.r, rg.g, ShaftShape.x) + (large - 0.5) * LargeScaleAmplitude;
    return saturate(ShaftShape.y + (field - ShaftLayer.y) * ShaftLayer.z);
}

// Height of the medium's top: no fog or precipitation above it.
float MediumTop()
{
    float top = -1e6;
    if (FogParams.x > 0.0)
        top = FogParams.y + 4.0 / FogParams.z;
    if (PrecipParams.x > 0.0 || ShaftLayer.w > 0.5)
        top = max(top, max(PrecipParams.y, ShaftShape.w));
    return top;
}

// The diffuse light of the medium seen along rd: the first-order (Eddington, P1) field whose hemispherical irradiances
// are the sky's from above and the ground's from below, L(ω) = L0 + L1·ω.y with L0 = (S + G)/2 and L1 = 3(S − G)/4 (S, G:
// SkyAmbient, GroundAmbient as E/π). One scattering of that field by a phase of mean cosine g sends L0 + g·L1·rd.y along
// rd; along the optically thick paths of a fog or a rain the multiple scattering returns the field itself, which is what
// is used. Half each whatever the direction made the fog as bright looking up as level: sky/level 1.01 in m-p-fog-day
// (with g·L1, 1.10) against 1.23–1.29 in the photographs inside a dense fog by day
// (data/cache/reference-photos/fog-airport).
float3 MediumAmbient(float3 rd)
{
    float3 l0 = 0.5 * (SkyAmbient + GroundAmbient);
    float3 l1 = 0.75 * (SkyAmbient - GroundAmbient);
    return max(l0 + rd.y * l1, 0.0) * MediumLight.x;
}

struct MediumPoint
{
    float Sigma;     // extinction of fog and precipitation, 1/m
    float3 Source;   // the radiance they scatter towards the eye per unit of their opacity (albedo not included)
    float VCloud;    // the sun's transmittance through the clouds (and a cell over a shaft) at the point
    float Shaft;     // shaft weight at the point (0..1)
};

// The medium at camera-relative p (altitude h). fogPhase: FogPhase of the view–sun angle; sunUp: the sun's elevation
// sine, at least 0.03; ambient: MediumAmbient(rd) of the view ray.
MediumPoint MediumAt(float3 p, float h, float fogPhase, float sunUp, float3 ambient)
{
    MediumPoint m;
    float sigmaFog = 0.0;
    float fogAbove = 0.0;
    [branch] if (FogParams.x > 0.0)
    {
        sigmaFog = FogParams.x * FogProfile(h);
        [branch] if (FogParams.w > 0.01 && sigmaFog > FogParams.x * 0.01)
            sigmaFog *= FogPatches(p);
        fogAbove = FogAbove(h);
    }
    float sigmaRain = h < PrecipParams.y && PrecipParams.z < 0.5 ? PrecipParams.x : 0.0;
    float shaft = 0.0;
    [branch] if (ShaftLayer.w > 0.5 && h < ShaftShape.w)
    {
        shaft = smoothstep(0.45, 0.9, ShaftCover(p));
        // Shafts thin towards the ground (evaporation) and blend into the cell's base over ~400 m.
        float hn = saturate((h - PrecipParams.w) / max(ShaftShape.w - PrecipParams.w, 1.0));
        float fadeTop = 1.0 - 0.6 * smoothstep(ShaftShape.w - 400.0, ShaftShape.w, h);
        sigmaRain += ShaftShape.z * shaft * lerp(0.55, 1.0, hn) * fadeTop;
    }
    m.Sigma = sigmaFog + sigmaRain;
    m.Shaft = shaft;

    // Sun visibility: clouds (the transmittance cascades), the cell above a shaft, and the fog above this point.
    float vCloud = 1.0 - 0.85 * shaft;
    [branch] if (CloudShadowParams.z > 0.5)
        vCloud *= CloudShadow(p);
    float vSun = vCloud * exp(-fogAbove / sunUp);
    m.VCloud = vCloud;

    // The sun light the fog above scattered out of the beam diffuses down as a nearly isotropic radiance
    // (≈ E·sinθ·(1 − T)·0.75/π): what makes fog glow white. Under a cell the sky above is its dark base: grey, a third
    // of the open sky's light.
    float3 diffused = SunColor * (vCloud * sunUp * (1.0 - vSun / max(vCloud, 1e-4)) * 0.75 / PI);
    float3 cellAmbient = Luminance(ambient) * 0.6;
    m.Source = SunColor * (vSun * fogPhase) + diffused + lerp(ambient, cellAmbient, shaft);
    return m;
}

#endif
