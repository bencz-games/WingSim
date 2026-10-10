// Shared scene shader code: shader models, logarithmic depth, BRDF building blocks and the sky.
// Surface shading with shadows, image-based lighting and ambient occlusion lives in Lighting.fxh.
// Conventions: render space is Y-up and camera-relative (camera at the origin). Colours are linear
// Rec.709 in photometric units (cd/m², lux). Every light/radiance uniform arrives already multiplied
// by PreExposure on the CPU, so scene shaders write L * PreExposure into the RGBA16F scene target and
// never tonemap: exposure, tonemapping and sRGB encoding happen once, in PostFinal.fx.

#if OPENGL
    #define VS_SHADERMODEL vs_3_0
    #define PS_SHADERMODEL ps_3_0
#else
    #define VS_SHADERMODEL vs_4_0
    #define PS_SHADERMODEL ps_4_0
#endif

static const float PI = 3.14159265;

// Value written to the linear-depth target by the sky (clouds treat anything beyond 1e8 m as sky).
static const float SkyLinearDepth = 1.0e9;

// Pre-exposure of this frame (see SkyLighting). Only absolute emitters (emissive materials) use it
// directly; lights and LUT scales already include it.
float PreExposure;

// ---- Logarithmic depth --------------------------------------------------------------------------
// depth = log2(1 + w) / log2(1 + far). Written per pixel so huge triangles near the camera stay exact.
float LogDepthFactor; // 1 / log2(far + 1)

float LogDepth(float viewDepth)
{
    return log2(max(1e-6, 1.0 + viewDepth)) * LogDepthFactor;
}

// ---- Lights -------------------------------------------------------------------------------------
float3 SunDirection;   // unit vector towards the sun
float3 SunColor;       // solar illuminance after atmospheric extinction, lux * PreExposure
float3 MoonDirection;  // unit vector towards the moon
float3 MoonColor;      // lunar illuminance after extinction, lux * PreExposure
float3 SkyAmbient;     // cosine-weighted mean sky radiance (E_sky / π), cd/m² * PreExposure (clouds; surfaces use the IBL)
float3 GroundAmbient;  // radiance of the ground seen from above, cd/m² * PreExposure

float D_GGX(float nh, float a)
{
    float a2 = a * a;
    float d = nh * nh * (a2 - 1.0) + 1.0;
    return a2 / (PI * d * d);
}

float V_SmithGGX(float nv, float nl, float a)
{
    float k = a * 0.5;
    return 0.25 / ((nv * (1.0 - k) + k) * (nl * (1.0 - k) + k));
}

float3 F_Schlick(float3 f0, float vh)
{
    return f0 + (1.0 - f0) * pow(1.0 - vh, 5.0);
}

// Geometric specular anti-aliasing (Kaplanyan 2016; Tokuyoshi & Kaplanyan 2019): widen the GGX lobe by
// the screen-space variance of the normal so sharp highlights do not sparkle without MSAA.
float SpecularAntiAliasedAlpha(float3 n, float a)
{
    float3 dndu = ddx(n);
    float3 dndv = ddy(n);
    float variance = 0.25 * (dot(dndu, dndu) + dot(dndv, dndv));
    float kernel = min(2.0 * variance, 0.18);
    return sqrt(saturate(a * a + kernel));
}

void AddDirectLight(float3 l, float3 illuminance, float3 n, float3 v, float3 albedo, float3 f0, float metallic, float a,
                    inout float3 diffuse, inout float3 specular)
{
    float nl = saturate(dot(n, l));
    float3 h = normalize(l + v);
    float nv = max(dot(n, v), 1e-3);
    float nh = saturate(dot(n, h));
    float vh = saturate(dot(v, h));
    float3 F = F_Schlick(f0, vh);
    specular += D_GGX(nh, a) * V_SmithGGX(nv, nl, a) * F * illuminance * nl;
    diffuse += (1.0 - F) * (1.0 - metallic) * albedo / PI * illuminance * nl;
}

// ---- Atmosphere --------------------------------------------------------------------------------
// Sky-view tables (SkyLighting): u = azimuth from the sun / π, v = zenith angle mapped non-linearly
// around the geometric horizon (Hillaire 2020). Table A = Rayleigh single scattering (with phase) +
// multiple scattering; table B = Mie single scattering without phase, multiplied per pixel by the
// Cornette-Shanks phase so the narrow aureole stays sharp. Values are normalised; the scales carry
// E_sun * PreExposure / normalisation.
texture SkyLutRayleigh;
sampler SkyLutRayleighSampler = sampler_state
{
    Texture = <SkyLutRayleigh>;
    MinFilter = Linear; MagFilter = Linear; MipFilter = None;
    AddressU = Clamp; AddressV = Clamp;
};
texture SkyLutMie;
sampler SkyLutMieSampler = sampler_state
{
    Texture = <SkyLutMie>;
    MinFilter = Linear; MagFilter = Linear; MipFilter = None;
    AddressU = Clamp; AddressV = Clamp;
};

float2 SkyLutSize;        // texels
float SkyRayleighScale;
float SkyMieScale;
float SkyHorizonZenith;   // zenith angle of the geometric horizon at the camera altitude, rad (> π/2)
float3 NightSkyRadiance;  // airglow + unresolved starlight at the zenith, cd/m² * PreExposure
float CameraAltitude;     // m MSL
float FogDensity;         // 1/m at sea level
float FogHeight;          // m

float MiePhase(float c)
{
    const float g = 0.8; // AtmosphericScattering.MieAsymmetry
    const float g2 = g * g;
    return 3.0 / (8.0 * PI) * (1.0 - g2) * (1.0 + c * c) / ((2.0 + g2) * pow(abs(1.0 + g2 - 2.0 * g * c), 1.5));
}

float2 SkyLutUv(float3 dir)
{
    float theta = acos(clamp(dir.y, -1.0, 1.0));
    float v = theta < SkyHorizonZenith
        ? 0.5 * (1.0 - sqrt(saturate(1.0 - theta / SkyHorizonZenith)))
        : 0.5 + 0.5 * sqrt(saturate((theta - SkyHorizonZenith) / (PI - SkyHorizonZenith)));
    float2 flatDir = dir.xz;
    float2 flatSun = SunDirection.xz;
    float cosPhi = dot(flatDir, flatSun) * rsqrt(max(dot(flatDir, flatDir) * dot(flatSun, flatSun), 1e-12));
    float u = acos(clamp(cosPhi, -1.0, 1.0)) / PI;
    return float2((u * (SkyLutSize.x - 1.0) + 0.5) / SkyLutSize.x, (v * (SkyLutSize.y - 1.0) + 0.5) / SkyLutSize.y);
}

// Dark-sky brightening towards the horizon relative to the zenith (airglow van Rhijn effect with
// extinction, Krisciunas & Schaefer 1991): X · 10^(−0.4 k (X − 1)), X = (1 − 0.96 sin² z)^−½, k = 0.172.
// Same function as Photometry.NightSkyGradient (1 at the zenith, 2.65 at the horizon).
float NightSkyGradient(float cosZenith)
{
    float mu = saturate(cosZenith);
    float airMass = rsqrt(1.0 - 0.96 * (1.0 - mu * mu));
    return airMass * exp2(-0.4 * 0.172 * 3.3219281 * (airMass - 1.0));
}

// Sky radiance (cd/m² * PreExposure) along a unit direction, without the solar disc.
float3 SkySample(float3 dir)
{
    float2 uv = SkyLutUv(dir);
    float3 rayleigh = tex2Dlod(SkyLutRayleighSampler, float4(uv, 0, 0)).rgb * SkyRayleighScale;
    float3 mie = tex2Dlod(SkyLutMieSampler, float4(uv, 0, 0)).rgb * SkyMieScale;
    return rayleigh + mie * MiePhase(dot(dir, SunDirection)) + NightSkyRadiance * NightSkyGradient(dir.y);
}

// Aerial perspective: exponential haze integrated analytically along the view ray, in-scattered
// light taken from the sky table in the same direction (so distant terrain melts into the horizon).
float3 ApplyAtmosphere(float3 color, float3 cameraRelativePos)
{
    float dist = length(cameraRelativePos);
    float3 dir = cameraRelativePos / max(dist, 1e-3);
    float k = FogDensity * exp(-max(CameraAltitude, 0.0) / FogHeight);
    float dy = dir.y * dist / FogHeight;
    float opticalDepth = abs(dy) > 1e-4 ? k * dist * (1.0 - exp(-dy)) / dy : k * dist;
    float transmittance = exp(-opticalDepth);
    float3 haze = SkySample(normalize(float3(dir.x, max(dir.y, -0.02), dir.z)));
    return color * transmittance + haze * (1.0 - transmittance);
}
