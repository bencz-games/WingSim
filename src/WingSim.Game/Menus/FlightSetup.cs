using WingSim.Core.Geodesy;
using WingSim.Core.Units;
using WingSim.Environment.Celestial;
using WingSim.Environment.Weather;
using WingSim.World.Airports;

namespace WingSim.Game.Menus;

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
/// reads it when the user presses Fly.
/// </summary>
public sealed class FlightSetup
{
    public string AircraftId { get; set; } = "b737-max8";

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

    public AirportInfo Airport { get; set; } = null!;
    public IReadOnlyList<RunwayEndInfo> Runways { get; set; } = [];
    public IReadOnlyList<ParkingInfo> ParkingSpots { get; set; } = [];

    /// <summary>Taxiways and aprons of the airport for the diagram (empty when the catalog has none).</summary>
    public IReadOnlyList<AirportDiagramPath> Diagram { get; set; } = [];

    /// <summary>Runway end for runway, approach and cruise starts (approach and cruise fly its heading).</summary>
    public string RunwayDesignator { get; set; } = "";

    public string? ParkingName { get; set; }

    /// <summary>Take-off flap setting for a runway start (detent name, e.g. "15"); null = the performance calculator's choice.</summary>
    public string? TakeoffFlaps { get; set; }
    public StartKind Start { get; set; } = StartKind.Runway;

    /// <summary>Approach start: distance from the threshold, NM.</summary>
    public double ApproachDistanceNm { get; set; } = 10;

    /// <summary>Approach start: glide path angle, degrees (null = the runway's published angle or 3°).</summary>
    public double? GlidePathDeg { get; set; }

    /// <summary>Cruise start: altitude MSL, ft (null = the package's cruise condition).</summary>
    public double? CruiseAltitudeFt { get; set; }

    /// <summary>Session start, UTC.</summary>
    public DateTime Utc { get; set; } = DateTime.UtcNow;

    public string? WeatherPresetId { get; set; } = "few-clouds";
    public WeatherScenario Weather { get; set; } = WeatherScenario.Standard;

    /// <summary>The weather was edited after picking the preset.</summary>
    public bool WeatherCustomised { get; set; }

    /// <summary>
    /// The global model behind real weather (research 14 B1): GFS or ECMWF, whose 4D field each aircraft samples at its
    /// own position, or none (<see cref="WingSim.Environment.Weather.Field.WeatherFieldSource.Scenario"/>: the METAR
    /// column only).
    /// </summary>
    public WingSim.Environment.Weather.Field.WeatherFieldSource WeatherModel { get; set; } = WingSim.Environment.Weather.Field.WeatherFieldSource.Gfs;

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

    /// <summary>Selects an airport and its first (longest-listed) runway and first stand.</summary>
    public void SetAirport(IAirportCatalog catalog, AirportInfo airport)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        Airport = airport ?? throw new ArgumentNullException(nameof(airport));
        Runways = catalog.GetRunways(airport.Ident);
        ParkingSpots = catalog.GetParking(airport.Ident);
        Diagram = catalog.GetDiagram(airport.Ident);
        if (Runway is not { } r || !string.Equals(r.Designator, RunwayDesignator, StringComparison.OrdinalIgnoreCase))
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

    public DateTime Local => Utc + UtcOffset;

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
