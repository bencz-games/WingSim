// The compute path of WingSim's MonoGame fork checked inside a real frame (--check-compute; research 14 R2 §5, phase R2.0;
// Engine/Graphics/Compute/ComputeProbe.cs). After the opaque scene, three passes:
//   CopyDepth  a pixel pass copies the linear depth (point read) into an R32F target: the truth the probe is checked against;
//   Probe      a compute shader (8 × 8 groups) reads the same linear depth (written by the frame's raster passes just
//              before: graphics → compute) and a StructuredBuffer<uint> (the 64 MB pattern of the upload test), and writes
//              an RGBA32F storage image (RWTexture2D);
//   Sample     a pixel pass samples that image into an RGBA32F target (compute → graphics, in the same command buffer).
// Every value the probe writes is exact in fp32 (integers below 2^24, a copied depth), so the check compares bit for bit:
//   r  the linear depth at the pixel;
//   g  ProbeHash(x, y, frame) & 0xFFFFFF;
//   b  Pattern[ProbeHash(x, y, frame) % elements] & 0xFFFFFF;
//   a  1.
// ComputeProbe.ProbeHash is the same hash on the CPU.
#include "../Core/Fullscreen.hlsli"

cbuffer ProbeConstants : register(b0)
{
    float4 Size;              // x, y image size (px); z frame number of the probe; w unused
};

Texture2D<float4> LinearDepth : register(t0);     // the frame's R32F view depth (m, 1e9 = sky)
SamplerState LinearDepthSampler : register(s0) = sampler_state { Texture = (LinearDepth); MinFilter = Point; MagFilter = Point; MipFilter = None; AddressU = Clamp; AddressV = Clamp; };
StructuredBuffer<uint> Pattern : register(t1);    // the uploaded pattern
Texture2D<float4> ProbeImage : register(t2);      // Output, sampled by the Sample pass
SamplerState ProbeImageSampler : register(s2) = sampler_state { Texture = (ProbeImage); MinFilter = Point; MagFilter = Point; MipFilter = None; AddressU = Clamp; AddressV = Clamp; };
[[vk::image_format("rgba32f")]] RWTexture2D<float4> Output : register(u0);

// Integer hash of a pixel and a frame (MurmurHash2's mix after a spatial hash): every pixel reads a different element.
uint ProbeHash(uint x, uint y, uint frame)
{
    uint h = (x * 73856093u) ^ (y * 19349663u) ^ (frame * 83492791u);
    h ^= h >> 13;
    h *= 0x5bd1e995u;
    h ^= h >> 15;
    return h;
}

float DepthAt(float2 pixelCentre)
{
    return LinearDepth.SampleLevel(LinearDepthSampler, pixelCentre / Size.xy, 0).r;
}

[numthreads(8, 8, 1)]
void CS_Probe(uint3 id : SV_DispatchThreadID)
{
    if (id.x >= (uint)Size.x || id.y >= (uint)Size.y)
        return;
    uint elements, stride;
    Pattern.GetDimensions(elements, stride);
    uint h = ProbeHash(id.x, id.y, (uint)Size.z);
    float depth = DepthAt(float2(id.xy) + 0.5);
    Output[id.xy] = float4(depth, (float)(h & 0xFFFFFFu), (float)(Pattern[h % elements] & 0xFFFFFFu), 1.0);
}

float4 PS_CopyDepth(FullscreenOut i) : SV_Target0
{
    return float4(DepthAt(i.Position.xy), 0.0, 0.0, 0.0);
}

float4 PS_Sample(FullscreenOut i) : SV_Target0
{
    return ProbeImage.SampleLevel(ProbeImageSampler, i.Position.xy / Size.xy, 0);
}

technique CopyDepth
{
    pass P0
    {
        VertexShader = compile vs_6_0 VS_Fullscreen();
        PixelShader = compile ps_6_0 PS_CopyDepth();
    }
}

technique Probe
{
    pass P0
    {
        ComputeShader = compile cs_6_0 CS_Probe();
    }
}

technique Sample
{
    pass P0
    {
        VertexShader = compile vs_6_0 VS_Fullscreen();
        PixelShader = compile ps_6_0 PS_Sample();
    }
}
