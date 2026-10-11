namespace WingSim.Environment.Atmosphere;

/// <summary>Contrail state of the air an engine exhausts into.</summary>
public enum ContrailKind
{
    /// <summary>The Schmidt–Appleman criterion is not met: no contrail.</summary>
    None = 0,

    /// <summary>A contrail forms but the air is subsaturated over ice: it evaporates within seconds to a minute.</summary>
    ShortLived,

    /// <summary>The air is ice-supersaturated: the contrail persists and spreads (contrail cirrus).</summary>
    Persistent,
}

/// <summary>Result of the contrail criterion at one point.</summary>
/// <param name="Kind">None, short-lived or persistent.</param>
/// <param name="ThresholdTemperature">Schmidt–Appleman threshold temperature T_LC at the ambient humidity, K.</param>
/// <param name="MixingLineSlope">Slope G of the exhaust mixing line, Pa/K.</param>
/// <param name="IceRelativeHumidity">Ambient relative humidity over ice, fraction.</param>
/// <param name="Lifetime">Visible lifetime of the trail, s (∞ when persistent).</param>
public readonly record struct ContrailState(ContrailKind Kind, double ThresholdTemperature, double MixingLineSlope,
    double IceRelativeHumidity, double Lifetime);

/// <summary>
/// Schmidt–Appleman criterion for contrail formation (Schumann 1996, "On conditions for contrail formation
/// from aircraft exhausts", Meteorol. Z. 5, 4–23). The exhaust mixes with ambient air along a straight line
/// in the (T, e) plane with slope G = EI_H2O·c_p·p / (ε·Q·(1 − η)); a contrail forms when that line crosses
/// liquid-water saturation, i.e. when the ambient temperature is below T_LC, where
/// e_w(T_LM) − G·(T_LM − T_LC) = U·e_w(T_LC) and T_LM is the tangent point de_w/dT = G. It persists when the
/// ambient air is supersaturated over ice (RH_i ≥ 100 %).
/// </summary>
public static class Contrails
{
    /// <summary>Emission index of water vapour for kerosene, kg/kg.</summary>
    public const double EmissionIndexWater = 1.25;

    /// <summary>Specific combustion heat of kerosene, J/kg.</summary>
    public const double CombustionHeat = 43.2e6;

    /// <summary>Isobaric heat capacity of air, J/(kg·K).</summary>
    public const double HeatCapacity = 1004.0;

    /// <summary>Overall propulsion efficiency of a modern high-bypass turbofan at cruise (CFM LEAP ≈ 0.35–0.4).</summary>
    public const double ModernTurbofanEfficiency = 0.37;

    /// <summary>Slope G of the mixing line, Pa/K, at ambient pressure <paramref name="pressure"/> (Pa).</summary>
    public static double MixingLineSlope(double pressure, double propulsionEfficiency = ModernTurbofanEfficiency) =>
        EmissionIndexWater * HeatCapacity * pressure / (Humidity.Epsilon * CombustionHeat * (1.0 - propulsionEfficiency));

    /// <summary>
    /// Maximum threshold temperature T_LM (K): where the mixing line is tangent to liquid saturation,
    /// de_w/dT = G. Solved by Newton iteration on the Magnus curve of <see cref="Humidity"/>.
    /// </summary>
    public static double TangentTemperature(double mixingLineSlope)
    {
        // Start from Schumann's (1996, eq. 31) fit in °C.
        double lg = Math.Log(Math.Max(mixingLineSlope - 0.053, 1e-6));
        double t = 273.15 - 46.46 + 9.43 * lg + 0.720 * lg * lg;
        for (int i = 0; i < 30; i++)
        {
            double f = SaturationSlope(t) - mixingLineSlope;
            double df = (SaturationSlope(t + 0.01) - SaturationSlope(t - 0.01)) / 0.02;
            double step = f / df;
            t -= step;
            if (Math.Abs(step) < 1e-7)
                break;
        }
        return t;
    }

    /// <summary>
    /// Threshold temperature T_LC (K) below which a contrail forms in air of relative humidity
    /// <paramref name="waterRelativeHumidity"/> (over liquid water, fraction): the root of
    /// e_w(T_LM) − G·(T_LM − T) − U·e_w(T) = 0 on T ≤ T_LM (bisection; the function is monotonic there).
    /// U = 1 gives T_LM itself.
    /// </summary>
    public static double ThresholdTemperature(double pressure, double waterRelativeHumidity, double propulsionEfficiency = ModernTurbofanEfficiency)
    {
        double g = MixingLineSlope(pressure, propulsionEfficiency);
        double tlm = TangentTemperature(g);
        double u = Math.Clamp(waterRelativeHumidity, 0.0, 1.0);
        double elm = Humidity.SaturationVaporPressure(tlm);
        double F(double t) => elm - g * (tlm - t) - u * Humidity.SaturationVaporPressure(t);
        if (u >= 1.0)
            return tlm;
        double lo = tlm - 40.0, hi = tlm;
        if (F(lo) > 0)
            return lo; // extremely dry air: threshold below the search range
        for (int i = 0; i < 60; i++)
        {
            double mid = 0.5 * (lo + hi);
            if (F(mid) > 0) hi = mid;
            else lo = mid;
        }
        return 0.5 * (lo + hi);
    }

    /// <summary>
    /// Contrail behind an engine at ambient temperature <paramref name="temperature"/> (K), pressure
    /// <paramref name="pressure"/> (Pa) and relative humidity over ice <paramref name="iceRelativeHumidity"/>.
    /// Short-lived trails last from a few seconds (dry air) to about a minute near ice saturation; an
    /// engineering estimate of the sublimation time of the ~1 µm ice crystals in the mixing plume.
    /// </summary>
    public static ContrailState Evaluate(double temperature, double pressure, double iceRelativeHumidity,
        double propulsionEfficiency = ModernTurbofanEfficiency)
    {
        double rhw = Moisture.WaterRelativeHumidity(temperature, iceRelativeHumidity);
        double g = MixingLineSlope(pressure, propulsionEfficiency);
        double threshold = ThresholdTemperature(pressure, rhw, propulsionEfficiency);
        if (temperature >= threshold)
            return new ContrailState(ContrailKind.None, threshold, g, iceRelativeHumidity, 0);
        if (iceRelativeHumidity >= 1.0)
            return new ContrailState(ContrailKind.Persistent, threshold, g, iceRelativeHumidity, double.PositiveInfinity);
        // Sublimation slows as the air approaches ice saturation: ~3 s in very dry air, ~60 s at RH_i 95 %.
        double lifetime = 3.0 / Math.Max(1.0 - iceRelativeHumidity, 0.05);
        return new ContrailState(ContrailKind.ShortLived, threshold, g, iceRelativeHumidity, lifetime);
    }

    // de_w/dT of the Magnus curve, Pa/K (analytic).
    private static double SaturationSlope(double temperature)
    {
        double t = temperature - 273.15;
        const double b = 17.62, c = 243.12;
        return Humidity.SaturationVaporPressure(temperature) * b * c / ((c + t) * (c + t));
    }
}
