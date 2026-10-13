namespace WingSim.Environment.Atmosphere;

/// <summary>Thermodynamic state of the air at a point.</summary>
/// <remarks>
/// <see cref="Density"/> and <see cref="SpeedOfSound"/> already include the effect of humidity (through
/// the virtual temperature); <see cref="VaporPressure"/> is 0 for dry air, the default for every sample
/// built by <see cref="StandardAtmosphere"/>.
/// </remarks>
public readonly record struct AtmosphereSample(
    double Temperature,   // K
    double Pressure,      // Pa
    double Density,       // kg/m^3
    double SpeedOfSound,  // m/s
    double DynamicViscosity) // Pa·s
{
    /// <summary>Partial pressure of water vapour, Pa (0 = dry air).</summary>
    public double VaporPressure { get; init; }

    /// <summary>σ = ρ/ρ₀ (ISA sea level): drives TAS/EAS and simple thrust lapse.</summary>
    public double DensityRatio => Density / StandardAtmosphere.SeaLevelDensity;

    /// <summary>Virtual temperature, K: the temperature dry air would need to have the same density.</summary>
    public double VirtualTemperature => Humidity.VirtualTemperature(Temperature, Pressure, VaporPressure);

    /// <summary>Dew point, K (<see cref="double.NaN"/> for perfectly dry air).</summary>
    public double DewPoint => VaporPressure > 0 ? Humidity.DewPoint(VaporPressure) : double.NaN;

    /// <summary>Relative humidity over water, 0–1.</summary>
    public double RelativeHumidity => VaporPressure / Humidity.SaturationVaporPressure(Temperature);

    /// <summary>Density altitude, m: the ISA altitude with the same density.</summary>
    public double DensityAltitude => StandardAtmosphere.DensityAltitude(Density);
}

/// <summary>
/// U.S. Standard Atmosphere 1976 (identical to ICAO ISA below 32 km), valid from -5 km to 86 km.
/// Altitudes are geometric heights above mean sea level; layers are defined in geopotential height.
/// </summary>
public static class StandardAtmosphere
{
    /// <summary>T₀, K.</summary>
    public const double SeaLevelTemperature = 288.15;

    /// <summary>p₀, Pa.</summary>
    public const double SeaLevelPressure = 101325.0;

    /// <summary>ρ₀, kg/m³.</summary>
    public const double SeaLevelDensity = 1.225;

    /// <summary>Specific gas constant of dry air R, J/(kg·K).</summary>
    public const double GasConstant = 287.05287;  // J/(kg·K), dry air

    /// <summary>Ratio of specific heats γ of air.</summary>
    public const double Gamma = 1.4;

    /// <summary>Standard gravity g₀ used by geopotential heights, m/s².</summary>
    public const double G0 = 9.80665;

    /// <summary>Effective Earth radius r₀ of the US-1976 geopotential conversion, m.</summary>
    public const double EarthRadius = 6356766.0;  // m, used for geopotential conversion

    // Layer base geopotential heights (m), base temperatures (K), lapse rates (K/m), base pressures (Pa).
    private static readonly double[] BaseHeight = [0, 11000, 20000, 32000, 47000, 51000, 71000, 84852];
    private static readonly double[] LapseRate = [-0.0065, 0.0, 0.001, 0.0028, 0.0, -0.0028, -0.002, 0.0];
    private static readonly double[] BaseTemperature;
    private static readonly double[] BasePressure;

    static StandardAtmosphere()
    {
        int n = BaseHeight.Length;
        BaseTemperature = new double[n];
        BasePressure = new double[n];
        BaseTemperature[0] = SeaLevelTemperature;
        BasePressure[0] = SeaLevelPressure;
        for (int i = 1; i < n; i++)
        {
            double dh = BaseHeight[i] - BaseHeight[i - 1];
            BaseTemperature[i] = BaseTemperature[i - 1] + LapseRate[i - 1] * dh;
            BasePressure[i] = LayerPressure(i - 1, BaseHeight[i]);
        }
    }

    /// <summary>Geometric height (m) → geopotential height (m'): h·r₀/(r₀ + h).</summary>
    public static double GeometricToGeopotential(double h) => EarthRadius * h / (EarthRadius + h);

    /// <summary>Geopotential height → geometric height, m.</summary>
    public static double GeopotentialToGeometric(double hp) => EarthRadius * hp / (EarthRadius - hp);

    /// <summary>ISA temperature (K) at a geometric altitude.</summary>
    public static double Temperature(double geometricAltitude)
    {
        double hp = GeometricToGeopotential(geometricAltitude);
        int i = Layer(hp);
        return BaseTemperature[i] + LapseRate[i] * (hp - BaseHeight[i]);
    }

    /// <summary>ISA pressure (Pa) at a geometric altitude.</summary>
    public static double Pressure(double geometricAltitude)
    {
        double hp = GeometricToGeopotential(geometricAltitude);
        return LayerPressure(Layer(hp), hp);
    }

    /// <summary>Inverse of <see cref="Pressure"/>: the geometric altitude at which ISA pressure equals <paramref name="pressure"/>.</summary>
    public static double PressureAltitude(double pressure)
    {
        int i = 0;
        while (i < BaseHeight.Length - 1 && pressure < BasePressure[i + 1])
            i++;
        double tb = BaseTemperature[i], pb = BasePressure[i], l = LapseRate[i];
        double hp = l == 0.0
            ? BaseHeight[i] - GasConstant * tb / G0 * Math.Log(pressure / pb)
            : BaseHeight[i] + tb / l * (Math.Pow(pressure / pb, -l * GasConstant / G0) - 1.0);
        return GeopotentialToGeometric(hp);
    }

    /// <summary>Dry ISA sample at a geometric altitude above MSL, m.</summary>
    public static AtmosphereSample Sample(double geometricAltitude) =>
        FromTemperaturePressure(Temperature(geometricAltitude), Pressure(geometricAltitude));

    /// <summary>Dry-air sample from temperature (K) and pressure (Pa): ideal gas, speed of sound, Sutherland viscosity.</summary>
    public static AtmosphereSample FromTemperaturePressure(double temperature, double pressure)
    {
        double density = pressure / (GasConstant * temperature);
        double a = Math.Sqrt(Gamma * GasConstant * temperature);
        // Sutherland's law.
        double mu = 1.458e-6 * Math.Pow(temperature, 1.5) / (temperature + 110.4);
        return new AtmosphereSample(temperature, pressure, density, a, mu);
    }

    /// <summary>
    /// Moist air: density ρ = p/(R_d·T_v) and speed of sound a = √(γ·R_d·T_v) from the virtual temperature
    /// (the change of γ with humidity is below 0.1 % and ignored). Viscosity stays Sutherland(T): the
    /// effect of vapour on μ is negligible for the Reynolds number (doc 03 §3.2).
    /// </summary>
    public static AtmosphereSample FromTemperaturePressure(double temperature, double pressure, double vaporPressure)
    {
        if (vaporPressure <= 0)
            return FromTemperaturePressure(temperature, pressure);
        double tv = Humidity.VirtualTemperature(temperature, pressure, vaporPressure);
        double density = pressure / (GasConstant * tv);
        double a = Math.Sqrt(Gamma * GasConstant * tv);
        double mu = 1.458e-6 * Math.Pow(temperature, 1.5) / (temperature + 110.4);
        return new AtmosphereSample(temperature, pressure, density, a, mu) { VaporPressure = vaporPressure };
    }

    /// <summary>
    /// Density altitude (geometric, m): the altitude at which the ISA density equals <paramref name="density"/>.
    /// In a gradient layer ρ/ρ_b = (T/T_b)^−(1 + g0/(R·L)); in an isothermal layer ρ/ρ_b = exp(−g0·Δh/(R·T_b)).
    /// In the troposphere this is the classic DA = (T0/L)·[1 − (ρ/ρ0)^(L·R/(g0 − L·R))].
    /// </summary>
    public static double DensityAltitude(double density)
    {
        int i = 0;
        while (i < BaseHeight.Length - 1 && density < BaseDensity(i + 1))
            i++;
        double tb = BaseTemperature[i], rhob = BaseDensity(i), l = LapseRate[i];
        double hp = l == 0.0
            ? BaseHeight[i] - GasConstant * tb / G0 * Math.Log(density / rhob)
            : BaseHeight[i] + tb / l * (Math.Pow(density / rhob, -1.0 / (1.0 + G0 / (GasConstant * l))) - 1.0);
        return GeopotentialToGeometric(hp);
    }

    private static double BaseDensity(int i) => BasePressure[i] / (GasConstant * BaseTemperature[i]);

    /// <summary>ISA layer breakpoints (geopotential m), used to continue a sounding upwards.</summary>
    internal static ReadOnlySpan<double> LayerBaseHeights => BaseHeight;

    /// <summary>ISA temperature (K) at a geopotential height.</summary>
    internal static double TemperatureAtGeopotential(double hp)
    {
        int i = Layer(hp);
        return BaseTemperature[i] + LapseRate[i] * (hp - BaseHeight[i]);
    }

    private static int Layer(double hp)
    {
        int i = BaseHeight.Length - 1;
        while (i > 0 && hp < BaseHeight[i])
            i--;
        return i;
    }

    private static double LayerPressure(int i, double hp)
    {
        double tb = BaseTemperature[i], pb = BasePressure[i], l = LapseRate[i];
        double dh = hp - BaseHeight[i];
        return l == 0.0
            ? pb * Math.Exp(-G0 * dh / (GasConstant * tb))
            : pb * Math.Pow(tb / (tb + l * dh), G0 / (GasConstant * l));
    }
}
