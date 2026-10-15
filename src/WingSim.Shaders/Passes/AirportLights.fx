// Aeronautical ground lights as photometric point sprites (Engine/Graphics/Airport/AirportLightRenderer.cs). Each
// emitter delivers the illuminance E = I(θ, φ) · T(d) / d² at the eye (I from its beam pattern, T the atmospheric
// transmittance along the path), split like the aircraft's lamps (Passes/Lights): a sharp image over a normalised
// Gaussian footprint of ~2 pixels (or the lens's true angular size up close) and a glare halo with the CIE 146 shape
// (Lighting/Glare), so what a light looks like emerges from the exposure.
//  - ResolvedLights: the sprites, drawn after the anti-aliasing resolve (or after the opaque scene without TAA) with the
//    unjittered projection, like the aircraft's lamps (Passes/Lights): the TAA reconstruction filter does not soften
//    their cores, and the transmittance of the clouds (Atmosphere/CloudTransmittance) and of the weather medium
//    (Atmosphere/Medium), which are composited before, is applied here. Each light is hidden as much as its occlusion
//    history says (Lighting/LampVisibility: the opaque depth, averaged over the jitter cycle).
//  - Visibility: that history's update, one texel per light.
//  - Environment: the same lights splatted into the octahedral environment source around the IBL probe.
//  - Mirror: their reflections in the water film of a wet runway.
#include "../Core/Common.hlsli"
#include "../Core/Frame.hlsli"
#include "../Atmosphere/SkyDecl.hlsli"
#include "../Atmosphere/MediumDecl.hlsli"
#include "../Atmosphere/CloudTransmittanceDecl.hlsli"
#include "../Lighting/Glare.hlsli"
#include "../Lighting/LampVisibilityDecl.hlsli"

// One cbuffer, read by both stages.
cbuffer AirportLightsConstants : register(b0)
{
    FRAME_CONSTANTS
    SKY_CONSTANTS
    float4x4 ViewProj;          // camera-relative render space → clip
    float4x4 PlanToRender;      // the airport's plan axes → camera-relative render space
    float2 ScreenSize;          // pixels
    float PixelSolidAngle;      // sr per pixel at the screen centre
    float PixelAngle;           // rad per pixel
    float Time;                 // s (flashing lights)
    float Brightness;           // brightness step of the lighting panel (0..1)
    float GlareScale;           // share of the CIE 146 halo drawn (LightSpriteMath.GlareScale: eye 1, camera ≈ 0.07)
    float GlareCoreShare;       // 1 − GlareScale · GlareShare: the light left in the sharp image
    float GlareDisplay;         // display-referred scale of a pre-exposed value at the bounding night exposure (quad sizes)
    // Environment layer:
    float3 EnvProbe;            // camera-relative probe position, m
    float EnvMapSize;           // texels across the octahedral map (N)
    float EnvNearRadius;        // lights nearer the probe are local lights (AirportScenery.AddNearLights), not texels, m
    // Wet pavement mirror:
    float Mirror;               // wetness of the pavement (0 dry … 1 standing water)
    // Resolved lights: the medium and the clouds in front of each light.
    MEDIUM_CONSTANTS
    CLOUD_TRANSMITTANCE_CONSTANTS
    // Occlusion history of the lights (Lighting/LampVisibility); this airport's first slot.
    LAMP_VISIBILITY_CONSTANTS
    float LampSlotBase;
};


Texture2D<float4> SceneDepthTexture : register(t0);   // linear view depth, m
SamplerState SceneDepthSampler : register(s0) = sampler_state { Texture = (SceneDepthTexture); MinFilter = Point; MagFilter = Point; MipFilter = None; AddressU = Clamp; AddressV = Clamp; };
CLOUD_TRANSMITTANCE_RESOURCES(1, 2, 3)
LAMP_VISIBILITY_RESOURCES(4)

#include "../Atmosphere/Transmittance.hlsli"
#include "../Atmosphere/Medium.hlsli"
#include "../Atmosphere/CloudTransmittance.hlsli"
#include "../Lighting/Octahedral.hlsli"
#include "../Lighting/LampVisibility.hlsli"

static const float Ln2 = 0.693147181;
static const float3 PapiRed = float3(1.0, 0.035, 0.012);   // aviation red through the PAPI filter (~15 %)

struct LightIn
{
    float3 Position : POSITION0;   // position of the lens in the airport's plan axes, m
    float4 Corner : TEXCOORD0;     // xy quad corner ±1, z lens radius (m), w flash offset (s)
    float4 Colour : TEXCOORD1;     // rgb colour (luminance 1) × peak intensity (cd), a omnidirectional fraction
    float4 Beam : TEXCOORD2;       // xy beam heading as render xz unit vector, z beam elevation (rad), w PAPI setting (rad, 0 none)
    float4 Spread : TEXCOORD3;     // x 1/half-angle horizontal², y 1/half-angle vertical² (rad⁻²), z flash period (s),
                                   // w 1 = apron floodlight, else −(lens height above the pavement, m)
    float Slot : TEXCOORD4;        // index of the light in its airport (its occlusion history slot − LampSlotBase); last,
                                   // so the techniques that do not read it keep the others' locations
};

float3 PlanToRenderPoint(float3 p)
{
    return mul(float4(p, 1.0), PlanToRender).xyz;
}

// Render-space direction → plan axes (the transposed rotation).
float3 RenderToPlanDirection(float3 v)
{
    return mul((float3x3)PlanToRender, v);
}

bool IsFloodlight(LightIn i)
{
    return i.Spread.w > 0.5;
}

// Intensity (cd, colour × candela) of a fitting towards a unit direction in the airport's plan axes: beam pattern, PAPI
// colour and flash state. Shared by the sprites, the environment layer and the wet-pavement mirror.
float3 BeamIntensity(LightIn i, float3 toEye)
{
    // Beam pattern: elliptical Gaussian about the axis + omnidirectional floor (AirportLight.IntensityToward).
    float2 flat = toEye.xz / max(length(toEye.xz), 1e-5);
    float cosAz = dot(flat, i.Beam.xy);
    float sinAz = flat.x * i.Beam.y - flat.y * i.Beam.x;
    float dAz = atan2(sinAz, cosAz);
    float elevation = asin(clamp(toEye.y, -1.0, 1.0));
    float dEl = elevation - i.Beam.z;
    float beam = exp(-Ln2 * (dAz * dAz * i.Spread.x + dEl * dEl * i.Spread.y));
    float3 intensity = i.Colour.rgb * (i.Colour.a + (1.0 - i.Colour.a) * beam);

    // PAPI: white above the unit's setting angle, red below, 3′ transition.
    if (i.Beam.w > 0.0)
    {
        float x = saturate((elevation - i.Beam.w) / 8.7e-4 + 0.5);
        float white = x * x * (3.0 - 2.0 * x);
        float3 red = PapiRed / Luminance(PapiRed) * Luminance(i.Colour.rgb) * 0.15;
        intensity = lerp(red, i.Colour.rgb, white);
    }

    // Flashing lights (sequenced flashers, runway guard lights): lit for a short pulse each period, stretched to
    // ~1/20 s so it survives the frame sampling; the stored intensity is the effective (Blondel-Rey) one.
    if (i.Spread.z > 0.0)
    {
        float phase = frac((Time - i.Corner.w) / i.Spread.z);
        float duty = i.Spread.z > 0.75 ? 0.5 : 0.1;
        intensity *= phase < duty ? 1.0 : 0.0;
    }
    return intensity;
}

// BeamIntensity, hidden below the fitting's local horizon (seen from underneath, through the ground). Floodlight lamp
// rings sit on 25 m masts and are seen from below.
float3 IntensityToward(LightIn i, float3 toEye)
{
    return BeamIntensity(i, toEye) * (IsFloodlight(i) ? 1.0 : smoothstep(-0.03, 0.0, toEye.y));
}

// Floodlights are switched, not dimmed: full output whenever the aerodrome lighting is on.
float Level(LightIn i)
{
    return IsFloodlight(i) ? ceil(Brightness) : Brightness;
}

// ---- Sprites ------------------------------------------------------------------------------------------------------
// Where and how large a light is on screen this frame (shared by the sprites and their occlusion pass).
struct LightFootprint
{
    float3 Illuminance;   // at the eye × PreExposure, lux, with the medium and the clouds in front
    float4 CentreClip;    // the light's centre, clip space (unjittered)
    float Sigma;          // Gaussian σ of the sharp image, px
    float LensPixels;     // lens radius, px
    float HalfSize;       // quad half size, px
    float Reach;          // radius of the glare halo, px (0 = none)
    bool Box;             // a floodlight projector resolved on screen: a rectangle of half-size (LensPixels, 0.6·LensPixels)
    bool Visible;
};

LightFootprint FootprintOf(LightIn i)
{
    LightFootprint f;
    float3 rel = PlanToRenderPoint(i.Position);
    float dist = length(rel);
    // Direction to the eye in the airport's plan axes (beams, the PAPI and the horizon are defined there).
    float3 intensity = IntensityToward(i, RenderToPlanDirection(-rel / max(dist, 1e-3)));
    float3 illuminance = intensity * Level(i) * PathTransmittance(rel) / max(dist * dist, 1.0);
    f.CentreClip = mul(float4(rel, 1.0), ViewProj);
    // Composited before the resolve, so not over these sprites: the medium and the clouds in front of the light.
    float2 uv = f.CentreClip.xy / max(f.CentreClip.w, 1e-3) * float2(0.5, -0.5) + 0.5;
    illuminance *= exp(-MediumOpticalDepth(rel / max(dist, 1e-3), dist)) * CloudTransmittanceTo(uv, dist);
    f.Illuminance = illuminance * PreExposure;

    // Footprint: the diffraction/seeing kernel (~1.5 px FWHM) or the lens disc when it is resolved.
    f.LensPixels = i.Corner.z / max(dist, 1e-3) / PixelAngle;
    float sigmaLens = max(0.65, f.LensPixels * 0.6);
    // fp16 holds 65504: a light that would exceed it in its core is spread over a wider Gaussian with the same energy
    // (what the lens/eye PSF does to it anyway) instead of being clipped flat; the core widens only a little (≤ 2.5 px)
    // and is clipped beyond that, the glare halo carrying the rest.
    float fluxLum = Luminance(f.Illuminance);
    f.Sigma = max(sigmaLens, min(sqrt(fluxLum * GlareCoreShare / (2.0 * PI * PixelSolidAngle * 30000.0)), 2.5));
    // Quad radius: where the core falls below ~1/500 of display white, or the halo's reach.
    float peak = fluxLum * GlareCoreShare / (2.0 * PI * f.Sigma * f.Sigma * PixelSolidAngle);
    f.HalfSize = min(f.Sigma * sqrt(2.0 * log(max(peak * 500.0, 90.0))), 48.0);
    float reach = GlareRadius(fluxLum * GlareDisplay * GlareScale, 0.001) / (PixelAngle * DegreesPerRadian);
    f.Reach = reach > 1.5 ? min(reach, 128.0) : 0.0;
    f.HalfSize = max(f.HalfSize, f.Reach);
    // A floodlight projector resolved on screen is its glass: a rectangle (0.6 × 0.36 m) of uniform luminance, unless
    // it is so bright that the fp16 spread above took over.
    f.Box = IsFloodlight(i) && f.LensPixels > 2.0 && f.Sigma <= sigmaLens;
    f.HalfSize = f.Box ? f.LensPixels + 1.0 : f.HalfSize;
    f.Visible = dist > 2.0 && f.CentreClip.w > 0.5 && dot(f.Illuminance, float3(1.0, 1.0, 1.0)) > 0.0;
    return f;
}

// The light's centre in target pixels (y down).
float2 CentrePixels(float4 clip)
{
    return (clip.xy / clip.w * float2(0.5, -0.5) + 0.5) * ScreenSize;
}

// The occlusion margin: the lens sits a little above the ground, so the ground "behind" it is farther; an aircraft or
// terrain in front is far nearer. The depth slope (Lighting/LampVisibility) handles the ground at grazing angles.
float OcclusionLimit(float depth)
{
    return depth * 0.97 - 1.0;
}

struct LightOut
{
    float4 Position : SV_Position;
    float2 Offset : TEXCOORD0;                     // pixels from the centre
    nointerpolation float3 Flux : TEXCOORD1;       // illuminance at the eye × PreExposure (lux)
    nointerpolation float4 Centre : TEXCOORD2;     // xy centre (target px), z view depth (m), w Gaussian σ (px; < 0: box half-width)
    nointerpolation float3 Halo : TEXCOORD3;       // x radius of the glare halo, px (0 = none), yz occlusion (LampHistoryRead)
};

LightOut VS_ResolvedLight(LightIn i)
{
    LightOut o;
    LightFootprint f = FootprintOf(i);
    float4 clip = f.CentreClip;
    float2 centre = CentrePixels(clip);
    clip.xy += i.Corner.xy * f.HalfSize * 2.0 / ScreenSize * clip.w;
    o.Position = clip * (f.Visible ? 1.0 : 0.0);
    o.Offset = i.Corner.xy * f.HalfSize;
    o.Flux = f.Illuminance;
    o.Centre = float4(centre, f.CentreClip.w, f.Box ? -f.LensPixels : f.Sigma);
    o.Halo = float3(f.Reach, LampHistoryRead(LampHistoryAt(LampSlotBase + i.Slot)));
    return o;
}

float4 PS_Light(LightOut i) : SV_Target0
{
    float kernel, disc;
    if (i.Centre.w < 0.0)
    {
        // Box of half-size (w, 0.6 w) px with one-pixel soft edges, normalised to unit sum.
        float2 h = float2(-i.Centre.w, -i.Centre.w * 0.6);
        float2 q = saturate(h + 0.5 - abs(i.Offset));
        kernel = q.x * q.y / (4.0 * h.x * h.y);
        disc = h.y;
    }
    else
    {
        float s2 = i.Centre.w * i.Centre.w;
        kernel = exp(-dot(i.Offset, i.Offset) / (2.0 * s2)) / (2.0 * PI * s2);
        disc = 0.0;
    }
    // The lens's visibility (mean over the jitter cycle; shaped per pixel for a projector glass resolved on screen).
    float visible = LampDrawnVisibility(SceneDepthTexture, SceneDepthSampler, i.Halo.yz, i.Centre.xy, i.Offset, disc, OcclusionLimit(i.Centre.z));
    // Sharp image (clipped at fp16) plus the glare halo, faded to zero at its reach; both hidden with the lens.
    float r = length(i.Offset);
    float fade = saturate(1.0 - r * r / max(i.Halo.x * i.Halo.x, 1e-4));
    float halo = i.Halo.x > 0.0 ? GlareScale * GlarePsf(r * PixelAngle * DegreesPerRadian) * PixelSolidAngle * fade * fade : 0.0;
    float3 radiance = min(i.Flux * (kernel * GlareCoreShare / PixelSolidAngle), HdrCap) * visible
                    + i.Flux * (halo / PixelSolidAngle) * i.Halo.y;
    return float4(min(radiance, HdrCap), 1.0);
}

// ---- Occlusion history (Lighting/LampVisibility): one texel per light, LampHistory = the previous frame's atlas ------
struct VisibilityOut
{
    float4 Position : SV_Position;
    nointerpolation float4 Lens : TEXCOORD0;   // xy centre (target px), z lens radius (px; 0 = a point), w σ (px)
    nointerpolation float2 Lamp : TEXCOORD1;   // x view depth (m), y slot
};

VisibilityOut VS_Visibility(LightIn i)
{
    VisibilityOut o;
    LightFootprint f = FootprintOf(i);
    float slot = LampSlotBase + i.Slot;
    o.Position = LampSlotPosition(slot, i.Corner.xy) * (f.Visible ? 1.0 : 0.0);
    o.Lens = float4(CentrePixels(f.CentreClip), f.Box ? 0.6 * f.LensPixels : 0.0, f.Box ? 0.5 : f.Sigma);
    o.Lamp = float2(f.CentreClip.w, slot);
    return o;
}

float4 PS_Visibility(VisibilityOut i) : SV_Target0
{
    float now = LampFootprintVisibility(SceneDepthTexture, SceneDepthSampler, i.Lens.xy, i.Lens.z, i.Lens.w, OcclusionLimit(i.Lamp.x));
    return LampHistoryUpdate(LampHistoryAt(i.Lamp.y), now);
}

// ---- Environment layer (Engine/Graphics/Lighting/EnvironmentLighting.cs) -------------------------------------------
// The lights splatted into the octahedral environment source around the IBL probe (the aircraft), so its clear coat and
// metal reflect the runway, taxiway and approach lights. Each light delivers its illuminance at the probe as radiance
// E/Ω over a bilinear (tent) footprint of one texel, Ω the exact solid angle of an octahedral texel there
// (4·L1(d)³/N², L1 the 1-norm of the unit direction). Additive.
struct EnvLightOut
{
    float4 Position : SV_Position;
    float2 Offset : TEXCOORD0;                     // texels from the light's direction
    nointerpolation float3 Radiance : TEXCOORD1;   // pre-exposed radiance of a texel holding the whole light
};

EnvLightOut VS_EnvironmentLight(LightIn i)
{
    EnvLightOut o;
    float3 rel = PlanToRenderPoint(i.Position) - EnvProbe;
    float dist = length(rel);
    float3 dir = rel / max(dist, 1e-3);
    float3 intensity = IntensityToward(i, RenderToPlanDirection(-dir));
    float3 illuminance = intensity * Level(i) * PathTransmittance(rel) / max(dist * dist, 1.0);
    float l1 = abs(dir.x) + abs(dir.y) + abs(dir.z);
    float texelSolidAngle = 4.0 * l1 * l1 * l1 / (EnvMapSize * EnvMapSize);
    float2 oct = OctEncode(dir);
    float2 ndc = float2(oct.x * 2.0 - 1.0, 1.0 - oct.y * 2.0) + i.Corner.xy * (3.0 / EnvMapSize);
    // Apron floodlights are local lights of the shading (with their shadow maps): not again here.
    bool visible = dist > EnvNearRadius && !IsFloodlight(i) && dot(illuminance, float3(1.0, 1.0, 1.0)) > 0.0;
    o.Position = float4(ndc, 0.0, 1.0) * (visible ? 1.0 : 0.0);
    o.Offset = i.Corner.xy * 1.5;
    o.Radiance = illuminance * PreExposure / texelSolidAngle;
    return o;
}

float4 PS_EnvironmentLight(EnvLightOut i) : SV_Target0
{
    float2 tent = saturate(1.0 - abs(i.Offset));
    return float4(min(i.Radiance * tent.x * tent.y, HdrCap), 1.0);
}

// ---- Wet pavement mirror ------------------------------------------------------------------------------------------
// On a wet runway each light is seen a second time, reflected by the water film: a sprite at its mirror image below the
// pavement, carrying the light the fitting sends down to the reflection point R (its beam towards the mirrored eye, no
// horizon cut) times the Fresnel reflectance of water there (Schlick, F0 = 0.02: ~0.8 at a runway's grazing angles) and
// the wetness. Wet asphalt (roughness 0.12, as Pavement) spreads the image by ~2α along the line of sight, a vertical
// streak on screen, shrinking to a sharp image over standing water (0.02). It shows only where the ground at R is what
// the eye sees (scene depth there).
struct MirrorOut
{
    float4 Position : SV_Position;
    float2 Offset : TEXCOORD0;                     // pixels from the centre
    nointerpolation float3 Flux : TEXCOORD1;       // reflected illuminance at the eye × PreExposure (lux)
    nointerpolation float4 Centre : TEXCOORD2;     // xy centre uv, z view depth of R (m), w the light itself, px above the centre
    nointerpolation float2 Sigma : TEXCOORD3;      // Gaussian σ across and along the streak, px
};

MirrorOut VS_Mirror(LightIn i)
{
    MirrorOut o;
    float h = max(-i.Spread.w, 0.01);                        // lens height above the water film, m
    float3 rel = PlanToRenderPoint(i.Position - float3(0.0, 2.0 * h, 0.0));   // the mirror image
    float dist = length(rel);
    float3 toEye = RenderToPlanDirection(-rel / max(dist, 1e-3));   // from the image towards the eye, plan axes
    float sinElevation = toEye.y;                                   // grazing angle of the line of sight at R
    // Leaving the fitting towards R: the image's direction mirrored back up.
    float3 intensity = BeamIntensity(i, float3(toEye.x, -toEye.y, toEye.z));
    float fresnel = 0.02 + 0.98 * pow(1.0 - saturate(sinElevation), 5.0);
    float3 illuminance = intensity * (Brightness * fresnel * Mirror) * PathTransmittance(rel) / max(dist * dist, 1.0);

    // The streak: reflected directions spread by ~2α (GGX α = roughness²) along the line of sight.
    float puddle = saturate((Mirror - 0.6) * 2.5);
    float roughness = lerp(0.12, 0.02, puddle);
    float spread = 2.0 * roughness * roughness / PixelAngle;        // px
    float sigmaY = max(0.65, spread);
    float sigmaX = max(0.65, spread * max(sinElevation, 0.05) * 2.0);
    float fluxLum = Luminance(illuminance) * PreExposure;
    float peak = fluxLum / (2.0 * PI * sigmaX * sigmaY * PixelSolidAngle);
    float2 halfSize = min(float2(sigmaX, sigmaY) * sqrt(2.0 * log(max(peak * 500.0, 90.0))), 96.0);

    float4 clip = mul(float4(rel, 1.0), ViewProj);
    // The eye's height above the film decides where R lies on the line to the image: depth(R) = depth(image)·t.
    float3 eyePlan = RenderToPlanDirection(-PlanToRender[3].xyz);
    float eyeHeight = eyePlan.y - (i.Position.y - h);
    float t = eyeHeight / max(eyeHeight + h, 1e-3);
    bool visible = Mirror > 0.0 && !IsFloodlight(i) && eyeHeight > 0.0 && dist > 2.0 && clip.w > 0.5 && fluxLum > 0.0;
    float2 centreNdc = clip.xy / clip.w;
    // The streak ends at the light: a reflection never shows above its source.
    float4 lightClip = mul(float4(PlanToRenderPoint(i.Position), 1.0), ViewProj);
    float above = (lightClip.y / max(lightClip.w, 1e-3) - centreNdc.y) * 0.5 * ScreenSize.y;
    clip.xy += i.Corner.xy * halfSize * 2.0 / ScreenSize * clip.w;
    o.Position = clip * (visible ? 1.0 : 0.0);
    o.Offset = i.Corner.xy * halfSize;
    o.Flux = illuminance * PreExposure;
    o.Centre = float4(centreNdc * float2(0.5, -0.5) + 0.5, clip.w * t, above);
    o.Sigma = float2(sigmaX, sigmaY);
    return o;
}

float4 PS_Mirror(MirrorOut i) : SV_Target0
{
    // Visible where the ground at the reflection point is what the scene shows there.
    float sceneDepth = SceneDepthTexture.SampleLevel(SceneDepthSampler, i.Centre.xy, 0).r;
    float seen = abs(sceneDepth - i.Centre.z) < 0.05 * i.Centre.z + 0.3 ? 1.0 : 0.0;
    // Nothing above the light, nor where something nearer than the water stands in front (the aircraft).
    seen *= saturate((i.Centre.w - i.Offset.y) / (0.5 * i.Sigma.y) + 0.5);
    uint2 pixel = (uint2)i.Position.xy;
    seen *= SceneDepthTexture.Load(int3(pixel, 0)).r < 0.8 * i.Centre.z ? 0.0 : 1.0;
    float2 q = i.Offset / i.Sigma;
    float kernel = exp(-0.5 * dot(q, q)) / (2.0 * PI * i.Sigma.x * i.Sigma.y);
    return float4(min(i.Flux * kernel / PixelSolidAngle * seen, HdrCap), 1.0);
}

technique ResolvedLights { pass P0 { VertexShader = compile vs_6_0 VS_ResolvedLight(); PixelShader = compile ps_6_0 PS_Light(); } }
technique Environment { pass P0 { VertexShader = compile vs_6_0 VS_EnvironmentLight(); PixelShader = compile ps_6_0 PS_EnvironmentLight(); } }
technique Mirror { pass P0 { VertexShader = compile vs_6_0 VS_Mirror(); PixelShader = compile ps_6_0 PS_Mirror(); } }
technique Visibility { pass P0 { VertexShader = compile vs_6_0 VS_Visibility(); PixelShader = compile ps_6_0 PS_Visibility(); } }
