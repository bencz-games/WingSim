namespace WingSim.Core.Units;

/// <summary>
/// Unit conversions. Internally everything is SI (m, kg, s, rad, N, Pa, K, W).
/// Aviation units only appear at the edges (data files, instruments, UI).
/// </summary>
public static class Units
{
    public const double FeetToMeters = 0.3048;
    public const double MetersToFeet = 1.0 / FeetToMeters;
    public const double KnotsToMps = 1852.0 / 3600.0;
    public const double MpsToKnots = 1.0 / KnotsToMps;
    public const double NauticalMilesToMeters = 1852.0;
    public const double MpsToFeetPerMinute = MetersToFeet * 60.0;
    public const double PoundsToKg = 0.45359237;
    public const double KgToPounds = 1.0 / PoundsToKg;
    public const double HorsepowerToWatts = 745.69987158;
    public const double WattsToHorsepower = 1.0 / HorsepowerToWatts;
    public const double InHgToPascal = 3386.389;
    public const double PascalToInHg = 1.0 / InHgToPascal;
    public const double HectopascalToPascal = 100.0;
    public const double UsGallonToLiters = 3.785411784;
    public const double SlugFt2ToKgM2 = 1.3558179483314;
    public const double CelsiusToKelvinOffset = 273.15;
    public const double RpmToRadPerSec = 2.0 * Math.PI / 60.0;
    public const double RadPerSecToRpm = 1.0 / RpmToRadPerSec;
    public const double StandardGravity = 9.80665;
}
