using WingSim.Core.Units;
using WingSim.Environment.Weather;
using WingSim.Environment.Weather.Metar;
using WingSim.Environment.Weather.RealWeather;

namespace WingSim.Game;

/// <summary>
/// The session's initial weather from the command line (automation; the flight-setup menu is the user's
/// path): a METAR (<c>--metar</c>), the legacy cloud spec (<c>--clouds</c>), the upper-air humidity, and the
/// scripted in-flight change used by the transition checks.
/// </summary>
internal static class WeatherSetup
{
    /// <summary>The scenario to start with at an aerodrome of elevation <paramref name="fieldElevation"/> (m) and latitude <paramref name="latitudeDeg"/>.</summary>
    public static WeatherScenario Initial(CommandLineOptions options, double fieldElevation, double latitudeDeg, DateTime utc)
    {
        WeatherScenario scenario;
        if (options.Metar is { } metar)
        {
            scenario = FromMetar(metar, latitudeDeg, utc);
        }
        else
        {
            scenario = WeatherScenario.Standard with { VisibilityM = WeatherScenario.UnrestrictedVisibility };
            if (options.Clouds is { } spec)
                scenario = scenario with { Clouds = FromCloudSpec(spec, fieldElevation, options.CloudSeed) };
            scenario = scenario with
            {
                WindsAloft = WindsAloftClimatology.Estimate(latitudeDeg, utc.Month, scenario.SurfaceWind),
                CloudSeed = options.CloudSeed,
            };
        }
        if (options.UpperAirIceHumidity is { } rh)
            scenario = scenario with { UpperAirIceHumidityPct = rh };
        return scenario;
    }

    /// <summary>A METAR decoded into a scenario, with climatological winds aloft.</summary>
    public static WeatherScenario FromMetar(string metar, double latitudeDeg, DateTime utc)
    {
        var report = MetarParser.Parse(metar);
        var scenario = MetarScenarioBuilder.Build(report);
        // A given report, not the live feed: RealWeather would make the director fetch and replace it.
        return scenario with { RealWeather = false, WindsAloft = WindsAloftClimatology.Estimate(latitudeDeg, utc.Month, scenario.SurfaceWind) };
    }

    /// <summary>The legacy <c>type:oktas:baseMsl:topMsl</c> list as scenario layers (feet above the field).</summary>
    private static CloudLayerSpec[] FromCloudSpec(string spec, double fieldElevation, int seed)
    {
        var layers = CloudLayers.Parse(spec, seed);
        var list = new List<CloudLayerSpec>();
        foreach (var l in layers.Volumetric)
            list.Add(Spec(l, fieldElevation));
        if (layers.Cirrus is { } ci)
            list.Add(Spec(ci, fieldElevation));
        return [.. list];
    }

    private static CloudLayerSpec Spec(CloudLayer l, double fieldElevation) =>
        new(l.Type, l.CoverageOktas, (l.BaseMsl - fieldElevation) * Units.MetersToFeet, (l.TopMsl - fieldElevation) * Units.MetersToFeet);
}
