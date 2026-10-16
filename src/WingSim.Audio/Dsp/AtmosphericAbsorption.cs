namespace WingSim.Audio.Dsp;

/// <summary>
/// Pure-tone attenuation of sound by the air, ISO 9613-1:1993 §6: classical (viscosity, heat conduction) and
/// rotational absorption plus the vibrational relaxation of oxygen and nitrogen, whose relaxation frequencies depend on
/// the water-vapour concentration. Valid for −20…+50 °C, 10–100 % RH and pressures below 200 kPa to within ±10 %
/// (the standard's own accuracy); used here at the listener's air, so a hot humid day carries the high frequencies
/// further than a dry cold one, as it does outdoors.
/// </summary>
public static class AtmosphericAbsorption
{
    /// <summary>Reference pressure p_r, Pa.</summary>
    public const double ReferencePressure = 101_325.0;

    /// <summary>Reference temperature T₀, K (20 °C).</summary>
    public const double ReferenceTemperature = 293.15;

    /// <summary>Triple-point isotherm T₀₁ of water, K.</summary>
    public const double TriplePoint = 273.16;

    /// <summary>
    /// Molar concentration of water vapour h, % (ISO 9613-1 Annex B): from relative humidity through the standard's
    /// saturation formula.
    /// </summary>
    /// <param name="temperature">Air temperature, K.</param>
    /// <param name="relativeHumidity">Relative humidity, 0–1.</param>
    /// <param name="pressure">Ambient pressure, Pa.</param>
    /// <returns>h, %.</returns>
    public static double MolarConcentrationFromRh(double temperature, double relativeHumidity, double pressure)
    {
        double c = -6.8346 * Math.Pow(TriplePoint / temperature, 1.261) + 4.6151;
        double psatOverPr = Math.Pow(10, c);
        return 100.0 * relativeHumidity * psatOverPr / (pressure / ReferencePressure);
    }

    /// <summary>Molar concentration of water vapour h, %, from the partial pressure of the vapour.</summary>
    /// <param name="vaporPressure">Water-vapour partial pressure, Pa.</param>
    /// <param name="pressure">Ambient pressure, Pa.</param>
    /// <returns>h, %.</returns>
    public static double MolarConcentrationFromVapour(double vaporPressure, double pressure) =>
        pressure > 0 ? 100.0 * vaporPressure / pressure : 0;

    /// <summary>Attenuation coefficient α, dB/m (ISO 9613-1 eq. 5).</summary>
    /// <param name="frequency">Frequency, Hz.</param>
    /// <param name="temperature">Air temperature, K.</param>
    /// <param name="h">Molar concentration of water vapour, %.</param>
    /// <param name="pressure">Ambient pressure, Pa.</param>
    /// <returns>α, dB/m.</returns>
    public static double DbPerMetre(double frequency, double temperature, double h, double pressure)
    {
        double pr = pressure / ReferencePressure;
        double tr = temperature / ReferenceTemperature;
        double frO = pr * (24 + 4.04e4 * h * (0.02 + h) / (0.391 + h));
        double frN = pr * Math.Pow(tr, -0.5) * (9 + 280 * h * Math.Exp(-4.170 * (Math.Pow(tr, -1.0 / 3.0) - 1)));
        double f2 = frequency * frequency;
        return 8.686 * f2 * (1.84e-11 / pr * Math.Sqrt(tr)
                             + Math.Pow(tr, -2.5) * (0.01275 * Math.Exp(-2239.1 / temperature) / (frO + f2 / frO)
                                                     + 0.1068 * Math.Exp(-3352.0 / temperature) / (frN + f2 / frN)));
    }

    /// <summary>The air at a point, for the absorption of a path.</summary>
    /// <param name="Temperature">Temperature, K.</param>
    /// <param name="Pressure">Pressure, Pa.</param>
    /// <param name="MolarConcentration">Water vapour h, %.</param>
    public readonly record struct Air(double Temperature, double Pressure, double MolarConcentration)
    {
        /// <summary>The ISO 9613-1 reference air: 20 °C, 101.325 kPa, 70 % RH.</summary>
        public static Air Reference { get; } = FromRh(293.15, 0.70, ReferencePressure);

        /// <summary>Air from temperature, relative humidity and pressure.</summary>
        /// <param name="temperature">Temperature, K.</param>
        /// <param name="relativeHumidity">Relative humidity, 0–1.</param>
        /// <param name="pressure">Pressure, Pa.</param>
        /// <returns>The air.</returns>
        public static Air FromRh(double temperature, double relativeHumidity, double pressure) =>
            new(temperature, pressure, MolarConcentrationFromRh(temperature, relativeHumidity, pressure));

        /// <summary>α at <paramref name="frequency"/>, dB/m.</summary>
        /// <param name="frequency">Hz.</param>
        /// <returns>dB/m.</returns>
        public double DbPerMetre(double frequency) => AtmosphericAbsorption.DbPerMetre(frequency, Temperature, MolarConcentration, Pressure);
    }
}
