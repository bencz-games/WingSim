namespace WingSim.Core.Geodesy;

/// <summary>
/// A stored magnetic variation table, as an inertial reference system carries it (research 14 A4 §4.2): declination on
/// a latitude/longitude grid computed once from a magnetic model at the table's <b>epoch</b>, interpolated bilinearly.
/// The IR outputs magnetic heading as true heading minus this stored variation, not from a magnetometer, so a table of
/// an old epoch disagrees with today's field (and with the runways' magnetic headings) by the secular variation since:
/// the reason those tables are revised every few years.
/// </summary>
public sealed class MagneticVariationTable
{
    private readonly double[] _values;
    private readonly int _rows, _columns;
    private readonly double _step;

    private MagneticVariationTable(double[] values, int rows, int columns, double step, double epoch)
    {
        _values = values;
        _rows = rows;
        _columns = columns;
        _step = step;
        Epoch = epoch;
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(double, double), Lazy<MagneticVariationTable>> Shared = new();

    /// <summary>
    /// The table of the built-in WMM2025 at an epoch, built once per process and shared (every aircraft of a type loads
    /// the same table; building one costs ≈ 0.1 s).
    /// </summary>
    /// <param name="epoch">Decimal year of the table.</param>
    /// <param name="stepDeg">Grid spacing, degrees.</param>
    /// <returns>The shared table.</returns>
    public static MagneticVariationTable FromWmm2025(double epoch, double stepDeg = 2) =>
        Shared.GetOrAdd((epoch, stepDeg), k => new Lazy<MagneticVariationTable>(() => Build(WorldMagneticModel.Current, k.Item1, k.Item2))).Value;

    /// <summary>Epoch of the table, decimal year.</summary>
    public double Epoch { get; }

    /// <summary>Grid spacing, degrees.</summary>
    public double StepDeg => _step;

    /// <summary>
    /// Builds a table from a magnetic model evaluated at sea level at <paramref name="epoch"/>, every
    /// <paramref name="stepDeg"/> degrees between ±<paramref name="maxLatitudeDeg"/>.
    /// </summary>
    /// <param name="model">The magnetic model (e.g. <see cref="WorldMagneticModel.Current"/>).</param>
    /// <param name="epoch">Decimal year of the table.</param>
    /// <param name="stepDeg">Grid spacing, degrees (a few degrees, as the avionics tables).</param>
    /// <param name="maxLatitudeDeg">Latitude coverage, degrees (the tables stop short of the poles).</param>
    /// <returns>The table.</returns>
    public static MagneticVariationTable Build(WorldMagneticModel model, double epoch, double stepDeg = 2, double maxLatitudeDeg = 88)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(stepDeg);
        int rows = (int)Math.Floor(2 * maxLatitudeDeg / stepDeg) + 1;
        int columns = (int)Math.Round(360 / stepDeg) + 1;
        var values = new double[rows * columns];
        for (int i = 0; i < rows; i++)
        {
            double lat = -maxLatitudeDeg + i * stepDeg;
            for (int j = 0; j < columns; j++)
            {
                double lon = -180 + j * stepDeg;
                values[i * columns + j] = model.Field(GeodeticPosition.FromDegrees(lat, lon, 0), epoch).DeclinationDeg;
            }
        }
        return new MagneticVariationTable(values, rows, columns, stepDeg, epoch);
    }

    /// <summary>Stored variation (declination, + east) at a position, degrees; clamped to the table's latitude band.</summary>
    /// <param name="latitudeDeg">Latitude, degrees.</param>
    /// <param name="longitudeDeg">Longitude, degrees.</param>
    /// <returns>Variation, degrees.</returns>
    public double VariationDeg(double latitudeDeg, double longitudeDeg)
    {
        double maxLat = (_rows - 1) * _step / 2;
        double y = (Math.Clamp(latitudeDeg, -maxLat, maxLat) + maxLat) / _step;
        double lon = ((longitudeDeg + 180) % 360 + 360) % 360;
        double x = lon / _step;
        int i = Math.Min((int)y, _rows - 2), j = Math.Min((int)x, _columns - 2);
        double fy = y - i, fx = x - j;
        double a = _values[i * _columns + j], b = _values[i * _columns + j + 1];
        double c = _values[(i + 1) * _columns + j], d = _values[(i + 1) * _columns + j + 1];
        // Interpolate the angles through their differences so a ±180° wrap near the poles does not average to zero.
        b = a + Wrap(b - a);
        c = a + Wrap(c - a);
        d = a + Wrap(d - a);
        return (a * (1 - fx) + b * fx) * (1 - fy) + (c * (1 - fx) + d * fx) * fy;
    }

    private static double Wrap(double deg) => (deg + 540) % 360 - 180;
}
