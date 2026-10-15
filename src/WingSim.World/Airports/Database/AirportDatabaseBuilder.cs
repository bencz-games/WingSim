using System.Globalization;
using System.Text.RegularExpressions;

namespace WingSim.World.Airports.Database;

/// <summary>
/// Compiles the OurAirports CSV files (https://davidmegginson.github.io/ourairports-data/, public domain)
/// into an <see cref="AirportDatabase"/>:
/// <list type="bullet">
/// <item><c>airports.csv</c>: every facility except closed ones and balloon ports;</item>
/// <item><c>runways.csv</c>: runway ends (position, elevation, true heading, displaced threshold), length,
/// width, surface, lighting, closed flag;</item>
/// <item><c>navaids.csv</c> (optional): magnetic variation per airport, from its own navaids or the nearest one;</item>
/// <item><c>airport-frequencies.csv</c> (optional): every published frequency of an airport (ATIS, delivery, ground,
/// tower, approach, ILS…), kept for the flight setup's airport panel; ILS frequencies naming a runway ("ILS RWY 10L",
/// "RWY 28L - IBC") also mark that runway end as a precision approach. OurAirports has no ILS table, so this is the only
/// published hint; the layout falls back to a plausibility rule elsewhere (<see cref="AirportLayoutFactory"/>).</item>
/// </list>
/// </summary>
public static partial class AirportDatabaseBuilder
{
    /// <summary>Builds the database from the four CSV files (the last two may be null).</summary>
    public static AirportDatabase Build(TextReader airports, TextReader runways, TextReader? navaids, TextReader? frequencies, DateTime? builtUtc = null)
    {
        var pool = new StringPool();
        var rows = new List<AirportDatabase.AirportRow>();
        var byId = new Dictionary<string, int>(StringComparer.Ordinal);
        var byIdent = new Dictionary<string, int>(StringComparer.Ordinal);

        var csv = new CsvReader(airports);
        int cId = csv.Column("id"), cIdent = csv.Column("ident"), cType = csv.Column("type"), cName = csv.Column("name");
        int cLat = csv.Column("latitude_deg"), cLon = csv.Column("longitude_deg"), cElev = csv.Column("elevation_ft");
        int cCountry = csv.Column("iso_country"), cRegion = csv.Column("iso_region"), cMuni = csv.Column("municipality");
        int cSched = csv.Column("scheduled_service"), cIcao = csv.Column("icao_code"), cIata = csv.Column("iata_code");
        int cGps = csv.Column("gps_code"), cLocal = csv.Column("local_code");
        while (csv.Read())
        {
            var type = OurAirportsVocabulary.ParseType(csv.Get(cType));
            if (type is AirportType.Closed or AirportType.BalloonPort)
                continue;
            double lat = csv.GetDouble(cLat), lon = csv.GetDouble(cLon);
            if (double.IsNaN(lat) || double.IsNaN(lon))
                continue;
            byId[csv.Get(cId)] = rows.Count;
            byIdent[csv.Get(cIdent)] = rows.Count;
            rows.Add(new AirportDatabase.AirportRow
            {
                LatE7 = AirportDatabase.ToE7(lat),
                LonE7 = AirportDatabase.ToE7(lon),
                ElevationFt = (float)csv.GetDouble(cElev),
                Type = (byte)type,
                Flags = (byte)(csv.Get(cSched) == "yes" ? 1 : 0),
                Ident = pool.Add(csv.Get(cIdent)),
                Name = pool.Add(csv.Get(cName)),
                Country = pool.Add(csv.Get(cCountry)),
                Region = pool.Add(csv.Get(cRegion)),
                Municipality = pool.Add(csv.Get(cMuni)),
                Icao = pool.Add(csv.Get(cIcao)),
                Iata = pool.Add(csv.Get(cIata)),
                Gps = pool.Add(csv.Get(cGps)),
                Local = pool.Add(csv.Get(cLocal)),
                MagneticVariation = float.NaN,
            });
        }

        // Frequencies per airport, and the ILS hints they carry: (airport row, runway ident) pairs.
        var frequencyRows = frequencies is null ? [] : ReadFrequencies(frequencies, byId, byIdent, pool);
        var ils = ReadIls(frequencyRows, pool);

        // Runways grouped per airport, in file order.
        var perAirport = new List<AirportDatabase.RunwayRow>[rows.Count];
        csv = new CsvReader(runways);
        int rAirport = csv.Column("airport_ref"), rIdent = csv.Column("airport_ident"), rLength = csv.Column("length_ft"), rWidth = csv.Column("width_ft");
        int rSurface = csv.Column("surface"), rLighted = csv.Column("lighted"), rClosed = csv.Column("closed");
        while (csv.Read())
        {
            if (!byId.TryGetValue(csv.Get(rAirport), out int a) && !byIdent.TryGetValue(csv.Get(rIdent), out a))
                continue;
            string surface = csv.Get(rSurface).Trim();
            var le = ReadEnd(csv, "le_", a, ils);
            var he = ReadEnd(csv, "he_", a, ils);
            le.Ident = pool.Add(EndIdent(csv, "le_"));
            he.Ident = pool.Add(EndIdent(csv, "he_"));
            var row = new AirportDatabase.RunwayRow
            {
                LengthFt = (float)csv.GetDouble(rLength),
                WidthFt = (float)csv.GetDouble(rWidth),
                SurfaceCode = pool.Add(surface),
                Surface = (byte)OurAirportsVocabulary.ParseSurface(surface),
                Flags = (byte)((csv.Get(rLighted) == "1" ? 1 : 0) | (csv.Get(rClosed) == "1" ? 2 : 0)),
                Le = le,
                He = he,
            };
            (perAirport[a] ??= []).Add(row);
        }

        var perAirportFrequencies = new List<AirportDatabase.FrequencyRow>[rows.Count];
        foreach (var (airport, row) in frequencyRows)
        {
            if (row.KHz > 0)
                (perAirportFrequencies[airport] ??= []).Add(row);
        }

        var runwayRows = new List<AirportDatabase.RunwayRow>();
        var frequencyList = new List<AirportDatabase.FrequencyRow>(frequencyRows.Count);
        for (int i = 0; i < rows.Count; i++)
        {
            var a = rows[i];
            a.FirstRunway = runwayRows.Count;
            a.RunwayCount = (ushort)(perAirport[i]?.Count ?? 0);
            if (perAirport[i] is { } list)
                runwayRows.AddRange(list);
            a.FirstFrequency = frequencyList.Count;
            a.FrequencyCount = (ushort)Math.Min(perAirportFrequencies[i]?.Count ?? 0, ushort.MaxValue);
            if (perAirportFrequencies[i] is { } f)
                frequencyList.AddRange(f.Take(a.FrequencyCount));
            rows[i] = a;
        }

        if (navaids is not null)
            AssignMagneticVariation(navaids, rows, byIdent);
        return AirportDatabase.Create(pool, rows, runwayRows, frequencyList, builtUtc ?? DateTime.UtcNow);
    }

    /// <summary>The frequency list's rows of known airports, in file order: (airport row, frequency; 0 kHz when none is given).</summary>
    private static List<(int Airport, AirportDatabase.FrequencyRow Row)> ReadFrequencies(TextReader frequencies, Dictionary<string, int> byId,
        Dictionary<string, int> byIdent, StringPool pool)
    {
        var rows = new List<(int, AirportDatabase.FrequencyRow)>();
        var csv = new CsvReader(frequencies);
        int cRef = csv.Column("airport_ref"), cIdent = csv.Column("airport_ident"), cType = csv.Column("type"), cDesc = csv.Column("description");
        int cMhz = csv.Column("frequency_mhz");
        while (csv.Read())
        {
            if (!byId.TryGetValue(csv.Get(cRef), out int a) && !byIdent.TryGetValue(csv.Get(cIdent), out a))
                continue;
            double mhz = csv.GetDouble(cMhz);
            rows.Add((a, new AirportDatabase.FrequencyRow
            {
                Type = pool.Add(csv.Get(cType).Trim().ToUpperInvariant()),
                Description = pool.Add(csv.Get(cDesc).Trim()),
                KHz = mhz > 0 ? (int)Math.Round(mhz * 1000) : 0,
            }));
        }
        return rows;
    }

    /// <summary>Builds from a directory holding the CSV files under their OurAirports names.</summary>
    public static AirportDatabase BuildFromDirectory(string directory)
    {
        StreamReader? Open(string name)
        {
            var path = Path.Combine(directory, name);
            return File.Exists(path) ? new StreamReader(path) : null;
        }
        using var airports = Open("airports.csv") ?? throw new FileNotFoundException("airports.csv missing", Path.Combine(directory, "airports.csv"));
        using var runways = Open("runways.csv") ?? throw new FileNotFoundException("runways.csv missing", Path.Combine(directory, "runways.csv"));
        using var navaids = Open("navaids.csv");
        using var frequencies = Open("airport-frequencies.csv");
        return Build(airports, runways, navaids, frequencies);
    }

    private static string EndIdent(CsvReader csv, string prefix) => csv.Get(prefix + "ident").Trim().ToUpperInvariant();

    private static AirportDatabase.RunwayEndRow ReadEnd(CsvReader csv, string prefix, int airport, HashSet<(int, string)> ils)
    {
        double displaced = csv.GetDouble(csv.Column(prefix + "displaced_threshold_ft"));
        string ident = EndIdent(csv, prefix);
        return new AirportDatabase.RunwayEndRow
        {
            LatE7 = AirportDatabase.ToE7(csv.GetDouble(csv.Column(prefix + "latitude_deg"))),
            LonE7 = AirportDatabase.ToE7(csv.GetDouble(csv.Column(prefix + "longitude_deg"))),
            ElevationFt = (float)csv.GetDouble(csv.Column(prefix + "elevation_ft")),
            HeadingT = (float)csv.GetDouble(csv.Column(prefix + "heading_degT")),
            DisplacedFt = double.IsNaN(displaced) ? 0 : (float)Math.Max(0, displaced),
            Flags = (byte)(ident.Length > 0 && ils.Contains((airport, NormaliseIdent(ident))) ? 1 : 0),
        };
    }

    /// <summary>"7" → "07", "07l" → "07L": the form runway idents take in runways.csv.</summary>
    public static string NormaliseIdent(string ident)
    {
        var s = ident.Trim().ToUpperInvariant();
        int digits = 0;
        while (digits < s.Length && char.IsDigit(s[digits]))
            digits++;
        return digits == 1 ? "0" + s : s;
    }

    /// <summary>
    /// Runway idents named by ILS/localizer entries of the frequency list. The type or the description must
    /// mention ILS or LOC; every runway-like token (1–36 with an optional L/C/R) in them counts.
    /// </summary>
    private static HashSet<(int, string)> ReadIls(List<(int Airport, AirportDatabase.FrequencyRow Row)> frequencies, StringPool pool)
    {
        var set = new HashSet<(int, string)>();
        foreach (var (a, row) in frequencies)
        {
            string text = (pool[row.Type] + " " + pool[row.Description]).ToUpperInvariant();
            if (!IlsWord().IsMatch(text))
                continue;
            foreach (Match m in RunwayToken().Matches(text))
            {
                int n = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                if (n is >= 1 and <= 36)
                    set.Add((a, n.ToString("00", CultureInfo.InvariantCulture) + m.Groups[2].Value));
            }
        }
        return set;
    }

    [GeneratedRegex(@"\b(ILS|LOC|LLZ|LOCALI[SZ]ER)\b")]
    private static partial Regex IlsWord();

    [GeneratedRegex(@"(?<![\d.])(\d{1,2})([LCR]?)(?![\d.])")]
    private static partial Regex RunwayToken();

    /// <summary>
    /// Magnetic variation per airport: the mean over the navaids associated with it, else the nearest navaid
    /// within 300 km (variation changes by well under 1° over that distance away from the poles).
    /// </summary>
    private static void AssignMagneticVariation(TextReader navaids, List<AirportDatabase.AirportRow> rows, Dictionary<string, int> byIdent)
    {
        var csv = new CsvReader(navaids);
        int cLat = csv.Column("latitude_deg"), cLon = csv.Column("longitude_deg"), cVar = csv.Column("magnetic_variation_deg");
        int cAssoc = csv.Column("associated_airport");
        var sum = new Dictionary<int, (double Sum, int Count)>();
        var points = new List<(double Lat, double Lon, double Var)>();
        while (csv.Read())
        {
            double v = csv.GetDouble(cVar), lat = csv.GetDouble(cLat), lon = csv.GetDouble(cLon);
            if (double.IsNaN(v) || double.IsNaN(lat) || double.IsNaN(lon))
                continue;
            points.Add((lat, lon, v));
            if (byIdent.TryGetValue(csv.Get(cAssoc), out int a))
            {
                var (s, n) = sum.GetValueOrDefault(a);
                sum[a] = (s + v, n + 1);
            }
        }
        // 2° buckets for the nearest-navaid search.
        var buckets = new Dictionary<(int, int), List<int>>();
        for (int i = 0; i < points.Count; i++)
        {
            var key = ((int)Math.Floor(points[i].Lat / 2), (int)Math.Floor(points[i].Lon / 2));
            if (!buckets.TryGetValue(key, out var list))
                buckets[key] = list = [];
            list.Add(i);
        }
        for (int a = 0; a < rows.Count; a++)
        {
            var row = rows[a];
            if (sum.TryGetValue(a, out var s))
            {
                row.MagneticVariation = (float)(s.Sum / s.Count);
            }
            else
            {
                double lat = row.LatE7 / 1e7, lon = row.LonE7 / 1e7;
                int bLat = (int)Math.Floor(lat / 2), bLon = (int)Math.Floor(lon / 2);
                double best = 300_000;
                for (int dy = -2; dy <= 2; dy++)
                {
                    for (int dx = -2; dx <= 2; dx++)
                    {
                        if (!buckets.TryGetValue((bLat + dy, bLon + dx), out var list))
                            continue;
                        foreach (int i in list)
                        {
                            double d = AirportDatabase.Distance(lat, lon, points[i].Lat, points[i].Lon);
                            if (d < best)
                            {
                                best = d;
                                row.MagneticVariation = (float)points[i].Var;
                            }
                        }
                    }
                }
            }
            rows[a] = row;
        }
    }
}
