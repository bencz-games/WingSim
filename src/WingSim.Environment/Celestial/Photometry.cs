namespace WingSim.Environment.Celestial;

/// <summary>
/// Photometric constants and the camera exposure model shared by the physics (sensors, illuminance
/// checks) and the renderer. Convention: luminance/radiance in cd/m², illuminance in lux, linear
/// Rec.709 RGB whose luminance is Y = 0.2126 R + 0.7152 G + 0.0722 B (Frostbite / Filament convention,
/// Lagarde &amp; de Rousiers 2014, "Moving Frostbite to PBR").
/// </summary>
public static class Photometry
{
    /// <summary>
    /// Solar illuminance outside the atmosphere at 1 au, normal incidence, lux. CIE uses ~127.5 klux;
    /// Darula, Kittler &amp; Gueymard (2005), Solar Energy 79(5), propose ~133.8 klux. 128 klux is the
    /// value used by Frostbite/Filament.
    /// </summary>
    public const double SolarIlluminance = 128_000;

    /// <summary>Mean apparent angular radius of the solar disc, rad (0.2666°: 695 700 km at 1 au).</summary>
    public const double SunAngularRadius = 0.2666 * Math.PI / 180;

    /// <summary>Solid angle of the mean solar disc, sr (≈ 6.80e-5).</summary>
    public static readonly double SunSolidAngle = 2 * Math.PI * (1 - Math.Cos(SunAngularRadius));

    /// <summary>Mean lunar radius, km (IAU).</summary>
    public const double MoonRadiusKm = 1737.4;

    /// <summary>
    /// Zenith luminance of the natural moonless night-sky background (airglow + zodiacal light +
    /// unresolved starlight): 21.6 mag/arcsec² in V at a dark site ≈ 2.5e-4 cd/m²
    /// (https://en.wikipedia.org/wiki/Sky_brightness: 21.5–22 mag/arcsec², ≈ 2–3e-4 cd/m²).
    /// </summary>
    public static readonly double NightSkyLuminance = SurfaceBrightnessToLuminance(21.6);

    /// <summary>V-band extinction coefficient of a clear sky, mag per air mass (Krisciunas &amp; Schaefer 1991).</summary>
    public const double NightSkyExtinction = 0.172;

    /// <summary>
    /// Brightening of the dark sky away from the zenith, relative to the zenith (1 at the zenith, ≈2.65 at
    /// the horizon). The airglow layer (~90 km) is seen through a longer path at low elevation (van Rhijn
    /// effect) and dimmed by extinction: B(z) = B_zen · X · 10^(−0.4 k (X − 1)), X = (1 − 0.96 sin² z)^−½
    /// (Krisciunas &amp; Schaefer 1991, PASP 103, 1033, eq. 2). <paramref name="cosZenith"/> is clamped to
    /// [0, 1]: below the horizon the haze model of the renderer takes over.
    /// </summary>
    public static double NightSkyGradient(double cosZenith)
    {
        double mu = Math.Clamp(cosZenith, 0, 1);
        double airMass = 1 / Math.Sqrt(1 - 0.96 * (1 - mu * mu));
        return airMass * Math.Pow(10, -0.4 * NightSkyExtinction * (airMass - 1));
    }

    /// <summary>
    /// Horizontal illuminance of the moonless night sky per unit zenith luminance, E / (π L_zen) =
    /// 2 ∫ g(μ) μ dμ ≈ 1.44 (the sky is brighter than its zenith on average). With
    /// <see cref="NightSkyLuminance"/> the ground receives ≈ 1.1e-3 lux, the measured 1–3e-3 lux of a
    /// clear moonless night (https://en.wikipedia.org/wiki/Lux).
    /// </summary>
    public static readonly double NightSkyIrradianceFactor = IntegrateNightSky();

    /// <summary>Horizontal illuminance from the moonless night sky, lux.</summary>
    public static double NightSkyIlluminance => Math.PI * NightSkyLuminance * NightSkyIrradianceFactor;

    /// <summary>
    /// Lowest and highest EV100 the auto exposure may meter (starlight … snow at noon). The dark limit is
    /// a rod-adapted eye under a moonless sky (≈ 7e-4 cd/m² average); with the night compensation of
    /// <see cref="ExposureCompensation"/> (−2.5 EV) the exposure actually applied there is EV100 −5.
    /// </summary>
    public const double MinEv100 = -7.5, MaxEv100 = 17;

    /// <summary>Reflected-light meter calibration constant K (ISO 2720, Lagarde 2014 §4).</summary>
    public const double MeterCalibration = 12.5;

    /// <summary>
    /// Incident-light meter calibration constant C for a flat receptor, lux·s (ISO 2720:1974 gives 240–400;
    /// 250 is the usual flat-disc value). An incident meter reading illuminance E sets EV100 = log2(E·100/C).
    /// </summary>
    public const double IncidentCalibration = 250;

    /// <summary>EV100 an incident meter gives for illuminance <paramref name="illuminance"/> (lux) at ISO 100.</summary>
    public static double Ev100FromIlluminance(double illuminance) =>
        Math.Log2(Math.Max(illuminance, 1e-12) * 100 / IncidentCalibration);

    /// <summary>
    /// Scene luminance (cd/m²) → scene-referred display input for an exposure of <paramref name="ev100"/>:
    /// k = π·100 / (C·2^EV). With the incident reading of the light falling on a Lambertian surface of
    /// albedo ρ, the surface maps to exactly ρ: diffuse white → 1, an 18 % card → 0.18 ("Sunny 16": a sunlit
    /// grey card at EV100 ≈ 15 lands on middle grey). A reflected reading (K = 12.5) maps the metered
    /// average to πK/C = 0.157, the standard ≈ 12–18 % placement. This is the scale the display transform
    /// expects (middle grey 0.18 in, middle grey out), unlike <see cref="Exposure"/>, which normalises to
    /// sensor saturation (78/(S q) rule) and would underexpose mid-tones by ~0.6 EV before a tone curve.
    /// </summary>
    public static double DisplayExposure(double ev100) => Math.PI * 100 / (IncidentCalibration * Math.Pow(2, ev100));

    /// <summary><see cref="DisplayExposure"/> times 2^EV: the constant π·100/C (≈ 1.2566).</summary>
    public const double DisplayKey = Math.PI * 100 / IncidentCalibration;

    /// <summary>Illuminance at the observer from a point source of apparent visual magnitude <paramref name="magnitude"/>, lux.
    /// E = 10^((−14.18 − m) / 2.5): m = 0 → 2.1e-6 lux (https://en.wikipedia.org/wiki/Apparent_magnitude).</summary>
    public static double MagnitudeToIlluminance(double magnitude) => Math.Pow(10, (-14.18 - magnitude) / 2.5);

    /// <summary>Surface brightness (mag/arcsec²) → luminance, cd/m²: L = 10.8e4 · 10^(−0.4 m).</summary>
    public static double SurfaceBrightnessToLuminance(double magnitudePerArcsec2) => 10.8e4 * Math.Pow(10, -0.4 * magnitudePerArcsec2);

    /// <summary>EV100 of a scene metered at average luminance <paramref name="averageLuminance"/> (ISO 100, K = 12.5).</summary>
    public static double Ev100FromAverageLuminance(double averageLuminance) =>
        Math.Log2(Math.Max(averageLuminance, 1e-12) * 100 / MeterCalibration);

    /// <summary>Luminance that saturates the sensor at <paramref name="ev100"/>: L_max = 78 / (S q) · 2^EV with q = 0.65 → 1.2 · 2^EV.</summary>
    public static double SaturationLuminance(double ev100) => 1.2 * Math.Pow(2, ev100);

    /// <summary>
    /// Exposure compensation (stops, ≤ 0) that keeps dim scenes dim: the eye does not turn night into day.
    /// −0.25 per stop below EV 10 down to −1 at civil twilight (EV 6), then −0.15 per stop down to −2.5 at
    /// EV −4 (full moonlight) and below. Darker scenes still darken on screen because the metering stops
    /// at <see cref="MinEv100"/>: a moonless night shows ≈ 1 stop under a moonlit one. The idea of a
    /// luminance-dependent key value follows Krawczyk et al. 2005, whose key also flattens at night
    /// (−2.5 EV below ~0.01 cd/m²). PostFinal.fx has the same curve.
    /// </summary>
    public static double ExposureCompensation(double ev100)
    {
        double below = 10 - ev100;
        double stops = below <= 4 ? 0.25 * below : 1 + 0.15 * (below - 4);
        return -Math.Clamp(stops, 0, 2.5);
    }

    /// <summary>
    /// Linear exposure multiplier (cd/m² → [0, 1] sensor value) for a metered EV100, including the
    /// compensation curve, EV limits and a user bias in stops.
    /// </summary>
    public static double Exposure(double meteredEv100, double biasStops = 0)
    {
        double ev = Math.Clamp(meteredEv100, MinEv100, MaxEv100);
        return Math.Pow(2, ExposureCompensation(ev) + biasStops) / SaturationLuminance(ev);
    }

    private static double IntegrateNightSky()
    {
        // 2 ∫₀¹ g(μ) μ dμ, midpoint rule (g is smooth; 512 steps give 1e-6 accuracy).
        const int steps = 512;
        double sum = 0;
        for (int i = 0; i < steps; i++)
        {
            double mu = (i + 0.5) / steps;
            sum += NightSkyGradient(mu) * mu;
        }
        return 2 * sum / steps;
    }
}
