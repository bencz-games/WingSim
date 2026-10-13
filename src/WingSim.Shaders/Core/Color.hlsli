// Colour-space conversions (linear Rec.709/sRGB primaries, D65).
#ifndef WINGSIM_CORE_COLOR
#define WINGSIM_CORE_COLOR

// Exact sRGB OETF (IEC 61966-2-1).
float3 LinearToSrgb(float3 c)
{
    c = saturate(c);
    float3 lo = c * 12.92;
    float3 hi = 1.055 * pow(max(c, 0.0031308), 1.0 / 2.4) - 0.055;
    return select(c <= 0.0031308, lo, hi);
}

// Exact sRGB decoding (IEC 61966-2-1), per component.
float3 SrgbToLinear(float3 c)
{
    float3 lo = c / 12.92;
    float3 hi = pow(max((c + 0.055) / 1.055, 1e-6), 2.4);
    return select(c <= 0.04045, lo, hi);
}

// Linear sRGB → CIE XYZ (D65).
float3 LinearSrgbToXyz(float3 c)
{
    return float3(dot(c, float3(0.4124564, 0.3575761, 0.1804375)),
                  dot(c, float3(0.2126729, 0.7151522, 0.0721750)),
                  dot(c, float3(0.0193339, 0.1191920, 0.9503041)));
}

// Linear sRGB ↔ Oklab (Ottosson 2020).
float3 LinearSrgbToOklab(float3 c)
{
    float3 lms = float3(dot(c, float3(0.4122214708, 0.5363325363, 0.0514459929)),
                        dot(c, float3(0.2119034982, 0.6806995451, 0.1073969566)),
                        dot(c, float3(0.0883024619, 0.2817188376, 0.6299787005)));
    lms = exp2(log2(max(lms, 1.0e-6)) / 3.0);
    return float3(dot(lms, float3(0.2104542553, 0.7936177850, -0.0040720468)),
                  dot(lms, float3(1.9779984951, -2.4285922050, 0.4505937099)),
                  dot(lms, float3(0.0259040371, 0.7827717662, -0.8086757660)));
}

float3 OklabToLinearSrgb(float3 o)
{
    float3 lms = float3(dot(o, float3(1.0, 0.3963377774, 0.2158037573)),
                        dot(o, float3(1.0, -0.1055613458, -0.0638541728)),
                        dot(o, float3(1.0, -0.0894841775, -1.2914855480)));
    lms = lms * lms * lms;
    return float3(dot(lms, float3(4.0767416621, -3.3077115913, 0.2309699292)),
                  dot(lms, float3(-1.2684380046, 2.6097574011, -0.3413193965)),
                  dot(lms, float3(-0.0041960863, -0.7034186147, 1.7076147010)));
}

#endif
