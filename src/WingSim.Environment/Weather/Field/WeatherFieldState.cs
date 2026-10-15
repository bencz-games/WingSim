using WingSim.Environment.Weather.Metar;

namespace WingSim.Environment.Weather.Field;

/// <summary>
/// The weather field in force, as the <see cref="WeatherSnapshot"/> carries it: the field, the METAR analysis on top of it
/// and the UTC of simulation time zero. Immutable; a new field, a new analysis or a new epoch is a new state (the
/// per-aircraft <see cref="FieldColumnCache"/> blends into it).
/// </summary>
/// <param name="Field">The 4D field.</param>
/// <param name="EpochUtc">UTC at simulation time 0 (the session's start time).</param>
public sealed record WeatherFieldState(WeatherField Field, DateTime EpochUtc)
{
    /// <summary>Surface analysis of the METARs around (empty: the model alone).</summary>
    public MetarAnalysis Analysis { get; init; } = MetarAnalysis.Empty;

    /// <summary>The field came from the cache because the network failed (informational; staleness is <see cref="IsStale"/>).</summary>
    public bool Offline { get; init; }

    /// <summary>UTC at simulation time <paramref name="simTime"/> (s).</summary>
    public DateTime UtcAt(double simTime) => EpochUtc.AddSeconds(simTime);

    /// <summary>
    /// True when the field is held frozen at <paramref name="simTime"/>: the time is outside its valid times by more
    /// than a minute (B1 §3.7: the network failed and the last time is held, or the cached cycle no longer covers now).
    /// </summary>
    public bool IsStale(double simTime)
    {
        var utc = UtcAt(simTime);
        return utc > Field.LastTime.AddMinutes(1) || utc < Field.FirstTime.AddMinutes(-1);
    }

    /// <summary>Hours since the model's analysis at <paramref name="simTime"/>.</summary>
    public double AgeHours(double simTime) => (UtcAt(simTime) - Field.Cycle).TotalHours;
}
