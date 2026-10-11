namespace WingSim.Environment.Atmosphere;

/// <summary>
/// Moisture relations that tie the weather together: where cumulus bases form (lifting condensation
/// level), saturation over ice (cirrus, contrail persistence), mixing ratios, and the hygroscopic growth
/// of the haze aerosol with relative humidity. Temperatures in kelvin, pressures in pascal.
/// </summary>
public static class Moisture
{
    private const double CelsiusOffset = 273.15;

    /// <summary>Dry-adiabatic lapse rate g/c_p, K/m (9.77 K/km with c_p = 1004 J/(kg·K)).</summary>
    public const double DryAdiabaticLapse = 9.80665 / 1004.0;

    /// <summary>
    /// Rate at which the dew point of a rising, unsaturated parcel falls, K/m (≈ 1.8 K/km: the dew point
    /// follows the constant-mixing-ratio line). With <see cref="DryAdiabaticLapse"/> it gives Espy's rule.
    /// </summary>
    public const double DewPointLapse = 0.0018;

    /// <summary>
    /// Espy's rule: height of the lifting condensation level above the surface, m, z ≈ 125 m·(T − T_d).
    /// The cumulus base on a day of mixed thermals (Lawrence 2005, BAMS 86, doi:10.1175/BAMS-86-2-225).
    /// </summary>
    public static double CumulusBaseEspy(double temperature, double dewPoint) => 125.0 * Math.Max(0.0, temperature - dewPoint);

    /// <summary>
    /// Lifting condensation level of a surface parcel, m above the surface, from Bolton's (1980, MWR 108,
    /// eq. 15) LCL temperature T_L = 1/(1/(T_d − 56) + ln(T/T_d)/800) + 56 and dry-adiabatic ascent.
    /// Within a few percent of Espy's 125 m/K for ordinary spreads.
    /// </summary>
    public static double LiftingCondensationLevel(double temperature, double dewPoint)
    {
        dewPoint = Math.Min(dewPoint, temperature);
        double tl = 1.0 / (1.0 / (dewPoint - 56.0) + Math.Log(temperature / dewPoint) / 800.0) + 56.0;
        return Math.Max(0.0, (temperature - tl) / DryAdiabaticLapse);
    }

    /// <summary>
    /// Saturation vapour pressure over ice, Pa: Magnus form e_i = 611.2·exp(22.46·t/(272.62 + t)), t in °C
    /// (WMO-No. 8, Annex 4.B), valid −65 … 0 °C.
    /// </summary>
    public static double SaturationVaporPressureIce(double temperature)
    {
        double t = temperature - CelsiusOffset;
        return 611.2 * Math.Exp(22.46 * t / (272.62 + t));
    }

    /// <summary>
    /// Relative humidity over ice (fraction) for a relative humidity over liquid water: RH_i = RH_w·e_w/e_i.
    /// Ice supersaturation (RH_i &gt; 1) is common in the upper troposphere while RH_w stays below 1.
    /// </summary>
    public static double IceRelativeHumidity(double temperature, double waterRelativeHumidity) =>
        waterRelativeHumidity * Humidity.SaturationVaporPressure(temperature) / SaturationVaporPressureIce(temperature);

    /// <summary>Relative humidity over water (fraction) for a relative humidity over ice.</summary>
    public static double WaterRelativeHumidity(double temperature, double iceRelativeHumidity) =>
        iceRelativeHumidity * SaturationVaporPressureIce(temperature) / Humidity.SaturationVaporPressure(temperature);

    /// <summary>Dew point (K) for a temperature and a relative humidity over water (fraction).</summary>
    public static double DewPointFromRelativeHumidity(double temperature, double relativeHumidity) =>
        Humidity.DewPoint(Math.Max(Humidity.VaporPressureFromRelativeHumidity(temperature, relativeHumidity), 1e-6));

    /// <summary>Relative humidity over water (fraction) of air at <paramref name="temperature"/> with dew point <paramref name="dewPoint"/>.</summary>
    public static double RelativeHumidity(double temperature, double dewPoint) =>
        Humidity.SaturationVaporPressure(Math.Min(dewPoint, temperature)) / Humidity.SaturationVaporPressure(temperature);

    /// <summary>Water-vapour mixing ratio, kg/kg: w = ε·e/(p − e).</summary>
    public static double MixingRatio(double vaporPressure, double pressure) =>
        Humidity.Epsilon * vaporPressure / Math.Max(pressure - vaporPressure, 1.0);

    /// <summary>
    /// Hygroscopic growth of the haze aerosol: the extinction multiplier f(RH) = (1 − RH)^−γ relative to dry
    /// air (Hänel 1976, Adv. Geophys. 19; Kasten 1969, Tellus 21), with γ = 0.6 for continental aerosol.
    /// RH is clamped at 0.97: wetter air activates droplets, which is mist or fog, not haze.
    /// </summary>
    public static double HazeGrowthFactor(double relativeHumidity, double gamma = 0.6)
    {
        double rh = Math.Clamp(relativeHumidity, 0.0, 0.97);
        return Math.Pow(1.0 - rh, -gamma);
    }
}
