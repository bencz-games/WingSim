// Aeronautical ground lights as photometric point sprites. Each emitter delivers the illuminance
// E = I(θ, φ) · T(d) / d² at the eye (I from its beam pattern, T the atmospheric transmittance along
// the path), split like the aircraft's lamps (Lights.fx): a sharp image over a normalised Gaussian footprint
// of ~2 pixels (or the lens's true angular size up close) and a glare halo with the CIE 146 shape (Glare.fxh,
// the camera's or the eye's share), so what a light looks like emerges from the exposure. Drawn additively into the HDR colour target after the
// opaque pass; occlusion is tested against the linear-depth target at the light's centre pixel.
#include "Common.fxh"
#include "Glare.fxh"

float4x4 ViewProj;
// Airport plan axes → camera-relative render space (rotation + plan origin): render axis k =
// dot(float4(p, 1), PlanToRender{X,Y,Z}), the columns of the row-vector matrix. Not a float4x4: the shader
// reads three of its registers and MonoGame uploads four, the fourth onto the next uniform.
float4 PlanToRenderX;
float4 PlanToRenderY;
float4 PlanToRenderZ;

float3 PlanToRenderPoint(float3 p)
{
    float4 p4 = float4(p, 1.0);
    return float3(dot(p4, PlanToRenderX), dot(p4, PlanToRenderY), dot(p4, PlanToRenderZ));
}

// Render-space direction → plan axes (the transposed rotation).
float3 RenderToPlanDirection(float3 v)
{
    return PlanToRenderX.xyz * v.x + PlanToRenderY.xyz * v.y + PlanToRenderZ.xyz * v.z;
}
float2 ScreenSize;          // pixels
float PixelSolidAngle;      // sr per pixel at the screen centre
float PixelAngle;           // rad per pixel
float Time;                 // s (flashing lights)
float Brightness;           // brightness step of the lighting panel (0..1)
float GlareScale;           // share of the CIE 146 halo drawn (LightSpriteMath.GlareScale: eye 1, camera ≈ 0.07)
float GlareCoreShare;       // 1 − GlareScale · GlareShare: the light left in the sharp image
float GlareDisplay;         // display-referred scale of a pre-exposed value at the bounding night exposure (quad sizes)

texture SceneDepthTexture;
sampler SceneDepthSampler = sampler_state
{
    Texture = <SceneDepthTexture>;
    MinFilter = Point; MagFilter = Point; MipFilter = None;
    AddressU = Clamp; AddressV = Clamp;
};

static const float Ln2 = 0.693147;
static const float3 PapiRed = float3(1.0, 0.035, 0.012);   // aviation red through the PAPI filter (~15 %)

struct LightIn
{
    float3 Position : POSITION0;   // position of the lens in the airport's plan axes, m
    float4 Corner   : TEXCOORD0;   // xy: quad corner ±1, z: lens radius (m), w: flash offset (s)
    float4 Colour   : TEXCOORD1;   // rgb: colour (luminance 1) × peak intensity (cd), a: omnidirectional fraction
    float4 Beam     : TEXCOORD2;   // xy: beam heading as render xz unit vector, z: beam elevation (rad), w: PAPI setting (rad, 0 = none)
    float4 Spread   : TEXCOORD3;   // x: 1/half-angle horizontal², y: 1/half-angle vertical² (rad⁻²), z: flash period (s), w: 1 = apron floodlight, else −(lens height above the pavement, m)
};

struct LightOut
{
    float4 Position : POSITION0;
    float2 Offset   : TEXCOORD0;   // pixels from the centre
    float3 Flux     : TEXCOORD1;   // illuminance at the eye × PreExposure (lux)
    float4 Centre   : TEXCOORD2;   // xy: centre uv, z: view depth (m), w: Gaussian σ (px)
    float  Reach    : TEXCOORD3;   // radius of the glare halo, px (0 = none)
};

// Transmittance along a path from the camera to a camera-relative point: the haze layer of
// ApplyAtmosphere (Koschmieder extinction, exponential in height) plus Rayleigh extinction, which
// reddens distant lights.
float3 PathTransmittance(float3 rel)
{
    float dist = length(rel);
    float3 dir = rel / max(dist, 1e-3);
    float hazeK = FogDensity * exp(-max(CameraAltitude, 0.0) / FogHeight);
    float dyH = dir.y * dist / FogHeight;
    float haze = abs(dyH) > 1e-4 ? hazeK * dist * (1.0 - exp(-dyH)) / dyH : hazeK * dist;
    const float RayleighHeight = 8000.0;
    float dyR = dir.y * dist / RayleighHeight;
    float rayleighPath = abs(dyR) > 1e-4 ? dist * (1.0 - exp(-dyR)) / dyR : dist;
    float3 rayleigh = RayleighExtinction * exp(-max(CameraAltitude, 0.0) / RayleighHeight) * rayleighPath;
    return exp(-haze - rayleigh);
}

// 1 for an apron floodlight (switched, seen from below), 0 for the aeronautical lights.
float IsFloodlight(LightIn i)
{
    return i.Spread.w > 0.5 ? 1.0 : 0.0;
}

// Intensity (cd, colour × candela) of a fitting towards a unit direction given in the airport's plan axes: beam
// pattern, PAPI colour and flash state. Shared by the sprites, the environment layer and the wet-pavement mirror.
float3 BeamIntensity(LightIn i, float3 toEye)
{
    // Beam pattern: elliptical Gaussian about the axis + omnidirectional floor (AirportLight.IntensityToward).
    float2 flat = toEye.xz;
    float flatLen = max(length(flat), 1e-5);
    float cosAz = dot(flat / flatLen, i.Beam.xy);
    float sinAz = flat.x / flatLen * i.Beam.y - flat.y / flatLen * i.Beam.x;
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
        float lum = dot(i.Colour.rgb, float3(0.2126, 0.7152, 0.0722));
        float3 red = PapiRed / dot(PapiRed, float3(0.2126, 0.7152, 0.0722)) * lum * 0.15;
        intensity = lerp(red, i.Colour.rgb, white);
    }

    // Flashing lights (sequenced flashers, runway guard lights): lit for a short pulse each period. The
    // pulse is stretched to ~1/20 s so it survives the frame sampling; the stored intensity is the
    // effective (Blondel-Rey) one.
    if (i.Spread.z > 0.0)
    {
        float phase = frac((Time - i.Corner.w) / i.Spread.z);
        float duty = i.Spread.z > 0.75 ? 0.5 : 0.1;
        intensity *= phase < duty ? 1.0 : 0.0;
    }

    return intensity;
}

// BeamIntensity, hidden below the local horizon of the fitting (seen from underneath, e.g. through the ground).
// Floodlight lamp rings sit on 25 m masts and are seen from below.
float3 IntensityToward(LightIn i, float3 toEye)
{
    return BeamIntensity(i, toEye) * max(smoothstep(-0.03, 0.0, toEye.y), IsFloodlight(i));
}

LightOut VS_Light(LightIn i)
{
    LightOut o;
    float3 rel = PlanToRenderPoint(i.Position);
    float dist = length(rel);
    // Direction to the eye in the airport's plan axes (beams, the PAPI and the horizon are defined there).
    float3 toEye = RenderToPlanDirection(-rel / max(dist, 1e-3));
    float3 intensity = IntensityToward(i, toEye);

    // Floodlights are switched, not dimmed: full output whenever the aerodrome lighting is on.
    float level = lerp(Brightness, ceil(Brightness), IsFloodlight(i));
    float3 illuminance = intensity * level * PathTransmittance(rel) / max(dist * dist, 1.0);

    // Footprint: the diffraction/seeing kernel (~1.5 px FWHM) or the lens disc when it is resolved.
    float lensPixels = i.Corner.z / max(dist, 1e-3) / PixelAngle;
    float sigmaLens = max(0.65, lensPixels * 0.6);
    float sigma = sigmaLens;
    // fp16 holds 65504: a light that would exceed it in its core is spread over a wider Gaussian with the
    // same energy (what the lens/eye PSF does to it anyway) instead of being clipped flat, which the bloom
    // pyramid would turn into a square glow.
    // The glare is the eye's or the lens's PSF (Glare.fxh), drawn as a halo; the core widens only a little
    // (≤ 2.5 px, as the aircraft's lamps) and is clipped beyond that, instead of turning into a large soft ball.
    float fluxLum = dot(illuminance, float3(0.2126, 0.7152, 0.0722)) * PreExposure;
    sigma = max(sigma, min(sqrt(fluxLum * GlareCoreShare / (2.0 * PI * PixelSolidAngle * 30000.0)), 2.5));
    // Quad radius: where the core falls below ~1/500 of display white, or the halo's reach.
    float peak = fluxLum * GlareCoreShare / (2.0 * PI * sigma * sigma * PixelSolidAngle);
    float halfSize = min(sigma * sqrt(2.0 * log(max(peak * 500.0, 90.0))), 48.0);
    float reach = GlareRadius(fluxLum * GlareDisplay * GlareScale, 0.001) / (PixelAngle * 57.29578);
    reach = reach > 1.5 ? min(reach, 128.0) : 0.0;
    halfSize = max(halfSize, reach);
    // A floodlight projector resolved on screen is its glass: a rectangle (0.6 × 0.36 m) of uniform luminance,
    // unless it is so bright that the fp16 spread above took over.
    bool box = i.Spread.w > 0.5 && lensPixels > 2.0 && sigma <= sigmaLens;
    halfSize = box ? lensPixels + 1.0 : halfSize;

    float4 clip = mul(float4(rel, 1.0), ViewProj);
    float visible = (dist > 2.0 && clip.w > 0.5 && dot(illuminance, float3(1, 1, 1)) * PreExposure > 0.0) ? 1.0 : 0.0;
    float2 centreNdc = clip.xy / clip.w;
    clip.xy += i.Corner.xy * halfSize * 2.0 / ScreenSize * clip.w;
    o.Position = clip * visible;
    o.Offset = i.Corner.xy * halfSize;
    o.Flux = illuminance * PreExposure;
    o.Centre = float4(centreNdc * float2(0.5, -0.5) + 0.5, clip.w, box ? -lensPixels : sigma);   // w < 0: box half-width
    o.Reach = reach;
    return o;
}

float4 PS_Light(LightOut i) : COLOR0
{
    // Occlusion: the scene's linear depth at the light's centre must not be (much) nearer than the light.
    // The lens sits a little above the ground, so the ground "behind" it in that pixel is farther; an
    // aircraft or terrain in front is far nearer.
    float sceneDepth = tex2Dlod(SceneDepthSampler, float4(i.Centre.xy, 0, 0)).r;
    float occluded = sceneDepth < i.Centre.z * 0.97 - 1.0 ? 0.0 : 1.0;
    float s2 = i.Centre.w * i.Centre.w;
    float kernel = exp(-dot(i.Offset, i.Offset) / (2.0 * s2)) / (2.0 * PI * s2);
    if (i.Centre.w < 0.0)
    {
        // Box of half-size (w, 0.6 w) px with one-pixel soft edges, normalised to unit sum.
        float2 h = float2(-i.Centre.w, -i.Centre.w * 0.6);
        float2 q = saturate(h + 0.5 - abs(i.Offset));
        kernel = q.x * q.y / (4.0 * h.x * h.y);
    }
    // Sharp image (clipped at fp16) plus the glare halo, faded to zero at its reach; both hidden with the lens.
    float r = length(i.Offset);
    float fade = saturate(1.0 - r * r / max(i.Reach * i.Reach, 1e-4));
    float halo = i.Reach > 0.0 ? GlareScale * GlarePsf(r * PixelAngle * 57.29578) * PixelSolidAngle * fade * fade : 0.0;
    float3 radiance = min(i.Flux * (kernel * GlareCoreShare / PixelSolidAngle), 60000.0) + i.Flux * (halo / PixelSolidAngle);
    return float4(min(radiance * occluded, 60000.0), 1.0);
}

technique Lights
{
    pass P0
    {
        VertexShader = compile VS_SHADERMODEL VS_Light();
        PixelShader = compile PS_SHADERMODEL PS_Light();
    }
}

// ---- Environment layer (Graphics/Lighting/EnvironmentLighting.cs, workstream NL) ---------------------
// The same lights splatted into the octahedral environment source around the IBL probe (the aircraft), so its
// clear coat and metal reflect the runway, taxiway and approach lights. Each light delivers its illuminance at the
// probe, E = I(towards the probe)·T/d², as radiance E/Ω over a bilinear (tent) footprint of one texel, Ω the exact
// solid angle of an octahedral texel there (4·L1(d)³/N², L1 the 1-norm of the unit direction). Additive.
float3 EnvProbe;            // camera-relative probe position, m
float EnvMapSize;           // texels across the octahedral map (N)
float EnvNearRadius;        // lights nearer the probe are local lights (AirportScenery.AddNearLights), not texels, m

float2 EnvOctEncode(float3 d)   // Lighting.fxh OctEncode (render-space y is the pole)
{
    float2 p = d.xz / (abs(d.x) + abs(d.y) + abs(d.z));
    if (d.y < 0.0)
        p = (1.0 - abs(p.yx)) * float2(p.x >= 0.0 ? 1.0 : -1.0, p.y >= 0.0 ? 1.0 : -1.0);
    return p * 0.5 + 0.5;
}

struct EnvLightOut
{
    float4 Position : POSITION0;
    float2 Offset   : TEXCOORD0;   // texels from the light's direction
    float3 Radiance : TEXCOORD1;   // pre-exposed radiance of a texel holding the whole light
};

EnvLightOut VS_EnvironmentLight(LightIn i)
{
    EnvLightOut o;
    float3 rel = PlanToRenderPoint(i.Position) - EnvProbe;
    float dist = length(rel);
    float3 dir = rel / max(dist, 1e-3);
    float3 intensity = IntensityToward(i, RenderToPlanDirection(-dir));
    float level = lerp(Brightness, ceil(Brightness), IsFloodlight(i));
    float3 illuminance = intensity * level * PathTransmittance(rel) / max(dist * dist, 1.0);
    float l1 = abs(dir.x) + abs(dir.y) + abs(dir.z);
    float texelSolidAngle = 4.0 * l1 * l1 * l1 / (EnvMapSize * EnvMapSize);
    float2 oct = EnvOctEncode(dir);
    float2 ndc = float2(oct.x * 2.0 - 1.0, 1.0 - oct.y * 2.0) + i.Corner.xy * (3.0 / EnvMapSize);
    // Apron floodlights are local lights of the shading (with their shadow maps): not again here.
    float visible = (dist > EnvNearRadius && i.Spread.w < 0.5 && dot(illuminance, float3(1, 1, 1)) > 0.0) ? 1.0 : 0.0;
    o.Position = float4(ndc, 0.0, 1.0) * visible;
    o.Offset = i.Corner.xy * 1.5;
    o.Radiance = illuminance * PreExposure / texelSolidAngle;
    return o;
}

float4 PS_EnvironmentLight(EnvLightOut i) : COLOR0
{
    float2 tent = saturate(1.0 - abs(i.Offset));
    return float4(min(i.Radiance * tent.x * tent.y, 60000.0), 1.0);
}

technique Environment
{
    pass P0
    {
        VertexShader = compile VS_SHADERMODEL VS_EnvironmentLight();
        PixelShader = compile PS_SHADERMODEL PS_EnvironmentLight();
    }
}

// ---- Wet pavement mirror (workstream NL) ------------------------------------------------------------------
// On a wet runway each light is seen a second time, reflected by the water film: a sprite at its mirror image
// below the pavement, carrying the light the fitting sends down to the reflection point R (its beam towards the
// mirrored eye, no horizon cut) times the Fresnel reflectance of water there (Schlick, F0 = 0.02: ~0.8 at the
// grazing angles of a runway) and the wetness. The water film is not a mirror: wet asphalt (roughness 0.12, as
// Pavement.fx) spreads the image by ~2α along the line of sight, a vertical streak on screen, shrinking to a sharp
// image over standing water (0.02). It shows only where the ground at R is what the eye sees (scene depth there).
float Mirror;               // wetness of the pavement (0 dry … 1 standing water) for the mirror pass

struct MirrorOut
{
    float4 Position : POSITION0;
    float2 Offset   : TEXCOORD0;   // pixels from the centre
    float3 Flux     : TEXCOORD1;   // reflected illuminance at the eye × PreExposure (lux)
    float4 Centre   : TEXCOORD2;   // xy centre uv, z view depth of the reflection point (m), w: the light itself, px above the centre
    float2 Sigma    : TEXCOORD3;   // Gaussian σ across and along the streak, px
    float3 Screen   : TEXCOORD4;   // clip x, y, w (this pixel, for the occlusion test)
};

MirrorOut VS_Mirror(LightIn i)
{
    MirrorOut o;
    float h = max(-i.Spread.w, 0.01);                       // lens height above the water film, m
    float3 planM = i.Position - float3(0.0, 2.0 * h, 0.0);   // the mirror image
    float3 rel = PlanToRenderPoint(planM);
    float dist = length(rel);
    float3 toEye = RenderToPlanDirection(-rel / max(dist, 1e-3));   // from the image towards the eye, plan axes
    float sinElevation = toEye.y;                                   // grazing angle of the line of sight at R
    // Leaving the fitting towards R: the image's direction mirrored back up.
    float3 intensity = BeamIntensity(i, float3(toEye.x, -toEye.y, toEye.z));
    float cosIncidence = saturate(sinElevation);
    float fresnel = 0.02 + 0.98 * pow(1.0 - cosIncidence, 5.0);
    float3 illuminance = intensity * (Brightness * fresnel * Mirror) * PathTransmittance(rel) / max(dist * dist, 1.0);

    // The streak: reflected directions spread by ~2α (GGX α = roughness²) along the line of sight.
    float puddle = saturate((Mirror - 0.6) * 2.5);
    float roughness = lerp(0.12, 0.02, puddle);
    float spread = 2.0 * roughness * roughness / PixelAngle;        // px
    float sigmaY = max(0.65, spread);
    float sigmaX = max(0.65, spread * max(sinElevation, 0.05) * 2.0);
    float fluxLum = dot(illuminance, float3(0.2126, 0.7152, 0.0722)) * PreExposure;
    float peak = fluxLum / (2.0 * PI * sigmaX * sigmaY * PixelSolidAngle);
    float reach = sqrt(2.0 * log(max(peak * 500.0, 90.0)));
    float2 halfSize = min(float2(sigmaX, sigmaY) * reach, 96.0);

    float4 clip = mul(float4(rel, 1.0), ViewProj);
    // The eye's height above the film decides where R lies on the line to the image: depth(R) = depth(image)·t.
    float3 eyePlan = RenderToPlanDirection(-float3(PlanToRenderX.w, PlanToRenderY.w, PlanToRenderZ.w));
    float eyeHeight = eyePlan.y - (i.Position.y - h);
    float t = eyeHeight / max(eyeHeight + h, 1e-3);
    float visible = (Mirror > 0.0 && IsFloodlight(i) < 0.5 && eyeHeight > 0.0 && dist > 2.0 && clip.w > 0.5 && fluxLum > 0.0) ? 1.0 : 0.0;
    float2 centreNdc = clip.xy / clip.w;
    // The streak ends at the light: a reflection never shows above its source.
    float4 lightClip = mul(float4(PlanToRenderPoint(i.Position), 1.0), ViewProj);
    float above = (lightClip.y / max(lightClip.w, 1e-3) - centreNdc.y) * 0.5 * ScreenSize.y;
    clip.xy += i.Corner.xy * halfSize * 2.0 / ScreenSize * clip.w;
    o.Position = clip * visible;
    o.Offset = i.Corner.xy * halfSize;
    o.Flux = illuminance * PreExposure;
    o.Centre = float4(centreNdc * float2(0.5, -0.5) + 0.5, clip.w * t, above);
    o.Sigma = float2(sigmaX, sigmaY);
    o.Screen = clip.xyw;
    return o;
}

float4 PS_Mirror(MirrorOut i) : COLOR0
{
    // Visible where the ground at the reflection point is what the scene shows there.
    float sceneDepth = tex2Dlod(SceneDepthSampler, float4(i.Centre.xy, 0, 0)).r;
    float seen = abs(sceneDepth - i.Centre.z) < 0.05 * i.Centre.z + 0.3 ? 1.0 : 0.0;
    // Nothing above the light, nor where something nearer than the water stands in front (the aircraft).
    seen *= saturate((i.Centre.w - i.Offset.y) / (0.5 * i.Sigma.y) + 0.5);
    float2 uv = i.Screen.xy / i.Screen.z * float2(0.5, -0.5) + 0.5;
    seen *= tex2Dlod(SceneDepthSampler, float4(uv, 0, 0)).r < 0.8 * i.Centre.z ? 0.0 : 1.0;
    float2 q = i.Offset / i.Sigma;
    float kernel = exp(-0.5 * dot(q, q)) / (2.0 * PI * i.Sigma.x * i.Sigma.y);
    return float4(min(i.Flux * kernel / PixelSolidAngle * seen, 60000.0), 1.0);
}

technique Mirror
{
    pass P0
    {
        VertexShader = compile VS_SHADERMODEL VS_Mirror();
        PixelShader = compile PS_SHADERMODEL PS_Mirror();
    }
}
