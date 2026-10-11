using WingSim.Environment.Weather;

namespace WingSim.Environment.Atmosphere;

/// <summary>
/// Visibility and extinction: the bridge between what a METAR reports (visibility, RVR) and the extinction
/// coefficient σ (1/m) that both the physics (in-cloud, RVR, icing) and the renderer (fog, haze,
/// runway-light visibility) use. Everything here is a pure function of σ, so the two can never disagree.
/// </summary>
/// <remarks>
/// <para><b>Visibility ↔ extinction.</b> The meteorological optical range (MOR, WMO-No. 8, Part I §9.1) is
/// the path that reduces a collimated beam to 5 % (Koschmieder's law with a 0.05 contrast threshold):
/// MOR = −ln 0.05/σ ≈ 3.0/σ. Reported daytime visibility is (close to) the MOR. The classic Koschmieder
/// 2 % threshold gives 3.912/σ and is kept for the "visual range of a black object" uses.</para>
/// <para><b>Lights (Allard's law).</b> A light of intensity I (cd) at distance R is seen while
/// E = I·e^(−σR)/R² ≥ E_T, the eye's illuminance threshold, which depends on the background luminance
/// (ICAO Doc 9328, Manual of RVR Observing and Reporting Practices, and Annex 3 Attachment D:
/// 8·10⁻⁷ lux at night, 10⁻⁵ intermediate, 10⁻⁴ normal day, 10⁻³ bright day / sunlit fog). RVR is the
/// larger of the light range of the runway edge/centre-line lights and the MOR (markings).</para>
/// </remarks>
public static class Visibility
{
    /// <summary>−ln(0.05): optical depth of the WMO meteorological optical range.</summary>
    public const double MorOpticalDepth = 2.995732273553991;

    /// <summary>−ln(0.02): Koschmieder's 2 % contrast threshold.</summary>
    public const double KoschmiederOpticalDepth = 3.912023005428146;

    /// <summary>Peak intensity of high-intensity runway edge lights in the main beam, cd (ICAO Annex 14 Vol. I App. 2, ~10 000 cd).</summary>
    public const double RunwayEdgeLightIntensity = 10_000;

    /// <summary>Extinction coefficient (1/m) for a reported visibility (MOR, 5 % threshold).</summary>
    public static double ExtinctionFromVisibility(double visibility) =>
        visibility > 0 && !double.IsInfinity(visibility) ? MorOpticalDepth / visibility : 0.0;

    /// <summary>Meteorological optical range (m) for an extinction coefficient; ∞ in a clear medium.</summary>
    public static double VisibilityFromExtinction(double extinction) =>
        extinction > 1e-12 ? MorOpticalDepth / extinction : double.PositiveInfinity;

    /// <summary>
    /// Eye illuminance threshold E_T (lux) for a background luminance (cd/m²), the four-step table of
    /// ICAO Annex 3 / Doc 9328: night ≤ 50 cd/m², intermediate ≤ 1000, normal day ≤ 12 000, bright day above.
    /// </summary>
    public static double IlluminanceThreshold(double backgroundLuminance) => backgroundLuminance switch
    {
        <= 50 => 8e-7,
        <= 1_000 => 1e-5,
        <= 12_000 => 1e-4,
        _ => 1e-3,
    };

    /// <summary>Illuminance (lux) at the eye from a light of <paramref name="intensity"/> cd at <paramref name="distance"/> m (Allard's law).</summary>
    public static double AllardIlluminance(double intensity, double distance, double extinction) =>
        intensity * Math.Exp(-extinction * distance) / Math.Max(distance * distance, 1e-6);

    /// <summary>
    /// Range (m) at which a light of <paramref name="intensity"/> cd falls to the threshold
    /// <paramref name="threshold"/> lux: the root of I·e^(−σR)/R² = E_T (Newton on ln E, monotonic).
    /// </summary>
    public static double LightVisualRange(double intensity, double extinction, double threshold)
    {
        // ln I − σR − 2 ln R − ln E_T = 0, decreasing in R.
        double r = Math.Sqrt(intensity / threshold); // range in a clear medium
        if (extinction <= 0)
            return r;
        r = Math.Min(r, 50.0 / extinction);
        for (int i = 0; i < 60; i++)
        {
            double f = Math.Log(intensity) - extinction * r - 2.0 * Math.Log(r) - Math.Log(threshold);
            double df = -extinction - 2.0 / r;
            double next = r - f / df;
            if (next <= 0)
                next = r * 0.5;
            if (Math.Abs(next - r) < 1e-6 * r)
                return next;
            r = next;
        }
        return r;
    }

    /// <summary>
    /// Runway visual range (m): the larger of the range of the runway lights (Allard) and the MOR (markings),
    /// for a background luminance (cd/m²) and a light intensity (cd).
    /// </summary>
    public static double RunwayVisualRange(double extinction, double backgroundLuminance, double lightIntensity = RunwayEdgeLightIntensity) =>
        Math.Max(LightVisualRange(lightIntensity, extinction, IlluminanceThreshold(backgroundLuminance)), VisibilityFromExtinction(extinction));

    /// <summary>
    /// Extinction (1/m) that gives the runway visual range <paramref name="rvr"/> (m) for the lights; inverse of
    /// <see cref="RunwayVisualRange"/> on its light branch (bisection on σ).
    /// </summary>
    public static double ExtinctionFromRunwayVisualRange(double rvr, double backgroundLuminance, double lightIntensity = RunwayEdgeLightIntensity)
    {
        double lo = 1e-7, hi = 1.0;
        for (int i = 0; i < 100; i++)
        {
            double mid = Math.Sqrt(lo * hi);
            if (RunwayVisualRange(mid, backgroundLuminance, lightIntensity) > rvr) lo = mid;
            else hi = mid;
        }
        return Math.Sqrt(lo * hi);
    }

    /// <summary>
    /// Typical liquid-equivalent precipitation rate (mm/h) for a reported intensity (AMS Glossary classes:
    /// rain light &lt; 2.5, moderate 2.5–7.6, heavy &gt; 7.6 mm/h; snow and drizzle per liquid equivalent).
    /// </summary>
    public static double TypicalRate(PrecipitationType type, PrecipitationIntensity intensity, bool showers = false)
    {
        double rate = type switch
        {
            PrecipitationType.Drizzle or PrecipitationType.FreezingDrizzle => intensity switch
            {
                PrecipitationIntensity.Light => 0.1,
                PrecipitationIntensity.Moderate => 0.3,
                _ => 0.8,
            },
            PrecipitationType.Snow or PrecipitationType.SnowGrains => intensity switch
            {
                PrecipitationIntensity.Light => 0.5,
                PrecipitationIntensity.Moderate => 1.5,
                _ => 4.0,
            },
            _ => intensity switch
            {
                PrecipitationIntensity.Light => 1.0,
                PrecipitationIntensity.Moderate => 4.0,
                _ => 16.0,
            },
        };
        return showers ? rate * 1.5 : rate;
    }

    /// <summary>
    /// Extinction (1/m) of falling precipitation for a liquid-equivalent rate (mm/h). Rain: σ = 0.21·R^0.74
    /// km⁻¹ (visible-band fit, Rasshofer et al. 2011, Adv. Radio Sci. 9); drizzle (small drops, more
    /// extinction per mm): 2.0·R^0.6 km⁻¹; snow (large, slow flakes): 2.4·R^0.7 km⁻¹, which gives the
    /// observed ~1.2 km in 1 mm/h and ~400 m in 5 mm/h. The drizzle and snow coefficients are estimates.
    /// </summary>
    public static double PrecipitationExtinction(PrecipitationType type, double rateMmPerHour)
    {
        if (rateMmPerHour <= 0)
            return 0.0;
        double perKm = type switch
        {
            PrecipitationType.Drizzle or PrecipitationType.FreezingDrizzle => 2.0 * Math.Pow(rateMmPerHour, 0.6),
            PrecipitationType.Snow or PrecipitationType.SnowGrains => 2.4 * Math.Pow(rateMmPerHour, 0.7),
            PrecipitationType.RainAndSnow => 1.3 * Math.Pow(rateMmPerHour, 0.7),
            _ => 0.21 * Math.Pow(rateMmPerHour, 0.74),
        };
        return perKm * 1e-3;
    }

    /// <summary>
    /// Mean visibility of the dry, clean continental aerosol near the ground, m: the haze reference that the
    /// hygroscopic growth factor scales (<see cref="Moisture.HazeGrowthFactor"/>). An estimate (clean rural
    /// air 50–100 km at low humidity).
    /// </summary>
    public const double DryAerosolVisibility = 80_000;

    /// <summary>
    /// Haze visibility (m) implied by the surface relative humidity alone: the dry aerosol visibility divided by
    /// the hygroscopic growth factor (≈ 50 km at 50 %, 30 km at 80 %, 13 km at 95 %).
    /// </summary>
    public static double HazeVisibility(double relativeHumidity) =>
        DryAerosolVisibility / Moisture.HazeGrowthFactor(relativeHumidity);
}
