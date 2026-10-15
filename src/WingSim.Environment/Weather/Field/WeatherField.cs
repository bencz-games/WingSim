using System.Collections.Immutable;

namespace WingSim.Environment.Weather.Field;

/// <summary>Where a weather field came from (also the value of the <c>weather.source</c> bus variable).</summary>
public enum WeatherFieldSource
{
    /// <summary>No field: the scenario's single column (menu, preset, METAR).</summary>
    Scenario = 0,

    /// <summary>NOAA/NCEP GFS 0.25° (public domain).</summary>
    Gfs = 1,

    /// <summary>ECMWF IFS Open Data 0.25° (CC BY 4.0).</summary>
    Ecmwf = 2,
}

/// <summary>One isobaric level of a column interpolated from a <see cref="WeatherField"/>.</summary>
/// <param name="Pressure">Pressure of the level, Pa.</param>
/// <param name="GeopotentialHeight">Geopotential height, gpm (NaN when the model has none here).</param>
/// <param name="Temperature">Temperature, K.</param>
/// <param name="SpecificHumidity">Specific humidity, kg/kg (NaN when the field has no humidity).</param>
/// <param name="WindEast">u, towards east, m/s.</param>
/// <param name="WindNorth">v, towards north, m/s.</param>
/// <param name="VerticalWind">w, upwards, m/s (NaN when the field has none).</param>
public readonly record struct FieldLevel(double Pressure, double GeopotentialHeight, double Temperature, double SpecificHumidity,
    double WindEast, double WindNorth, double VerticalWind);

/// <summary>Surface values of a column interpolated from a <see cref="WeatherField"/> (NaN = not in the field).</summary>
/// <param name="Pressure">Surface pressure at the model orography, Pa.</param>
/// <param name="GeopotentialHeight">Model orography, gpm.</param>
/// <param name="MeanSeaLevelPressure">Pressure reduced to MSL by the model, Pa.</param>
/// <param name="Temperature">2 m temperature, K.</param>
/// <param name="SpecificHumidity">2 m specific humidity, kg/kg.</param>
/// <param name="WindEast">10 m u, m/s.</param>
/// <param name="WindNorth">10 m v, m/s.</param>
/// <param name="BoundaryLayerHeight">Planetary boundary-layer depth above the surface, m.</param>
/// <param name="Gust">Surface wind gust, m/s.</param>
public readonly record struct FieldSurface(double Pressure, double GeopotentialHeight, double MeanSeaLevelPressure, double Temperature,
    double SpecificHumidity, double WindEast, double WindNorth, double BoundaryLayerHeight, double Gust);

/// <summary>Variables of a <see cref="WeatherField"/> on the isobaric levels.</summary>
public enum FieldLevelVariable
{
    /// <summary>Geopotential height, gpm.</summary>
    GeopotentialHeight,

    /// <summary>Temperature, K.</summary>
    Temperature,

    /// <summary>Specific humidity, kg/kg.</summary>
    SpecificHumidity,

    /// <summary>Wind towards east, m/s.</summary>
    WindEast,

    /// <summary>Wind towards north, m/s.</summary>
    WindNorth,

    /// <summary>Vertical wind, + up, m/s.</summary>
    VerticalWind,
}

/// <summary>Variables of a <see cref="WeatherField"/> at the surface.</summary>
public enum FieldSurfaceVariable
{
    /// <summary>Surface pressure, Pa.</summary>
    Pressure,

    /// <summary>Model orography, gpm.</summary>
    GeopotentialHeight,

    /// <summary>Mean-sea-level pressure, Pa.</summary>
    MeanSeaLevelPressure,

    /// <summary>2 m temperature, K.</summary>
    Temperature,

    /// <summary>2 m specific humidity, kg/kg.</summary>
    SpecificHumidity,

    /// <summary>10 m wind towards east, m/s.</summary>
    WindEast,

    /// <summary>10 m wind towards north, m/s.</summary>
    WindNorth,

    /// <summary>Boundary-layer depth, m.</summary>
    BoundaryLayerHeight,

    /// <summary>Surface gust, m/s.</summary>
    Gust,
}

/// <summary>
/// An immutable 4D weather field (research 14 B1 §3.1): a regular latitude/longitude grid × isobaric levels × a few
/// valid times, stored as structure-of-arrays (<c>float[]</c> per variable, index [time][level][row][column], rows south
/// to north, columns west to east). Built by <see cref="WeatherFieldBuilder"/> from GRIB2 (GFS, ECMWF); sampled by
/// <see cref="FieldColumnBuilder"/> into the column at a point and per aircraft by <see cref="FieldColumnCache"/>.
/// </summary>
/// <remarks>
/// <para>Interpolation: bilinear in the cell (fractional grid indices: linear inside the cell, continuous across its
/// edges), linear in time between the bracketing valid times. Outside its time range the field is held at the first or
/// last time (frozen; <see cref="WeatherFieldState.IsStale"/> reports it).</para>
/// <para>Heights stay in the model's geopotential metres. Memory: a 1 000 km region at 0.25° (~40 × 40 columns),
/// 21 levels, 6 variables and 3 times is ≈ 0.8 MB.</para>
/// <para>Thread-safe and allocation free to query.</para>
/// </remarks>
public sealed class WeatherField
{
    private readonly float[]?[] _level;
    private readonly float[]?[] _surface;
    private readonly double[] _pressures;
    private readonly double[] _timeSeconds;
    private readonly int _plane;   // Ni·Nj

    internal WeatherField(WeatherFieldSource source, string attribution, DateTime cycle, IReadOnlyList<DateTime> times, double southDeg,
        double westDeg, double stepDeg, int ni, int nj, IReadOnlyList<double> pressures, float[]?[] level, float[]?[] surface)
    {
        if (times.Count == 0)
            throw new ArgumentException("A field needs at least one time.", nameof(times));
        Source = source;
        Attribution = attribution;
        Cycle = cycle;
        Times = [.. times];
        SouthDeg = southDeg;
        WestDeg = westDeg;
        StepDeg = stepDeg;
        Ni = ni;
        Nj = nj;
        _pressures = [.. pressures];
        Pressures = [.. pressures];
        _level = level;
        _surface = surface;
        _plane = ni * nj;
        _timeSeconds = new double[times.Count];
        for (int i = 0; i < times.Count; i++)
            _timeSeconds[i] = (times[i] - times[0]).TotalSeconds;
    }

    /// <summary>The variable arrays (serialisation).</summary>
    internal (float[]?[] Level, float[]?[] Surface) Arrays => (_level, _surface);

    /// <summary>The model and centre.</summary>
    public WeatherFieldSource Source { get; }

    /// <summary>Credit line required by the data licence.</summary>
    public string Attribution { get; }

    /// <summary>Analysis time of the model cycle, UTC.</summary>
    public DateTime Cycle { get; }

    /// <summary>Valid times, ascending, UTC.</summary>
    public ImmutableArray<DateTime> Times { get; }

    /// <summary>First valid time, UTC.</summary>
    public DateTime FirstTime => Times[0];

    /// <summary>Last valid time, UTC.</summary>
    public DateTime LastTime => Times[^1];

    /// <summary>Latitude of the southernmost row, °.</summary>
    public double SouthDeg { get; }

    /// <summary>Longitude of the westernmost column, ° in [−180, 180).</summary>
    public double WestDeg { get; }

    /// <summary>Grid spacing in latitude and longitude, °.</summary>
    public double StepDeg { get; }

    /// <summary>Columns (west to east).</summary>
    public int Ni { get; }

    /// <summary>Rows (south to north).</summary>
    public int Nj { get; }

    /// <summary>Latitude of the northernmost row, °.</summary>
    public double NorthDeg => SouthDeg + (Nj - 1) * StepDeg;

    /// <summary>Longitude of the easternmost column, °.</summary>
    public double EastDeg => WestDeg + (Ni - 1) * StepDeg;

    /// <summary>Isobaric levels, Pa, descending (the lowest level first).</summary>
    public ImmutableArray<double> Pressures { get; }

    /// <summary>Number of isobaric levels.</summary>
    public int LevelCount => _pressures.Length;

    /// <summary>True when the field carries this level variable.</summary>
    public bool Has(FieldLevelVariable variable) => _level[(int)variable] is not null;

    /// <summary>True when the field carries this surface variable.</summary>
    public bool Has(FieldSurfaceVariable variable) => _surface[(int)variable] is not null;

    /// <summary>Seconds of <paramref name="utc"/> after <see cref="FirstTime"/>.</summary>
    public double SecondsOf(DateTime utc) => (utc - Times[0]).TotalSeconds;

    /// <summary>True when (<paramref name="latDeg"/>, <paramref name="lonDeg"/>) is inside the grid.</summary>
    public bool Contains(double latDeg, double lonDeg)
    {
        double y = (latDeg - SouthDeg) / StepDeg;
        double x = WrapLon(lonDeg - WestDeg) / StepDeg;
        return y >= 0 && y <= Nj - 1 && x >= 0 && x <= Ni - 1;
    }

    /// <summary>
    /// Distance from (<paramref name="latDeg"/>, <paramref name="lonDeg"/>) to the nearest edge of the grid, in grid
    /// cells (negative outside): the field source moves the region before the aircraft reaches the edge.
    /// </summary>
    public double CellsFromEdge(double latDeg, double lonDeg)
    {
        double y = (latDeg - SouthDeg) / StepDeg;
        double x = WrapLon(lonDeg - WestDeg) / StepDeg;
        return Math.Min(Math.Min(y, Nj - 1 - y), Math.Min(x, Ni - 1 - x));
    }

    /// <summary>A raw grid value (tests and tools): level variable at time index, level index, row and column.</summary>
    public float Value(FieldLevelVariable variable, int time, int level, int row, int column) =>
        _level[(int)variable] is { } a ? a[((time * _pressures.Length + level) * Nj + row) * Ni + column] : float.NaN;

    /// <summary>A raw surface value (tests and tools).</summary>
    public float Value(FieldSurfaceVariable variable, int time, int row, int column) =>
        _surface[(int)variable] is { } a ? a[(time * Nj + row) * Ni + column] : float.NaN;

    /// <summary>
    /// The column at a point and time: every isobaric level into <paramref name="levels"/> (at least
    /// <see cref="LevelCount"/> long) and the surface values. Bilinear in space, linear in time; outside the time range
    /// the nearest time. Allocation free.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The point is outside the grid.</exception>
    public FieldSurface SampleColumn(double latDeg, double lonDeg, DateTime utc, Span<FieldLevel> levels) =>
        SampleColumn(latDeg, lonDeg, SecondsOf(utc), levels);

    /// <summary>As <see cref="SampleColumn(double, double, DateTime, Span{FieldLevel})"/>, time in seconds after <see cref="FirstTime"/>.</summary>
    public FieldSurface SampleColumn(double latDeg, double lonDeg, double seconds, Span<FieldLevel> levels)
    {
        if (levels.Length < _pressures.Length)
            throw new ArgumentException("Level buffer shorter than the field's levels.", nameof(levels));
        var w = Weights(latDeg, lonDeg, seconds);
        for (int k = 0; k < _pressures.Length; k++)
        {
            levels[k] = new FieldLevel(_pressures[k],
                Level(FieldLevelVariable.GeopotentialHeight, k, w),
                Level(FieldLevelVariable.Temperature, k, w),
                Level(FieldLevelVariable.SpecificHumidity, k, w),
                Level(FieldLevelVariable.WindEast, k, w),
                Level(FieldLevelVariable.WindNorth, k, w),
                Level(FieldLevelVariable.VerticalWind, k, w));
        }
        return new FieldSurface(
            Surface(FieldSurfaceVariable.Pressure, w),
            Surface(FieldSurfaceVariable.GeopotentialHeight, w),
            Surface(FieldSurfaceVariable.MeanSeaLevelPressure, w),
            Surface(FieldSurfaceVariable.Temperature, w),
            Surface(FieldSurfaceVariable.SpecificHumidity, w),
            Surface(FieldSurfaceVariable.WindEast, w),
            Surface(FieldSurfaceVariable.WindNorth, w),
            Surface(FieldSurfaceVariable.BoundaryLayerHeight, w),
            Surface(FieldSurfaceVariable.Gust, w));
    }

    /// <summary>One surface variable at a point and time (NaN when the field lacks it).</summary>
    public double SampleSurface(FieldSurfaceVariable variable, double latDeg, double lonDeg, double seconds) =>
        Surface(variable, Weights(latDeg, lonDeg, seconds));

    /// <summary>Interpolation weights: the four corners and the two times.</summary>
    private readonly struct Stencil
    {
        public readonly int I0, I1, J0, J1, T0, T1;
        public readonly double Fx, Fy, Ft;

        public Stencil(int i0, int i1, int j0, int j1, int t0, int t1, double fx, double fy, double ft)
        {
            I0 = i0;
            I1 = i1;
            J0 = j0;
            J1 = j1;
            T0 = t0;
            T1 = t1;
            Fx = fx;
            Fy = fy;
            Ft = ft;
        }
    }

    private Stencil Weights(double latDeg, double lonDeg, double seconds)
    {
        double y = (latDeg - SouthDeg) / StepDeg;
        double x = WrapLon(lonDeg - WestDeg) / StepDeg;
        // A point a hair outside the grid (round-off at the edge) is clamped; anything farther is a caller error.
        const double Slack = 1e-6;
        if (y < -Slack || y > Nj - 1 + Slack || x < -Slack || x > Ni - 1 + Slack)
            throw new ArgumentOutOfRangeException(nameof(latDeg), $"({latDeg:0.###}, {lonDeg:0.###}) is outside the weather field.");
        y = Math.Clamp(y, 0, Nj - 1);
        x = Math.Clamp(x, 0, Ni - 1);
        int j0 = Math.Min((int)y, Math.Max(Nj - 2, 0)), i0 = Math.Min((int)x, Math.Max(Ni - 2, 0));
        int j1 = Math.Min(j0 + 1, Nj - 1), i1 = Math.Min(i0 + 1, Ni - 1);
        double fy = y - j0, fx = x - i0;

        int t0 = 0, t1 = 0;
        double ft = 0;
        int last = _timeSeconds.Length - 1;
        if (seconds >= _timeSeconds[last])
        {
            t0 = t1 = last;
        }
        else if (seconds > _timeSeconds[0])
        {
            while (t0 < last - 1 && _timeSeconds[t0 + 1] <= seconds)
                t0++;
            t1 = t0 + 1;
            ft = (seconds - _timeSeconds[t0]) / (_timeSeconds[t1] - _timeSeconds[t0]);
        }
        return new Stencil(i0, i1, j0, j1, t0, t1, fx, fy, ft);
    }

    private double Level(FieldLevelVariable variable, int k, in Stencil s)
    {
        if (_level[(int)variable] is not { } a)
            return double.NaN;
        int n = _pressures.Length;
        double v0 = Bilinear(a, ((s.T0 * n + k) * Nj) * Ni, s);
        if (s.Ft == 0)
            return v0;
        double v1 = Bilinear(a, ((s.T1 * n + k) * Nj) * Ni, s);
        return v0 + (v1 - v0) * s.Ft;
    }

    private double Surface(FieldSurfaceVariable variable, in Stencil s)
    {
        if (_surface[(int)variable] is not { } a)
            return double.NaN;
        double v0 = Bilinear(a, s.T0 * _plane, s);
        if (s.Ft == 0)
            return v0;
        double v1 = Bilinear(a, s.T1 * _plane, s);
        return v0 + (v1 - v0) * s.Ft;
    }

    private double Bilinear(float[] a, int plane, in Stencil s)
    {
        int r0 = plane + s.J0 * Ni, r1 = plane + s.J1 * Ni;
        double south = a[r0 + s.I0] + (a[r0 + s.I1] - (double)a[r0 + s.I0]) * s.Fx;
        double north = a[r1 + s.I0] + (a[r1 + s.I1] - (double)a[r1 + s.I0]) * s.Fx;
        return south + (north - south) * s.Fy;
    }

    /// <summary>A longitude difference wrapped to [−180, 180): fields are regional (less than half the globe wide).</summary>
    private static double WrapLon(double d) => ((d + 180) % 360 + 360) % 360 - 180;
}
