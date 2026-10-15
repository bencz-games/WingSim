using WingSim.Core.Geodesy;
using WingSim.Core.Units;
using WingSim.Environment.Celestial;
using WingSim.Environment.Weather;
using WingSim.World.Airports;

namespace WingSim.Simulation.Setup;

/// <summary>Where the flight begins.</summary>
public enum StartKind
{
    /// <summary>Lined up on the runway, engines running, take-off configuration.</summary>
    Runway,

    /// <summary>Parked at a gate or stand.</summary>
    Parking,

    /// <summary>On final approach to the runway.</summary>
    Approach,

    /// <summary>In cruise above the airport.</summary>
    Cruise,
}

/// <summary>
/// The flight being prepared on the flight-setup screen (and edited live from the pause menu): aircraft and
/// load, airport and start position, date and time, weather. Plain mutable state owned by the menu; the game
/// reads it when the user presses Fly. It lives in the simulation layer (no MonoGame) so the selection rules — which
/// runway an airport starts on, whatever way it was picked — are tested on their own.
/// </summary>
public sealed class FlightSetup
{
    /// <summary>
    /// The aircraft package id (<c>data/aircraft/&lt;id&gt;</c>). Empty until the host picks one (the command line, the last
    /// flight, else the first installed package): the simulator has no built-in aircraft.
    /// </summary>
    public string AircraftId { get; set; } = "";

    /// <summary>
    /// Fuel load as a fraction of tank capacity, loaded in the manufacturer's standard order (null = the package's initial
    /// fuel). <see cref="FuelTanks"/> overrides it tank by tank.
    /// </summary>
    public double? FuelFraction { get; set; }

    /// <summary>
    /// Custom fuel per tank, kg (tank name → content): the load sheet's balanced or custom distributions. Empty: the
    /// standard order for <see cref="FuelFraction"/>.
    /// </summary>
    public Dictionary<string, double> FuelTanks { get; } = [];

    /// <summary>Planned trip fuel for the landing weight on the load sheet, kg (null = two thirds of the fuel load).</summary>
    public double? TripFuel { get; set; }

    /// <summary>Back to the package's default load (aircraft change, "package default load").</summary>
    public void ResetLoad()
    {
        Payload.Clear();
        FuelTanks.Clear();
        FuelFraction = null;
        TripFuel = null;
    }

    /// <summary>Payload per station, kg (stations missing here keep the package value).</summary>
    public Dictionary<string, double> Payload { get; } = [];

    /// <summary>The departure airport.</summary>
    public AirportInfo Airport { get; set; } = null!;

    /// <summary>Every runway direction of <see cref="Airport"/> (the catalog's order: the main runway first).</summary>
    public IReadOnlyList<RunwayEndInfo> Runways { get; set; } = [];

    /// <summary>The parking positions of <see cref="Airport"/>.</summary>
    public IReadOnlyList<ParkingInfo> ParkingSpots { get; set; } = [];

    /// <summary>Taxiways and aprons of the airport for the diagram (empty when the catalog has none).</summary>
    public IReadOnlyList<AirportDiagramPath> Diagram { get; set; } = [];

    /// <summary>Runway end for runway, approach and cruise starts (approach and cruise fly its heading).</summary>
    public string RunwayDesignator { get; set; } = "";

    /// <summary>Stand for a parking start (null = the first listed).</summary>
    public string? ParkingName { get; set; }

    /// <summary>Take-off flap setting for a runway start (detent name, e.g. "15"); null = the performance calculator's choice.</summary>
    public string? TakeoffFlaps { get; set; }

    /// <summary>Where the flight begins.</summary>
    public StartKind Start { get; set; } = StartKind.Runway;

    /// <summary>Approach start: distance from the threshold, NM.</summary>
    public double ApproachDistanceNm { get; set; } = 10;

    /// <summary>Approach start: glide path angle, degrees (null = the runway's published angle or 3°).</summary>
    public double? GlidePathDeg { get; set; }

    /// <summary>Cruise start: altitude MSL, ft (null = the package's cruise condition).</summary>
    public double? CruiseAltitudeFt { get; set; }

    /// <summary>Session start, UTC.</summary>
    public DateTime Utc { get; set; } = DateTime.UtcNow;

    /// <summary>The weather preset picked (<c>data/weather/&lt;id&gt;.json</c>), or null.</summary>
    public string? WeatherPresetId { get; set; } = "few-clouds";

    /// <summary>The weather (manual, or the fallback of real weather when <see cref="WeatherScenario.RealWeather"/> is set).</summary>
    public WeatherScenario Weather { get; set; } = WeatherScenario.Standard;

    /// <summary>The weather was edited after picking the preset.</summary>
    public bool WeatherCustomised { get; set; }

    /// <summary>
    /// The preset in force defines its wind relative to the departure runway (a "crosswind" preset is a crosswind on any
    /// runway, <c>WeatherPreset.RunwayRelativeWind</c>): its wind follows the runway chosen and never picks one.
    /// </summary>
    public bool WeatherWindFollowsRunway { get; set; }

    /// <summary>
    /// The wind that picks the runway in use when an airport is selected: the manual weather's surface wind, true
    /// direction. Null when the wind cannot pick it: a runway-relative preset (its wind follows the runway) or real
    /// weather, which is known only once the airport's report or field arrives.
    /// </summary>
    public SurfaceWindSpec? RunwaySelectionWind =>
        Weather.RealWeather || (WeatherWindFollowsRunway && !WeatherCustomised) ? null : Weather.SurfaceWind;

    /// <summary>
    /// The global model behind real weather (research 14 B1): GFS or ECMWF, whose 4D field each aircraft samples at its
    /// own position, or none (<see cref="WingSim.Environment.Weather.Field.WeatherFieldSource.Scenario"/>: the METAR
    /// column only).
    /// </summary>
    public WingSim.Environment.Weather.Field.WeatherFieldSource WeatherModel { get; set; } = WingSim.Environment.Weather.Field.WeatherFieldSource.Gfs;

    /// <summary>The selected runway end (<see cref="RunwayDesignator"/>), else the first listed (null without runways).</summary>
    public RunwayEndInfo? Runway
    {
        get
        {
            // Indexed loops: the menus read these every frame, and foreach over the interface boxes its enumerator.
            for (int i = 0; i < Runways.Count; i++)
            {
                if (string.Equals(Runways[i].Designator, RunwayDesignator, StringComparison.OrdinalIgnoreCase))
                    return Runways[i];
            }
            return Runways.Count > 0 ? Runways[0] : null;
        }
    }

    /// <summary>
    /// The runway direction an approach start flies to: the selected one, or its reciprocal when the selected
    /// end takes no landings (one-way runways: at Lukla the default departure is 24, approaches land on 06).
    /// </summary>
    public RunwayEndInfo? ApproachRunway
    {
        get
        {
            var r = Runway;
            if (r is null || r.Arrivals)
                return r;
            for (int i = 0; i < Runways.Count; i++)
            {
                var e = Runways[i];
                if (string.Equals(e.Designator, r.ReciprocalDesignator, StringComparison.OrdinalIgnoreCase) && e.Arrivals)
                    return e;
            }
            return r;
        }
    }

    /// <summary>
    /// Magnetic variation at the airport, degrees east (World Magnetic Model at the session date): runway headings
    /// are shown magnetic, as charts and pilots use them.
    /// </summary>
    public double MagneticVariationDeg
    {
        get
        {
            int year = Utc.Year;
            if (!ReferenceEquals(_variationAirport, Airport) || year != _variationYear)
            {
                _variationAirport = Airport;
                _variationYear = year;
                _variation = Airport is null ? 0 : WorldMagneticModel.Current.DeclinationDeg(Airport.Reference, Utc);
            }
            return _variation;
        }
    }

    private AirportInfo? _variationAirport;
    private int _variationYear;
    private double _variation;

    /// <summary>Magnetic heading of a runway direction, degrees 1–360 (north is 360, as runway headings are written).</summary>
    public double MagneticHeadingDeg(RunwayEndInfo end)
    {
        ArgumentNullException.ThrowIfNull(end);
        double m = ((end.HeadingDeg - MagneticVariationDeg) % 360 + 360) % 360;
        return m < 0.5 ? 360 : m;
    }

    /// <summary>The stand of a parking start: <see cref="ParkingName"/>, else the first listed (null without stands).</summary>
    public ParkingInfo? Parking
    {
        get
        {
            for (int i = 0; i < ParkingSpots.Count; i++)
            {
                if (string.Equals(ParkingSpots[i].Name, ParkingName, StringComparison.Ordinal))
                    return ParkingSpots[i];
            }
            return ParkingSpots.Count > 0 ? ParkingSpots[0] : null;
        }
    }

    /// <summary>
    /// Selects an airport with its runways, stands and diagram, and its first stand. The departure runway: the runway in
    /// use for <paramref name="wind"/> (<see cref="RunwayInUse"/>: into the wind, the main runway in calm air) when a
    /// wind is given, else the selected designator if the airport has it, else its first (main) runway. The flight
    /// setup's map and its search both select through here, so the same airport starts the same flight.
    /// </summary>
    public void SetAirport(IAirportCatalog catalog, AirportInfo airport, SurfaceWindSpec? wind = null)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        Airport = airport ?? throw new ArgumentNullException(nameof(airport));
        Runways = catalog.GetRunways(airport.Ident);
        ParkingSpots = catalog.GetParking(airport.Ident);
        Diagram = catalog.GetDiagram(airport.Ident);
        if (wind is not null && RunwayInUse.ForDeparture(Runways, wind.FromDirectionDeg, Math.Max(0, wind.SpeedKt)) is { } inUse)
            RunwayDesignator = inUse.Designator;
        else if (Runway is not { } r || !string.Equals(r.Designator, RunwayDesignator, StringComparison.OrdinalIgnoreCase))
            RunwayDesignator = Runways.Count > 0 ? Runways[0].Designator : "";
        if (Parking is not { } p || p.Name != ParkingName)
            ParkingName = ParkingSpots.Count > 0 ? ParkingSpots[0].Name : null;
        if (Start == StartKind.Parking && ParkingSpots.Count == 0)
            Start = StartKind.Runway;
    }

    /// <summary>Offset of the airport's local time from UTC (its time zone, or the solar estimate from the longitude).</summary>
    public TimeSpan UtcOffset
    {
        get
        {
            // The zone lookup allocates (adjustment rules): cache it per airport and UTC hour.
            long hour = Utc.Ticks / TimeSpan.TicksPerHour;
            if (!ReferenceEquals(_offsetAirport, Airport) || hour != _offsetHour)
            {
                _offsetAirport = Airport;
                _offsetHour = hour;
                _offset = UtcOffsetAt(Airport, Utc);
            }
            return _offset;
        }
    }

    private AirportInfo? _offsetAirport;
    private long _offsetHour = long.MinValue;
    private TimeSpan _offset;

    /// <summary>Offset of <paramref name="airport"/>'s local time from UTC at <paramref name="utc"/> (zero without an airport).</summary>
    public static TimeSpan UtcOffsetAt(AirportInfo? airport, DateTime utc)
    {
        if (airport is null)
            return TimeSpan.Zero;
        if (airport.TimeZone is { } id && Zone(id) is { } zone)
            return zone.GetUtcOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc));
        return TimeSpan.FromHours(Math.Round(airport.Reference.LongitudeDegrees / 15.0));
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, TimeZoneInfo?> Zones = new(StringComparer.Ordinal);

    /// <summary>Time zone by IANA id, looked up once (the lookup reads the zone database and allocates).</summary>
    private static TimeZoneInfo? Zone(string id) => Zones.GetOrAdd(id, static key =>
    {
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById(key);
        }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            return null; // the solar estimate is used instead
        }
    });

    /// <summary>Session start, the airport's local time.</summary>
    public DateTime Local => Utc + UtcOffset;

    /// <summary>The season at the airport on the session date.</summary>
    public Season Season => SolarDay.SeasonOf(Local, Airport?.Reference.Latitude ?? 0);

    /// <summary>The weather made true for the selected runway (runway-relative presets).</summary>
    public double RunwayHeadingDeg => Runway?.HeadingDeg ?? 0;

    /// <summary>Wind components on the selected runway, kt (head positive, cross from the right positive).</summary>
    public (double Head, double Cross) RunwayWind()
    {
        double rel = (Weather.SurfaceWind.FromDirectionDeg - RunwayHeadingDeg) * Math.PI / 180;
        return (Weather.SurfaceWind.SpeedKt * Math.Cos(rel), Weather.SurfaceWind.SpeedKt * Math.Sin(rel));
    }

    /// <summary>Field elevation, ft.</summary>
    public double ElevationFt => (Airport?.Elevation ?? 0) * Units.MetersToFeet;
}
