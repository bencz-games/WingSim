// Full-screen passes: the engine draws an oversized triangle (Graphics/Post/FullScreenTriangle.cs) whose vertices carry the
// clip-space position and the screen uv, (0, 0) top-left, (1, 1) bottom-right.
#ifndef WINGSIM_CORE_FULLSCREEN
#define WINGSIM_CORE_FULLSCREEN

struct FullscreenIn
{
    float4 Position : POSITION0;
    float2 Uv : TEXCOORD0;
};

struct FullscreenOut
{
    float4 Position : SV_Position;
    float2 Uv : TEXCOORD0;
};

FullscreenOut VS_Fullscreen(FullscreenIn i)
{
    FullscreenOut o;
    o.Position = float4(i.Position.xy, 0.0, 1.0);
    o.Uv = i.Uv;
    return o;
}

#endif
