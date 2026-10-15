using System.IO.Compression;
using System.Text;

namespace WingSim.World.Airports.Database;

/// <summary>
/// Every airport in the world (OurAirports, public domain) as a compact, read-only index: airports and
/// runways in flat arrays, a 1° × 1° spatial grid (the airports are stored sorted by grid cell, so a cell is
/// a contiguous range) and sorted code tables for ICAO/ident/GPS-code and IATA lookups.
/// <para>
/// The binary file (<c>airports-v2.wsad</c>, GZip-compressed, ~4 MB) is compiled from the CSV files by
/// <see cref="AirportDatabaseBuilder"/> and cached in the user data directory (<see cref="AirportDataStore"/>);
/// it is never committed. Format: magic "WSAD", version, string pool, airports, runways, frequencies, grid, code tables
/// (see <see cref="Write"/>). Lookups allocate only the records they return. Version 2 adds each airport's frequencies.
/// </para>
/// </summary>
public sealed class AirportDatabase
{
    /// <summary>Version of the binary format (2: the airports' frequencies).</summary>
    public const int FormatVersion = 2;
    private const int Unknown = int.MinValue;
    private const double E7 = 1e7;
    private const int GridColumns = 360, GridRows = 180;

    private readonly string[] _strings;
    private readonly AirportRow[] _airports;
    private readonly RunwayRow[] _runways;
    private readonly FrequencyRow[] _frequencies;
    private readonly int[] _cellStart;          // GridRows·GridColumns + 1 entries
    private readonly CodeEntry[] _codes;        // ident, ICAO code, GPS code
    private readonly CodeEntry[] _iata;

    private AirportDatabase(string[] strings, AirportRow[] airports, RunwayRow[] runways, FrequencyRow[] frequencies, int[] cellStart, CodeEntry[] codes,
        CodeEntry[] iata, DateTime built)
    {
        _strings = strings;
        _airports = airports;
        _runways = runways;
        _frequencies = frequencies;
        _cellStart = cellStart;
        _codes = codes;
        _iata = iata;
        BuiltUtc = built;
    }

    /// <summary>Number of airports (heliports, seaplane bases included; closed ones excluded).</summary>
    public int Count => _airports.Length;

    public int RunwayCount => _runways.Length;

    /// <summary>When the database was compiled.</summary>
    public DateTime BuiltUtc { get; }

    /// <summary>The airport at <paramref name="index"/> (0 … <see cref="Count"/> − 1).</summary>
    public AirportEntry GetAirport(int index)
    {
        ref readonly var a = ref _airports[index];
        return new AirportEntry(index, _strings[a.Ident], (AirportType)a.Type, _strings[a.Name], Deg(a.LatE7), Deg(a.LonE7), a.ElevationFt,
            _strings[a.Country], _strings[a.Region], _strings[a.Municipality], (a.Flags & 1) != 0, _strings[a.Icao], _strings[a.Iata],
            _strings[a.Gps], _strings[a.Local], a.MagneticVariation);
    }

    /// <summary>Latitude and longitude of an airport's reference point, degrees (no allocation).</summary>
    public (double LatitudeDeg, double LongitudeDeg) PositionOf(int index) => (Deg(_airports[index].LatE7), Deg(_airports[index].LonE7));

    public AirportType TypeOf(int index) => (AirportType)_airports[index].Type;

    /// <summary>The runways of an airport.</summary>
    public IReadOnlyList<RunwayEntry> GetRunways(int airport)
    {
        ref readonly var a = ref _airports[airport];
        var list = new RunwayEntry[a.RunwayCount];
        for (int i = 0; i < a.RunwayCount; i++)
        {
            ref readonly var r = ref _runways[a.FirstRunway + i];
            list[i] = new RunwayEntry(r.LengthFt, r.WidthFt, _strings[r.SurfaceCode], (RunwaySurface)r.Surface, (r.Flags & 1) != 0, (r.Flags & 2) != 0,
                End(r.Le), End(r.He));
        }
        return list;
    }

    /// <summary>Number of runways of an airport.</summary>
    public int RunwayCountOf(int airport) => _airports[airport].RunwayCount;

    /// <summary>The published frequencies of an airport (ATIS, delivery, ground, tower, approach, ILS…), in the source's order.</summary>
    public IReadOnlyList<FrequencyEntry> GetFrequencies(int airport)
    {
        ref readonly var a = ref _airports[airport];
        var list = new FrequencyEntry[a.FrequencyCount];
        for (int i = 0; i < list.Length; i++)
        {
            ref readonly var f = ref _frequencies[a.FirstFrequency + i];
            list[i] = new FrequencyEntry(_strings[f.Type], _strings[f.Description], f.KHz / 1000.0);
        }
        return list;
    }

    /// <summary>
    /// True when the airport has an open runway with a paved (or paved-like) surface: what separates an airfield from a
    /// grass strip on the map.
    /// </summary>
    public bool HasPavedRunway(int airport)
    {
        ref readonly var a = ref _airports[airport];
        for (int i = 0; i < a.RunwayCount; i++)
        {
            ref readonly var r = ref _runways[a.FirstRunway + i];
            var surface = (RunwaySurface)r.Surface;
            bool closed = (r.Flags & 2) != 0, lighted = (r.Flags & 1) != 0;
            if (!closed && (surface is RunwaySurface.Asphalt or RunwaySurface.Concrete or RunwaySurface.Other || (surface == RunwaySurface.Unknown && lighted)))
                return true;
        }
        return false;
    }

    /// <summary>True when the airport has scheduled airline service (OurAirports <c>scheduled_service</c>).</summary>
    public bool HasScheduledService(int airport) => (_airports[airport].Flags & 1) != 0;

    /// <summary>The ICAO location indicator when published, else the GPS code, else the OurAirports ident (<see cref="AirportEntry.Code"/>, without allocating).</summary>
    public string CodeOf(int airport)
    {
        ref readonly var a = ref _airports[airport];
        string icao = _strings[a.Icao], gps = _strings[a.Gps];
        return icao.Length == 4 ? icao : gps.Length == 4 ? gps : _strings[a.Ident];
    }

    /// <summary>The airport's name (no allocation).</summary>
    public string NameOf(int airport) => _strings[_airports[airport].Name];

    /// <summary>The airport's elevation, ft MSL (NaN when unknown).</summary>
    public double ElevationFtOf(int airport) => _airports[airport].ElevationFt;

    /// <summary>Length of the longest runway of an airport, ft (0 without runways).</summary>
    public double LongestRunwayFt(int airport)
    {
        ref readonly var a = ref _airports[airport];
        double longest = 0;
        for (int i = 0; i < a.RunwayCount; i++)
            longest = Math.Max(longest, _runways[a.FirstRunway + i].LengthFt);
        return longest;
    }

    /// <summary>True when any runway of the airport is lighted.</summary>
    public bool IsLighted(int airport)
    {
        ref readonly var a = ref _airports[airport];
        for (int i = 0; i < a.RunwayCount; i++)
        {
            if ((_runways[a.FirstRunway + i].Flags & 3) == 1)
                return true;
        }
        return false;
    }

    /// <summary>
    /// Finds an airport by ICAO location indicator, OurAirports ident, GPS code or IATA code (case
    /// insensitive; ICAO-style codes are tried first). Returns −1 when unknown.
    /// </summary>
    public int Find(string code)
    {
        var key = code.Trim().ToUpperInvariant();
        if (key.Length == 0)
            return -1;
        int i = Search(_codes, key);
        if (i >= 0)
            return i;
        return key.Length == 3 ? Search(_iata, key) : -1;
    }

    /// <summary>
    /// Airports within <paramref name="radius"/> metres of a point (great-circle distance on a sphere of
    /// mean radius), appended to <paramref name="results"/> as indices.
    /// </summary>
    public void FindNear(double latitudeDeg, double longitudeDeg, double radius, List<int> results)
    {
        const double MetresPerDegree = 111_195;
        double dLat = radius / MetresPerDegree;
        double cosLat = Math.Max(Math.Cos(Math.Min(Math.Abs(latitudeDeg) + dLat, 89.9) * Math.PI / 180), 1e-6);
        double dLon = Math.Min(radius / (MetresPerDegree * cosLat), 180);
        int row0 = Math.Clamp((int)Math.Floor(latitudeDeg - dLat + 90), 0, GridRows - 1);
        int row1 = Math.Clamp((int)Math.Floor(latitudeDeg + dLat + 90), 0, GridRows - 1);
        int col0 = (int)Math.Floor(longitudeDeg - dLon + 180), col1 = (int)Math.Floor(longitudeDeg + dLon + 180);
        if (col1 - col0 >= GridColumns)
        {
            col0 = 0;
            col1 = GridColumns - 1;
        }
        for (int row = row0; row <= row1; row++)
        {
            for (int c = col0; c <= col1; c++)
            {
                int col = ((c % GridColumns) + GridColumns) % GridColumns;
                int cell = row * GridColumns + col;
                for (int i = _cellStart[cell]; i < _cellStart[cell + 1]; i++)
                {
                    if (Distance(latitudeDeg, longitudeDeg, Deg(_airports[i].LatE7), Deg(_airports[i].LonE7)) <= radius)
                        results.Add(i);
                }
            }
        }
    }

    /// <summary>Great-circle distance between two points, m (haversine on the mean Earth radius).</summary>
    public static double Distance(double lat1Deg, double lon1Deg, double lat2Deg, double lon2Deg)
    {
        const double R = 6_371_008.8, D = Math.PI / 180;
        double dLat = (lat2Deg - lat1Deg) * D, dLon = (lon2Deg - lon1Deg) * D;
        double a = Math.Sin(dLat / 2) * Math.Sin(dLat / 2) + Math.Cos(lat1Deg * D) * Math.Cos(lat2Deg * D) * Math.Sin(dLon / 2) * Math.Sin(dLon / 2);
        return 2 * R * Math.Asin(Math.Min(1, Math.Sqrt(a)));
    }

    // ---- Serialisation ---------------------------------------------------------------------------------

    /// <summary>Loads a compiled database file.</summary>
    public static AirportDatabase Load(string path)
    {
        using var file = File.OpenRead(path);
        return Load(file);
    }

    public static AirportDatabase Load(Stream stream)
    {
        using var gzip = new GZipStream(stream, CompressionMode.Decompress, leaveOpen: true);
        using var buffered = new BufferedStream(gzip, 1 << 16);
        using var r = new BinaryReader(buffered, Encoding.UTF8);
        if (r.ReadInt32() != 0x44415357) // "WSAD"
            throw new InvalidDataException("Not a WingSim airport database.");
        int version = r.ReadInt32();
        if (version != FormatVersion)
            throw new InvalidDataException($"Airport database version {version}, expected {FormatVersion}.");
        var built = DateTime.FromBinary(r.ReadInt64());

        var strings = new string[r.ReadInt32()];
        for (int i = 0; i < strings.Length; i++)
            strings[i] = r.ReadString();

        var airports = new AirportRow[r.ReadInt32()];
        for (int i = 0; i < airports.Length; i++)
        {
            airports[i] = new AirportRow
            {
                LatE7 = r.ReadInt32(), LonE7 = r.ReadInt32(), ElevationFt = r.ReadSingle(), Type = r.ReadByte(), Flags = r.ReadByte(),
                FirstRunway = r.ReadInt32(), RunwayCount = r.ReadUInt16(), Ident = r.ReadInt32(), Name = r.ReadInt32(), Country = r.ReadInt32(),
                Region = r.ReadInt32(), Municipality = r.ReadInt32(), Icao = r.ReadInt32(), Iata = r.ReadInt32(), Gps = r.ReadInt32(),
                Local = r.ReadInt32(), MagneticVariation = r.ReadSingle(), FirstFrequency = r.ReadInt32(), FrequencyCount = r.ReadUInt16(),
            };
        }
        var runways = new RunwayRow[r.ReadInt32()];
        for (int i = 0; i < runways.Length; i++)
        {
            runways[i] = new RunwayRow
            {
                LengthFt = r.ReadSingle(), WidthFt = r.ReadSingle(), SurfaceCode = r.ReadInt32(), Surface = r.ReadByte(), Flags = r.ReadByte(),
                Le = ReadEnd(r), He = ReadEnd(r),
            };
        }
        var frequencies = new FrequencyRow[r.ReadInt32()];
        for (int i = 0; i < frequencies.Length; i++)
            frequencies[i] = new FrequencyRow { Type = r.ReadInt32(), Description = r.ReadInt32(), KHz = r.ReadInt32() };
        var cellStart = new int[r.ReadInt32()];
        for (int i = 0; i < cellStart.Length; i++)
            cellStart[i] = r.ReadInt32();
        return new AirportDatabase(strings, airports, runways, frequencies, cellStart, ReadCodes(r), ReadCodes(r), built);
    }

    /// <summary>Writes the database (GZip-compressed binary).</summary>
    public void Write(Stream stream)
    {
        using var gzip = new GZipStream(stream, CompressionLevel.SmallestSize, leaveOpen: true);
        using var w = new BinaryWriter(gzip, Encoding.UTF8);
        w.Write(0x44415357);
        w.Write(FormatVersion);
        w.Write(BuiltUtc.ToBinary());
        w.Write(_strings.Length);
        foreach (var s in _strings)
            w.Write(s);
        w.Write(_airports.Length);
        foreach (var a in _airports)
        {
            w.Write(a.LatE7); w.Write(a.LonE7); w.Write(a.ElevationFt); w.Write(a.Type); w.Write(a.Flags);
            w.Write(a.FirstRunway); w.Write(a.RunwayCount); w.Write(a.Ident); w.Write(a.Name); w.Write(a.Country);
            w.Write(a.Region); w.Write(a.Municipality); w.Write(a.Icao); w.Write(a.Iata); w.Write(a.Gps);
            w.Write(a.Local); w.Write(a.MagneticVariation); w.Write(a.FirstFrequency); w.Write(a.FrequencyCount);
        }
        w.Write(_runways.Length);
        foreach (var r in _runways)
        {
            w.Write(r.LengthFt); w.Write(r.WidthFt); w.Write(r.SurfaceCode); w.Write(r.Surface); w.Write(r.Flags);
            WriteEnd(w, r.Le);
            WriteEnd(w, r.He);
        }
        w.Write(_frequencies.Length);
        foreach (var f in _frequencies)
        {
            w.Write(f.Type); w.Write(f.Description); w.Write(f.KHz);
        }
        w.Write(_cellStart.Length);
        foreach (int c in _cellStart)
            w.Write(c);
        WriteCodes(w, _codes);
        WriteCodes(w, _iata);
    }

    private static RunwayEndRow ReadEnd(BinaryReader r) => new()
    {
        Ident = r.ReadInt32(), LatE7 = r.ReadInt32(), LonE7 = r.ReadInt32(), ElevationFt = r.ReadSingle(), HeadingT = r.ReadSingle(),
        DisplacedFt = r.ReadSingle(), Flags = r.ReadByte(),
    };

    private static void WriteEnd(BinaryWriter w, in RunwayEndRow e)
    {
        w.Write(e.Ident); w.Write(e.LatE7); w.Write(e.LonE7); w.Write(e.ElevationFt); w.Write(e.HeadingT); w.Write(e.DisplacedFt); w.Write(e.Flags);
    }

    private static CodeEntry[] ReadCodes(BinaryReader r)
    {
        var codes = new CodeEntry[r.ReadInt32()];
        for (int i = 0; i < codes.Length; i++)
            codes[i] = new CodeEntry(r.ReadInt32(), r.ReadInt32());
        return codes;
    }

    private static void WriteCodes(BinaryWriter w, CodeEntry[] codes)
    {
        w.Write(codes.Length);
        foreach (var c in codes)
        {
            w.Write(c.Key);
            w.Write(c.Airport);
        }
    }

    private int Search(CodeEntry[] table, string key)
    {
        int lo = 0, hi = table.Length - 1;
        while (lo <= hi)
        {
            int mid = (lo + hi) >>> 1;
            int cmp = string.CompareOrdinal(_strings[table[mid].Key], key);
            if (cmp == 0)
                return table[mid].Airport;
            if (cmp < 0) lo = mid + 1;
            else hi = mid - 1;
        }
        return -1;
    }

    private RunwayEndEntry End(in RunwayEndRow e) => new(_strings[e.Ident], Deg(e.LatE7), Deg(e.LonE7), e.ElevationFt, e.HeadingT, e.DisplacedFt, (e.Flags & 1) != 0);

    private static double Deg(int e7) => e7 == Unknown ? double.NaN : e7 / E7;

    internal static int ToE7(double deg) => double.IsNaN(deg) ? Unknown : (int)Math.Round(deg * E7);

    // ---- Construction (AirportDatabaseBuilder) ----------------------------------------------------------

    internal static AirportDatabase Create(StringPool pool, List<AirportRow> airports, List<RunwayRow> runways, List<FrequencyRow> frequencies, DateTime built)
    {
        // Sort airports by grid cell (stable: by input order within a cell) and remap the runway ranges.
        int CellOf(in AirportRow a)
        {
            int row = Math.Clamp((int)Math.Floor(a.LatE7 / E7 + 90), 0, GridRows - 1);
            int col = Math.Clamp((int)Math.Floor(a.LonE7 / E7 + 180), 0, GridColumns - 1);
            return row * GridColumns + col;
        }
        var order = Enumerable.Range(0, airports.Count).OrderBy(i => CellOf(airports[i])).ThenBy(i => i).ToArray();
        var sorted = new AirportRow[order.Length];
        var sortedRunways = new List<RunwayRow>(runways.Count);
        var sortedFrequencies = new List<FrequencyRow>(frequencies.Count);
        var cellStart = new int[GridRows * GridColumns + 1];
        for (int k = 0; k < order.Length; k++)
        {
            var a = airports[order[k]];
            int first = sortedRunways.Count;
            for (int j = 0; j < a.RunwayCount; j++)
                sortedRunways.Add(runways[a.FirstRunway + j]);
            a.FirstRunway = first;
            int firstFrequency = sortedFrequencies.Count;
            for (int j = 0; j < a.FrequencyCount; j++)
                sortedFrequencies.Add(frequencies[a.FirstFrequency + j]);
            a.FirstFrequency = firstFrequency;
            sorted[k] = a;
            cellStart[CellOf(a) + 1]++;
        }
        for (int c = 0; c < GridRows * GridColumns; c++)
            cellStart[c + 1] += cellStart[c];

        var strings = pool.ToArray();
        var codes = new Dictionary<string, int>(StringComparer.Ordinal);
        var iata = new Dictionary<string, int>(StringComparer.Ordinal);
        // Priority: an airport's own ident beats another airport's ICAO/GPS code with the same text.
        for (int pass = 0; pass < 3; pass++)
        {
            for (int k = 0; k < sorted.Length; k++)
            {
                ref readonly var a = ref sorted[k];
                int key = pass == 0 ? a.Ident : pass == 1 ? a.Icao : a.Gps;
                var s = strings[key];
                if (s.Length > 0)
                    codes.TryAdd(s.ToUpperInvariant(), k);
                if (pass == 0 && strings[a.Iata].Length == 3)
                {
                    // Prefer the bigger airport when an IATA code is (wrongly) shared.
                    var code = strings[a.Iata].ToUpperInvariant();
                    if (!iata.TryGetValue(code, out int other) || sorted[other].Type == (byte)AirportType.SmallAirport)
                        iata[code] = k;
                }
            }
        }
        CodeEntry[] Table(Dictionary<string, int> d)
        {
            var list = new List<CodeEntry>(d.Count);
            foreach (var (key, airport) in d.OrderBy(p => p.Key, StringComparer.Ordinal))
                list.Add(new CodeEntry(pool.Add(key), airport));
            return [.. list];
        }
        var codeTable = Table(codes);
        var iataTable = Table(iata);
        return new AirportDatabase(pool.ToArray(), sorted, [.. sortedRunways], [.. sortedFrequencies], cellStart, codeTable, iataTable, built);
    }

    internal struct AirportRow
    {
        public int LatE7, LonE7;
        public float ElevationFt;
        public byte Type, Flags;
        public int FirstRunway;
        public ushort RunwayCount;
        public int Ident, Name, Country, Region, Municipality, Icao, Iata, Gps, Local;
        public float MagneticVariation;
        public int FirstFrequency;
        public ushort FrequencyCount;
    }

    internal struct FrequencyRow
    {
        public int Type, Description, KHz;
    }

    internal struct RunwayEndRow
    {
        public int Ident, LatE7, LonE7;
        public float ElevationFt, HeadingT, DisplacedFt;
        public byte Flags;
    }

    internal struct RunwayRow
    {
        public float LengthFt, WidthFt;
        public int SurfaceCode;
        public byte Surface, Flags;
        public RunwayEndRow Le, He;
    }

    private readonly record struct CodeEntry(int Key, int Airport);
}

/// <summary>Deduplicating string table for the database builder.</summary>
internal sealed class StringPool
{
    private readonly Dictionary<string, int> _index = new(StringComparer.Ordinal);
    private readonly List<string> _strings = [];

    public StringPool() => Add("");

    /// <summary>The string at <paramref name="index"/>.</summary>
    public string this[int index] => _strings[index];

    public int Add(string s)
    {
        if (_index.TryGetValue(s, out int i))
            return i;
        i = _strings.Count;
        _strings.Add(s);
        _index[s] = i;
        return i;
    }

    public string[] ToArray() => [.. _strings];
}
