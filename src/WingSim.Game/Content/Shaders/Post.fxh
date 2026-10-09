// Shared post-processing code: full-screen triangle vertex shader and colour helpers.

#if OPENGL
    #define VS_SHADERMODEL vs_3_0
    #define PS_SHADERMODEL ps_3_0
#else
    #define VS_SHADERMODEL vs_4_0
    #define PS_SHADERMODEL ps_4_0
#endif

static const float3 LuminanceWeights = float3(0.2126, 0.7152, 0.0722); // Rec.709 Y

struct PostVSIn
{
    float4 Position : POSITION0;  // clip-space xy of an oversized triangle
    float2 Uv       : TEXCOORD0;  // (0,0) top-left, (1,1) bottom-right on screen
};

struct PostVSOut
{
    float4 Position : POSITION0;
    float2 Uv       : TEXCOORD0;
};

PostVSOut VS_FullScreen(PostVSIn i)
{
    PostVSOut o;
    o.Position = float4(i.Position.xy, 0.0, 1.0);
    o.Uv = i.Uv;
    return o;
}

float Luminance(float3 c)
{
    return dot(c, LuminanceWeights);
}
