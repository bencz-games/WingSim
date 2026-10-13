// Falling precipitation around the camera and rain on the windscreen (Engine/Graphics/Particles/PrecipitationRenderer.cs).
//
// Particles: a static buffer of quads with random seeds fills a box anchored in the world (it wraps around the camera as
// it moves) and drifts with the fall velocity and the wind. Each particle is drawn as a streak from its position back
// along its velocity relative to the camera over the exposure time, so rain is a sheet of short lines at rest and snow
// turns into "hyperspace" streaks at speed. Drawn after the AA resolve with the unjittered projection, depth-tested by
// hand against the scene's linear depth, lit by the sky, the sun and the aircraft's lamps (drops in a landing-light beam
// glitter), attenuated by the fog.
//
// Windscreen: a procedural field of drops in screen space that refract the outside scene (a drop is a small lens: the
// image inside is shifted and inverted), beading at rest and streaming up the glass at speed; interior pixels (short
// view depth) are left alone.
#include "../Core/Common.hlsli"
#include "../Core/Frame.hlsli"
#include "../Core/Fullscreen.hlsli"

static const uint MaxBeams = 2;   // PrecipitationRenderer.SetLights

// One cbuffer, read by both stages.
cbuffer PrecipitationConstants : register(b0)
{
    FRAME_CONSTANTS
    float4x4 ViewProj;          // camera-relative render space → clip (unjittered)
    float2 ScreenSize;          // pixels
    float PixelAngle;           // rad per pixel
    float Time;                 // s (snow swirl)
    float4 BoxParams;           // x box size (m), y density fraction kept, z exposure (s), w 1 = snow
    float3 BoxOffset;           // frac((world − drift) / box) of the camera, per axis
    float NearClip;             // m: no particles closer (inside the cockpit)
    float3 Velocity;            // particle velocity relative to the camera, render axes, m/s
    float BeamCount;
    float4 DropParams;          // x drop radius (m), y base opacity, z fog extinction (1/m), w sun visibility
    // The aircraft's lamps that light the drops: camera-relative position and source radius; axis and cos(cutoff);
    // pre-exposed colour and cutoff fade; core sharpness, core weight, spill sharpness, spill weight.
    float4 BeamPosition[MaxBeams];
    float4 BeamAxis[MaxBeams];
    float4 BeamColor[MaxBeams];
    float4 BeamLobe[MaxBeams];
    float4 GlassParams;         // x drop cells across the screen height, y occupancy 0..1, z airspeed factor (beading 0 .. streaming 1), w time (s)
};

Texture2D<float4> SceneDepth : register(t0);   // linear view depth, m
Texture2D<float4> SceneColor : register(t1);   // the windscreen's copy of the scene
SamplerState SceneDepthSampler : register(s0) = sampler_state { Texture = (SceneDepth); MinFilter = Point; MagFilter = Point; MipFilter = None; AddressU = Clamp; AddressV = Clamp; };
SamplerState SceneColorSampler : register(s1) = sampler_state { Texture = (SceneColor); MinFilter = Linear; MagFilter = Linear; MipFilter = None; AddressU = Clamp; AddressV = Clamp; };

// ---- Particles ----------------------------------------------------------------------------------------------------
struct ParticleIn
{
    float4 Seed : POSITION0;      // xyz in [0, 1), w random
    float2 Corner : TEXCOORD0;    // x −1/+1 across the streak, y 0 head, 1 tail
};

struct ParticleOut
{
    float4 Position : SV_Position;
    float3 Uvw : TEXCOORD0;                        // across (−1..1), along (0 head .. 1 tail), view depth
    nointerpolation float4 Colour : TEXCOORD1;     // pre-multiplied radiance, opacity
    float3 Screen : TEXCOORD2;                     // clip x, y, w
};

float3 Beam(float3 p, uint k)
{
    float3 l = p - BeamPosition[k].xyz;
    float d2 = max(dot(l, l), 16.0);   // no drop is lit closer than the lamp's own beam forms (~4 m)
    float c = dot(l * rsqrt(d2), BeamAxis[k].xyz);
    float4 lobe = BeamLobe[k];
    float shape = (lobe.y * exp(lobe.x * (c - 1.0)) + lobe.w * exp(lobe.z * (c - 1.0))) * saturate((c - BeamAxis[k].w) * BeamColor[k].w);
    return BeamColor[k].rgb * (shape / d2);
}

ParticleOut VS_Particle(ParticleIn i)
{
    ParticleOut o;
    float box = BoxParams.x;
    float3 p = (frac(i.Seed.xyz + BoxOffset) - 0.5) * box;
    bool snow = BoxParams.w > 0.5;
    if (snow)
    {
        // Tumbling flakes: a slow helix around the mean fall.
        float phase = Time * (0.8 + i.Seed.w) + i.Seed.w * 40.0;
        p.xz += float2(sin(phase), cos(phase * 1.3)) * 0.25;
    }
    float3 tail = p - Velocity * BoxParams.z;

    float4 head = mul(float4(p, 1.0), ViewProj);
    float4 back = mul(float4(tail, 1.0), ViewProj);
    float dist = length(p);
    // Thin the box towards its faces (no pop at the wrap) and keep the requested density.
    float3 edge = abs(p) / (0.5 * box);
    float fade = saturate((1.0 - max(edge.x, max(edge.y, edge.z))) * 6.0) * (i.Seed.w < BoxParams.y ? 1.0 : 0.0);
    fade *= saturate((dist - max(NearClip, 0.6)) * 2.0);   // not inside the eye (or the cockpit)
    if (head.w < 0.3 || back.w < 0.3)
        fade = 0.0;

    // Screen-space streak: a quad between the two ends, a little wider than a pixel, with round caps.
    float2 sHead = head.xy / max(head.w, 1e-3) * ScreenSize * 0.5;
    float2 sBack = back.xy / max(back.w, 1e-3) * ScreenSize * 0.5;
    float2 axisPx = sHead - sBack;
    float lenPx = length(axisPx);
    float2 dir = lenPx > 1e-3 ? axisPx / lenPx : float2(0.0, 1.0);
    float2 normal = float2(-dir.y, dir.x);
    float radiusPx = DropParams.x / max(dist, 0.1) / PixelAngle;
    float halfWidth = clamp(radiusPx, snow ? 1.1 : 0.6, snow ? 6.0 : 2.0);
    float4 clip = i.Corner.y < 0.5 ? head : back;
    float2 along = (i.Corner.y < 0.5 ? dir : -dir) * halfWidth;
    clip.xy += (normal * i.Corner.x * halfWidth + along) * 2.0 / ScreenSize * clip.w;
    o.Position = clip;
    o.Uvw = float3(i.Corner.x, i.Corner.y, clip.w);
    o.Screen = clip.xyw;

    // Light: sky and ground (a drop shows the sky around it), the sun on snow, the beams of the aircraft. A drop in a
    // beam scatters it forward and glints: brighter than its share of a pixel suggests.
    float3 lit = SkyAmbient * (snow ? 0.9 : 0.55) + GroundAmbient * 0.35 + SunColor * (DropParams.w * (snow ? 0.25 : 0.04));
    float3 beams = 0.0;
    uint count = (uint)min(BeamCount, (float)MaxBeams);
    for (uint k = 0; k < count; k++)
        beams += Beam(p, k);
    lit += beams * (snow ? 0.15 : 0.25) / PI;
    // The streak spreads the drop over its length: thinner, fainter lines at speed.
    float smear = saturate((2.0 * halfWidth + 2.0) / (lenPx + 2.0 * halfWidth + 2.0));
    float alpha = DropParams.y * fade * lerp(0.35, 1.0, smear) * exp(-DropParams.z * dist);
    o.Colour = float4(lit * alpha, alpha);
    return o;
}

float4 PS_Particle(ParticleOut i) : SV_Target0
{
    float2 uv = i.Screen.xy / i.Screen.z * float2(0.5, -0.5) + 0.5;
    clip(SceneDepth.SampleLevel(SceneDepthSampler, uv, 0).r - i.Uvw.z);
    float across = 1.0 - i.Uvw.x * i.Uvw.x;
    float along = 1.0 - 0.6 * i.Uvw.y;   // the head is brighter than the tail
    return min(i.Colour * (across * along), HdrCap);
}

// ---- Windscreen ---------------------------------------------------------------------------------------------------
float Hash(float2 p)
{
    return frac(sin(dot(p, float2(127.1, 311.7))) * 43758.5453);
}

float4 PS_Copy(FullscreenOut i) : SV_Target0
{
    return SceneColor.SampleLevel(SceneColorSampler, i.Uv, 0);
}

// One layer of drops: each cell may hold a drop; at speed the drops are blown up the glass and stretched.
// Returns the lens offset (xy), the drop height (z) and coverage (w).
float4 DropLayer(float2 uv, float cells, float seed)
{
    float aspect = ScreenSize.x / ScreenSize.y;
    float stream = GlassParams.z;
    float2 q = float2(uv.x * aspect, uv.y) * cells;
    // Airflow moves the drops up the screen at speed; at rest they creep down.
    q.y += GlassParams.w * lerp(-0.08, 3.0, stream) * (0.6 + 0.4 * Hash(float2(floor(q.x), seed)));
    float2 cell = floor(q);
    float2 f = frac(q) - 0.5;
    if (Hash(cell + seed) > GlassParams.y)
        return 0.0;
    float2 centre = (float2(Hash(cell + seed + 1.7), Hash(cell + seed + 4.1)) - 0.5) * 0.6;
    float radius = lerp(0.12, 0.3, Hash(cell + seed + 9.3));
    float2 d = f - centre;
    d.y /= lerp(1.0, 3.5, stream);   // streaks along the flow
    float r = length(d) / radius;
    if (r >= 1.0)
        return 0.0;
    // Lens: the refracted image is shifted towards the drop centre and inverted (a drop is a convex lens).
    float2 n = d / radius;
    float height = sqrt(1.0 - r * r);
    return float4(-n * (1.0 - height) * 0.035, height, 1.0);
}

float4 PS_Windscreen(FullscreenOut i) : SV_Target0
{
    if (SceneDepth.SampleLevel(SceneDepthSampler, i.Uv, 0).r < 4.0)
        return 0.0;   // cockpit interior: no glass in front of it
    float4 a = DropLayer(i.Uv, GlassParams.x, 0.0);
    float4 b = DropLayer(i.Uv + 0.37, GlassParams.x * 2.3, 13.0);
    float4 drop = a.w > 0.0 ? a : b;
    if (drop.w <= 0.0)
        return 0.0;
    float2 uv = i.Uv + drop.xy * float2(ScreenSize.y / ScreenSize.x, 1.0) - drop.xy * 2.0;
    float3 refracted = SceneColor.SampleLevel(SceneColorSampler, saturate(uv), 0).rgb;
    // Darker rim (total internal reflection) and a faint highlight from the sky.
    float rim = smoothstep(0.0, 0.5, drop.z);
    float3 colour = refracted * lerp(0.55, 1.0, rim) + SkyAmbient * 0.08 * (1.0 - rim);
    float alpha = 0.92;
    return float4(colour * alpha, alpha);
}

technique Particles { pass P0 { VertexShader = compile vs_6_0 VS_Particle(); PixelShader = compile ps_6_0 PS_Particle(); } }
technique Copy { pass P0 { VertexShader = compile vs_6_0 VS_Fullscreen(); PixelShader = compile ps_6_0 PS_Copy(); } }
technique Windscreen { pass P0 { VertexShader = compile vs_6_0 VS_Fullscreen(); PixelShader = compile ps_6_0 PS_Windscreen(); } }
