using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;

namespace WingSim.World.Airports;

/// <summary>
/// Catalog with the one synthetic aerodrome the simulator has flown from so far: a 3000 × 45 m runway 09/27 at
/// 600 m in the interior of São Paulo state, with the synthesised code 4E layout. It stands in for the global
/// OurAirports database (workstream W3, <c>Airports/Database</c>), which implements the same interface, and
/// stays available as a test field. Its ident <c>XWSF</c> uses the unallocated ICAO prefix X so it can never
/// collide with a real airport.
/// </summary>
public sealed class SyntheticAirportCatalog : IAirportCatalog
{
    /// <summary>Ident of the synthetic field.</summary>
    public const string Ident = "XWSF";

    /// <summary>Field elevation, m MSL.</summary>
    public const double FieldElevation = 600;

    /// <summary>Threshold of runway 09, also the aerodrome reference point.</summary>
    public static readonly GeodeticPosition Reference = GeodeticPosition.FromDegrees(-23.0, -47.0, FieldElevation);

    private const double RunwayLength = 3000, RunwayWidth = 45;

    private readonly AirportInfo _airport;
    private readonly RunwayEndInfo[] _runways;
    private readonly Lazy<ParkingInfo[]> _parking;

    public SyntheticAirportCatalog()
    {
        _airport = new AirportInfo(Ident, null, "WingSim Test Field", "Synthetic", "BR", Reference, AirportKind.MediumAirport,
            "America/Sao_Paulo");
        var frame = new LocalTangentFrame(Reference);
        var far = Wgs84.EcefToGeodetic(frame.LocalToEcef(new Vec3d(RunwayLength, 0, 0))) with { Height = FieldElevation };
        _runways =
        [
            new RunwayEndInfo("09", Reference, Math.PI / 2, RunwayLength, RunwayWidth, "ASP", true, 3.0, "27"),
            new RunwayEndInfo("27", far, 3 * Math.PI / 2, RunwayLength, RunwayWidth, "ASP", true, 3.0, "09"),
        ];
        _parking = new(() => [.. AirportWorldFactory.Stands(AirportWorldFactory.Build(_airport, _runways).Layout)]);
    }

    /// <inheritdoc />
    public IReadOnlyList<AirportInfo> Search(string text, int maxResults = 50)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (maxResults <= 0)
            return [];
        string q = text.Trim();
        if (q.Length == 0 || Matches(_airport, q))
            return [_airport];
        return [];
    }

    /// <inheritdoc />
    public AirportInfo? GetAirport(string ident) =>
        string.Equals(ident, Ident, StringComparison.OrdinalIgnoreCase) ? _airport : null;

    /// <inheritdoc />
    public IReadOnlyList<RunwayEndInfo> GetRunways(string ident) => GetAirport(ident) is null ? [] : _runways;

    /// <inheritdoc />
    public IReadOnlyList<ParkingInfo> GetParking(string ident) => GetAirport(ident) is null ? [] : _parking.Value;

    /// <summary>Case-insensitive match on ident, IATA code, name or city (substring), as a catalog search does.</summary>
    public static bool Matches(AirportInfo airport, string query)
    {
        ArgumentNullException.ThrowIfNull(airport);
        ArgumentNullException.ThrowIfNull(query);
        return airport.Ident.Contains(query, StringComparison.OrdinalIgnoreCase)
               || (airport.Iata?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false)
               || airport.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
               || airport.City.Contains(query, StringComparison.OrdinalIgnoreCase);
    }
}
