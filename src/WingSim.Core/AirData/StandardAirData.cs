namespace WingSim.Core.AirData;

/// <summary>
/// The computations of an air data computer (ADC): the conversions it makes from the two pressures it measures
/// (total pressure p_t at the pitot, static pressure p_s at the static ports) and the total temperature, all referred to
/// the ICAO standard atmosphere (ICAO Doc 7488/3, ARINC 706 "Subsonic air data system"). They are fixed by standard,
/// whatever the real atmosphere: that is why an altimeter has a cold-temperature error and why CAS differs from TAS.
/// <para>
/// Pressure altitude is <b>geopotential</b> (the altitude of the ICAO tables to which altimeters and FL are calibrated;
/// FL350 is 35 000 ft of geopotential pressure altitude, p = 238.42 hPa). The physics of the air
/// (<c>WingSim.Environment.Atmosphere</c>) works in geometric heights; the two differ by h²/R (≈ 59 ft at FL350).
/// </para>
/// Everything here is a pure function of its arguments, allocation-free, so package scripts (avionics) can use it in
/// their 240 Hz step.
/// </summary>
public static class StandardAirData
{
    /// <summary>Sea-level standard pressure p₀, Pa (1013.25 hPa).</summary>
    public const double SeaLevelPressure = 101325.0;

    /// <summary>Sea-level standard temperature T₀, K.</summary>
    public const double SeaLevelTemperature = 288.15;

    /// <summary>Sea-level standard speed of sound a₀, m/s (661.48 kt), as the air data standards quote it.</summary>
    public const double SeaLevelSpeedOfSound = 340.294;

    /// <summary>Specific gas constant of dry air, J/(kg·K).</summary>
    public const double GasConstant = 287.05287;

    /// <summary>Standard gravity g₀ of the geopotential, m/s².</summary>
    public const double StandardGravity = 9.80665;

    /// <summary>Ratio of specific heats γ of air.</summary>
    public const double Gamma = 1.4;

    // ICAO standard atmosphere layers (geopotential base height m, base temperature K, lapse rate K/m) to 47 km.
    private static readonly double[] BaseHeight = [0, 11000, 20000, 32000, 47000];
    private static readonly double[] BaseTemperature = [288.15, 216.65, 216.65, 228.65, 270.65];
    private static readonly double[] LapseRate = [-0.0065, 0, 0.001, 0.0028, 0];
    private static readonly double[] BasePressure = BuildBasePressures();

    private static double[] BuildBasePressures()
    {
        var p = new double[BaseHeight.Length];
        p[0] = SeaLevelPressure;
        for (int i = 1; i < p.Length; i++)
            p[i] = LayerPressure(i - 1, BaseHeight[i], p[i - 1]);
        return p;
    }

    private static double LayerPressure(int layer, double h, double basePressure)
    {
        double tb = BaseTemperature[layer], l = LapseRate[layer], dh = h - BaseHeight[layer];
        return l == 0
            ? basePressure * Math.Exp(-StandardGravity * dh / (GasConstant * tb))
            : basePressure * Math.Pow((tb + l * dh) / tb, -StandardGravity / (GasConstant * l));
    }

    /// <summary>Static pressure of the standard atmosphere at a geopotential pressure altitude, Pa.</summary>
    /// <param name="pressureAltitude">Geopotential pressure altitude, m (−5 km to 47 km+).</param>
    /// <returns>Pressure, Pa.</returns>
    public static double PressureAt(double pressureAltitude)
    {
        int i = 0;
        while (i < BaseHeight.Length - 1 && pressureAltitude >= BaseHeight[i + 1])
            i++;
        return LayerPressure(i, pressureAltitude, BasePressure[i]);
    }

    /// <summary>Standard temperature at a geopotential pressure altitude, K.</summary>
    /// <param name="pressureAltitude">Geopotential pressure altitude, m.</param>
    /// <returns>Temperature, K.</returns>
    public static double TemperatureAt(double pressureAltitude)
    {
        int i = 0;
        while (i < BaseHeight.Length - 1 && pressureAltitude >= BaseHeight[i + 1])
            i++;
        return BaseTemperature[i] + LapseRate[i] * (pressureAltitude - BaseHeight[i]);
    }

    /// <summary>
    /// Pressure altitude: the geopotential altitude at which the standard atmosphere has the static pressure
    /// <paramref name="staticPressure"/>, m. What an altimeter set to 1013.25 hPa shows.
    /// </summary>
    /// <param name="staticPressure">Measured static pressure, Pa.</param>
    /// <returns>Geopotential pressure altitude, m.</returns>
    public static double PressureAltitude(double staticPressure)
    {
        int i = 0;
        while (i < BaseHeight.Length - 1 && staticPressure < BasePressure[i + 1])
            i++;
        double tb = BaseTemperature[i], pb = BasePressure[i], l = LapseRate[i];
        return l == 0
            ? BaseHeight[i] - GasConstant * tb / StandardGravity * Math.Log(staticPressure / pb)
            : BaseHeight[i] + tb / l * (Math.Pow(staticPressure / pb, -l * GasConstant / StandardGravity) - 1.0);
    }

    /// <summary>
    /// Baro-corrected (indicated) altitude for an altimeter setting, m: the pressure altitude minus the pressure
    /// altitude of the setting (the Kollsman shift of the altimeter dial). QNH, QFE and STD are only different settings:
    /// with QNH the altimeter reads the field elevation on the field, with QFE it reads zero, with STD (1013.25 hPa) it
    /// reads the pressure altitude. The standard atmosphere is assumed between the setting's level and the aircraft:
    /// in colder air the aircraft is lower than indicated.
    /// </summary>
    /// <param name="staticPressure">Measured static pressure, Pa.</param>
    /// <param name="altimeterSetting">Altimeter setting, Pa.</param>
    /// <returns>Indicated altitude, m.</returns>
    public static double BaroCorrectedAltitude(double staticPressure, double altimeterSetting) =>
        PressureAltitude(staticPressure) - PressureAltitude(altimeterSetting);

    /// <summary>
    /// Mach number from the impact pressure q_c = p_t − p_s and the static pressure: the isentropic (St Venant)
    /// relation below Mach 1, the Rayleigh pitot formula above it (a normal shock stands in front of the probe; solved
    /// by Newton iteration). Negative impact pressures read 0.
    /// </summary>
    /// <param name="impactPressure">q_c = p_t − p_s, Pa.</param>
    /// <param name="staticPressure">p_s, Pa.</param>
    /// <returns>Mach number.</returns>
    public static double Mach(double impactPressure, double staticPressure)
    {
        if (impactPressure <= 0 || staticPressure <= 0)
            return 0;
        double ratio = impactPressure / staticPressure + 1; // p_t/p_s
        double m = Math.Sqrt(5 * (Math.Pow(ratio, 2.0 / 7.0) - 1));
        if (m <= 1)
            return m;
        // Rayleigh: p_t2/p_s = 166.921·M⁷/(7M² − 1)^2.5 (γ = 1.4). Newton on f(M) = that − ratio.
        for (int k = 0; k < 20; k++)
        {
            double m2 = m * m, d = 7 * m2 - 1;
            double f = 166.92158 * Math.Pow(m, 7) / Math.Pow(d, 2.5) - ratio;
            double df = 166.92158 * (7 * Math.Pow(m, 6) * Math.Pow(d, 2.5) - Math.Pow(m, 7) * 2.5 * Math.Pow(d, 1.5) * 14 * m)
                        / Math.Pow(d, 5);
            double step = f / df;
            m -= step;
            if (Math.Abs(step) < 1e-12)
                break;
        }
        return m;
    }

    /// <summary>Impact pressure q_c a pitot measures at a Mach number and static pressure (inverse of <see cref="Mach"/>), Pa.</summary>
    /// <param name="mach">Mach number.</param>
    /// <param name="staticPressure">p_s, Pa.</param>
    /// <returns>q_c, Pa.</returns>
    public static double ImpactPressure(double mach, double staticPressure)
    {
        if (mach <= 0)
            return 0;
        if (mach <= 1)
            return staticPressure * (Math.Pow(1 + 0.2 * mach * mach, 3.5) - 1);
        return staticPressure * (166.92158 * Math.Pow(mach, 7) / Math.Pow(7 * mach * mach - 1, 2.5) - 1);
    }

    /// <summary>
    /// Calibrated airspeed from the impact pressure, m/s: the speed at which the sea-level standard atmosphere gives
    /// that impact pressure (subsonic and supersonic branches, so it holds above 661 kt CAS too).
    /// </summary>
    /// <param name="impactPressure">q_c = p_t − p_s, Pa.</param>
    /// <returns>CAS, m/s (0 for q_c ≤ 0).</returns>
    public static double CalibratedAirspeed(double impactPressure) =>
        SeaLevelSpeedOfSound * Mach(impactPressure, SeaLevelPressure);

    /// <summary>Impact pressure for a calibrated airspeed (inverse of <see cref="CalibratedAirspeed"/>), Pa.</summary>
    /// <param name="calibratedAirspeed">CAS, m/s.</param>
    /// <returns>q_c, Pa.</returns>
    public static double ImpactPressureFromCas(double calibratedAirspeed) =>
        ImpactPressure(calibratedAirspeed / SeaLevelSpeedOfSound, SeaLevelPressure);

    /// <summary>
    /// Static air temperature from the measured total temperature: SAT = TAT/(1 + r·(γ−1)/2·M²), K, with the probe's
    /// recovery factor r (a TAT probe: r ≈ 0.97–1).
    /// </summary>
    /// <param name="totalTemperature">Indicated total air temperature, K.</param>
    /// <param name="mach">Mach number.</param>
    /// <param name="recovery">Recovery factor the ADC assumes.</param>
    /// <returns>SAT, K.</returns>
    public static double StaticTemperature(double totalTemperature, double mach, double recovery = 1.0) =>
        totalTemperature / (1 + recovery * 0.2 * mach * mach);

    /// <summary>True airspeed from the Mach number and the static temperature, m/s: TAS = M·√(γ·R·SAT).</summary>
    /// <param name="mach">Mach number.</param>
    /// <param name="staticTemperature">SAT, K.</param>
    /// <returns>TAS, m/s.</returns>
    public static double TrueAirspeed(double mach, double staticTemperature) =>
        mach * Math.Sqrt(Gamma * GasConstant * Math.Max(staticTemperature, 1));
}
