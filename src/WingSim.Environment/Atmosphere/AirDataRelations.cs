namespace WingSim.Environment.Atmosphere;

/// <summary>
/// Air-data relations that depend on the atmosphere but not on the aircraft: total temperature, impact pressure and
/// the calibrated/equivalent airspeeds an air-data computer derives from them (subsonic isentropic flow). One place for
/// these formulas, so the flight model, the trim solver and the instruments agree to the last bit.
/// </summary>
public static class AirDataRelations
{
    /// <summary>
    /// Sea-level ISA speed of sound a₀, m/s: √(γ·R·T₀) with the US-1976 constants, rounded as the air-data standards
    /// quote it.
    /// </summary>
    public const double SeaLevelSpeedOfSound = 340.294;

    /// <summary>
    /// Total air temperature (K) read by a probe with recovery factor <paramref name="recovery"/>:
    /// TAT = SAT·(1 + r·(γ − 1)/2·M²). A TAT probe has r ≈ 1.
    /// </summary>
    public static double TotalAirTemperature(double staticTemperature, double mach, double recovery = 1.0) =>
        staticTemperature * (1.0 + recovery * 0.5 * (StandardAtmosphere.Gamma - 1.0) * mach * mach);

    /// <summary>Impact pressure q_c = p·((1 + 0.2·M²)^3.5 − 1), Pa (subsonic, γ = 1.4).</summary>
    public static double ImpactPressure(double staticPressure, double mach) =>
        staticPressure * (Math.Pow(1 + 0.2 * mach * mach, 3.5) - 1);

    /// <summary>
    /// Calibrated airspeed (m/s) for a static pressure (Pa) and Mach number: the speed at which the sea-level standard
    /// atmosphere gives the same impact pressure. What an airspeed indicator without instrument error shows.
    /// </summary>
    public static double CalibratedAirspeed(double staticPressure, double mach)
    {
        double qc = ImpactPressure(staticPressure, mach);
        return SeaLevelSpeedOfSound * Math.Sqrt(5 * (Math.Pow(qc / StandardAtmosphere.SeaLevelPressure + 1, 2.0 / 7.0) - 1));
    }

    /// <summary>Mach number that gives the calibrated airspeed <paramref name="cas"/> (m/s) at a static pressure (Pa).</summary>
    public static double MachFromCalibratedAirspeed(double cas, double staticPressure)
    {
        const double a0 = SeaLevelSpeedOfSound, p0 = StandardAtmosphere.SeaLevelPressure;
        double qc = p0 * (Math.Pow(1 + 0.2 * (cas / a0) * (cas / a0), 3.5) - 1);
        return Math.Sqrt(5 * (Math.Pow(qc / staticPressure + 1, 2.0 / 7.0) - 1));
    }

    /// <summary>Equivalent airspeed EAS = TAS·√(ρ/ρ₀), m/s: the speed that gives the same dynamic pressure at sea level.</summary>
    public static double EquivalentAirspeed(double trueAirspeed, double density) =>
        trueAirspeed * Math.Sqrt(density / StandardAtmosphere.SeaLevelDensity);
}
