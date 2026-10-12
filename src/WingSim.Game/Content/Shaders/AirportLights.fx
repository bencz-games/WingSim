// Aeronautical ground lights as photometric point sprites. Each emitter delivers the illuminance
// E = I(θ, φ) · T(d) / d² at the eye (I from its beam pattern, T the atmospheric transmittance along
// the path), spread over a normalised Gaussian footprint of ~2 pixels (or the lens's true angular size
// up close), so what a light looks like emerges from the exposure and the bloom of the post chain,
// exactly as with the stars (Celestial.fx). Drawn additively into the HDR colour target after the
// opaque pass; occlusion is tested against the linear-depth target at the light's centre pixel.
#include "Common.fxh"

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
    float4 Spread   : TEXCOORD3;   // x: 1/half-angle horizontal², y: 1/half-angle vertical² (rad⁻²), z: flash period (s), w: 1 = apron floodlight
};

struct LightOut
{
    float4 Position : POSITION0;
    float2 Offset   : TEXCOORD0;   // pixels from the centre
    float3 Flux     : TEXCOORD1;   // illuminance at the eye × PreExposure (lux)
    float4 Centre   : TEXCOORD2;   // xy: centre uv, z: view depth (m), w: Gaussian σ (px)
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

LightOut VS_Light(LightIn i)
{
    LightOut o;
    float3 rel = PlanToRenderPoint(i.Position);
    float dist = length(rel);
    // Direction to the eye in the airport's plan axes (beams, the PAPI and the horizon are defined there).
    float3 toEye = RenderToPlanDirection(-rel / max(dist, 1e-3));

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

    // Hidden below the local horizon of the fitting (seen from underneath, e.g. through the ground).
    // Floodlight lamp rings sit on 25 m masts and are seen from below.
    intensity *= max(smoothstep(-0.03, 0.0, toEye.y), i.Spread.w);

    // Floodlights are switched, not dimmed: full output whenever the aerodrome lighting is on.
    float level = lerp(Brightness, ceil(Brightness), i.Spread.w);
    float3 illuminance = intensity * level * PathTransmittance(rel) / max(dist * dist, 1.0);

    // Footprint: the diffraction/seeing kernel (~1.5 px FWHM) or the lens disc when it is resolved.
    float lensPixels = i.Corner.z / max(dist, 1e-3) / PixelAngle;
    float sigmaLens = max(0.65, lensPixels * 0.6);
    float sigma = sigmaLens;
    // fp16 holds 65504: a light that would exceed it in its core is spread over a wider Gaussian with the
    // same energy (what the lens/eye PSF does to it anyway) instead of being clipped flat, which the bloom
    // pyramid would turn into a square glow.
    float fluxLum = dot(illuminance, float3(0.2126, 0.7152, 0.0722)) * PreExposure;
    sigma = max(sigma, sqrt(fluxLum / (2.0 * PI * PixelSolidAngle * 30000.0)));
    // Quad radius: where the Gaussian falls below ~1/500 of display white (pre-exposed radiance 1), so a
    // very bright light is not clipped to a visible square; capped at 48 px (bloom does the wide glare).
    float peak = fluxLum / (2.0 * PI * sigma * sigma * PixelSolidAngle);
    float halfSize = min(sigma * sqrt(2.0 * log(max(peak * 500.0, 90.0))), 48.0);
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
    float3 radiance = i.Flux * kernel / PixelSolidAngle * occluded;
    return float4(min(radiance, 60000.0), 1.0);
}

technique Lights
{
    pass P0
    {
        VertexShader = compile VS_SHADERMODEL VS_Light();
        PixelShader = compile PS_SHADERMODEL PS_Light();
    }
}
