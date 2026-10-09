namespace WingSim.Environment.Atmosphere;

/// <summary>
/// Moist-air thermodynamics needed by the flight model: saturation vapour pressure, dew point and
/// virtual temperature.
/// </summary>
/// <remarks>
/// Saturation over water uses the Magnus form with the WMO coefficients
/// e_s = 611.2·exp(17.62·t/(243.12 + t)) Pa, t in °C (WMO-No. 8, <i>Guide to Instruments and Methods of
/// Observation</i>, Annex 4.B; Sonntag 1990). Good to ~0.1 % from −45 °C to +60 °C; the same
/// coefficients are used by JSBSim's <c>FGAtmosphere</c>. See also Alduchov &amp; Eskridge (1996),
/// doi:10.1175/1520-0450(1996)035&lt;0601:IMFAOS&gt;2.0.CO;2.
/// </remarks>
public static class Humidity
{
    private const double MagnusA = 611.2;    // Pa
    private const double MagnusB = 17.62;
    private const double MagnusC = 243.12;   // °C
    private const double CelsiusOffset = 273.15;

    /// <summary>Specific gas constant of water vapour, J/(kg·K).</summary>
    public const double VaporGasConstant = 461.5;

    /// <summary>ε = R_d/R_v ≈ 0.622.</summary>
    public const double Epsilon = StandardAtmosphere.GasConstant / VaporGasConstant;

    /// <summary>Saturation vapour pressure over liquid water, Pa, for a temperature in K.</summary>
    public static double SaturationVaporPressure(double temperature)
    {
        double t = temperature - CelsiusOffset;
        return MagnusA * Math.Exp(MagnusB * t / (MagnusC + t));
    }

    /// <summary>Dew point (K) for a vapour pressure (Pa): inverse of <see cref="SaturationVaporPressure"/>.</summary>
    public static double DewPoint(double vaporPressure)
    {
        double g = Math.Log(vaporPressure / MagnusA);
        return MagnusC * g / (MagnusB - g) + CelsiusOffset;
    }

    /// <summary>Vapour pressure (Pa) from temperature and relative humidity (0–1).</summary>
    public static double VaporPressureFromRelativeHumidity(double temperature, double relativeHumidity) =>
        Math.Clamp(relativeHumidity, 0, 1) * SaturationVaporPressure(temperature);

    /// <summary>T_v = T / (1 − (e/p)(1 − ε)).</summary>
    public static double VirtualTemperature(double temperature, double pressure, double vaporPressure) =>
        vaporPressure <= 0 ? temperature : temperature / (1.0 - vaporPressure / pressure * (1.0 - Epsilon));
}

/// <summary>Air-data helpers that depend on the atmosphere but not on the aircraft.</summary>
public static class AirDataRelations
{
    /// <summary>
    /// Total air temperature (K) read by a probe with recovery factor <paramref name="recovery"/>:
    /// TAT = SAT·(1 + r·(γ − 1)/2·M²). A TAT probe has r ≈ 1.
    /// </summary>
    public static double TotalAirTemperature(double staticTemperature, double mach, double recovery = 1.0) =>
        staticTemperature * (1.0 + recovery * 0.5 * (StandardAtmosphere.Gamma - 1.0) * mach * mach);
}
