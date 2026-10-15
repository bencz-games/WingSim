// Tiled light culling (Forward+; Engine/Graphics/Lighting/LocalLightGrid.cs): one pixel per 32-px screen tile, the masks of
// the frame's local lights (the table in the lit effects' constants, LightingDecl.hlsli) that reach the tile's surfaces,
// which every lit pass reads as LocalLightData. A mask holds 48 bits in two floats of 24 (exact in fp32): (opaque 0–23,
// opaque 24–47, glass 0–23, glass 24–47).
// Opaque surfaces are the half-resolution depth pre-pass's: the tile's depth range split into 32 logarithmic slices, of
// which those holding a surface count (2.5D culling, Harada et al. 2012). Glass, which the pre-pass does not hold, may be
// anywhere from the camera to the farthest surface (8 slices of that range). A light reaches a slice when its reach sphere (where its pre-exposed
// illuminance falls below the shading cut-off) meets the tile's four side planes and the slice, the lit side of its
// shadow plane meets the slice's bounding sphere and, for a spot lamp, so does its cone (Wronski 2017): an apron
// floodlight's pool reaches the ground tiles under it, not every tile that spans the apron's depth, and the upper beacon
// none of the cockpit's.
#include "../Core/Common.hlsli"
#include "../Core/Fullscreen.hlsli"

cbuffer LightCullConstants : register(b0)
{
    float4x4 View;            // camera-relative render space → view space (camera looks along −z; rotation only)
    float4 Projection;        // x, y: projection scales (P11, P22); z near plane (m); w far plane (m)
    float4 Grid;              // x tiles across, y tiles down, z tile size (render px), w lights in the table
    float4 Target;            // x, y render size (px); z, w pre-pass size (px)
};

Texture2D<float4> Table : register(t0);           // three texels per light, 256 per row: (position, reach²), (axis, cos cutoff), shadow plane
SamplerState TableSampler : register(s0) = sampler_state { Texture = (Table); MinFilter = Point; MagFilter = Point; MipFilter = None; AddressU = Clamp; AddressV = Clamp; };
Texture2D<float4> PrepassDepth : register(t1);    // half-resolution view depth of the opaque scene (1e9 = sky)
SamplerState PrepassDepthSampler : register(s1) = sampler_state { Texture = (PrepassDepth); MinFilter = Point; MagFilter = Point; MipFilter = None; AddressU = Clamp; AddressV = Clamp; };

static const float TableRows = 1.0;               // LocalLightGrid.TableRows
static const uint LightsPerWord = 24u;            // bits per float of a mask (exact in fp32)
static const uint MaxLights = 40u;                // LocalLightGrid.MaxLights (MAX_LOCAL_LIGHTS)
static const uint Slices = 32u;                   // depth slices of a tile's surfaces
static const uint GlassSlices = 8u;               // depth slices of the glass range (camera to the farthest surface)

float4 TableTexel(uint index)
{
    return Table.SampleLevel(TableSampler, (float2(index & 255u, index >> 8) + 0.5) / float2(256.0, TableRows), 0);
}

float PrepassDepthAt(int x, int y)
{
    return PrepassDepth.SampleLevel(PrepassDepthSampler, (float2(x, y) + 0.5) / Target.zw, 0).r;
}

// The tile's frustum, shared by both masks.
struct TileFrustum
{
    float3 Axis;              // view-space direction of the tile's centre, z = −1
    float AxisLength;
    float HalfDiagonal;       // half the tile's diagonal at depth 1
};

// Whether the light reaches one of the `slices` (bits over [minDepth, maxDepth], slicesPerLog2 per octave): its depth
// extent overlaps them, and for one candidate the lit side of its shadow plane and its cone (spot lamps) meet the slice's
// bounding sphere (centred on the tile's axis at mid depth, radius |axis| (d1 − d0) / 2 + half diagonal · d1, by the
// triangle inequality on its corners).
bool ReachesSlices(TileFrustum f, uint slices, uint sliceCount, float minDepth, float maxDepth, float slicesPerLog2,
                   float3 p, float range, float3 dir, float cosA, float4 plane)
{
    float depth = -p.z;
    if (depth + range < minDepth || depth - range > maxDepth)
        return false;
    float s0 = floor(log2(max(depth - range, minDepth) / minDepth) * slicesPerLog2);
    float s1 = floor(log2(clamp(depth + range, minDepth, maxDepth) / minDepth) * slicesPerLog2);
    uint low = (uint)clamp(s0, 0.0, sliceCount - 1.0), high = (uint)clamp(s1, 0.0, sliceCount - 1.0);
    uint candidates = slices & ((high >= 31u ? 0xffffffffu : (2u << high) - 1u) & ~((1u << low) - 1u));
    float sinA = sqrt(saturate(1.0 - cosA * cosA));
    [loop] while (candidates != 0u)
    {
        uint slice = firstbitlow(candidates);
        candidates &= candidates - 1u;
        float d0 = minDepth * exp2(slice / slicesPerLog2), d1 = minDepth * exp2((slice + 1.0) / slicesPerLog2);
        float3 centre = f.Axis * (0.5 * (d0 + d1));
        float radius = f.AxisLength * 0.5 * (d1 - d0) + f.HalfDiagonal * d1;
        // Wholly behind the shadow plane: nothing lit there.
        if (dot(plane.xyz, centre) + plane.w < -radius)
            continue;
        if (cosA <= 0.0)
            return true;
        float3 v = centre - p;
        float along = dot(v, dir);
        float closest = cosA * sqrt(max(dot(v, v) - along * along, 0.0)) - along * sinA;
        if (closest <= radius && along <= radius + range && along >= -radius)
            return true;
    }
    return false;
}

float4 PS_Cull(FullscreenOut i) : SV_Target0
{
    uint2 pixel = (uint2)i.Position.xy;
    uint tile = pixel.y * 256u + pixel.x;
    uint tilesX = (uint)Grid.x;
    uint2 t = uint2(tile % tilesX, tile / tilesX);
    if (t.y >= (uint)Grid.y)
        return 0.0;

    // The surfaces of the tile in the half-resolution pre-pass, one texel wider on every side (a thin object the
    // pre-pass's samples missed, a pole or an antenna, has its neighbours' depth near its own): their depth range, then
    // which of the slices of it they occupy. Sky is no surface.
    float2 scale = Target.zw / Target.xy;
    int2 first = max((int2)floor(float2(t) * Grid.z * scale) - 1, 0);
    int2 last = min((int2)ceil(float2(t + 1u) * Grid.z * scale), (int2)Target.zw - 1);
    float minDepth = 1e30, maxDepth = 0.0;
    [loop] for (int y = first.y; y <= last.y; y++)
    {
        [loop] for (int x = first.x; x <= last.x; x++)
        {
            float d = PrepassDepthAt(x, y);
            if (d < 1e8)
            {
                minDepth = min(minDepth, d);
                maxDepth = max(maxDepth, d);
            }
        }
    }
    bool opaque = maxDepth > 0.0;
    // Opaque: the surfaces' range. Glass: the camera to the farthest surface (the far plane over sky).
    minDepth = max(opaque ? minDepth : Projection.z, Projection.z);
    maxDepth = max(opaque ? maxDepth : Projection.w, minDepth * 1.0001);
    float glassMin = Projection.z, glassMax = max(maxDepth, glassMin * 1.0001);
    float slicesPerLog2 = Slices / log2(maxDepth / minDepth);
    float glassSlicesPerLog2 = GlassSlices / log2(glassMax / glassMin);
    uint occupied = 0u;
    if (opaque)
    {
        [loop] for (int y = first.y; y <= last.y; y++)
        {
            [loop] for (int x = first.x; x <= last.x; x++)
            {
                float d = PrepassDepthAt(x, y);
                uint slice = (uint)clamp(log2(max(d, minDepth) / minDepth) * slicesPerLog2, 0.0, Slices - 1.0);
                occupied |= d < 1e8 ? 1u << slice : 0u;
            }
        }
    }

    // The tile's frustum: view-space tangents of its edges (x right, y up; the camera looks along −z).
    float2 ndc0 = float2(t) * Grid.z / Target.xy * 2.0 - 1.0;
    float2 ndc1 = float2(t + 1u) * Grid.z / Target.xy * 2.0 - 1.0;
    float left = ndc0.x / Projection.x, right = ndc1.x / Projection.x;
    float top = -ndc0.y / Projection.y, bottom = -ndc1.y / Projection.y;   // screen y runs down
    // Inward unit normals of the four side planes through the eye (a point at depth d has z = −d).
    float3 nLeft = normalize(float3(1.0, 0.0, left));
    float3 nRight = normalize(float3(-1.0, 0.0, -right));
    float3 nBottom = normalize(float3(0.0, 1.0, bottom));
    float3 nTop = normalize(float3(0.0, -1.0, -top));
    TileFrustum f;
    f.Axis = float3(0.5 * (left + right), 0.5 * (top + bottom), -1.0);
    f.AxisLength = length(f.Axis);
    f.HalfDiagonal = 0.5 * length(float2(right - left, top - bottom));

    uint lights = min((uint)Grid.w, MaxLights);
    uint4 words = 0u;
    [loop] for (uint k = 0; k < lights; k++)
    {
        float4 position = TableTexel(k * 3u);
        float range = sqrt(position.w);
        float3 p = mul(float4(position.xyz, 1.0), View).xyz;
        if (dot(nLeft, p) < -range || dot(nRight, p) < -range || dot(nBottom, p) < -range || dot(nTop, p) < -range)
            continue;
        float4 beam = TableTexel(k * 3u + 1u);
        float4 clip = TableTexel(k * 3u + 2u);
        float3 dir = normalize(mul(float4(beam.xyz, 0.0), View).xyz);
        // The shadow plane in view space (the view is a rotation: the offset is unchanged).
        float4 plane = float4(mul(float4(clip.xyz, 0.0), View).xyz, clip.w);
        uint bit = 1u << (k % LightsPerWord);
        bool high = k >= LightsPerWord;
        if (opaque && ReachesSlices(f, occupied, Slices, minDepth, maxDepth, slicesPerLog2, p, range, dir, beam.w, plane))
        {
            words.x |= high ? 0u : bit;
            words.y |= high ? bit : 0u;
        }
        if (ReachesSlices(f, (1u << GlassSlices) - 1u, GlassSlices, glassMin, glassMax, glassSlicesPerLog2, p, range, dir, beam.w, plane))
        {
            words.z |= high ? 0u : bit;
            words.w |= high ? bit : 0u;
        }
    }
    return float4(words);
}

technique Cull { pass P0 { VertexShader = compile vs_6_0 VS_Fullscreen(); PixelShader = compile ps_6_0 PS_Cull(); } }
