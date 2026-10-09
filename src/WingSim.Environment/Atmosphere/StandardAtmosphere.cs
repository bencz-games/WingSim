namespace WingSim.Environment.Atmosphere;

/// <summary>Thermodynamic state of the air at a point.</summary>
public readonly record struct AtmosphereSample(
    double Temperature,   // K
    double Pressure,      // Pa
    double Density,       // kg/m^3
    double SpeedOfSound,  // m/s
    double DynamicViscosity) // Pa·s
{
    public double DensityRatio => Density / StandardAtmosphere.SeaLevelDensity;
}

/// <summary>
/// U.S. Standard Atmosphere 1976 (identical to ICAO ISA below 32 km), valid from -5 km to 86 km.
/// Altitudes are geometric heights above mean sea level; layers are defined in geopotential height.
/// </summary>
public static class StandardAtmosphere
{
    public const double SeaLevelTemperature = 288.15;
    public const double SeaLevelPressure = 101325.0;
    public const double SeaLevelDensity = 1.225;
    public const double GasConstant = 287.05287;  // J/(kg·K), dry air
    public const double Gamma = 1.4;
    public const double G0 = 9.80665;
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

    public static double GeometricToGeopotential(double h) => EarthRadius * h / (EarthRadius + h);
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

    public static AtmosphereSample Sample(double geometricAltitude) =>
        FromTemperaturePressure(Temperature(geometricAltitude), Pressure(geometricAltitude));

    public static AtmosphereSample FromTemperaturePressure(double temperature, double pressure)
    {
        double density = pressure / (GasConstant * temperature);
        double a = Math.Sqrt(Gamma * GasConstant * temperature);
        // Sutherland's law.
        double mu = 1.458e-6 * Math.Pow(temperature, 1.5) / (temperature + 110.4);
        return new AtmosphereSample(temperature, pressure, density, a, mu);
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
