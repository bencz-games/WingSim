namespace WingSim.Environment.Weather.Metar;

/// <summary>Kind of a TAF change group (WMO-No. 306, FM 51 TAF; ICAO Annex 3, App. 5 §1.3).</summary>
public enum TafChange
{
    /// <summary><c>FMddhhmm</c>: from that time a complete new set of conditions.</summary>
    From,

    /// <summary><c>BECMG ddhh/ddhh</c>: the given elements change, gradually, within the period.</summary>
    Becoming,

    /// <summary><c>TEMPO ddhh/ddhh</c>: temporary fluctuations, each under an hour, in total less than half the period.</summary>
    Temporary,

    /// <summary><c>PROB30/40 ddhh/ddhh</c>: the conditions occur with that probability (treated as temporary when they do).</summary>
    Probable,
}

/// <summary>A TAF change group.</summary>
/// <param name="Kind">FM, BECMG, TEMPO or PROB.</param>
/// <param name="Probability">30 or 40 for PROB groups (also PROB.. TEMPO), else 0.</param>
/// <param name="Start">Start of the period (FM: the time of the change), UTC.</param>
/// <param name="End">End of the period (FM: the end of the TAF's validity), UTC.</param>
/// <param name="Conditions">The forecast elements of the group, decoded with the METAR grammar.</param>
public sealed record TafGroup(TafChange Kind, int Probability, DateTime Start, DateTime End, MetarReport Conditions);

/// <summary>A forecast temperature extreme (<c>TXttt/ddhhZ</c>, <c>TNttt/ddhhZ</c>).</summary>
/// <param name="Maximum">True for TX, false for TN.</param>
/// <param name="TemperatureC">Temperature, °C.</param>
/// <param name="Time">When it is forecast, UTC.</param>
public readonly record struct TafTemperature(bool Maximum, double TemperatureC, DateTime Time);

/// <summary>A decoded aerodrome forecast (TAF).</summary>
public sealed record TafReport
{
    /// <summary>The report as received.</summary>
    public required string Raw { get; init; }

    /// <summary>ICAO station.</summary>
    public required string Station { get; init; }

    /// <summary>Issue time, UTC.</summary>
    public DateTime Issued { get; init; }

    /// <summary>Start of validity, UTC.</summary>
    public DateTime ValidFrom { get; init; }

    /// <summary>End of validity, UTC.</summary>
    public DateTime ValidTo { get; init; }

    /// <summary>True for an amended (AMD) or corrected (COR) TAF.</summary>
    public bool Amended { get; init; }

    /// <summary>The prevailing conditions at the start of validity.</summary>
    public required MetarReport Base { get; init; }

    /// <summary>Change groups in the order given.</summary>
    public IReadOnlyList<TafGroup> Groups { get; init; } = [];

    /// <summary>TX/TN groups.</summary>
    public IReadOnlyList<TafTemperature> Temperatures { get; init; } = [];
}
