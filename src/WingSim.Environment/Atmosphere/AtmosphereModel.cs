namespace WingSim.Environment.Atmosphere;

/// <summary>
/// Non-standard day atmosphere: the ISA profile shifted by a sea-level pressure (QNH) and a uniform
/// temperature deviation. Pressure is integrated hydrostatically with the actual temperature, so true
/// altitude differs from pressure altitude exactly as it does for a real altimeter.
/// </summary>
public sealed class AtmosphereModel
{
    private double _qnh = StandardAtmosphere.SeaLevelPressure;
    private double _seaLevelPressureAltitude;

    /// <summary>Sea level pressure, Pa (altimeter setting QNH).</summary>
    public double Qnh
    {
        get => _qnh;
        set
        {
            _qnh = value;
            _seaLevelPressureAltitude = StandardAtmosphere.PressureAltitude(value);
        }
    }

    /// <summary>Temperature deviation from ISA, K (ISA+15 hot day = 15).</summary>
    public double IsaDeviation { get; set; }

    /// <summary>Atmosphere at a geometric altitude above mean sea level.</summary>
    public AtmosphereSample Sample(double altitudeMsl)
    {
        // With a constant ΔT the hydrostatic equation gives dh_p/dh = T_isa(h_p)/(T_isa(h_p) + ΔT).
        // Using the mid-layer temperature ratio is accurate to centimetres below 15 km.
        double tIsa = StandardAtmosphere.Temperature(altitudeMsl * 0.5);
        double ratio = tIsa / (tIsa + IsaDeviation);
        double pressureAltitude = _seaLevelPressureAltitude + altitudeMsl * ratio;
        double pressure = StandardAtmosphere.Pressure(pressureAltitude);
        double temperature = StandardAtmosphere.Temperature(pressureAltitude) + IsaDeviation;
        return StandardAtmosphere.FromTemperaturePressure(temperature, pressure);
    }

    /// <summary>Pressure altitude (what an altimeter set to 1013.25 hPa reads) for a pressure.</summary>
    public static double PressureAltitudeOf(double pressure) => StandardAtmosphere.PressureAltitude(pressure);

    /// <summary>Indicated altitude for an altimeter set to <paramref name="altimeterSetting"/> (Pa).</summary>
    public static double IndicatedAltitude(double staticPressure, double altimeterSetting) =>
        StandardAtmosphere.PressureAltitude(staticPressure) - StandardAtmosphere.PressureAltitude(altimeterSetting);
}
