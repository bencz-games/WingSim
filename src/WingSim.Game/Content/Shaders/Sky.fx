// Full-screen sky from the physically based sky-view tables, plus the solar disc at its true size.
// Drawn first, without depth writes; writes the far "sky" value to the linear-depth target.
// View rays come from the four frustum corner directions.
#include "Common.fxh"

float3 CornerTopLeft;
float3 CornerTopRight;
float3 CornerBottomLeft;
float3 CornerBottomRight;

float3 SunDiscRadiance;   // mean disc luminance E·T/Ω, cd/m² * PreExposure
float SunAngularRadius;   // rad (0.2666° at 1 au)
float PixelAngle;         // rad per pixel, for a one-pixel soft edge

struct VSIn
{
    float4 Position : POSITION0;  // clip-space xy of a full-screen triangle
    float2 Uv       : TEXCOORD0;
};

struct VSOut
{
    float4 Position : POSITION0;
    float3 Ray      : TEXCOORD0;
};

struct PSOut
{
    float4 Color       : COLOR0;
    float4 LinearDepth : COLOR1;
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

// Solar disc with linear limb darkening I(μ)/I(1) = 1 − u(1 − μ), normalised by (1 − u/3) so the disc
// still integrates to the solar illuminance. u ≈ (0.50, 0.58, 0.68) for the sRGB primaries, a fit to
// Neckel & Labs 1994 (stronger darkening in the blue). Angle from the chord for fp32 precision.
float3 SunDisc(float3 d)
{
    float3 c = d - SunDirection;
    float ang = sqrt(dot(c, c));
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
    float3 color = SkySample(d) + SunDisc(d);

    PSOut o;
    // fp16 tops out at 65504: keep the disc representable even with a large pre-exposure.
    o.Color = float4(min(color, 60000.0), 1.0);
    o.LinearDepth = float4(SkyLinearDepth, 0, 0, 1);
    return o;
}

technique Sky
{
    pass P0
    {
        VertexShader = compile VS_SHADERMODEL VS_Sky();
        PixelShader = compile PS_SHADERMODEL PS_Sky();
    }
}
