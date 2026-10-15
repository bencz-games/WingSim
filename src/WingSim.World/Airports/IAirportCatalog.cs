using WingSim.Core.Geodesy;

namespace WingSim.World.Airports;

/// <summary>Airport classes as OurAirports reports them (used for ranking and icons).</summary>
public enum AirportKind
{
    LargeAirport,
    MediumAirport,
    SmallAirport,
    Heliport,
    SeaplaneBase,
    Other,
}

/// <summary>Kind of parking position.</summary>
public enum ParkingKind
{
    /// <summary>Contact stand at a terminal (jet bridge).</summary>
    Gate,

    /// <summary>Remote stand on an apron.</summary>
    Stand,

    /// <summary>General-aviation ramp or tie-down.</summary>
    Ramp,

    /// <summary>Cargo stand.</summary>
    Cargo,
}

/// <summary>An airport as listed in a catalog.</summary>
/// <param name="Ident">ICAO location indicator, or the local/GPS code where there is none.</param>
/// <param name="Iata">IATA code, or null.</param>
/// <param name="Name">Airport name.</param>
/// <param name="City">Municipality served.</param>
/// <param name="Country">ISO 3166-1 alpha-2 country code.</param>
/// <param name="Reference">Aerodrome reference point; <see cref="GeodeticPosition.Height"/> is the field elevation (m MSL).</param>
/// <param name="Kind">Airport class.</param>
/// <param name="TimeZone">IANA time zone id (e.g. <c>America/Sao_Paulo</c>), or null to estimate local time from the longitude.</param>
public sealed record AirportInfo(string Ident, string? Iata, string Name, string City, string Country,
    GeodeticPosition Reference, AirportKind Kind, string? TimeZone = null)
{
    /// <summary>Field elevation, m MSL.</summary>
    public double Elevation => Reference.Height;
}

/// <summary>
/// One usable runway direction (a physical runway appears twice, once per end): what a pilot picks to depart
/// from or land on.
/// </summary>
/// <param name="Designator">Runway designator of this end, e.g. <c>09L</c>.</param>
/// <param name="Threshold">Landing threshold (displaced threshold included); height = threshold elevation, m MSL.</param>
/// <param name="Heading">True heading of the runway direction, rad.</param>
/// <param name="Length">Distance from the threshold to the far end, m.</param>
/// <param name="Width">Runway width, m.</param>
/// <param name="Surface">Surface code (ASP, CON, GRS, …) as the source reports it.</param>
/// <param name="Lighted">The runway has edge lights.</param>
/// <param name="GlideSlopeDeg">Published glide path angle (ILS or PAPI), degrees; null = use 3°.</param>
/// <param name="ReciprocalDesignator">Designator of the opposite end (the runway's other direction).</param>
public sealed record RunwayEndInfo(string Designator, GeodeticPosition Threshold, double Heading, double Length, double Width,
    string Surface, bool Lighted, double? GlideSlopeDeg, string ReciprocalDesignator)
{
    /// <summary>Heading in degrees true, 0–360.</summary>
    public double HeadingDeg => (Heading * 180 / Math.PI % 360 + 360) % 360;

    /// <summary>Threshold crossing height of the approach path, m (ICAO default 15 m = 50 ft).</summary>
    public double ThresholdCrossingHeight { get; init; } = 15;

    /// <summary>Take-offs are made in this direction (false on the landing-only end of a one-way runway, e.g. Lukla 06).</summary>
    public bool Departures { get; init; } = true;

    /// <summary>Landings are made in this direction (false on the take-off-only end, e.g. Lukla 24).</summary>
    public bool Arrivals { get; init; } = true;
}

/// <summary>
/// A parking position. <see cref="Position"/> is the stop point of the nose (nose-in stands: the stop bar
/// end of the lead-in line); the simulator places each aircraft so that its own nose stops there.
/// </summary>
/// <param name="Name">Stand name, e.g. <c>Gate 12</c> or <c>A3</c>.</param>
/// <param name="Position">Nose stop point (height ignored: the aircraft is put on the ground).</param>
/// <param name="Heading">True heading the aircraft faces when parked, rad.</param>
/// <param name="Kind">Stand kind.</param>
/// <param name="MaxWingspan">Largest wingspan the stand accepts, m (null = unknown).</param>
public sealed record ParkingInfo(string Name, GeodeticPosition Position, double Heading, ParkingKind Kind, double? MaxWingspan = null);

/// <summary>What a line of the airport diagram is.</summary>
public enum DiagramPathKind
{
    /// <summary>Taxiway centre line (a paved strip of its own).</summary>
    Taxiway,

    /// <summary>Apron taxi lane or stand lead-in (painted line on an apron).</summary>
    Taxilane,

    /// <summary>Apron outline (closed ring).</summary>
    Apron,
}

/// <summary>
/// One line of the airport diagram beyond runways and stands: a taxiway centre line, or an apron outline
/// (closed: the last point joins the first). Heights are ignored.
/// </summary>
/// <param name="Name">Taxiway designation ("A", "B2"), or empty.</param>
/// <param name="Points">Polyline vertices.</param>
/// <param name="Width">Paved width, m (0 for apron outlines).</param>
/// <param name="Kind">Taxiway, taxi lane or apron.</param>
public sealed record AirportDiagramPath(string Name, IReadOnlyList<GeodeticPosition> Points, double Width, DiagramPathKind Kind);

/// <summary>
/// The airports the simulator knows about: what the flight-setup screen searches and what the world is
/// built from. Implementations must be thread-safe for concurrent reads; <see cref="Search"/> is called as
/// the user types (on a background thread), so it should answer in a few milliseconds.
/// </summary>
public interface IAirportCatalog
{
    /// <summary>
    /// Airports matching <paramref name="text"/> in ident (ICAO), IATA code, name or city, best first:
    /// exact codes, then prefixes, then larger airports. Empty text returns a short default list.
    /// </summary>
    IReadOnlyList<AirportInfo> Search(string text, int maxResults = 50);

    /// <summary>One airport by ident (case-insensitive), or null.</summary>
    AirportInfo? GetAirport(string ident);

    /// <summary>Every runway direction of the airport (empty if unknown).</summary>
    IReadOnlyList<RunwayEndInfo> GetRunways(string ident);

    /// <summary>Parking positions of the airport (empty if none are known).</summary>
    IReadOnlyList<ParkingInfo> GetParking(string ident);

    /// <summary>
    /// Taxiways and aprons for the airport diagram (empty when the catalog knows only runways). Same layout as
    /// <see cref="GetRunways"/> and <see cref="GetParking"/>, so the lines meet the runways they serve.
    /// </summary>
    IReadOnlyList<AirportDiagramPath> GetDiagram(string ident) => [];

    /// <summary>The airport's published frequencies (ATIS, delivery, ground, tower, approach, ILS…); empty when unknown.</summary>
    IReadOnlyList<Database.FrequencyEntry> GetFrequencies(string ident) => [];

    /// <summary>
    /// Every airport of the catalog for a map (the flight setup's globe), heliports and strips included: positions,
    /// classes, codes. Built on first use; thread-safe.
    /// </summary>
    AirportMarkerSet Markers => AirportMarkerSet.Empty;

    /// <summary>
    /// The catalog's record of marker <paramref name="marker"/>: the same record <see cref="Search"/> and
    /// <see cref="GetAirport"/> return for that airport, so a pick on the map and a search start the same flight.
    /// </summary>
    AirportInfo MarkerInfo(int marker) => throw new ArgumentOutOfRangeException(nameof(marker), "The catalog has no map markers.");

    /// <summary>The marker of an airport (by ident, as <see cref="GetAirport"/> finds it), or −1.</summary>
    int MarkerOf(string ident) => -1;
}
