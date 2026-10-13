namespace WingSim.Core.Units;

/// <summary>
/// Unit conversions. Internally everything is SI (m, kg, s, rad, N, Pa, K, W).
/// Aviation units only appear at the edges (data files, instruments, UI).
/// </summary>
public static class Units
{
    /// <summary>International foot, m per ft (exact).</summary>
    public const double FeetToMeters = 0.3048;

    /// <summary>ft per m.</summary>
    public const double MetersToFeet = 1.0 / FeetToMeters;

    /// <summary>m/s per knot (1852 m per hour, exact).</summary>
    public const double KnotsToMps = 1852.0 / 3600.0;

    /// <summary>Knots per m/s.</summary>
    public const double MpsToKnots = 1.0 / KnotsToMps;

    /// <summary>m per international nautical mile (exact).</summary>
    public const double NauticalMilesToMeters = 1852.0;

    /// <summary>ft/min per m/s (vertical speed).</summary>
    public const double MpsToFeetPerMinute = MetersToFeet * 60.0;

    /// <summary>kg per avoirdupois pound (exact).</summary>
    public const double PoundsToKg = 0.45359237;

    /// <summary>Pounds per kg.</summary>
    public const double KgToPounds = 1.0 / PoundsToKg;

    /// <summary>W per mechanical horsepower (550 ft·lbf/s).</summary>
    public const double HorsepowerToWatts = 745.69987158;

    /// <summary>Mechanical horsepower per W.</summary>
    public const double WattsToHorsepower = 1.0 / HorsepowerToWatts;

    /// <summary>Pa per inch of mercury (0 °C, conventional value used by altimeters).</summary>
    public const double InHgToPascal = 3386.389;

    /// <summary>Inches of mercury per Pa.</summary>
    public const double PascalToInHg = 1.0 / InHgToPascal;

    /// <summary>Pa per hPa (= mbar).</summary>
    public const double HectopascalToPascal = 100.0;

    /// <summary>Litres per US gallon (exact).</summary>
    public const double UsGallonToLiters = 3.785411784;

    /// <summary>kg·m² per slug·ft² (moments of inertia in US data, e.g. JSBSim files).</summary>
    public const double SlugFt2ToKgM2 = 1.3558179483314;

    /// <summary>Kelvin at 0 °C.</summary>
    public const double CelsiusToKelvinOffset = 273.15;

    /// <summary>rad/s per rpm.</summary>
    public const double RpmToRadPerSec = 2.0 * Math.PI / 60.0;

    /// <summary>rpm per rad/s.</summary>
    public const double RadPerSecToRpm = 1.0 / RpmToRadPerSec;

    /// <summary>Standard acceleration of gravity g₀, m/s² (defines load factor and geopotential altitude).</summary>
    public const double StandardGravity = 9.80665;
}
