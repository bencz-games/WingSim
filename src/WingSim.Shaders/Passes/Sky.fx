// Full-screen sky from the physically based sky-view tables and the city skyglow, drawn first, without depth writes; writes
// the far "sky" value to the linear-depth target. The solar disc at its true size is its own pass (SunDisc), drawn after
// the cloud composite over the sky pixels only and multiplied by the clouds' exact transmittance towards it
// (Atmosphere/BodyTransmittance.hlsli, N1 decision 11). View rays come from the four frustum corner directions.
#include "../Core/Common.hlsli"
#include "../Core/Frame.hlsli"
#include "../Atmosphere/SkyDecl.hlsli"
#include "../Atmosphere/BodyTransmittanceDecl.hlsli"

cbuffer SkyConstants : register(b0)
{
    FRAME_CONSTANTS
    SKY_CONSTANTS
    float3 CornerTopLeft;
    float3 CornerTopRight;
    float3 CornerBottomLeft;
    float3 CornerBottomRight;
    float3 SunDiscRadiance;   // mean disc luminance E·T/Ω, cd/m² · PreExposure
    float SunAngularRadius;   // rad (0.2666° at 1 au)
    float SunDiscAspect;      // vertical / horizontal diameter as refraction shows it (≈ 0.8 on a sea-level horizon)
    float PixelAngle;         // rad per pixel, for a one-pixel soft edge
    // City skyglow (SkyglowModel): luminance profile at 0.5, 3, 8, 15 | 30, 50, 70, 90° elevation, times a colour, with
    // a first azimuthal harmonic towards the brightest part of the horizon (fading to none at the zenith).
    float3 SkyglowColor;      // colour × lights on × PreExposure (0 = none)
    float4 SkyglowLow;
    float4 SkyglowHigh;
    float4 SkyglowLobe;       // xyz: horizontal unit vector (render space), w: gain at 8°
};

SKY_RESOURCES(0)
BODY_TRANSMITTANCE_RESOURCES(1)
#include "../Atmosphere/Sky.hlsli"
#include "../Atmosphere/BodyTransmittance.hlsli"

float3 Skyglow(float3 d)
{
    static const float elevations[8] = { 0.5, 3.0, 8.0, 15.0, 30.0, 50.0, 70.0, 90.0 };
    float profile[8] = { SkyglowLow.x, SkyglowLow.y, SkyglowLow.z, SkyglowLow.w,
                         SkyglowHigh.x, SkyglowHigh.y, SkyglowHigh.z, SkyglowHigh.w };
    float el = max(degrees(asin(clamp(d.y, -1.0, 1.0))), 0.5);
    float v = profile[0];
    [unroll] for (uint k = 0; k < 7; k++)
    {
        if (el > elevations[k])
            v = lerp(profile[k], profile[k + 1], saturate((el - elevations[k]) / (elevations[k + 1] - elevations[k])));
    }
    float2 h = d.xz / max(length(d.xz), 1e-4);
    float lobe = SkyglowLobe.w * dot(h, SkyglowLobe.xz) * saturate((1.0 - sin(radians(el))) / 0.861);
    return SkyglowColor * (v * max(1.0 + lobe, 0.0));
}

struct VSIn
{
    float4 Position : POSITION0;  // clip-space xy of a full-screen triangle
    float2 Uv : TEXCOORD0;
};

struct VSOut
{
    float4 Position : SV_Position;
    float3 Ray : TEXCOORD0;
};

struct PSOut
{
    float4 Color : SV_Target0;
    float4 LinearDepth : SV_Target1;
};

VSOut VS_Sky(VSIn i)
{
    VSOut o;
    o.Position = float4(i.Position.xy, 1.0, 1.0);
    float3 top = lerp(CornerTopLeft, CornerTopRight, i.Uv.x);
    float3 bottom = lerp(CornerBottomLeft, CornerBottomRight, i.Uv.x);
    o.Ray = lerp(top, bottom, i.Uv.y);
    return o;
}

// Solar disc with linear limb darkening I(μ)/I(1) = 1 − u(1 − μ), normalised by (1 − u/3) so the disc still integrates
// to the solar illuminance. u ≈ (0.50, 0.58, 0.68) for the sRGB primaries, a fit to Neckel & Labs 1994. Angle from the
// chord for fp32 precision.
float3 SunDisc(float3 d)
{
    // Refraction squeezes the low disc vertically (its lower limb is lifted more than the upper): an ellipse about the
    // sun's direction, the vertical across it divided by the aspect.
    float3 c = d - SunDirection;
    float3 vertical = float3(0.0, 1.0, 0.0) - SunDirection * SunDirection.y;
    float vLen2 = dot(vertical, vertical);
    float cv = vLen2 > 1e-8 ? dot(c, vertical) * rsqrt(vLen2) : 0.0;
    float3 ch = c - (vLen2 > 1e-8 ? vertical * rsqrt(vLen2) * cv : 0.0);
    float ang = sqrt(dot(ch, ch) + cv * cv / max(SunDiscAspect * SunDiscAspect, 1e-4));
    float edge = saturate((SunAngularRadius - ang) / PixelAngle + 0.5);
    float r = saturate(ang / SunAngularRadius);
    float mu = sqrt(1.0 - r * r);
    const float3 u = float3(0.50, 0.58, 0.68);
    float3 limb = (1.0 - u * (1.0 - mu)) / (1.0 - u / 3.0);
    return SunDiscRadiance * limb * edge;
}

PSOut PS_Sky(VSOut i)
{
    float3 d = normalize(i.Ray);
    PSOut o;
    o.Color = float4(min(SkySample(d) + Skyglow(d), HdrCap), 1.0);
    o.LinearDepth = float4(SkyLinearDepth, 0, 0, 1);
    return o;
}

// Additive, depth-tested against the opaque scene at the far plane (VS_Sky's z = 1): the disc only where the sky shows.
float4 PS_SunDisc(VSOut i) : SV_Target0
{
    float3 disc = SunDisc(normalize(i.Ray));
    [branch] if (all(disc <= 0.0))
        discard;
    // Keep the disc representable in fp16 even with a large pre-exposure.
    return float4(min(disc * BodyTransmittance(BODY_SUN), HdrCap), 1.0);
}

technique Sky { pass P0 { VertexShader = compile vs_6_0 VS_Sky(); PixelShader = compile ps_6_0 PS_Sky(); } }
technique SunDisc { pass P0 { VertexShader = compile vs_6_0 VS_Sky(); PixelShader = compile ps_6_0 PS_SunDisc(); } }
