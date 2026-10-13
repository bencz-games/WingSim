// Octahedral environment mapping, render-space y as the pole (the CPU twin is Engine/Graphics/Lighting/Octahedral.cs).
#ifndef WINGSIM_LIGHTING_OCTAHEDRAL
#define WINGSIM_LIGHTING_OCTAHEDRAL

float2 OctSignNotZero(float2 v)
{
    return select(v >= 0.0, float2(1.0, 1.0), float2(-1.0, -1.0));
}

float2 OctEncode(float3 d)
{
    float2 p = d.xz / (abs(d.x) + abs(d.y) + abs(d.z));
    if (d.y < 0.0)
        p = (1.0 - abs(p.yx)) * OctSignNotZero(p);
    return p * 0.5 + 0.5;
}

float3 OctDecode(float2 uv)
{
    float2 p = uv * 2.0 - 1.0;
    float y = 1.0 - abs(p.x) - abs(p.y);
    if (y < 0.0)
        p = (1.0 - abs(p.yx)) * OctSignNotZero(p);
    return normalize(float3(p.x, y, p.y));
}

#endif
