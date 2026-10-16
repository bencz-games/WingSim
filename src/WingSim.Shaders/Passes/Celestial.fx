// Night sky: catalogue stars as photometric point sprites and the Moon as a shaded disc, both additive. The stars are drawn
// after the sky and before opaque geometry (no depth test: geometry drawn later covers them); the Moon after the cloud
// composite, at the far plane and depth-tested against the opaque scene, times the clouds' exact transmittance towards
// it (Atmosphere/BodyTransmittance.hlsli, N1 decision 11: a full Moon through the march's 1 % floor outshone a night
// storm's base). Brightness is physical: each star
// delivers its illuminance E·T(airmass) spread over a normalised Gaussian footprint of ~2 pixels, so visibility emerges
// from the sky luminance and the exposure instead of an artistic "night factor".
#include "../Core/Common.hlsli"
#include "../Core/Frame.hlsli"
#include "../Atmosphere/BodyTransmittanceDecl.hlsli"

cbuffer CelestialConstants : register(b0)
{
    FRAME_CONSTANTS
    float SkyHorizonZenith;      // zenith angle of the geometric horizon at the camera altitude, rad
    float4x4 ViewProj;           // rotation-only view · projection
    float3x3 CelestialToRender;  // J2000 equatorial direction → render direction (rotation)
    float4 StarRefraction[8];    // refraction (rad) at true elevations e_h + (90° − e_h)·(k/31)³, k = 0…31 (SkyLighting)
    float StarRefractionHorizon; // e_h: true elevation of the apparent horizon, rad
    float3 StarOpticalDepth;     // zenith optical depth at the camera altitude (per channel)
    float2 ScreenSize;           // pixels
    float PixelSolidAngle;       // sr per pixel at the screen centre
    float PixelAngle;            // rad per pixel
    float StarSigma;             // Gaussian footprint radius, pixels
    float Time;                  // s, for scintillation
    float Scintillation;         // relative twinkle amplitude at the zenith (decreases with altitude)
    // Moon disc
    float3 MoonRight;            // render-space vectors spanning the disc, length tan(angular radius)
    float3 MoonUp;
    float3 MoonDiscRadiance;     // radiance of a fully lit disc point at normal incidence (Lommel-Seeliger), · PreExposure
    float3 EarthshineRadiance;   // faint light on the night side, · PreExposure
};

BODY_TRANSMITTANCE_RESOURCES(0)
#include "../Atmosphere/BodyTransmittance.hlsli"

// Kasten & Young (1989) relative air mass, valid down to the horizon.
float AirMass(float sinElevation)
{
    float h = degrees(asin(clamp(sinElevation, 0.0, 1.0)));
    return 1.0 / (max(sinElevation, 0.0) + 0.50572 * pow(max(h + 6.07995, 1e-3), -1.6364));
}

float3 Extinction(float3 dir)
{
    return exp(-StarOpticalDepth * AirMass(dir.y));
}

struct StarIn
{
    float3 Direction : POSITION0;   // J2000 unit vector
    float2 Corner : TEXCOORD0;      // quad corner, ±1
    float4 Flux : TEXCOORD1;        // rgb: illuminance above the atmosphere (lux), a: random phase
};

struct StarOut
{
    float4 Position : SV_Position;
    float2 Offset : TEXCOORD0;                  // pixels from the star centre
    nointerpolation float3 Flux : TEXCOORD1;    // lux · PreExposure after extinction and twinkle
};

// A true direction lifted by the refraction of the air above the camera (the table traced through the column).
float3 Refract(float3 dir)
{
    float e = asin(clamp(dir.y, -1.0, 1.0));
    float t = pow(saturate((e - StarRefractionHorizon) / (0.5 * PI - StarRefractionHorizon)), 1.0 / 3.0) * 31.0;
    uint k = min((uint)t, 30u);
    float r0 = StarRefraction[k >> 2][k & 3];
    float r1 = StarRefraction[(k + 1) >> 2][(k + 1) & 3];
    float r = lerp(r0, r1, saturate(t - k));
    float2 horizontal = dir.xz * rsqrt(max(dot(dir.xz, dir.xz), 1e-12));
    float raised = e + r;
    return float3(horizontal.x * cos(raised), sin(raised), horizontal.y * cos(raised));
}

StarOut VS_Star(StarIn i)
{
    StarOut o;
    float3 dir = Refract(normalize(mul(i.Direction, CelestialToRender)));
    // A point 1 m away in that direction: valid depth, same x, y, w as the direction itself.
    float4 clip = mul(float4(dir, 1.0), ViewProj);
    float halfSize = 3.0 * StarSigma;
    clip.xy += i.Corner * halfSize * 2.0 / ScreenSize * clip.w;
    bool visible = acos(clamp(dir.y, -1.0, 1.0)) < SkyHorizonZenith;
    o.Position = visible ? clip : 0.0;   // degenerate below the horizon
    o.Offset = i.Corner * halfSize;

    float airMass = AirMass(dir.y);
    float twinkle = 1.0 + Scintillation * min(airMass, 6.0) * 0.5
        * (sin(Time * (11.0 + 7.0 * i.Flux.a) + i.Flux.a * 40.0) + sin(Time * (17.0 + 5.0 * i.Flux.a) + i.Flux.a * 90.0));
    o.Flux = i.Flux.rgb * exp(-StarOpticalDepth * airMass) * max(twinkle, 0.0) * PreExposure;
    return o;
}

float4 PS_Star(StarOut i) : SV_Target0
{
    float s2 = StarSigma * StarSigma;
    float kernel = exp(-dot(i.Offset, i.Offset) / (2.0 * s2)) / (2.0 * PI * s2); // integrates to 1 over pixels
    return float4(i.Flux * kernel / PixelSolidAngle, 1.0);
}

struct MoonIn
{
    float4 Corner : POSITION0;   // xy: quad corner, ±1
};

struct MoonOut
{
    float4 Position : SV_Position;
    float2 Disc : TEXCOORD0;     // position on the disc in lunar radii
};

static const float MoonQuadScale = 1.1;

MoonOut VS_Moon(MoonIn i)
{
    MoonOut o;
    float2 q = i.Corner.xy * MoonQuadScale;
    float3 dir = MoonDirection + q.x * MoonRight + q.y * MoonUp;
    float4 clip = mul(float4(dir, 1.0), ViewProj);
    // A quad whose corners straddle the w = 0 plane (Moon ~90° off the view axis) would project into long slivers:
    // drop it unless the Moon is clearly in front of the camera.
    float centreW = mul(float4(MoonDirection, 1.0), ViewProj).w;
    // At the far plane (z = w), so the depth test keeps it behind every opaque surface.
    o.Position = centreW > 0.05 ? clip.xyww : 0.0;
    o.Disc = q;
    return o;
}

float MoonHash(float2 p)
{
    return frac(sin(dot(p, float2(127.1, 311.7))) * 43758.5453);
}

float MoonNoise(float2 p)
{
    float2 i = floor(p);
    float2 f = frac(p);
    f = f * f * (3.0 - 2.0 * f);
    return lerp(lerp(MoonHash(i), MoonHash(i + float2(1, 0)), f.x), lerp(MoonHash(i + float2(0, 1)), MoonHash(i + float2(1, 1)), f.x), f.y);
}

float4 PS_Moon(MoonOut i) : SV_Target0
{
    float r2 = dot(i.Disc, i.Disc);
    float pixelInRadii = PixelAngle / max(length(MoonRight), 1e-6);
    float coverage = saturate((1.0 - sqrt(r2)) / pixelInRadii + 0.5);
    float z = sqrt(saturate(1.0 - r2));
    float3 right = normalize(MoonRight);
    float3 up = normalize(MoonUp);
    // Surface normal on the visible hemisphere (towards the observer is −MoonDirection).
    float3 n = i.Disc.x * right + i.Disc.y * up - z * MoonDirection;
    float mu0 = dot(n, SunDirection);   // the Sun is ~400× farther than the Moon: same direction
    float mu = z;
    // Lommel-Seeliger BRDF: a full Moon looks flat, without limb darkening.
    float lit = mu0 > 0.0 ? mu0 / (mu0 + mu) : 0.0;
    // Maria: darker low-albedo basins (cheap stand-in for an albedo map).
    float maria = MoonNoise(i.Disc * 2.3 + 4.0) * 0.6 + MoonNoise(i.Disc * 5.1 + 9.0) * 0.4;
    float albedo = lerp(1.15, 0.7, smoothstep(0.45, 0.7, maria));
    float3 L = (MoonDiscRadiance * 2.0 * lit + EarthshineRadiance * (mu0 <= 0.0 ? 1.0 : 0.0)) * albedo;
    return float4(L * (Extinction(MoonDirection) * coverage * BodyTransmittance(BODY_MOON)), 1.0);
}

technique Stars { pass P0 { VertexShader = compile vs_6_0 VS_Star(); PixelShader = compile ps_6_0 PS_Star(); } }
technique Moon { pass P0 { VertexShader = compile vs_6_0 VS_Moon(); PixelShader = compile ps_6_0 PS_Moon(); } }
