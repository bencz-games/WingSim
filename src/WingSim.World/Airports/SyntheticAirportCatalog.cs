using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;

namespace WingSim.World.Airports;

/// <summary>
/// Catalog with the one synthetic aerodrome the simulator flies from until the global OurAirports database
/// (workstream W3, <c>Airports/Database</c>) implements the same interface: the synthesised code 4E layout on the
/// real site of São Paulo/Guarulhos runway 10L/28R (OurAirports: threshold 23.434059° S 46.482548° W, 074° true,
/// 3 700 × 45 m), where workstream W1 streams the real terrain around it. Its ident <c>XWSF</c> uses the
/// unallocated ICAO prefix X, so the synthetic layout is never mistaken for the real airport; its runway
/// designators follow the synthesised markings (true heading), not SBGR's magnetic 10L/28R.
/// </summary>
public sealed class SyntheticAirportCatalog : IAirportCatalog
{
    /// <summary>Ident of the synthetic field.</summary>
    public const string Ident = "XWSF";

    /// <summary>Field elevation without terrain data: SBGR 2 445 ft MSL + EGM2008 N (−3.15 m), m (WGS-84).</summary>
    public const double FieldElevation = 742.1;

    /// <summary>Threshold of the 074° runway (SBGR 10L), also the aerodrome reference point.</summary>
    public static readonly GeodeticPosition Reference = GeodeticPosition.FromDegrees(-23.434059, -46.482548, FieldElevation);

    /// <summary>True heading of the primary runway direction, degrees.</summary>
    public const double HeadingDeg = 74.0;

    private const double RunwayLength = 3700, RunwayWidth = 45;

    private readonly AirportInfo _airport;
    private readonly RunwayEndInfo[] _runways;
    private readonly Lazy<ParkingInfo[]> _parking;
    private readonly Lazy<AirportMarkerSet> _markers;

    public SyntheticAirportCatalog()
    {
        _airport = new AirportInfo(Ident, null, "WingSim Test Field (SBGR site)", "Guarulhos", "BR", Reference, AirportKind.MediumAirport,
            "America/Sao_Paulo");
        double heading = HeadingDeg * Math.PI / 180;
        var frame = new LocalTangentFrame(Reference);
        var far = Wgs84.EcefToGeodetic(frame.LocalToEcef(new Vec3d(Math.Sin(heading) * RunwayLength, Math.Cos(heading) * RunwayLength, 0)))
            with { Height = FieldElevation };
        string primary = RunwayEnd.DesignatorFor(heading), reciprocal = RunwayEnd.DesignatorFor(heading + Math.PI);
        _runways =
        [
            new RunwayEndInfo(primary, Reference, heading, RunwayLength, RunwayWidth, "ASP", true, 3.0, reciprocal),
            new RunwayEndInfo(reciprocal, far, heading + Math.PI, RunwayLength, RunwayWidth, "ASP", true, 3.0, primary),
        ];
        _parking = new(() => [.. AirportWorldFactory.Stands(AirportWorldFactory.Build(_airport, _runways).Layout)]);
        _markers = new(() => AirportMarkerSet.FromAirports([_airport]));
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

    /// <inheritdoc />
    public AirportMarkerSet Markers => _markers.Value;

    /// <inheritdoc />
    public AirportInfo MarkerInfo(int marker) => marker == 0 ? _airport : throw new ArgumentOutOfRangeException(nameof(marker));

    /// <inheritdoc />
    public int MarkerOf(string ident) => GetAirport(ident) is null ? -1 : 0;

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
