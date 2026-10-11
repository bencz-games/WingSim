namespace WingSim.Environment.Weather;

// Weather-workstream extensions of the scenario contract (WeatherScenario.cs belongs to the UI workstream).
// Everything here is an optional init property with a neutral default, so presets written without these
// fields and every existing constructor keep their meaning. WeatherScenarioMapper consumes them.

public sealed partial record WeatherScenario
{
    /// <summary>
    /// Relative humidity with respect to ice in the upper troposphere (FL250–FL400), %. Drives contrail
    /// persistence (ice supersaturation above 100 %) and the moisture of the column above the boundary layer.
    /// Null: a climatological 60 %.
    /// </summary>
    public double? UpperAirIceHumidityPct { get; init; }

    /// <summary>Seed of the procedural cloud field (where individual clouds and cells are).</summary>
    public int CloudSeed { get; init; } = 1;

    /// <summary>ICAO identifier of the reference station (real weather), or null.</summary>
    public string? Station { get; init; }

    /// <summary>Thunderstorm activity: lightning in Cb, convective turbulence.</summary>
    public bool Thunderstorm { get; init; }

    /// <summary>The METAR this scenario was decoded from, as received (real weather; shown by the menus), or null.</summary>
    public string? ReportedMetar { get; init; }

    /// <summary>Runway visual range of the runway in use, m (null = not reported).</summary>
    public double? RunwayVisualRangeM { get; init; }

    /// <summary>Spread between temperature and dew point, °C (never negative).</summary>
    public double DewPointSpreadC => Math.Max(0, SurfaceTemperatureC - DewPointC);
}

public sealed partial record SurfaceWindSpec
{
    /// <summary>Direction variable without a mean (METAR <c>VRB</c>).</summary>
    public bool Variable { get; init; }

    /// <summary>Start of a reported direction variation (<c>dddVddd</c>), ° true, or null.</summary>
    public double? VariableFromDeg { get; init; }

    /// <summary>End of a reported direction variation, ° true, or null.</summary>
    public double? VariableToDeg { get; init; }
}

public sealed partial record CloudLayerSpec
{
    /// <summary>
    /// A convective layer whose base is the lifting condensation level of the surface air (NaN base): the
    /// mapper places it at ≈ 125 m per °C of dew-point spread (<see cref="Atmosphere.Moisture.LiftingCondensationLevel"/>).
    /// </summary>
    public static CloudLayerSpec AtCondensationLevel(CloudType type, int oktas, double depthFt) =>
        new(type, oktas, double.NaN, depthFt);

    /// <summary>Continuous cover 0–1 overriding the oktas (set by weather transitions to fade a layer smoothly).</summary>
    public double? CoverageFraction { get; init; }

    /// <summary>True when the base is to be computed from temperature and dew point (NaN base).</summary>
    public bool BaseAtCondensationLevel => double.IsNaN(BaseFtAgl);
}

/// <summary>Kind of fog layer: how it is shaped and how it moves.</summary>
public enum FogKind
{
    /// <summary>Radiation fog: calm night cooling, shallow and patchy, thickest in low ground.</summary>
    Radiation = 0,

    /// <summary>Advection fog: moist air over a cold surface, deeper, arrives as a bank with the wind.</summary>
    Advection,

    /// <summary>Mist (BR): visibility 1–5 km, thin and uniform.</summary>
    Mist,
}

public sealed partial record FogSpec
{
    /// <summary>Radiation, advection or mist.</summary>
    public FogKind Kind { get; init; }

    /// <summary>0 uniform … 1 patches with clear gaps (MIFG, BCFG, PRFG).</summary>
    public double Patchiness { get; init; }
}

public sealed partial record PrecipitationSpec
{
    /// <summary>Liquid-equivalent rate, mm/h. Null: the typical rate of the type and intensity.</summary>
    public double? RateMmPerHour { get; init; }

    /// <summary>Showery (SH): falls in shafts under convective cells instead of uniformly (implied by <see cref="PrecipitationType.Showers"/>).</summary>
    public bool Convective { get; init; }

    /// <summary>True for showers of any kind.</summary>
    public bool IsShowery => Convective || Type == PrecipitationType.Showers;
}

public sealed partial record RunwayConditionSpec
{
    /// <summary>Derive the runway condition from the precipitation (rain → wet or standing water, snow → snow cover, freezing rain → ice).</summary>
    public bool FromWeather { get; init; }

    /// <summary>Follow the precipitation.</summary>
    public static RunwayConditionSpec Automatic { get; } = new(Surface.RunwayContaminant.Dry) { FromWeather = true };
}
