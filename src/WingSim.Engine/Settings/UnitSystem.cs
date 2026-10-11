using WingSim.Core.Units;

namespace WingSim.Engine.Settings;

/// <summary>Physical quantities the UI displays in the user's units.</summary>
public enum Quantity
{
    Speed,
    Altitude,
    Pressure,
    Temperature,
    TemperatureDelta,
    Weight,
    Distance,
    Visibility,
}

/// <summary>
/// Conversions between SI values (the simulation's units) and the display units chosen in Settings → Units,
/// in both directions so editors can show and accept user units. Temperatures are converted from °C (the
/// unit weather is reported in), pressures from hPa, visibilities from metres.
/// </summary>
public sealed class UnitSystem(UnitSettings settings)
{
    public UnitSettings Settings { get; } = settings ?? throw new ArgumentNullException(nameof(settings));

    /// <summary>SI (or °C/hPa/m, see the class remarks) → display value.</summary>
    public double ToDisplay(Quantity q, double value) => q switch
    {
        Quantity.Speed => Settings.Speed switch
        {
            SpeedUnit.KilometresPerHour => value * 3.6,
            SpeedUnit.MilesPerHour => value * 3600 / 1609.344,
            _ => value * Units.MpsToKnots,
        },
        Quantity.Altitude => Settings.Altitude == AltitudeUnit.Metres ? value : value * Units.MetersToFeet,
        Quantity.Pressure => Settings.Pressure == PressureUnit.InchesOfMercury ? value * Units.HectopascalToPascal * Units.PascalToInHg : value,
        Quantity.Temperature => Settings.Temperature == TemperatureUnit.Fahrenheit ? value * 1.8 + 32 : value,
        Quantity.TemperatureDelta => Settings.Temperature == TemperatureUnit.Fahrenheit ? value * 1.8 : value,
        Quantity.Weight => Settings.Weight == WeightUnit.Pounds ? value * Units.KgToPounds : value,
        Quantity.Distance => Settings.Distance == DistanceUnit.Kilometres ? value / 1000 : value / Units.NauticalMilesToMeters,
        Quantity.Visibility => Settings.Distance == DistanceUnit.NauticalMiles ? value / 1609.344 : value / 1000,
        _ => value,
    };

    /// <summary>Display value → SI (inverse of <see cref="ToDisplay"/>).</summary>
    public double FromDisplay(Quantity q, double value) => q switch
    {
        Quantity.Speed => Settings.Speed switch
        {
            SpeedUnit.KilometresPerHour => value / 3.6,
            SpeedUnit.MilesPerHour => value * 1609.344 / 3600,
            _ => value * Units.KnotsToMps,
        },
        Quantity.Altitude => Settings.Altitude == AltitudeUnit.Metres ? value : value * Units.FeetToMeters,
        Quantity.Pressure => Settings.Pressure == PressureUnit.InchesOfMercury ? value * Units.InHgToPascal / Units.HectopascalToPascal : value,
        Quantity.Temperature => Settings.Temperature == TemperatureUnit.Fahrenheit ? (value - 32) / 1.8 : value,
        Quantity.TemperatureDelta => Settings.Temperature == TemperatureUnit.Fahrenheit ? value / 1.8 : value,
        Quantity.Weight => Settings.Weight == WeightUnit.Pounds ? value * Units.PoundsToKg : value,
        Quantity.Distance => Settings.Distance == DistanceUnit.Kilometres ? value * 1000 : value * Units.NauticalMilesToMeters,
        Quantity.Visibility => Settings.Distance == DistanceUnit.NauticalMiles ? value * 1609.344 : value * 1000,
        _ => value,
    };

    /// <summary>Unit symbol.</summary>
    public string Symbol(Quantity q) => q switch
    {
        Quantity.Speed => Settings.Speed switch { SpeedUnit.KilometresPerHour => "km/h", SpeedUnit.MilesPerHour => "mph", _ => "kt" },
        Quantity.Altitude => Settings.Altitude == AltitudeUnit.Metres ? "m" : "ft",
        Quantity.Pressure => Settings.Pressure == PressureUnit.InchesOfMercury ? "inHg" : "hPa",
        Quantity.Temperature or Quantity.TemperatureDelta => Settings.Temperature == TemperatureUnit.Fahrenheit ? "°F" : "°C",
        Quantity.Weight => Settings.Weight == WeightUnit.Pounds ? "lb" : "kg",
        Quantity.Distance => Settings.Distance == DistanceUnit.Kilometres ? "km" : "NM",
        Quantity.Visibility => Settings.Distance == DistanceUnit.NauticalMiles ? "SM" : "km",
        _ => "",
    };

    /// <summary>Decimals worth showing for a quantity in the current unit.</summary>
    public int Decimals(Quantity q) => q switch
    {
        Quantity.Pressure => Settings.Pressure == PressureUnit.InchesOfMercury ? 2 : 0,
        Quantity.Visibility => 1,
        Quantity.Distance => 1,
        _ => 0,
    };

    /// <summary>A sensible editor step for a quantity in the current unit.</summary>
    public double Step(Quantity q) => q switch
    {
        Quantity.Speed => 1,
        Quantity.Altitude => Settings.Altitude == AltitudeUnit.Metres ? 50 : 100,
        Quantity.Pressure => Settings.Pressure == PressureUnit.InchesOfMercury ? 0.01 : 1,
        Quantity.Weight => Settings.Weight == WeightUnit.Pounds ? 500 : 250,
        Quantity.Distance => 0.5,
        Quantity.Visibility => 0.1,
        _ => 1,
    };
}
