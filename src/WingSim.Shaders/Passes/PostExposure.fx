// Automatic exposure on the GPU, without CPU read-back: centre-weighted log-average luminance of a small bloom level,
// reduced to 1×1, then a 1×1 adaptation step in EV100 with asymmetric time constants (light adaptation fast, dark
// adaptation slow). Lagarde & de Rousiers 2014 §4. By day the target blends in an incident-light reading (the
// illuminance on a horizontal surface around the camera, through the clouds there): surfaces then display by their
// albedo whatever the framing.
#include "../Core/Common.hlsli"
#include "../Core/Fullscreen.hlsli"
#include "../Atmosphere/CloudShadowDecl.hlsli"

cbuffer PostExposureConstants : register(b0)
{
    float PreExposure;
    float2 SourceTexel;
    float AspectRatio;
    float DeltaTime;
    float Snap;                // 1 = jump straight to the target (first frame, time jumps)
    float TauBrighter;         // s, adaptation to more light
    float TauDarker;           // s, adaptation to less light
    float MinEv;
    float MaxEv;
    float DirectIlluminance;   // sun + Moon on a horizontal surface at the camera, lux (before cloud shadow)
    float DiffuseIlluminance;  // sky on a horizontal surface, lux
    float IncidentWeight;      // share of the incident reading by day (PostSettings.IncidentMetering)
    float FixedEv;             // > -100: manual exposure, EV100 (meter bypassed)
    float MeterRadius;         // m, radius of the disc the incident reading averages the clouds over
    CLOUD_SHADOW_CONSTANTS
};

Texture2D<float4> Source : register(t0);
Texture2D<float4> Previous : register(t1);
SamplerState SourceSampler : register(s0) = sampler_state { Texture = (Source); MinFilter = Linear; MagFilter = Linear; MipFilter = None; AddressU = Clamp; AddressV = Clamp; };
SamplerState PreviousSampler : register(s1) = sampler_state { Texture = (Previous); MinFilter = Point; MagFilter = Point; MipFilter = None; AddressU = Clamp; AddressV = Clamp; };
CLOUD_SHADOW_RESOURCES(2)
#include "../Atmosphere/CloudShadow.hlsli"

// Night metering: at scotopic/mesopic adaptation the rods set the eye's sensitivity, and lamps or a floodlit patch
// produce glare more than adaptation. Each texel's log luminance counts only with weight NightHighlightSlope beyond
// NightHighlightStops above the current adaptation when the adapted EV100 is below 0; the knee opens up to "none" at
// EV 4, so daylight metering is unchanged. A landing-light pool seen from outside no longer turns the starlit
// surroundings black, while a pool filling the windscreen still pulls the pilot's adaptation up.
static const float NightHighlightStops = 4.0;
static const float NightHighlightSlope = 0.5;

// Night: the lit part of the scene sets the adaptation. A night city or apron is a few lit surfaces in a field of
// near-black sky, sea and roofs; the plain log-average of the whole frame sits stops below every lit surface and blew
// them out. The second reading is the log-average weighted by luminance, capped at 32 cd/m² so that lamps and their
// glare count no more than a lit window: the level of the light the eye is looking at, shown at mid grey before
// PostFinal's night compensation. It replaces the reflected reading only when higher, and only at night (adapted
// EV100 below 4, fully below 0).
static const float NightLitStops = 0.0;
static const float NightLitCapLog2 = 5.0;   // 32 cd/m²

float AdaptedEv()
{
    return Previous.SampleLevel(PreviousSampler, 0.5.xx, 0).r;   // EV100 of the last frame
}

// rgba = (Σ w·log2 L, Σ w, Σ lit·log2 L, Σ lit) in absolute cd/m².
float4 PS_LogLuminance(FullscreenOut i) : SV_Target0
{
    float3 c = Source.SampleLevel(SourceSampler, i.Uv + SourceTexel * float2(-0.5, -0.5), 0).rgb;
    c += Source.SampleLevel(SourceSampler, i.Uv + SourceTexel * float2(0.5, -0.5), 0).rgb;
    c += Source.SampleLevel(SourceSampler, i.Uv + SourceTexel * float2(-0.5, 0.5), 0).rgb;
    c += Source.SampleLevel(SourceSampler, i.Uv + SourceTexel * float2(0.5, 0.5), 0).rgb;
    float L = Luminance(c * 0.25) / PreExposure;
    // Centre-weighted metering: Gaussian, σ = 0.35 of the screen height.
    float2 d = (i.Uv - 0.5) * float2(AspectRatio, 1.0);
    float w = exp(-dot(d, d) / (2.0 * 0.35 * 0.35));
    float adapted = AdaptedEv();
    float knee = adapted - 3.0 + lerp(NightHighlightStops, 64.0, saturate(adapted / 4.0));
    float raw = log2(max(L, 1e-6));   // 1e-6 cd/m²: far below a starlit ground
    // Texels darker than a moonless sky (≈ 10⁻³ cd/m², log2 −10) count a tenth, rising to full weight at 0.016 cd/m²:
    // a black sky holds no detail to adapt to. An all-dark scene keeps its mean.
    w *= lerp(0.1, 1.0, saturate((raw + 10.0) / 4.0));
    float logL = raw > knee ? knee + (raw - knee) * NightHighlightSlope : raw;
    // Luminance weight, capped and relative to the cap (in [0, 1], half-float friendly), from the uncompressed
    // luminance so the reading does not depend on the adaptation (a feedback through the knee made it oscillate).
    float lit = w * exp2(min(raw, NightLitCapLog2) - NightLitCapLog2);
    return float4(w * logL, w, lit * min(raw, NightLitCapLog2), lit);
}

// Average of a 4×4 texel block (four bilinear taps on 2×2 corners).
float4 PS_Reduce(FullscreenOut i) : SV_Target0
{
    float4 s = Source.SampleLevel(SourceSampler, i.Uv + SourceTexel * float2(-1, -1), 0);
    s += Source.SampleLevel(SourceSampler, i.Uv + SourceTexel * float2(1, -1), 0);
    s += Source.SampleLevel(SourceSampler, i.Uv + SourceTexel * float2(-1, 1), 0);
    s += Source.SampleLevel(SourceSampler, i.Uv + SourceTexel * float2(1, 1), 0);
    return s * 0.25;
}

// Incident light that reaches the scene through the clouds, as a share of the clear-sky value: the mean over a disc at
// the camera's height (12 points, Vogel spiral) whose radius grows with the height above the ground (PostProcessor:
// five times it, 200 m to 8 km), roughly the ground the centre-weighted meter sees. A cloud scatters what it blocks
// rather than absorbing it: a thick deck passes about 0.2 down as diffuse light
// (CloudEnvironmentField.BaseTransmittance, what the IBL puts under a cloud base).
static const float CloudScatteredShare = 0.2;

float SceneCloudTransmission()
{
    float sum = 0.0;
    [unroll] for (uint k = 0; k < 12; k++)
    {
        float r = MeterRadius * sqrt((k + 0.5) / 12.0);
        float a = k * 2.39996; // golden angle
        float t = CloudShadow(float3(r * cos(a), 0.0, r * sin(a)));
        sum += t + (1.0 - t) * CloudScatteredShare;
    }
    return sum / 12.0;
}

// Output: x = adapted EV100 (metered, before exposure compensation); y, z = this frame's reflected and incident
// readings, w = their blend (diagnostics: FrameRenderer.ReadMeter).
float4 PS_Adapt(FullscreenOut i) : SV_Target0
{
    float4 s = Source.SampleLevel(SourceSampler, 0.5.xx, 0);
    float meanLog2 = s.r / max(s.g, 1e-6);
    // Reflected reading: EV100 = log2(L_avg · S / K) = log2(L_avg) + log2(100 / 12.5).
    float reflected = meanLog2 + 3.0;
    float previous = AdaptedEv();
    float litEv = s.a > 1e-6 ? s.b / s.a + 3.0 - NightLitStops : reflected;
    reflected = lerp(reflected, max(reflected, litEv), saturate(1.0 - previous / 4.0));
    // Incident reading (ISO 2720 flat receptor, C = 250): EV100 = log2(E · 100 / C). Night (EV < 4) keeps the
    // reflected reading: lamps and the Purkinje regime are handled there.
    float illuminance = (DirectIlluminance + DiffuseIlluminance) * SceneCloudTransmission();
    float incident = log2(max(illuminance, 1e-6) * 0.4);
    float target = lerp(reflected, incident, IncidentWeight * smoothstep(4.0, 8.0, incident));
    target = clamp(target, MinEv, MaxEv);
    float tau = target > previous ? TauBrighter : TauDarker;
    float k = Snap > 0.5 ? 1.0 : 1.0 - exp(-DeltaTime / tau);
    float ev = FixedEv > -100.0 ? FixedEv : previous + (target - previous) * k;
    return float4(ev, reflected, incident, target);
}

technique LogLuminance { pass P0 { VertexShader = compile vs_6_0 VS_Fullscreen(); PixelShader = compile ps_6_0 PS_LogLuminance(); } }
technique Reduce { pass P0 { VertexShader = compile vs_6_0 VS_Fullscreen(); PixelShader = compile ps_6_0 PS_Reduce(); } }
technique Adapt { pass P0 { VertexShader = compile vs_6_0 VS_Fullscreen(); PixelShader = compile ps_6_0 PS_Adapt(); } }
