using WingSim.Core.Units;
using WingSim.World.Airports.Database;

namespace WingSim.World.Airports;

/// <summary>Which kind of facility a map marker is: what a map shows at a given scale.</summary>
public enum AirportMarkerClass : byte
{
    /// <summary>Large airports (OurAirports <c>large_airport</c>: international hubs).</summary>
    Large,

    /// <summary>Medium (regional) airports.</summary>
    Medium,

    /// <summary>Small airfields with a paved runway.</summary>
    Small,

    /// <summary>Small airfields whose runways are all grass, gravel, dirt, sand or snow.</summary>
    Unpaved,

    /// <summary>Seaplane bases.</summary>
    Seaplane,

    /// <summary>Heliports.</summary>
    Heliport,
}

/// <summary>
/// Every airport of a catalog for a map, as structure-of-arrays: position, elevation, class, label priority, code and
/// name, with a 1° × 1° grid per class for the airports inside a latitude/longitude box. Built once (OurAirports: ~75 000
/// facilities, ~6 MB); queries write into the caller's buffer and allocate nothing. Marker <c>i</c> is
/// <see cref="IAirportCatalog.MarkerInfo"/>(<c>i</c>), the catalog's own record of that airport.
/// </summary>
public sealed class AirportMarkerSet
{
    /// <summary>Number of marker classes.</summary>
    public const int ClassCount = 6;

    private const int GridColumns = 360, GridRows = 180;

    private readonly double[] _latitude, _longitude, _elevation;
    private readonly AirportMarkerClass[] _class;
    private readonly float[] _rank;
    private readonly string[] _code, _name;
    private readonly int[][] _cellStart;   // per class: GridRows·GridColumns + 1
    private readonly int[][] _cellMarkers; // per class: marker indices sorted by cell

    /// <summary>A set without airports.</summary>
    public static AirportMarkerSet Empty { get; } = new([], [], [], [], [], [], []);

    /// <param name="latitudeDeg">Latitudes, degrees.</param>
    /// <param name="longitudeDeg">Longitudes, degrees.</param>
    /// <param name="elevation">Field elevations, m MSL.</param>
    /// <param name="classes">Marker classes.</param>
    /// <param name="rank">Label priority within a class (higher first).</param>
    /// <param name="code">ICAO (or local) codes.</param>
    /// <param name="name">Names.</param>
    public AirportMarkerSet(double[] latitudeDeg, double[] longitudeDeg, double[] elevation, AirportMarkerClass[] classes, float[] rank, string[] code,
        string[] name)
    {
        ArgumentNullException.ThrowIfNull(latitudeDeg);
        ArgumentNullException.ThrowIfNull(longitudeDeg);
        ArgumentNullException.ThrowIfNull(elevation);
        ArgumentNullException.ThrowIfNull(classes);
        ArgumentNullException.ThrowIfNull(rank);
        ArgumentNullException.ThrowIfNull(code);
        ArgumentNullException.ThrowIfNull(name);
        int n = latitudeDeg.Length;
        if (longitudeDeg.Length != n || elevation.Length != n || classes.Length != n || rank.Length != n || code.Length != n || name.Length != n)
            throw new ArgumentException("Marker arrays must have the same length.");
        _latitude = latitudeDeg;
        _longitude = longitudeDeg;
        _elevation = elevation;
        _class = classes;
        _rank = rank;
        _code = code;
        _name = name;
        _cellStart = new int[ClassCount][];
        _cellMarkers = new int[ClassCount][];
        for (int c = 0; c < ClassCount; c++)
        {
            var start = new int[GridRows * GridColumns + 1];
            int count = 0;
            for (int i = 0; i < n; i++)
            {
                if ((int)classes[i] == c)
                {
                    start[Cell(latitudeDeg[i], longitudeDeg[i]) + 1]++;
                    count++;
                }
            }
            for (int k = 0; k < GridRows * GridColumns; k++)
                start[k + 1] += start[k];
            var fill = (int[])start.Clone();
            var markers = new int[count];
            for (int i = 0; i < n; i++)
            {
                if ((int)classes[i] == c)
                    markers[fill[Cell(latitudeDeg[i], longitudeDeg[i])]++] = i;
            }
            _cellStart[c] = start;
            _cellMarkers[c] = markers;
        }
    }

    /// <summary>Number of markers.</summary>
    public int Count => _latitude.Length;

    /// <summary>Latitudes, degrees.</summary>
    public ReadOnlySpan<double> LatitudeDeg => _latitude;

    /// <summary>Longitudes, degrees.</summary>
    public ReadOnlySpan<double> LongitudeDeg => _longitude;

    /// <summary>Field elevations, m MSL.</summary>
    public ReadOnlySpan<double> Elevation => _elevation;

    /// <summary>Marker classes.</summary>
    public ReadOnlySpan<AirportMarkerClass> Classes => _class;

    /// <summary>Label priority within a class (higher is labelled first).</summary>
    public ReadOnlySpan<float> Rank => _rank;

    /// <summary>The marker's code (ICAO location indicator, else the local or GPS code).</summary>
    public string Code(int marker) => _code[marker];

    /// <summary>The marker's name.</summary>
    public string Name(int marker) => _name[marker];

    /// <summary>Number of markers of a class.</summary>
    public int CountOf(AirportMarkerClass c) => _cellMarkers[(int)c].Length;

    /// <summary>
    /// Appends to <paramref name="results"/> (from <paramref name="count"/>) the markers of class <paramref name="c"/> in
    /// the 1° cells overlapping the box (degrees; <paramref name="westDeg"/> &gt; <paramref name="eastDeg"/> crosses the
    /// antimeridian). Returns the new count; stops when the buffer is full. Allocation-free.
    /// </summary>
    public int Query(AirportMarkerClass c, double southDeg, double northDeg, double westDeg, double eastDeg, Span<int> results, int count)
    {
        var start = _cellStart[(int)c];
        var markers = _cellMarkers[(int)c];
        if (markers.Length == 0)
            return count;
        int row0 = Math.Clamp((int)Math.Floor(southDeg + 90), 0, GridRows - 1);
        int row1 = Math.Clamp((int)Math.Floor(northDeg + 90), 0, GridRows - 1);
        int col0 = (int)Math.Floor(westDeg + 180), col1 = (int)Math.Floor(eastDeg + 180);
        if (eastDeg < westDeg)
            col1 += GridColumns;
        if (col1 - col0 >= GridColumns - 1)
        {
            col0 = 0;
            col1 = GridColumns - 1;
        }
        if ((long)(row1 - row0 + 1) * (col1 - col0 + 1) > markers.Length)
        {
            // A box of more cells than the class has markers (the whole-globe view of the large airports): test them all.
            double west = col0 - 180.0, east = col1 + 1 - 180.0;
            for (int k = 0; k < markers.Length; k++)
            {
                int m = markers[k];
                double lat = _latitude[m], lon = _longitude[m];
                if (lat < row0 - 90.0 || lat >= row1 + 1 - 90.0)
                    continue;
                if (lon < west)
                    lon += 360;
                if (lon >= east)
                    continue;
                if (count >= results.Length)
                    return count;
                results[count++] = m;
            }
            return count;
        }
        for (int row = row0; row <= row1; row++)
        {
            for (int c0 = col0; c0 <= col1; c0++)
            {
                int col = ((c0 % GridColumns) + GridColumns) % GridColumns;
                int cell = row * GridColumns + col;
                // Whole rows of empty cells cost two reads each; a cell's markers are contiguous.
                for (int k = start[cell]; k < start[cell + 1]; k++)
                {
                    if (count >= results.Length)
                        return count;
                    results[count++] = markers[k];
                }
            }
        }
        return count;
    }

    private static int Cell(double latDeg, double lonDeg)
    {
        int row = Math.Clamp((int)Math.Floor(latDeg + 90), 0, GridRows - 1);
        int col = Math.Clamp((int)Math.Floor(lonDeg + 180), 0, GridColumns - 1);
        return row * GridColumns + col;
    }

    /// <summary>The map class of a database airport: OurAirports' type, small airfields split by their runway surface.</summary>
    public static AirportMarkerClass ClassOf(AirportDatabase db, int airport)
    {
        ArgumentNullException.ThrowIfNull(db);
        return db.TypeOf(airport) switch
        {
            AirportType.LargeAirport => AirportMarkerClass.Large,
            AirportType.MediumAirport => AirportMarkerClass.Medium,
            AirportType.Heliport => AirportMarkerClass.Heliport,
            AirportType.SeaplaneBase => AirportMarkerClass.Seaplane,
            _ => db.HasPavedRunway(airport) ? AirportMarkerClass.Small : AirportMarkerClass.Unpaved,
        };
    }

    /// <summary>
    /// Every airport of the database, in its order (marker <c>i</c> = database airport <c>i</c>). Label priority: the
    /// longest runway, plus 20 000 ft-equivalent for scheduled airline service, so a city's main airport labels first.
    /// </summary>
    public static AirportMarkerSet FromDatabase(AirportDatabase db)
    {
        ArgumentNullException.ThrowIfNull(db);
        int n = db.Count;
        var lat = new double[n];
        var lon = new double[n];
        var elevation = new double[n];
        var classes = new AirportMarkerClass[n];
        var rank = new float[n];
        var code = new string[n];
        var name = new string[n];
        for (int i = 0; i < n; i++)
        {
            (lat[i], lon[i]) = db.PositionOf(i);
            double ft = db.ElevationFtOf(i);
            elevation[i] = double.IsNaN(ft) ? 0 : ft * Units.FeetToMeters;
            classes[i] = ClassOf(db, i);
            rank[i] = (float)(db.LongestRunwayFt(i) + (db.HasScheduledService(i) ? 20_000 : 0));
            code[i] = db.CodeOf(i);
            name[i] = db.NameOf(i);
        }
        return new AirportMarkerSet(lat, lon, elevation, classes, rank, code, name);
    }

    /// <summary>The markers of a few catalog records (a synthetic catalog): marker <c>i</c> = <paramref name="airports"/>[<c>i</c>].</summary>
    public static AirportMarkerSet FromAirports(IReadOnlyList<AirportInfo> airports)
    {
        ArgumentNullException.ThrowIfNull(airports);
        int n = airports.Count;
        var set = (lat: new double[n], lon: new double[n], elevation: new double[n], classes: new AirportMarkerClass[n], rank: new float[n],
            code: new string[n], name: new string[n]);
        for (int i = 0; i < n; i++)
        {
            var a = airports[i];
            set.lat[i] = a.Reference.LatitudeDegrees;
            set.lon[i] = a.Reference.LongitudeDegrees;
            set.elevation[i] = a.Elevation;
            set.classes[i] = a.Kind switch
            {
                AirportKind.LargeAirport => AirportMarkerClass.Large,
                AirportKind.MediumAirport => AirportMarkerClass.Medium,
                AirportKind.Heliport => AirportMarkerClass.Heliport,
                AirportKind.SeaplaneBase => AirportMarkerClass.Seaplane,
                _ => AirportMarkerClass.Small,
            };
            set.code[i] = a.Ident;
            set.name[i] = a.Name;
        }
        return new AirportMarkerSet(set.lat, set.lon, set.elevation, set.classes, set.rank, set.code, set.name);
    }
}
