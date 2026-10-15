using System.Globalization;
using System.Text;
using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;
using WingSim.World.Airports.Osm;
using WingSim.World.Airports.Packages;
using WingSim.World.Terrain;

namespace WingSim.World.Airports.Database;

/// <summary>
/// The flight-setup menu's <see cref="IAirportCatalog"/> over the compiled OurAirports database: every airport
/// in the world, searched by ICAO, IATA, name or city (accent-insensitive: "sao paulo" finds São Paulo).
/// <para>
/// Runways, stands and the diagram come from the same <see cref="AirportLayout"/> the simulator draws and rolls
/// on (<see cref="AirportLayoutFactory"/>: OurAirports runways, the cached OpenStreetMap extract when there is
/// one), so a threshold or a stand picked in the menu is exactly where the aircraft appears. The catalog never
/// touches the network: an airport whose OSM data has not been downloaded yet gets the synthesised taxiways and
/// apron stands until the first flight there fetches it. Heights are metres above mean sea level, as
/// <see cref="IAirportCatalog"/> specifies; the world converts them with its geoid.
/// </para>
/// Thread-safe: searches scan a prebuilt, accent-folded key table (≈ 72 000 entries, a few ms); the layouts of
/// the last few airports asked for are kept.
/// </summary>
public sealed class AirportCatalog : IAirportCatalog
{
    /// <summary>Airports whose runways, stands and diagram stay cached (the menu asks for them repeatedly).</summary>
    private const int CachedLayouts = 8;

    private readonly AirportDatabase _db;
    private readonly OverpassClient? _osm;
    private readonly AirportPackageLibrary _packages;
    private readonly string[] _codes, _names;
    private readonly Lock _gate = new();
    private readonly List<(int Index, Details Details)> _recent = [];
    private int[]? _defaults;
    private readonly Lazy<AirportMarkerSet> _markers;

    /// <param name="db">The compiled OurAirports database.</param>
    /// <param name="osmCache">Reads the cached OSM extracts (never downloads); null = runways only, synthesised taxiways.</param>
    /// <param name="packages">Airport packages (<c>data/airports</c>) applied over the procedural layouts, as the world applies them.</param>
    public AirportCatalog(AirportDatabase db, OverpassClient? osmCache = null, AirportPackageLibrary? packages = null)
    {
        ArgumentNullException.ThrowIfNull(db);
        _db = db;
        _osm = osmCache;
        _packages = packages ?? AirportPackageLibrary.Empty;
        _markers = new Lazy<AirportMarkerSet>(() => AirportMarkerSet.FromDatabase(db), LazyThreadSafetyMode.ExecutionAndPublication);
        _codes = new string[db.Count];
        _names = new string[db.Count];
        for (int i = 0; i < db.Count; i++)
        {
            var a = db.GetAirport(i);
            _codes[i] = $" {a.Ident} {a.IcaoCode} {a.IataCode} {a.GpsCode} {a.LocalCode} ".ToUpperInvariant();
            _names[i] = Fold($"{a.Name} {a.Municipality}");
        }
    }

    /// <summary>The database the catalog reads (shared with the airport streamer).</summary>
    public AirportDatabase Database => _db;

    /// <summary>
    /// Airports matching <paramref name="text"/>: exact codes first, then code prefixes, then names and
    /// cities containing every word; larger airports and longer runways first. Heliports, balloon ports and
    /// closed airfields are not listed (nothing to take off from). Empty text: the largest airports.
    /// </summary>
    public IReadOnlyList<AirportInfo> Search(string text, int maxResults = 50)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (maxResults <= 0)
            return [];
        var query = text.Trim();
        if (query.Length == 0)
            return [.. Defaults().Take(maxResults).Select(Info)];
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
            if (!Listed(i))
                continue;
            hits.Add((rank * 10 + TypeRank(_db.TypeOf(i)), i));
        }
        return [.. hits.OrderBy(h => h.Rank).ThenByDescending(h => _db.LongestRunwayFt(h.Index)).Take(maxResults).Select(h => Info(h.Index))];
    }

    /// <inheritdoc />
    public AirportInfo? GetAirport(string ident)
    {
        ArgumentNullException.ThrowIfNull(ident);
        int index = _db.Find(ident);
        return index < 0 ? null : Info(index);
    }

    /// <summary>Both directions of every usable runway, the airport's main runway first (paved, precision, longest).</summary>
    public IReadOnlyList<RunwayEndInfo> GetRunways(string ident) => DetailsOf(ident)?.Runways ?? [];

    /// <summary>OSM parking positions with a reference (else the synthesised apron's stands), gates first.</summary>
    public IReadOnlyList<ParkingInfo> GetParking(string ident) => DetailsOf(ident)?.Parking ?? [];

    /// <inheritdoc />
    public IReadOnlyList<AirportDiagramPath> GetDiagram(string ident) => DetailsOf(ident)?.Diagram ?? [];

    /// <inheritdoc />
    public AirportMarkerSet Markers => _markers.Value;

    /// <inheritdoc />
    public AirportInfo MarkerInfo(int marker) => Info(marker);

    /// <inheritdoc />
    public int MarkerOf(string ident)
    {
        ArgumentNullException.ThrowIfNull(ident);
        return _db.Find(ident);
    }

    /// <inheritdoc />
    public IReadOnlyList<FrequencyEntry> GetFrequencies(string ident)
    {
        ArgumentNullException.ThrowIfNull(ident);
        int index = _db.Find(ident);
        return index < 0 ? [] : _db.GetFrequencies(index);
    }

    /// <summary>The layout the catalog describes an airport with (MSL heights, cached OSM), or null when unknown.</summary>
    public AirportLayout? GetLayout(string ident) => DetailsOf(ident)?.Layout;

    /// <summary>The catalog record of a database airport.</summary>
    public AirportInfo Info(int index)
    {
        var a = _db.GetAirport(index);
        return new AirportInfo(a.Code, a.IataCode.Length > 0 ? a.IataCode : null, a.Name, a.Municipality, a.Country, a.Reference,
            KindOf(a.Type));
    }

    private bool Listed(int index) =>
        _db.TypeOf(index) is not (AirportType.Heliport or AirportType.BalloonPort or AirportType.Closed) && _db.LongestRunwayFt(index) > 0;

    private int[] Defaults()
    {
        lock (_gate)
        {
            return _defaults ??= [.. Enumerable.Range(0, _db.Count)
                .Where(i => _db.TypeOf(i) == AirportType.LargeAirport)
                .OrderByDescending(_db.LongestRunwayFt)
                .Take(50)];
        }
    }

    private sealed record Details(AirportLayout? Layout, RunwayEndInfo[] Runways, ParkingInfo[] Parking, AirportDiagramPath[] Diagram);

    private Details? DetailsOf(string ident)
    {
        ArgumentNullException.ThrowIfNull(ident);
        int index = _db.Find(ident);
        if (index < 0)
            return null;
        lock (_gate)
        {
            for (int i = 0; i < _recent.Count; i++)
            {
                if (_recent[i].Index != index)
                    continue;
                var hit = _recent[i];
                _recent.RemoveAt(i);
                _recent.Add(hit);
                return hit.Details;
            }
        }
        var details = Describe(index);
        lock (_gate)
        {
            _recent.Add((index, details));
            if (_recent.Count > CachedLayouts)
                _recent.RemoveAt(0);
        }
        return details;
    }

    private Details Describe(int index)
    {
        var airport = _db.GetAirport(index);
        var runways = _db.GetRunways(index);
        if (!runways.Any(r => !r.Closed && !r.IsHelipad && r.Surface != RunwaySurface.Water))
            return new Details(null, [], [], []);
        var osm = _osm?.TryLoadCached(airport.Code);
        var layout = AirportLayoutFactory.Build(airport, runways, osm, ZeroGeoid.Instance, _packages.Find(airport.Code));
        return new Details(layout, [.. RunwayEnds(layout)], [.. Parking(layout)], [.. Diagram(layout)]);
    }

    // ---- Layout → catalog records -----------------------------------------------------------------------------

    /// <summary>
    /// Both directions of every runway of a layout, the main runway (paved, highest priority, longest) first and
    /// its primary direction before the reciprocal — unless only the reciprocal is used for take-off (one-way
    /// runways: Lukla departs on 24), so the first entry is always the default departure. Thresholds are the
    /// landing thresholds (displaced ones included) on the layout's surface.
    /// </summary>
    public static List<RunwayEndInfo> RunwayEnds(AirportLayout layout)
    {
        ArgumentNullException.ThrowIfNull(layout);
        var list = new List<RunwayEndInfo>(layout.Runways.Count * 2);
        foreach (var r in layout.Runways.OrderByDescending(r => r.Surface.IsPaved()).ThenByDescending(r => r.Priority).ThenByDescending(r => r.Runway.Length))
        {
            var start = layout.ThresholdOf(r);
            double heading = r.Runway.Heading, length = r.Runway.Length;
            var dir = PlanPoint.FromHeading(heading);
            var primary = End(layout, r, r.Primary, r.Reciprocal, start, dir, heading);
            var reciprocal = End(layout, r, r.Reciprocal, r.Primary, start + dir * length, dir * -1, heading + Math.PI);
            bool reciprocalFirst = !r.Primary.Departures && r.Reciprocal.Departures;
            list.Add(reciprocalFirst ? reciprocal : primary);
            list.Add(reciprocalFirst ? primary : reciprocal);
        }
        return list;

        static RunwayEndInfo End(AirportLayout layout, RunwayLayout r, RunwayEnd end, RunwayEnd other, PlanPoint from, PlanPoint dir, double heading)
        {
            double displaced = Math.Clamp(end.DisplacedThreshold, 0, r.Runway.Length * 0.9);
            var threshold = layout.PlanToGeodetic(from + dir * displaced);
            // The published approach angle: the airport package's, else the layout's (ILS/PAPI setting, 3° by default).
            return new RunwayEndInfo(end.Designator, threshold, MathUtil.Wrap2Pi(heading), r.Runway.Length - displaced, r.Runway.Width,
                SurfaceCode(r.Surface), r.Lighted, end.GlidePathDeg, other.Designator)
            {
                ThresholdCrossingHeight = end.ThresholdCrossingHeight,
                Departures = end.Departures,
                Arrivals = end.Arrivals,
            };
        }
    }

    /// <summary>
    /// The stands of a layout: OSM parking positions with a reference (one per reference; those within 80 m of
    /// an OSM gate are contact gates), else the stands painted on the synthesised aprons.
    /// </summary>
    public static List<ParkingInfo> Parking(AirportLayout layout)
    {
        ArgumentNullException.ThrowIfNull(layout);
        var stands = layout.Features.Stands;
        var gates = stands.Where(s => s.Kind == StandKind.Gate).Select(s => s.Position).ToList();
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var list = new List<ParkingInfo>();
        foreach (var s in stands)
        {
            if (s.Kind != StandKind.ParkingPosition || s.Ref.Length == 0 || !taken.Add(s.Ref))
                continue;
            bool gate = gates.Any(g => PlanPoint.Distance(g, s.Position) < 80);
            list.Add(new ParkingInfo(s.Ref, layout.PlanToGeodetic(s.Position), MathUtil.Wrap2Pi(s.Heading), gate ? ParkingKind.Gate : ParkingKind.Stand));
        }
        if (list.Count == 0)
            return AirportWorldFactory.Stands(layout);
        return [.. list.OrderBy(p => p.Kind).ThenBy(p => p.Name, StandNameComparer.Instance)];
    }

    /// <summary>Taxiway centre lines and apron outlines of a layout (OSM, or the synthesised ones).</summary>
    public static List<AirportDiagramPath> Diagram(AirportLayout layout)
    {
        ArgumentNullException.ThrowIfNull(layout);
        var list = new List<AirportDiagramPath>();
        GeodeticPosition[] Geo(IReadOnlyList<PlanPoint> points)
        {
            var g = new GeodeticPosition[points.Count];
            for (int i = 0; i < g.Length; i++)
                g[i] = Wgs84.EcefToGeodetic(layout.Frame.LocalToEcef(new Vec3d(points[i].East, points[i].North, 0)));
            return g;
        }
        foreach (var apron in layout.Features.Aprons)
            list.Add(new AirportDiagramPath(apron.Name, Geo(apron.Outer), 0, DiagramPathKind.Apron));
        foreach (var apron in layout.Aprons)
        {
            var along = PlanPoint.FromHeading(apron.Heading) * apron.Length;
            var depth = PlanPoint.RightOf(apron.Heading) * apron.Depth;
            list.Add(new AirportDiagramPath("", Geo([apron.Origin, apron.Origin + along, apron.Origin + along + depth, apron.Origin + depth]), 0, DiagramPathKind.Apron));
        }
        foreach (var t in layout.Features.Taxiways)
        {
            if (t.Kind == TaxiwayPathKind.LeadIn || t.Points.Length < 2)
                continue;
            list.Add(new AirportDiagramPath(t.Name, Geo(t.Points), t.Width, t.Kind == TaxiwayPathKind.Taxiway ? DiagramPathKind.Taxiway : DiagramPathKind.Taxilane));
        }
        foreach (var t in layout.Taxiways)
            list.Add(new AirportDiagramPath(t.Name, Geo([t.Start, t.End]), t.Width, DiagramPathKind.Taxiway));
        return list;
    }

    /// <summary>OurAirports-style surface code of a material.</summary>
    public static string SurfaceCode(PavementMaterial material) => material switch
    {
        PavementMaterial.Asphalt => "ASP",
        PavementMaterial.Concrete => "CON",
        PavementMaterial.Grass => "GRS",
        PavementMaterial.Gravel => "GVL",
        PavementMaterial.Water => "WATER",
        _ => "DIRT",
    };

    private static AirportKind KindOf(AirportType t) => t switch
    {
        AirportType.LargeAirport => AirportKind.LargeAirport,
        AirportType.MediumAirport => AirportKind.MediumAirport,
        AirportType.SmallAirport => AirportKind.SmallAirport,
        AirportType.Heliport => AirportKind.Heliport,
        AirportType.SeaplaneBase => AirportKind.SeaplaneBase,
        _ => AirportKind.Other,
    };

    private static int TypeRank(AirportType t) => t switch
    {
        AirportType.LargeAirport => 0,
        AirportType.MediumAirport => 1,
        AirportType.SmallAirport => 2,
        AirportType.SeaplaneBase => 3,
        _ => 4,
    };

    /// <summary>
    /// Upper case without diacritics ("São Paulo" → "SAO PAULO", "Zürich" → "ZURICH"). The runtime runs with
    /// invariant globalization (Directory.Build.props), where <see cref="string.Normalize()"/> does not decompose,
    /// so Latin letters are folded through a table (Latin-1 Supplement and Latin Extended-A, which cover the
    /// airport names that carry accents); combining marks of already-decomposed text are dropped.
    /// </summary>
    internal static string Fold(string s)
    {
        var b = new StringBuilder(s.Length);
        foreach (char c in s)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark)
                continue;
            int k = Accented.IndexOf(c, StringComparison.Ordinal);
            if (k >= 0)
                b.Append(Plain[k]);
            else if (c == 'ß')
                b.Append("SS");
            else if (c is 'Æ' or 'æ')
                b.Append("AE");
            else if (c is 'Œ' or 'œ')
                b.Append("OE");
            else
                b.Append(char.ToUpperInvariant(c));
        }
        return b.ToString();
    }

    private const string Accented =
        "ÀÁÂÃÄÅàáâãäåĀāĂăĄąÇçĆćĈĉĊċČčĎďĐđÈÉÊËèéêëĒēĔĕĖėĘęĚěĜĝĞğĠġĢģĤĥĦħÌÍÎÏìíîïĨĩĪīĬĭĮįİıĴĵĶķĹĺĻļĽľĿŀŁłÑñŃńŅņŇňÒÓÔÕÖØòóôõöøŌōŎŏŐőŔŕŖŗŘřŚśŜŝŞşŠšŢţŤťŦŧÙÚÛÜùúûüŨũŪūŬŭŮůŰűŲųŴŵÝýÿŶŷŸŹźŻżŽžÐðÞþ";

    private const string Plain =
        "AAAAAAAAAAAAAAAAAACCCCCCCCCCDDDDEEEEEEEEEEEEEEEEEEGGGGGGGGHHHHIIIIIIIIIIIIIIIIIIJJKKLLLLLLLLLLNNNNNNNNOOOOOOOOOOOOOOOOOORRRRRRSSSSSSSSTTTTTTUUUUUUUUUUUUUUUUUUUUWWYYYYYYZZZZZZDDTT";

    /// <summary>Stand references in natural order ("2" before "10", "A9" before "A10").</summary>
    private sealed class StandNameComparer : IComparer<string>
    {
        public static readonly StandNameComparer Instance = new();

        public int Compare(string? x, string? y)
        {
            if (x is null || y is null)
                return string.CompareOrdinal(x, y);
            int i = 0, j = 0;
            while (i < x.Length && j < y.Length)
            {
                if (char.IsDigit(x[i]) && char.IsDigit(y[j]))
                {
                    int si = i, sj = j;
                    while (i < x.Length && char.IsDigit(x[i])) i++;
                    while (j < y.Length && char.IsDigit(y[j])) j++;
                    var a = x.AsSpan(si, i - si).TrimStart('0');
                    var b = y.AsSpan(sj, j - sj).TrimStart('0');
                    int c = a.Length != b.Length ? a.Length.CompareTo(b.Length) : a.SequenceCompareTo(b);
                    if (c != 0)
                        return c;
                    continue;
                }
                int d = char.ToUpperInvariant(x[i]).CompareTo(char.ToUpperInvariant(y[j]));
                if (d != 0)
                    return d;
                i++;
                j++;
            }
            return (x.Length - i).CompareTo(y.Length - j);
        }
    }
}
