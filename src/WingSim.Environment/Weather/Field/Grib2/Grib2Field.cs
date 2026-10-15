namespace WingSim.Environment.Weather.Field.Grib2;

/// <summary>
/// A regular latitude/longitude grid (GRIB2 grid definition template 3.0). Coordinates in degrees, longitudes as
/// encoded (0–360 for NCEP and ECMWF global grids).
/// </summary>
/// <param name="Ni">Points along a parallel (columns).</param>
/// <param name="Nj">Points along a meridian (rows).</param>
/// <param name="FirstLatitudeDeg">Latitude of the first grid point, °.</param>
/// <param name="FirstLongitudeDeg">Longitude of the first grid point, °.</param>
/// <param name="LastLatitudeDeg">Latitude of the last grid point, °.</param>
/// <param name="LastLongitudeDeg">Longitude of the last grid point, °.</param>
/// <param name="IncrementIDeg">i-direction increment Di, ° (always positive; the direction is in <paramref name="ScanMode"/>).</param>
/// <param name="IncrementJDeg">j-direction increment Dj, °.</param>
/// <param name="ScanMode">Scanning mode flags (code table 3.4): 0x80 i decreasing, 0x40 j increasing, 0x20 j consecutive.</param>
public readonly record struct Grib2Grid(int Ni, int Nj, double FirstLatitudeDeg, double FirstLongitudeDeg, double LastLatitudeDeg,
    double LastLongitudeDeg, double IncrementIDeg, double IncrementJDeg, int ScanMode)
{
    /// <summary>Number of points of the grid.</summary>
    public int Count => Ni * Nj;

    /// <summary>Points run west to east along i (scan flag 0x80 clear).</summary>
    public bool IPositive => (ScanMode & 0x80) == 0;

    /// <summary>Points run south to north along j (scan flag 0x40 set).</summary>
    public bool JPositive => (ScanMode & 0x40) != 0;

    /// <summary>Consecutive points run along j (scan flag 0x20 set; not used by NCEP or ECMWF).</summary>
    public bool JConsecutive => (ScanMode & 0x20) != 0;
}

/// <summary>Discipline, category and number of a GRIB2 parameter (WMO code tables 0.0, 4.1, 4.2).</summary>
/// <param name="Discipline">Discipline (0 = meteorological products).</param>
/// <param name="Category">Parameter category.</param>
/// <param name="Number">Parameter number.</param>
public readonly record struct Grib2Parameter(int Discipline, int Category, int Number)
{
    /// <summary>Temperature, K (0.0.0).</summary>
    public static Grib2Parameter Temperature => new(0, 0, 0);

    /// <summary>Dew-point temperature, K (0.0.6).</summary>
    public static Grib2Parameter DewPoint => new(0, 0, 6);

    /// <summary>Specific humidity, kg/kg (0.1.0).</summary>
    public static Grib2Parameter SpecificHumidity => new(0, 1, 0);

    /// <summary>Relative humidity, % (0.1.1).</summary>
    public static Grib2Parameter RelativeHumidity => new(0, 1, 1);

    /// <summary>u-component of wind (towards east), m/s (0.2.2).</summary>
    public static Grib2Parameter WindU => new(0, 2, 2);

    /// <summary>v-component of wind (towards north), m/s (0.2.3).</summary>
    public static Grib2Parameter WindV => new(0, 2, 3);

    /// <summary>Vertical velocity in pressure ω, Pa/s (0.2.8).</summary>
    public static Grib2Parameter VerticalVelocityPressure => new(0, 2, 8);

    /// <summary>Geometric vertical velocity w, m/s (0.2.9; NCEP's DZDT).</summary>
    public static Grib2Parameter VerticalVelocity => new(0, 2, 9);

    /// <summary>Wind speed (gust), m/s (0.2.22).</summary>
    public static Grib2Parameter Gust => new(0, 2, 22);

    /// <summary>Pressure, Pa (0.3.0).</summary>
    public static Grib2Parameter Pressure => new(0, 3, 0);

    /// <summary>Pressure reduced to mean sea level, Pa (0.3.1; NCEP's PRMSL).</summary>
    public static Grib2Parameter MeanSeaLevelPressure => new(0, 3, 1);

    /// <summary>Geopotential, m²/s² (0.3.4; ECMWF's z).</summary>
    public static Grib2Parameter Geopotential => new(0, 3, 4);

    /// <summary>Geopotential height, gpm (0.3.5).</summary>
    public static Grib2Parameter GeopotentialHeight => new(0, 3, 5);

    /// <summary>Planetary boundary-layer height, m (0.3.196; NCEP local table, HPBL).</summary>
    public static Grib2Parameter BoundaryLayerHeight => new(0, 3, 196);

    /// <summary>Boundary-layer height, m (0.3.18; WMO table, ECMWF's blh).</summary>
    public static Grib2Parameter BoundaryLayerHeightWmo => new(0, 3, 18);
}

/// <summary>A fixed surface (WMO code table 4.5) with its value in SI units (Pa for isobaric levels, m for heights).</summary>
/// <param name="Type">Type of surface: 1 ground or water, 100 isobaric, 101 mean sea level, 103 height above ground.</param>
/// <param name="Value">Scaled value of the surface (Pa, m), NaN when missing.</param>
public readonly record struct Grib2Level(int Type, double Value)
{
    /// <summary>Ground or water surface.</summary>
    public const int Surface = 1;

    /// <summary>Isobaric surface (value in Pa).</summary>
    public const int Isobaric = 100;

    /// <summary>Mean sea level.</summary>
    public const int MeanSeaLevel = 101;

    /// <summary>Specified height above ground (value in m).</summary>
    public const int HeightAboveGround = 103;
}

/// <summary>
/// One decoded GRIB2 field: identification, grid, product and the packed data, unpacked on demand by
/// <see cref="Decode()"/> (simple packing 5.0, complex packing 5.2, complex packing with spatial differencing 5.3 and
/// CCSDS/AEC 5.42). Messages from NCEP's NOMADS subsets, NCEP's full files and ECMWF Open Data use these.
/// </summary>
public sealed class Grib2Field
{
    private readonly ReadOnlyMemory<byte> _section5;
    private readonly ReadOnlyMemory<byte> _bitmap;
    private readonly ReadOnlyMemory<byte> _section7;

    internal Grib2Field(DateTime referenceTime, TimeSpan forecastOffset, Grib2Parameter parameter, Grib2Level level, Grib2Grid grid,
        int productTemplate, int dataTemplate, int packedPoints, ReadOnlyMemory<byte> section5, ReadOnlyMemory<byte> bitmap, ReadOnlyMemory<byte> section7)
    {
        ReferenceTime = referenceTime;
        ForecastOffset = forecastOffset;
        Parameter = parameter;
        Level = level;
        Grid = grid;
        ProductTemplate = productTemplate;
        DataTemplate = dataTemplate;
        PackedPoints = packedPoints;
        _section5 = section5;
        _bitmap = bitmap;
        _section7 = section7;
    }

    /// <summary>Reference time (analysis time of the cycle), UTC.</summary>
    public DateTime ReferenceTime { get; }

    /// <summary>Forecast time after <see cref="ReferenceTime"/> (start of the period for statistically processed fields).</summary>
    public TimeSpan ForecastOffset { get; }

    /// <summary>Valid time, UTC.</summary>
    public DateTime ValidTime => ReferenceTime + ForecastOffset;

    /// <summary>The parameter.</summary>
    public Grib2Parameter Parameter { get; }

    /// <summary>The first fixed surface.</summary>
    public Grib2Level Level { get; }

    /// <summary>The grid.</summary>
    public Grib2Grid Grid { get; }

    /// <summary>Product definition template number (4.x).</summary>
    public int ProductTemplate { get; }

    /// <summary>Data representation template number (5.x).</summary>
    public int DataTemplate { get; }

    /// <summary>Number of packed values (grid points where the bitmap is set).</summary>
    public int PackedPoints { get; }

    /// <summary>
    /// Quantisation step of the packing, 2^E/10^D: decoded values are exact to half of it (the precision any two
    /// correct decoders agree to).
    /// </summary>
    public double Precision
    {
        get
        {
            var s = _section5.Span;
            int e = Grib2Reader.SignedInt16(s.Slice(15, 2));
            int d = Grib2Reader.SignedInt16(s.Slice(17, 2));
            return Math.Pow(2, e) * Math.Pow(10, -d);
        }
    }

    /// <summary>True when a bitmap masks some points (they decode as NaN).</summary>
    public bool HasBitmap => !_bitmap.IsEmpty;

    /// <summary>Unpacks the values in the grid's scanning order (NaN where the bitmap or the packing marks them missing).</summary>
    public float[] Decode()
    {
        var values = new float[Grid.Count];
        Decode(values);
        return values;
    }

    /// <summary>Unpacks the values into <paramref name="destination"/> (at least <see cref="Grib2Grid.Count"/> long).</summary>
    public void Decode(Span<float> destination)
    {
        if (destination.Length < Grid.Count)
            throw new ArgumentException("Destination shorter than the grid.", nameof(destination));
        var dest = destination[..Grid.Count];
        if (_bitmap.IsEmpty)
        {
            if (PackedPoints != Grid.Count)
                throw new InvalidDataException($"GRIB2: {PackedPoints} packed values for a grid of {Grid.Count} points and no bitmap.");
            Grib2Unpacker.Unpack(DataTemplate, _section5.Span, _section7.Span, dest);
            return;
        }
        var packed = new float[PackedPoints];
        Grib2Unpacker.Unpack(DataTemplate, _section5.Span, _section7.Span, packed);
        var bitmap = _bitmap.Span;
        int k = 0;
        for (int i = 0; i < dest.Length; i++)
        {
            bool present = (bitmap[i >> 3] & (0x80 >> (i & 7))) != 0;
            dest[i] = present && k < packed.Length ? packed[k++] : float.NaN;
        }
    }

    /// <inheritdoc />
    public override string ToString() =>
        $"GRIB2 {Parameter.Discipline}.{Parameter.Category}.{Parameter.Number} level {Level.Type}:{Level.Value} +{ForecastOffset.TotalHours:0.##} h {Grid.Ni}x{Grid.Nj} t5.{DataTemplate}";
}
