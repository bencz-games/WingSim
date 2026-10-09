// Shared shader code: shader models, logarithmic depth, lighting and tone mapping.
// Conventions: render space is Y-up, camera-relative (camera at the origin), linear colours,
// tone mapping + gamma applied at the end of every opaque pixel shader.

#if OPENGL
    #define VS_SHADERMODEL vs_3_0
    #define PS_SHADERMODEL ps_3_0
#else
    #define VS_SHADERMODEL vs_4_0
    #define PS_SHADERMODEL ps_4_0
#endif

static const float PI = 3.14159265;

// ---- Logarithmic depth --------------------------------------------------------------------------
// depth = log2(1 + w) / log2(1 + far). Written per pixel so huge triangles near the camera stay exact.
float LogDepthFactor; // 1 / log2(far + 1)

float LogDepth(float viewDepth)
{
    return log2(max(1e-6, 1.0 + viewDepth)) * LogDepthFactor;
}

// ---- Lighting -----------------------------------------------------------------------------------
float3 SunDirection;   // unit vector towards the sun
float3 SunColor;       // illuminance, linear
float3 SkyAmbient;     // hemispheric ambient from above
float3 GroundAmbient;  // hemispheric ambient from below
float Exposure;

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

float3 ShadePbr(float3 albedo, float metallic, float roughness, float3 n, float3 v)
{
    float3 l = SunDirection;
    float3 h = normalize(l + v);
    float nl = saturate(dot(n, l));
    float nv = max(dot(n, v), 1e-3);
    float nh = saturate(dot(n, h));
    float vh = saturate(dot(v, h));
    float a = max(roughness * roughness, 0.002);

    float3 f0 = lerp(float3(0.04, 0.04, 0.04), albedo, metallic);
    float3 F = F_Schlick(f0, vh);
    float3 specular = D_GGX(nh, a) * V_SmithGGX(nv, nl, a) * F;
    float3 diffuse = (1.0 - F) * (1.0 - metallic) * albedo / PI;
    float3 direct = (diffuse + specular) * SunColor * nl;

    // Hemispheric ambient + a cheap environment specular term (sky reflected in the paint).
    float up = n.y * 0.5 + 0.5;
    float3 ambient = lerp(GroundAmbient, SkyAmbient, up);
    float3 r = reflect(-v, n);
    float3 envSpec = lerp(GroundAmbient, SkyAmbient, saturate(r.y * 0.5 + 0.5)) * F_Schlick(f0, nv) * (1.0 - roughness * 0.7);
    return direct + ambient * albedo * (1.0 - metallic * 0.8) + envSpec;
}

// ---- Atmosphere --------------------------------------------------------------------------------
// Sky radiance table: columns = azimuth relative to the sun (0..π), rows = s = sqrt((elev + 10°)/100°).
texture SkyLutTexture;
sampler SkyLutSampler = sampler_state
{
    Texture = <SkyLutTexture>;
    MinFilter = Linear; MagFilter = Linear; MipFilter = None;
    AddressU = Clamp; AddressV = Clamp;
};

float CameraAltitude;   // m MSL
float FogDensity;       // 1/m at sea level
float FogHeight;        // m
float NightFactor;      // 0 day .. 1 night

static const float LutColumns = 8.0;
static const float LutRows = 16.0;

float3 SkySample(float3 dir)
{
    float elevationDeg = degrees(asin(clamp(dir.y, -1.0, 1.0)));
    float s = sqrt(saturate((elevationDeg + 10.0) / 100.0));
    float2 flatDir = dir.xz;
    float2 flatSun = SunDirection.xz;
    float cosPhi = dot(flatDir, flatSun) * rsqrt(max(dot(flatDir, flatDir) * dot(flatSun, flatSun), 1e-8));
    float phi = acos(clamp(cosPhi, -1.0, 1.0)) / PI;
    float2 uv = float2((phi * (LutColumns - 1.0) + 0.5) / LutColumns, (s * (LutRows - 1.0) + 0.5) / LutRows);
    return tex2Dlod(SkyLutSampler, float4(uv, 0, 0)).rgb;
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
    float3 haze = SkySample(float3(dir.x, max(dir.y, -0.02), dir.z));
    return color * transmittance + haze * (1.0 - transmittance);
}

// ---- Tone mapping -------------------------------------------------------------------------------
// ACES filmic fit (Narkowicz 2015) followed by the exact sRGB transfer curve (the back buffer is not
// an sRGB surface). A plain gamma 2.2 lifts the darkest values and washes out night scenes.
float3 LinearToSrgb(float3 c)
{
    float3 low = c * 12.92;
    float3 high = 1.055 * pow(max(c, 0.0031308), 1.0 / 2.4) - 0.055;
    return lerp(high, low, step(c, 0.0031308));
}

float3 ToneMap(float3 hdr)
{
    float3 x = hdr * Exposure;
    float3 mapped = saturate((x * (2.51 * x + 0.03)) / (x * (2.43 * x + 0.59) + 0.14));
    return LinearToSrgb(mapped);
}
