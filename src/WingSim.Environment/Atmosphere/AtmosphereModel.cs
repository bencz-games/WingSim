namespace WingSim.Environment.Atmosphere;

/// <summary>
/// Mutable, convenient front end to the immutable <see cref="AtmosphereColumn"/>: either the ISA profile
/// shifted by a sea-level pressure and a uniform temperature deviation (the classic "non-standard day"),
/// or any sounding assigned to <see cref="Column"/>. Pressure is always integrated hydrostatically with
/// the real temperature, so true altitude differs from pressure altitude exactly as it does for a real
/// altimeter.
/// </summary>
/// <remarks>
/// Every change builds a new column (allocation, off the hot path) and bumps <see cref="Version"/>; the
/// <see cref="Weather.WeatherSystem"/> uses the version to publish a new immutable snapshot at the next step
/// boundary. <see cref="Sample"/> itself never allocates.
/// </remarks>
public sealed class AtmosphereModel
{
    private double _qnh = StandardAtmosphere.SeaLevelPressure;
    private double _isaDeviation;

    /// <summary>Current column (ISA-based unless a custom sounding was assigned).</summary>
    public AtmosphereColumn Column { get; private set; } = AtmosphereColumn.Standard;

    /// <summary>Incremented on every change.</summary>
    public long Version { get; private set; }

    /// <summary>
    /// True sea-level pressure, Pa. Setting it (or <see cref="IsaDeviation"/>) replaces any custom column with
    /// an ISA + ΔT column. For a METAR QNH at an aerodrome above sea level use
    /// <see cref="AtmosphereColumn.FromQnh"/>.
    /// </summary>
    public double Qnh
    {
        get => _qnh;
        set
        {
            _qnh = value;
            Rebuild();
        }
    }

    /// <summary>Temperature deviation from ISA, K (ISA+15 hot day = 15).</summary>
    public double IsaDeviation
    {
        get => _isaDeviation;
        set
        {
            _isaDeviation = value;
            Rebuild();
        }
    }

    /// <summary>Replaces the profile with an arbitrary column (sounding, inversion, GRIB).</summary>
    public void SetColumn(AtmosphereColumn column)
    {
        ArgumentNullException.ThrowIfNull(column);
        Column = column;
        _qnh = column.SeaLevelPressure;
        _isaDeviation = column.IsaDeviation(0);
        Version++;
    }

    /// <summary>Atmosphere at a geometric altitude above mean sea level.</summary>
    public AtmosphereSample Sample(double altitudeMsl) => Column.Sample(altitudeMsl);

    /// <summary>Pressure altitude (what an altimeter set to 1013.25 hPa reads) for a pressure.</summary>
    public static double PressureAltitudeOf(double pressure) => StandardAtmosphere.PressureAltitude(pressure);

    /// <summary>Indicated altitude for an altimeter set to <paramref name="altimeterSetting"/> (Pa).</summary>
    public static double IndicatedAltitude(double staticPressure, double altimeterSetting) =>
        StandardAtmosphere.PressureAltitude(staticPressure) - StandardAtmosphere.PressureAltitude(altimeterSetting);

    private void Rebuild()
    {
        Column = AtmosphereColumn.Isa(_isaDeviation, _qnh);
        Version++;
    }
}
