using System.Globalization;
using System.Text;
using WingSim.Core.Geodesy;
using WingSim.Core.Units;
using WingSim.World.Airports.Osm;

namespace WingSim.World.Airports.Database;

/// <summary>An airport as a flight-setup menu lists it.</summary>
public sealed record AirportSummary(string Icao, string Iata, string Name, string Municipality, string Country, AirportType Type,
    double LatitudeDeg, double LongitudeDeg, double ElevationFt);

/// <summary>One runway direction as a flight-setup menu lists it (metres, true heading in degrees).</summary>
public sealed record RunwaySummary(string Designator, double LengthM, double WidthM, RunwaySurface Surface, bool Lighted, double HeadingDegT,
    double DisplacedThresholdM, bool Ils);

/// <summary>A stand or gate from OpenStreetMap (true heading the aircraft parks on, degrees).</summary>
public sealed record ParkingSummary(string Ref, StandKind Kind, double LatitudeDeg, double LongitudeDeg, double HeadingDegT);

/// <summary>
/// Read-only queries for menus (the shape of the UI workstream's <c>IAirportCatalog</c>: <see cref="Search"/>,
/// <see cref="GetRunways"/>, <see cref="GetParking"/>), over the compiled OurAirports database. Parking comes
/// from the cached OSM extract of an airport (no network access here: an airport never loaded has none yet).
/// Thread-safe after construction; searches scan a prebuilt, accent-folded key table (≈ 72 000 entries, ~2 ms).
/// </summary>
public sealed class AirportCatalog
{
    private readonly AirportDatabase _db;
    private readonly OverpassClient? _osm;
    private readonly string[] _codes, _names;

    public AirportCatalog(AirportDatabase db, OverpassClient? osmCache = null)
    {
        _db = db;
        _osm = osmCache;
        _codes = new string[db.Count];
        _names = new string[db.Count];
        for (int i = 0; i < db.Count; i++)
        {
            var a = db.GetAirport(i);
            _codes[i] = $" {a.Ident} {a.IcaoCode} {a.IataCode} {a.GpsCode} {a.LocalCode} ".ToUpperInvariant();
            _names[i] = Fold($"{a.Name} {a.Municipality}");
        }
    }

    /// <summary>
    /// Airports matching <paramref name="text"/>: exact codes first, then code prefixes, then names and
    /// cities containing every word; airfields before heliports, larger airports first.
    /// </summary>
    public IReadOnlyList<AirportSummary> Search(string text, int limit = 50)
    {
        var query = text.Trim();
        if (query.Length == 0)
            return [];
        string code = " " + query.ToUpperInvariant();
        var words = Fold(query).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var hits = new List<(int Rank, int Index)>();
        for (int i = 0; i < _codes.Length; i++)
        {
            int rank;
            if (_codes[i].Contains(code + " ", StringComparison.Ordinal)) rank = 0;
            else if (_codes[i].Contains(code, StringComparison.Ordinal)) rank = 1;
            else if (words.Length > 0 && words.All(w => _names[i].Contains(w, StringComparison.Ordinal))) rank = 2;
            else continue;
            hits.Add((rank * 10 + TypeRank(_db.TypeOf(i)), i));
        }
        return hits.OrderBy(h => h.Rank).ThenByDescending(h => _db.LongestRunwayFt(h.Index)).Take(limit).Select(h => Summary(h.Index)).ToList();
    }

    /// <summary>Runway directions of an airport (both ends of every open, non-helipad runway); empty when unknown.</summary>
    public IReadOnlyList<RunwaySummary> GetRunways(string icao)
    {
        int index = _db.Find(icao);
        if (index < 0)
            return [];
        var airport = _db.GetAirport(index);
        var list = new List<RunwaySummary>();
        foreach (var r in _db.GetRunways(index))
        {
            if (r.Closed || r.IsHelipad)
                continue;
            double heading = HeadingOf(r.Le, r.He, airport);
            foreach (var (end, h) in new[] { (r.Le, heading), (r.He, double.IsNaN(heading) ? double.NaN : (heading + 180) % 360) })
            {
                if (end.Ident.Length == 0)
                    continue;
                list.Add(new RunwaySummary(end.Ident, r.LengthM, r.WidthM, r.Surface, r.Lighted, h,
                    end.DisplacedThresholdFt * Units.FeetToMeters, end.Ils));
            }
        }
        return list;
    }

    /// <summary>Stands and gates of an airport from its cached OSM extract (empty when none is cached).</summary>
    public IReadOnlyList<ParkingSummary> GetParking(string icao)
    {
        int index = _db.Find(icao);
        if (index < 0 || _osm is null)
            return [];
        var airport = _db.GetAirport(index);
        var osm = _osm.TryLoadCached(airport.Code);
        if (osm is null)
            return [];
        var frame = new LocalTangentFrame(airport.Reference with { Height = 0 });
        var data = OsmAirportExtractor.Extract(osm, frame, 23, buildingRadius: 3000);
        var list = new List<ParkingSummary>();
        foreach (var s in data.Features.Stands)
        {
            if (s.Ref.Length == 0)
                continue;
            var geo = Wgs84.EcefToGeodetic(frame.LocalToEcef(new Core.Mathematics.Vec3d(s.Position.East, s.Position.North, 0)));
            list.Add(new ParkingSummary(s.Ref, s.Kind, geo.LatitudeDegrees, geo.LongitudeDegrees, s.Heading * 180 / Math.PI));
        }
        return list.OrderBy(p => p.Kind).ThenBy(p => p.Ref, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private AirportSummary Summary(int index)
    {
        var a = _db.GetAirport(index);
        return new AirportSummary(a.Code, a.IataCode, a.Name, a.Municipality, a.Country, a.Type, a.LatitudeDeg, a.LongitudeDeg, a.ElevationFt);
    }

    private static int TypeRank(AirportType t) => t switch
    {
        AirportType.LargeAirport => 0,
        AirportType.MediumAirport => 1,
        AirportType.SmallAirport => 2,
        AirportType.SeaplaneBase => 3,
        _ => 4,
    };

    private static double HeadingOf(RunwayEndEntry le, RunwayEndEntry he, AirportEntry airport)
    {
        if (le.HasPosition && he.HasPosition)
        {
            var frame = new LocalTangentFrame(GeodeticPosition.FromDegrees(le.LatitudeDeg, le.LongitudeDeg, 0));
            var b = PlanPoint.FromGeodetic(frame, GeodeticPosition.FromDegrees(he.LatitudeDeg, he.LongitudeDeg, 0));
            return PlanPoint.Heading(default, b) * 180 / Math.PI;
        }
        if (!double.IsNaN(le.HeadingDegT))
            return le.HeadingDegT;
        int n = new RunwayEnd(le.Ident).Number;
        double variation = double.IsNaN(airport.MagneticVariationDeg) ? 0 : airport.MagneticVariationDeg;
        return n > 0 ? ((n * 10 + variation) % 360 + 360) % 360 : double.NaN;
    }

    /// <summary>Upper case without diacritics ("São Paulo" → "SAO PAULO").</summary>
    private static string Fold(string s)
    {
        var d = s.Normalize(NormalizationForm.FormD);
        var b = new StringBuilder(d.Length);
        foreach (char c in d)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                b.Append(char.ToUpperInvariant(c));
        }
        return b.ToString();
    }
}
