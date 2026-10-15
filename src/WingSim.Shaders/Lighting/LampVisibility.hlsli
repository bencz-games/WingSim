// Occlusion of the lamps drawn after the anti-aliasing resolve (the aircraft's lamp sprites, Passes/Lights; the airport's
// lights, Passes/AirportLights), Engine/Graphics/Lights/LampVisibility.cs. Include after LampVisibilityDecl.hlsli's
// declarations.
//
// The depth those lamps are tested against was rasterised with the TAA jitter: one sample per pixel, at a sub-pixel
// position that moves every frame. A lamp is usually smaller than a pixel, so one depth sample decides it, and next to a
// silhouette (a runway light behind the fin, the tail light on the tail cone) that sample falls on the occluder in some
// frames and beside it in others: the lamp blinked. The scene itself does not blink there because the TAA averages its
// samples over the jitter cycle; the lamps get the same treatment, per lamp:
//  - each frame a visibility pass measures S, the share of the lamp's sharp image that this frame's depth leaves visible
//    (LampFootprintVisibility), one texel per lamp in the history atlas;
//  - the texel keeps the last 8 values, one full cycle of the Halton (2, 3) jitter (TemporalMath.DefaultSampleCount),
//    and the lamp is drawn with their mean. On a still view the 8 samples are the same 8 every cycle, so the mean is
//    exactly constant; an occluder edge crossing the lamp fades it over ~1 pixel of travel instead of popping;
//  - a lamp wider than a pixel keeps the shape of its occlusion: each pixel of its image is tested, and the image is
//    renormalised to the mean (LampHistoryRead's S_now is this frame's share).
// Every texture is read through a point sampler (SampleLevel), never Load: MonoGame binds an effect's textures through its
// samplers, and a texture only loaded is left unbound.
// The depth test itself:
//  - is registered with the jitter (an unjittered point q is at depth-map coordinate q·scale + jitter), bilinear between
//    the four nearest samples;
//  - takes a sample as an occluder only if the surface it shows, extrapolated along its own depth slope to the lamp's line
//    of sight, still lies in front: ground seen at a grazing angle spans hundreds of metres per pixel near the horizon,
//    and its sample half a pixel below a distant runway light is far nearer than the light without hiding it. The slope
//    is the smaller one-sided difference on each axis, so a silhouette's depth step is not mistaken for slope, and none
//    at a local depth minimum (a thin occluder, LampSlope).
#ifndef WINGSIM_LIGHTING_LAMPVISIBILITY
#define WINGSIM_LIGHTING_LAMPVISIBILITY

static const float LampStampWrap = 8388608.0;   // 2^23: stamps stay exact in a float channel
static const int LampMaxTapsPerAxis = 24;       // larger images are sampled with a stride

// Unjittered target pixel position (pixel units, y down) → continuous depth-map coordinate.
float2 LampDepthCoord(float2 targetPixel)
{
    return targetPixel * LampDepthMap.z + LampDepthMap.xy;
}

// Depth slope along one axis from the one-sided differences ahead and behind: the smaller one where both have the same
// sign (a surface whose depth keeps rising or falling: ground towards the horizon, a fuselage curving away), zero where
// they differ (a local extremum: a strut or a wing edge one or two pixels thick, nearer than everything around it,
// whose neighbours give no slope of its own).
float LampSlope(float ahead, float behind)
{
    return ahead * behind > 0.0 ? min(abs(ahead), abs(behind)) : 0.0;
}

// 1 when the surface depth texel t shows does not hide a lamp at depth limit (m, the lamp's depth with the caller's margin)
// whose line of sight crosses the depth map at coord.
float LampTexelClear(Texture2D<float4> depth, SamplerState pointSampler, int2 size, int2 t, float2 coord, float limit)
{
    float2 texel = 1.0 / float2(size);
    float2 uv = (float2(t) + 0.5) * texel;
    float d = depth.SampleLevel(pointSampler, uv, 0).r;
    float l = depth.SampleLevel(pointSampler, uv - float2(texel.x, 0.0), 0).r;
    float r = depth.SampleLevel(pointSampler, uv + float2(texel.x, 0.0), 0).r;
    float u = depth.SampleLevel(pointSampler, uv - float2(0.0, texel.y), 0).r;
    float b = depth.SampleLevel(pointSampler, uv + float2(0.0, texel.y), 0).r;
    float2 slope = float2(LampSlope(r - d, d - l), LampSlope(b - d, d - u));
    float reach = length(float2(t) + 0.5 - coord) + 0.5;
    return d + length(slope) * reach >= limit ? 1.0 : 0.0;
}

// Visibility of a point of the lamp at depth-map coordinate coord: bilinear over the four nearest depth samples.
float LampPointVisible(Texture2D<float4> depth, SamplerState pointSampler, int2 size, float2 coord, float limit)
{
    float2 t = coord - 0.5;
    int2 base = int2(floor(t));
    float2 f = t - float2(base);
    float v00 = LampTexelClear(depth, pointSampler, size, base, coord, limit);
    float v10 = LampTexelClear(depth, pointSampler, size, base + int2(1, 0), coord, limit);
    float v01 = LampTexelClear(depth, pointSampler, size, base + int2(0, 1), coord, limit);
    float v11 = LampTexelClear(depth, pointSampler, size, base + int2(1, 1), coord, limit);
    return lerp(lerp(v00, v10, f.x), lerp(v01, v11, f.x), f.y);
}

// Sharp-image kernel of a lamp (flat disc of radius disc px with a Gaussian edge σ px) at r px from its centre.
float LampKernel(float r, float disc, float sigma)
{
    float edge = max(r - disc, 0.0);
    return exp(-edge * edge / (2.0 * sigma * sigma));
}

// Visibility of the lamp's image at offset (target px from the centre): the point of the lens disc nearest to it is
// what is hidden or not (the point-spread blur forms after the occlusion, in the lens or the eye).
float LampImageVisible(Texture2D<float4> depth, SamplerState pointSampler, int2 size, float2 centre, float2 offset, float disc, float limit)
{
    float r = length(offset);
    float2 onDisc = r > disc ? offset * (disc / max(r, 1e-4)) : offset;
    return LampPointVisible(depth, pointSampler, size, LampDepthCoord(centre + onDisc), limit);
}

// S: the kernel-weighted share of the lamp's sharp image left visible this frame, over the pixels the sprite covers
// (the same pixel centres and weights the sprite draws). A lens under half a pixel is one point.
float LampFootprintVisibility(Texture2D<float4> depth, SamplerState pointSampler, float2 centre, float disc, float sigma, float limit)
{
    uint w, h;
    depth.GetDimensions(w, h);
    int2 size = int2(w, h);
    if (disc < 0.5)
        return LampPointVisible(depth, pointSampler, size, LampDepthCoord(centre), limit);
    float reach = disc + 3.5 * sigma;
    int2 lo = int2(floor(centre - reach));
    int2 hi = int2(floor(centre + reach));
    int2 n = hi - lo + 1;
    int stride = max(1, (max(n.x, n.y) + LampMaxTapsPerAxis - 1) / LampMaxTapsPerAxis);
    float sum = 0.0, weight = 0.0;
    [loop] for (int y = lo.y; y <= hi.y; y += stride)
    {
        [loop] for (int x = lo.x; x <= hi.x; x += stride)
        {
            float2 offset = float2(x, y) + 0.5 - centre;
            float k = LampKernel(length(offset), disc, sigma);
            sum += k * LampImageVisible(depth, pointSampler, size, centre, offset, disc, limit);
            weight += k;
        }
    }
    return weight > 0.0 ? sum / weight : 1.0;
}

// ---- The history texel ------------------------------------------------------------------------------------------
// x: ring slots 0–2, y: 3–5, z: 6–7 and this frame's S (bits 16–23), 8 bits each; w: the stamp of the frame that wrote it.

uint LampRingWord(float4 h, uint word)
{
    return (uint)(word == 0 ? h.x : (word == 1 ? h.y : h.z));
}

float LampRingValue(float4 h, uint k)
{
    return (float)((LampRingWord(h, k / 3) >> (8 * (k % 3))) & 255u);
}

// The texel after this frame's measurement now (0–1). A lamp not measured last frame starts over: all 8 slots = now.
float4 LampHistoryUpdate(float4 previous, float now)
{
    uint q = (uint)round(saturate(now) * 255.0);
    bool continued = previous.w == LampDepthMap.w;
    uint ring = (uint)LampAtlas.w;
    uint words[3];
    [unroll] for (uint i = 0; i < 3; i++)
        words[i] = continued ? LampRingWord(previous, i) : (i == 2 ? (q | (q << 8)) : (q | (q << 8) | (q << 16)));
    uint word = ring / 3, shift = 8 * (ring % 3);
    words[word] = (words[word] & ~(255u << shift)) | (q << shift);
    words[2] = (words[2] & 0xFFFFu) | (q << 16);
    return float4(words[0], words[1], words[2], LampAtlas.z);
}

// (mean visibility over the last 8 frames, this frame's S). A texel this frame did not write reads as fully visible.
float2 LampHistoryRead(float4 h)
{
    if (h.w != LampAtlas.z)
        return float2(1.0, 1.0);
    float sum = 0.0;
    [unroll] for (uint k = 0; k < 8; k++)
        sum += LampRingValue(h, k);
    return float2(sum / (8.0 * 255.0), (float)(((uint)h.z >> 16) & 255u) / 255.0);
}

// Whether the atlas holds the slot (an airport claimed in this frame waits for the atlas to grow at the next).
bool LampSlotInAtlas(float slot)
{
    return slot < LampAtlas.x * LampAtlas.y;
}

// Atlas texel of a lamp's slot.
int2 LampSlotTexel(float slot)
{
    float y = floor(slot / LampAtlas.x);
    return int2(slot - y * LampAtlas.x, y);
}

// Clip position of a corner (±1) of the quad that covers exactly the slot's texel in the atlas (visibility pass).
float4 LampSlotPosition(float slot, float2 corner)
{
    if (!LampSlotInAtlas(slot))
        return float4(0.0, 0.0, 0.0, 0.0);   // claimed this frame, the atlas grows next frame
    float2 texel = float2(LampSlotTexel(slot)) + 0.5 + 0.5 * corner;
    return float4(texel / LampAtlas.xy * float2(2.0, -2.0) + float2(-1.0, 1.0), 0.0, 1.0);
}

// The history texel of a slot (the vertex shaders read it once per lamp; point-sampled at the texel centre).
float4 LampHistoryAt(float slot)
{
    if (!LampSlotInAtlas(slot))
        return float4(0.0, 0.0, 0.0, -1.0);   // no history yet: read as visible
    return LampHistory.SampleLevel(LampHistorySampler, (float2(LampSlotTexel(slot)) + 0.5) / LampAtlas.xy, 0);
}

// Visibility of one pixel of a lamp's sharp image as drawn: the mean over the jitter cycle, shaped by this frame's
// per-pixel test when the lens covers pixels (renormalised so the image carries exactly the mean).
float LampDrawnVisibility(Texture2D<float4> depth, SamplerState pointSampler, float2 visibility, float2 centre, float2 offset, float disc, float limit)
{
    if (disc < 0.5 || visibility.y < 1.0 / 64.0)
        return visibility.x;
    uint w, h;
    depth.GetDimensions(w, h);
    return LampImageVisible(depth, pointSampler, int2(w, h), centre, offset, disc, limit) * visibility.x / visibility.y;
}

#endif
