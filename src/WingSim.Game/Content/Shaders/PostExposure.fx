// Automatic exposure on the GPU, without CPU read-back: centre-weighted log-average luminance of a
// small bloom level, reduced to 1×1, then a 1×1 adaptation step in EV100 with asymmetric time
// constants (light adaptation fast, dark adaptation slow). Lagarde & de Rousiers 2014 §4.
// By day the target blends in an incident-light reading (the illuminance falling on a horizontal surface
// around the camera, through the clouds there): surfaces then display by their albedo whatever the framing.
#include "Post.fxh"
#include "CloudsShadow.fxh"

texture Source;
sampler SourceSampler = sampler_state
{
    Texture = <Source>;
    MinFilter = Linear; MagFilter = Linear; MipFilter = None;
    AddressU = Clamp; AddressV = Clamp;
};

texture Previous;
sampler PreviousSampler = sampler_state
{
    Texture = <Previous>;
    MinFilter = Point; MagFilter = Point; MipFilter = None;
    AddressU = Clamp; AddressV = Clamp;
};

float2 SourceTexel;
float PreExposure;
float AspectRatio;
float DeltaTime;
float Snap;            // 1 = jump straight to the target (first frame, time jumps)
float TauBrighter;     // s, adaptation to more light
float TauDarker;       // s, adaptation to less light
float MinEv;
float MaxEv;
float DirectIlluminance;   // sun + Moon on a horizontal surface at the camera, lux (before cloud shadow)
float DiffuseIlluminance;  // sky on a horizontal surface, lux
float IncidentWeight;      // share of the incident reading by day (PostSettings.IncidentMetering)
float FixedEv;             // > -100: manual exposure, EV100 (meter bypassed)
float MeterRadius;         // m, radius of the disc the incident reading averages the clouds over

// Night metering: at scotopic/mesopic adaptation the rods set the eye's sensitivity, and lamps or a
// floodlit patch (cone-range stimuli) produce glare more than adaptation. Each texel's log luminance
// counts only with weight NightHighlightSlope beyond NightHighlightStops above the current adaptation
// when the adapted EV100 is below 0; the knee opens up to "none" at EV 4, so daylight metering is
// unchanged. A landing-light pool seen from outside no longer turns the starlit surroundings black,
// while a pool filling the windscreen still pulls the pilot's adaptation up.
static const float NightHighlightStops = 4.0;
static const float NightHighlightSlope = 0.5;

// Night: the lit part of the scene sets the adaptation. A night city or apron is a few lit surfaces (windows,
// walls under street lights, floodlit concrete) in a field of near-black sky, sea and roofs; the plain
// log-average of the whole frame sits stops below every lit surface and blew them out to white (Paulista from
// 1300 ft metered EV −0.7 against about +2 for a camera: f/2, 1/30 s, ISO 3200), the more so the more of the
// frame is dark (Copacabana from the sea, −5.5). The second reading is the log-average weighted by luminance,
// capped at 32 cd/m² so that lamps and their glare do not count more than a lit window: the level of the light
// the eye is actually looking at. That level is shown at mid grey (NightLitStops) before PostFinal's night
// compensation darkens it (walls under street lights dark grey, windows bright, as in a night photograph). It replaces the reflected reading only when it is higher, and only at night (adapted
// EV100 below 4, full below 0), so daylight metering is unchanged.
static const float NightLitStops = 0.0;
static const float NightLitCapLog2 = 5.0;   // 32 cd/m²: above lit windows (25) and walls; lamps count as no more

// rg = (Σ w·log2 L, Σ w) in absolute cd/m².
float4 PS_LogLuminance(PostVSOut i) : COLOR0
{
    float3 c = tex2Dlod(SourceSampler, float4(i.Uv + SourceTexel * float2(-0.5, -0.5), 0, 0)).rgb;
    c += tex2Dlod(SourceSampler, float4(i.Uv + SourceTexel * float2(0.5, -0.5), 0, 0)).rgb;
    c += tex2Dlod(SourceSampler, float4(i.Uv + SourceTexel * float2(-0.5, 0.5), 0, 0)).rgb;
    c += tex2Dlod(SourceSampler, float4(i.Uv + SourceTexel * float2(0.5, 0.5), 0, 0)).rgb;
    float L = Luminance(c * 0.25) / PreExposure;
    // Centre-weighted metering: Gaussian, σ = 0.35 of the screen height.
    float2 d = (i.Uv - 0.5) * float2(AspectRatio, 1.0);
    float w = exp(-dot(d, d) / (2.0 * 0.35 * 0.35));
    float adapted = tex2Dlod(PreviousSampler, float4(0.5, 0.5, 0, 0)).r;   // EV100 of the last frame
    float knee = adapted - 3.0 + lerp(NightHighlightStops, 64.0, saturate(adapted / 4.0));
    float logL = log2(max(L, 1e-6)); // not 1e-7: MojoShader would write it as 0.0 (log2(0) = −inf)
    // Texels darker than a moonless sky (≈ 10⁻³ cd/m², log2 −10) count a tenth, rising to full weight at
    // 0.016 cd/m²: a black sky holds no detail to adapt to, and filling half the frame it held the mean of a
    // floodlit apron (≈ 3 cd/m²) four stops down and blew the apron out. An all-dark scene keeps its mean.
    w *= lerp(0.1, 1.0, saturate((logL + 10.0) / 4.0));
    logL = logL > knee ? knee + (logL - knee) * NightHighlightSlope : logL;
    // Luminance weight, capped at NightLitCap and relative to it (in [0, 1], half-float friendly); from the
    // uncompressed luminance, so the reading does not depend on the adaptation (a feedback through the knee
    // made it oscillate).
    float raw = log2(max(L, 1e-6));
    float lit = w * exp2(min(raw, NightLitCapLog2) - NightLitCapLog2);
    return float4(w * logL, w, lit * min(raw, NightLitCapLog2), lit);
}

// Average of a 4×4 texel block (four bilinear taps on 2×2 corners).
float4 PS_Reduce(PostVSOut i) : COLOR0
{
    float4 s = tex2Dlod(SourceSampler, float4(i.Uv + SourceTexel * float2(-1, -1), 0, 0));
    s += tex2Dlod(SourceSampler, float4(i.Uv + SourceTexel * float2(1, -1), 0, 0));
    s += tex2Dlod(SourceSampler, float4(i.Uv + SourceTexel * float2(-1, 1), 0, 0));
    s += tex2Dlod(SourceSampler, float4(i.Uv + SourceTexel * float2(1, 1), 0, 0));
    return s * 0.25;
}

// Incident light that reaches the scene through the clouds, as a share of the clear-sky value: the mean over
// a disc at the camera's height (12 points, Vogel spiral) whose radius grows with the height above the
// ground (PostProcessor: five times it, 200 m to 8 km), roughly the ground the centre-weighted meter sees.
// Not the camera's point alone: one cloud's shadow on the camera says nothing about the sunlit sea or deck
// it looks at (that metered such views 2–3 EV too bright), and a cloud's interior is lit by the cloud
// around it. A cloud scatters what it blocks rather than absorbing it: of the light it stops, a thick deck
// passes about 0.2 down as diffuse light (CloudEnvironmentField.BaseTransmittance, which is what the IBL
// puts under a cloud base), so the reading matches the light the surfaces are actually shaded with.
static const float CloudScatteredShare = 0.2;

float SceneCloudTransmission()
{
    float sum = 0.0;
    [unroll] for (int k = 0; k < 12; k++)
    {
        float r = MeterRadius * sqrt((k + 0.5) / 12.0);
        float a = k * 2.39996; // golden angle
        float t = CloudShadow(float3(r * cos(a), 0.0, r * sin(a)));
        sum += t + (1.0 - t) * CloudScatteredShare;
    }
    return sum / 12.0;
}

// Output: x = adapted EV100 (metered, before exposure compensation); y, z = this frame's reflected and
// incident readings, w = their blend (diagnostics: FrameRenderer.ReadMeter).
float4 PS_Adapt(PostVSOut i) : COLOR0
{
    float4 s = tex2Dlod(SourceSampler, float4(0.5, 0.5, 0, 0));
    float meanLog2 = s.r / max(s.g, 1e-6);
    // Reflected reading: EV100 = log2(L_avg · S / K) = log2(L_avg) + log2(100 / 12.5). (Dim scenes are kept
    // dim afterwards, by PostFinal's ExposureCompensation.)
    float reflected = meanLog2 + 3.0;
    float previousEv = tex2Dlod(PreviousSampler, float4(0.5, 0.5, 0, 0)).r;
    float litEv = s.a > 1e-6 ? s.b / s.a + 3.0 - NightLitStops : reflected;
    reflected = lerp(reflected, max(reflected, litEv), saturate(1.0 - previousEv / 4.0));
    // Incident reading (ISO 2720 flat receptor, C = 250): EV100 = log2(E · 100 / C). Night (EV < 4) keeps
    // the reflected reading: lamps and the Purkinje regime are handled there.
    float illuminance = (DirectIlluminance + DiffuseIlluminance) * SceneCloudTransmission();
    float incident = log2(max(illuminance, 1e-6) * 0.4);
    float target = lerp(reflected, incident, IncidentWeight * smoothstep(4.0, 8.0, incident));
    target = clamp(target, MinEv, MaxEv);
    float previous = tex2Dlod(PreviousSampler, float4(0.5, 0.5, 0, 0)).r;
    float tau = target > previous ? TauBrighter : TauDarker;
    float k = Snap > 0.5 ? 1.0 : 1.0 - exp(-DeltaTime / tau);
    float ev = FixedEv > -100.0 ? FixedEv : previous + (target - previous) * k;
    return float4(ev, reflected, incident, target);
}

technique LogLuminance
{
    pass P0
    {
        VertexShader = compile VS_SHADERMODEL VS_FullScreen();
        PixelShader = compile PS_SHADERMODEL PS_LogLuminance();
    }
}

technique Reduce
{
    pass P0
    {
        VertexShader = compile VS_SHADERMODEL VS_FullScreen();
        PixelShader = compile PS_SHADERMODEL PS_Reduce();
    }
}

technique Adapt
{
    pass P0
    {
        VertexShader = compile VS_SHADERMODEL VS_FullScreen();
        PixelShader = compile PS_SHADERMODEL PS_Adapt();
    }
}
