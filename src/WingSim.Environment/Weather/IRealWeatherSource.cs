namespace WingSim.Environment.Weather;

/// <summary>
/// Live weather ("Real weather (METAR)" in the flight setup): turns reports for an aerodrome (METAR, TAF,
/// winds aloft) into a <see cref="WeatherScenario"/>. Implemented by the weather workstream; the simulator
/// falls back to the scenario the user edited when no source is available or a fetch fails.
/// </summary>
public interface IRealWeatherSource
{
    /// <summary>Human-readable name of the source (e.g. "NOAA aviationweather.gov").</summary>
    string Name { get; }

    /// <summary>The source can be queried now (network, configuration).</summary>
    bool Available { get; }

    /// <summary>
    /// Weather at <paramref name="icao"/> for <paramref name="utc"/>, or null when there is no report. The
    /// returned scenario has <see cref="WeatherScenario.RealWeather"/> set and may carry the raw report in a
    /// field the weather workstream adds.
    /// </summary>
    Task<WeatherScenario?> FetchAsync(string icao, DateTime utc, CancellationToken cancellation = default);
}
