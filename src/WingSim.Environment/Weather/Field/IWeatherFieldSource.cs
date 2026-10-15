namespace WingSim.Environment.Weather.Field;

/// <summary>Where a weather field result came from.</summary>
public enum WeatherFieldOrigin
{
    /// <summary>Downloaded now.</summary>
    Live = 0,

    /// <summary>From the local cache: fresh enough, or the network failed (then <see cref="WeatherFieldResult.Offline"/>).</summary>
    Cache,

    /// <summary>Nothing usable: the caller keeps the scenario weather.</summary>
    None,
}

/// <summary>A request for a weather field: a region and the times to cover.</summary>
/// <param name="Region">The box (the source adds no margin of its own).</param>
/// <param name="FromUtc">First time needed, UTC.</param>
/// <param name="ToUtc">Last time needed, UTC (the source brackets [from, to] with its valid times).</param>
public sealed record WeatherFieldRequest(WeatherFieldRegion Region, DateTime FromUtc, DateTime ToUtc);

/// <summary>The answer of a <see cref="IWeatherFieldSource"/>.</summary>
/// <param name="Field">The field, or null with <see cref="WeatherFieldOrigin.None"/>.</param>
/// <param name="Origin">Live, cache or none.</param>
/// <param name="Offline">The network failed and the cache was used.</param>
/// <param name="Message">Diagnostics (why the network failed, what was used), or null.</param>
public sealed record WeatherFieldResult(WeatherField? Field, WeatherFieldOrigin Origin, bool Offline, string? Message = null);

/// <summary>
/// A source of 4D weather fields (research 14 B1 §2): GFS from NOAA NOMADS or AWS, ECMWF Open Data. Implementations do
/// their own I/O (the environment layer never touches the network; they live in <c>WingSim.Simulation</c>), are
/// asynchronous and cached on disk, and never throw for network or data problems: without network they return the most
/// recent cached field covering the request (<see cref="WeatherFieldResult.Offline"/>), and with nothing at all
/// <see cref="WeatherFieldOrigin.None"/>, so the caller keeps the synthetic scenario (B1 §3.7).
/// </summary>
public interface IWeatherFieldSource
{
    /// <summary>Human-readable name (menus, diagnostics).</summary>
    string Name { get; }

    /// <summary>The field for <paramref name="request"/>.</summary>
    Task<WeatherFieldResult> FetchFieldAsync(WeatherFieldRequest request, CancellationToken cancellationToken = default);
}
