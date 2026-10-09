// Full-screen sky from the physically based radiance table, plus the sun disc, its aureole and stars.
// Drawn first, without depth writes. View rays come from the four frustum corner directions.
#include "Common.fxh"

float3 CornerTopLeft;
float3 CornerTopRight;
float3 CornerBottomLeft;
float3 CornerBottomRight;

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

VSOut VS_Sky(VSIn i)
{
    VSOut o;
    o.Position = float4(i.Position.xy, 1.0, 1.0);
    float3 top = lerp(CornerTopLeft, CornerTopRight, i.Uv.x);
    float3 bottom = lerp(CornerBottomLeft, CornerBottomRight, i.Uv.x);
    o.Ray = lerp(top, bottom, i.Uv.y);
    return o;
}

float StarField(float3 d)
{
    // Hash a fine grid of directions; a tiny fraction of cells hold a star of random brightness.
    float3 cell = floor(d * 350.0);
    float h = frac(sin(dot(cell, float3(12.9898, 78.233, 37.719))) * 43758.5453);
    float star = step(0.9965, h) * (h - 0.9965) / 0.0035;
    return star * star * saturate(d.y * 4.0);
}

float4 PS_Sky(VSOut i) : COLOR0
{
    float3 d = normalize(i.Ray);
    float3 color = SkySample(d);

    // Sun disc: angular radius 0.2666° (cos = 0.9999892), limb darkening, narrow aureole.
    float cosSun = dot(d, SunDirection);
    float disc = smoothstep(0.9999885, 0.9999898, cosSun);
    float limb = sqrt(saturate((cosSun - 0.9999892) / (1.0 - 0.9999892)));
    color += SunColor * disc * (0.5 + 0.5 * limb) * 4000.0 * saturate(d.y * 50.0 + 1.0);
    color += SunColor * pow(saturate(cosSun), 2000.0) * 2.0;

    // Night: stars above the horizon, fading in at astronomical twilight.
    color += StarField(d) * NightFactor * 0.04;

    return float4(ToneMap(color), 1.0);
}

technique Sky
{
    pass P0
    {
        VertexShader = compile VS_SHADERMODEL VS_Sky();
        PixelShader = compile PS_SHADERMODEL PS_Sky();
    }
}
