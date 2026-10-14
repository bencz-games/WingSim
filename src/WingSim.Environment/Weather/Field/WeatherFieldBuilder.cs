using WingSim.Environment.Atmosphere;
using WingSim.Environment.Weather.Field.Grib2;

namespace WingSim.Environment.Weather.Field;

/// <summary>
/// Builds a <see cref="WeatherField"/> from decoded GRIB2 fields (any number of files: one per forecast hour). Knows the
/// parameters of NCEP's GFS (<c>pgrb2.0p25</c>) and ECMWF's Open Data: geopotential height or geopotential, temperature,
/// specific humidity (or relative humidity), u, v, vertical velocity (w, or ω converted with the hydrostatic density) on
/// isobaric levels; surface pressure, orography, MSL pressure, 2 m temperature and humidity (or dew point), 10 m wind,
/// boundary-layer height and gust at the surface. Grids are re-ordered south-to-north, west-to-east; the longitude of the
/// west edge is wrapped to [−180, 180).
/// </summary>
/// <remarks>
/// A level is kept when its geopotential and temperature exist at every time; an optional variable when it exists at
/// every kept level and time (otherwise it is left out, and the column treats it as absent: dry air, no vertical wind).
/// Statistically processed products (templates 4.8, 4.11) are ignored.
/// </remarks>
public static class WeatherFieldBuilder
{
    /// <summary>Attribution line of NOAA/NCEP GFS data.</summary>
    public const string GfsAttribution = "Weather field: NOAA/NCEP GFS (public domain)";

    /// <summary>Attribution line of ECMWF Open Data (CC BY 4.0 requires it).</summary>
    public const string EcmwfAttribution = "Weather field: © ECMWF, CC BY 4.0 (IFS Open Data)";

    private const int LevelVariables = 6;
    private const int SurfaceVariables = 9;

    /// <summary>
    /// The field of every usable GRIB2 field in <paramref name="fields"/>, optionally only inside <paramref name="region"/>
    /// (snapped outwards to the grid): global messages (AWS, ECMWF) are decoded one at a time and only the region is kept.
    /// </summary>
    /// <exception cref="InvalidDataException">The fields share no grid or hold no complete level.</exception>
    public static WeatherField FromGrib(IEnumerable<Grib2Field> fields, WeatherFieldSource source, string? attribution = null,
        WeatherFieldRegion? region = null)
    {
        ArgumentNullException.ThrowIfNull(fields);
        var list = new List<Grib2Field>();
        foreach (var f in fields)
        {
            if (f.Parameter.Discipline == 0 && f.ProductTemplate is 0 or 1)
                list.Add(f);
        }
        if (list.Count == 0)
            throw new InvalidDataException("No usable GRIB2 field.");
        var grid = list[0].Grid;
        if (Math.Abs(grid.IncrementIDeg - grid.IncrementJDeg) > 1e-6)
            throw new NotSupportedException($"Grid increments differ ({grid.IncrementIDeg}° × {grid.IncrementJDeg}°).");
        if (grid.JConsecutive)
            throw new NotSupportedException("GRIB2 grids with consecutive points along meridians are not supported.");

        // Classify.
        var level = new Dictionary<(int Var, double P, DateTime T), Grib2Field>();
        var levelRh = new Dictionary<(double P, DateTime T), Grib2Field>();
        var levelOmega = new Dictionary<(double P, DateTime T), Grib2Field>();
        var surface = new Dictionary<(int Var, DateTime T), Grib2Field>();
        var dewPoint2m = new Dictionary<DateTime, Grib2Field>();
        var times = new SortedSet<DateTime>();
        DateTime cycle = DateTime.MaxValue;
        foreach (var f in list)
        {
            if (f.Grid != grid)
                throw new InvalidDataException($"GRIB2 fields on different grids ({f.Grid} and {grid}).");
            var t = f.ValidTime;
            var p = f.Parameter;
            int c = p.Category, n = p.Number, lt = f.Level.Type;
            double lv = f.Level.Value;
            if (f.ReferenceTime < cycle)
                cycle = f.ReferenceTime;
            if (lt == Grib2Level.Isobaric)
            {
                int v = (c, n) switch
                {
                    (3, 5) or (3, 4) => (int)FieldLevelVariable.GeopotentialHeight,
                    (0, 0) => (int)FieldLevelVariable.Temperature,
                    (1, 0) => (int)FieldLevelVariable.SpecificHumidity,
                    (2, 2) => (int)FieldLevelVariable.WindEast,
                    (2, 3) => (int)FieldLevelVariable.WindNorth,
                    (2, 9) => (int)FieldLevelVariable.VerticalWind,
                    _ => -1,
                };
                if (v >= 0)
                    level[(v, lv, t)] = f;
                else if ((c, n) == (1, 1))
                    levelRh[(lv, t)] = f;
                else if ((c, n) == (2, 8))
                    levelOmega[(lv, t)] = f;
                times.Add(t);
                continue;
            }
            int s = (c, n, lt) switch
            {
                (3, 0, Grib2Level.Surface) => (int)FieldSurfaceVariable.Pressure,
                (3, 5, Grib2Level.Surface) or (3, 4, Grib2Level.Surface) => (int)FieldSurfaceVariable.GeopotentialHeight,
                (3, 1, Grib2Level.MeanSeaLevel) or (3, 0, Grib2Level.MeanSeaLevel) => (int)FieldSurfaceVariable.MeanSeaLevelPressure,
                (0, 0, Grib2Level.HeightAboveGround) when Math.Abs(lv - 2) < 0.01 => (int)FieldSurfaceVariable.Temperature,
                (1, 0, Grib2Level.HeightAboveGround) when Math.Abs(lv - 2) < 0.01 => (int)FieldSurfaceVariable.SpecificHumidity,
                (2, 2, Grib2Level.HeightAboveGround) when Math.Abs(lv - 10) < 0.01 => (int)FieldSurfaceVariable.WindEast,
                (2, 3, Grib2Level.HeightAboveGround) when Math.Abs(lv - 10) < 0.01 => (int)FieldSurfaceVariable.WindNorth,
                (3, 196, Grib2Level.Surface) when source == WeatherFieldSource.Gfs => (int)FieldSurfaceVariable.BoundaryLayerHeight,
                (3, 18, Grib2Level.Surface) => (int)FieldSurfaceVariable.BoundaryLayerHeight,
                (2, 22, Grib2Level.Surface) => (int)FieldSurfaceVariable.Gust,
                _ => -1,
            };
            if (s >= 0)
            {
                surface[(s, t)] = f;
                // The orography does not change: ECMWF sends it with the analysis only.
                times.Add(t);
            }
            else if ((c, n, lt) == (0, 6, Grib2Level.HeightAboveGround) && Math.Abs(lv - 2) < 0.01)
            {
                dewPoint2m[t] = f;
            }
        }

        // Times with the core of the field (geopotential and temperature somewhere); levels complete at all of them.
        var validTimes = new List<DateTime>();
        foreach (var t in times)
        {
            foreach (var key in level.Keys)
            {
                if (key.T == t && key.Var == (int)FieldLevelVariable.Temperature)
                {
                    validTimes.Add(t);
                    break;
                }
            }
        }
        var pressures = new SortedSet<double>(Comparer<double>.Create(static (a, b) => b.CompareTo(a)));
        foreach (var key in level.Keys)
        {
            if (key.Var == (int)FieldLevelVariable.Temperature && key.P > 0)
                pressures.Add(key.P);
        }
        var kept = new List<double>();
        foreach (double p in pressures)
        {
            bool complete = true;
            foreach (var t in validTimes)
            {
                complete &= level.ContainsKey(((int)FieldLevelVariable.GeopotentialHeight, p, t))
                    && level.ContainsKey(((int)FieldLevelVariable.Temperature, p, t));
            }
            if (complete)
                kept.Add(p);
        }
        if (validTimes.Count == 0 || kept.Count == 0)
            throw new InvalidDataException("The GRIB2 fields hold no isobaric level with both geopotential and temperature.");

        var window = Window.Of(grid, region);
        int ni = window.Ni, nj = window.Nj, plane = ni * nj, nt = validTimes.Count, nk = kept.Count;
        var levelArrays = new float[]?[LevelVariables];
        var scratch = new float[grid.Count];
        for (int v = 0; v < LevelVariables; v++)
        {
            if (!AllPresent(level, v, kept, validTimes))
                continue;
            var a = new float[nt * nk * plane];
            for (int t = 0; t < nt; t++)
            {
                for (int k = 0; k < nk; k++)
                    Fill(level[(v, kept[k], validTimes[t])], window, scratch, a.AsSpan((t * nk + k) * plane, plane));
            }
            if (v == (int)FieldLevelVariable.GeopotentialHeight)
                ToGeopotentialHeight(level, kept, validTimes, a, plane);
            levelArrays[v] = a;
        }

        // Humidity from relative humidity when the specific humidity is missing (with respect to water).
        var tArray = levelArrays[(int)FieldLevelVariable.Temperature]!;
        if (levelArrays[(int)FieldLevelVariable.SpecificHumidity] is null && AllPresent(levelRh, kept, validTimes))
        {
            var q = new float[nt * nk * plane];
            for (int t = 0; t < nt; t++)
            {
                for (int k = 0; k < nk; k++)
                {
                    var dst = q.AsSpan((t * nk + k) * plane, plane);
                    Fill(levelRh[(kept[k], validTimes[t])], window, scratch, dst);
                    var temp = tArray.AsSpan((t * nk + k) * plane, plane);
                    for (int i = 0; i < plane; i++)
                    {
                        double e = Humidity.VaporPressureFromRelativeHumidity(temp[i], dst[i] / 100.0);
                        dst[i] = (float)SpecificHumidity(e, kept[k]);
                    }
                }
            }
            levelArrays[(int)FieldLevelVariable.SpecificHumidity] = q;
        }

        // Vertical wind from ω when w is missing: w = −ω/(ρg), ρ = p/(R_d·T_v).
        if (levelArrays[(int)FieldLevelVariable.VerticalWind] is null && AllPresent(levelOmega, kept, validTimes))
        {
            var w = new float[nt * nk * plane];
            var qArray = levelArrays[(int)FieldLevelVariable.SpecificHumidity];
            for (int t = 0; t < nt; t++)
            {
                for (int k = 0; k < nk; k++)
                {
                    int o = (t * nk + k) * plane;
                    var dst = w.AsSpan(o, plane);
                    Fill(levelOmega[(kept[k], validTimes[t])], window, scratch, dst);
                    for (int i = 0; i < plane; i++)
                    {
                        double tv = tArray[o + i] * (1 + 0.608 * (qArray is null ? 0 : qArray[o + i]));
                        double rho = kept[k] / (StandardAtmosphere.GasConstant * tv);
                        dst[i] = (float)(-dst[i] / (rho * StandardAtmosphere.G0));
                    }
                }
            }
            levelArrays[(int)FieldLevelVariable.VerticalWind] = w;
        }

        var surfaceArrays = new float[]?[SurfaceVariables];
        for (int s = 0; s < SurfaceVariables; s++)
        {
            bool all = true, any = false;
            foreach (var t in validTimes)
            {
                bool has = surface.ContainsKey((s, t));
                all &= has;
                any |= has;
            }
            if (!any)
                continue;
            if (!all && s != (int)FieldSurfaceVariable.GeopotentialHeight)
                continue;
            var a = new float[nt * plane];
            Grib2Field? previous = null;
            for (int t = 0; t < nt; t++)
            {
                // The orography may come once (ECMWF: with the analysis): reuse the nearest earlier one.
                var f = surface.TryGetValue((s, validTimes[t]), out var g) ? g : previous;
                if (f is null)
                {
                    foreach (var key in surface.Keys)
                    {
                        if (key.Var == s)
                            f = surface[key];
                    }
                }
                Fill(f!, window, scratch, a.AsSpan(t * plane, plane));
                if (s == (int)FieldSurfaceVariable.GeopotentialHeight && f!.Parameter.Number == 4)
                {
                    var span = a.AsSpan(t * plane, plane);
                    for (int i = 0; i < plane; i++)
                        span[i] = (float)(span[i] / StandardAtmosphere.G0);
                }
                previous = f;
            }
            surfaceArrays[s] = a;
        }

        // 2 m specific humidity from the 2 m dew point and the surface pressure (ECMWF).
        if (surfaceArrays[(int)FieldSurfaceVariable.SpecificHumidity] is null && surfaceArrays[(int)FieldSurfaceVariable.Pressure] is { } ps)
        {
            bool all = true;
            foreach (var t in validTimes)
                all &= dewPoint2m.ContainsKey(t);
            if (all)
            {
                var q = new float[nt * plane];
                for (int t = 0; t < nt; t++)
                {
                    var dst = q.AsSpan(t * plane, plane);
                    Fill(dewPoint2m[validTimes[t]], window, scratch, dst);
                    for (int i = 0; i < plane; i++)
                        dst[i] = (float)SpecificHumidity(Humidity.SaturationVaporPressure(dst[i]), ps[t * plane + i]);
                }
                surfaceArrays[(int)FieldSurfaceVariable.SpecificHumidity] = q;
            }
        }

        double west = ((window.WestDeg + 180) % 360 + 360) % 360 - 180;
        return new WeatherField(source, attribution ?? (source == WeatherFieldSource.Ecmwf ? EcmwfAttribution : GfsAttribution),
            cycle, validTimes, window.SouthDeg, west, grid.IncrementIDeg, ni, nj, kept, levelArrays, surfaceArrays);
    }

    /// <summary>
    /// One field of the valid times of several (each forecast hour downloaded and cached separately). The grids and the
    /// levels must match; a variable is kept when every part has it; a time present twice is taken from the later cycle.
    /// </summary>
    public static WeatherField Merge(IReadOnlyList<WeatherField> fields)
    {
        ArgumentNullException.ThrowIfNull(fields);
        if (fields.Count == 0)
            throw new ArgumentException("Nothing to merge.", nameof(fields));
        if (fields.Count == 1)
            return fields[0];
        var first = fields[0];
        foreach (var f in fields)
        {
            if (f.Ni != first.Ni || f.Nj != first.Nj || Math.Abs(f.SouthDeg - first.SouthDeg) > 1e-9 || Math.Abs(f.WestDeg - first.WestDeg) > 1e-9
                || Math.Abs(f.StepDeg - first.StepDeg) > 1e-12 || !f.Pressures.SequenceEqual(first.Pressures))
                throw new ArgumentException("Weather fields on different grids or levels cannot be merged.", nameof(fields));
        }
        // (time, field, index of the time in it), latest cycle wins on duplicates.
        var byTime = new SortedDictionary<DateTime, (WeatherField Field, int Index)>();
        foreach (var f in fields)
        {
            for (int t = 0; t < f.Times.Length; t++)
            {
                if (!byTime.TryGetValue(f.Times[t], out var existing) || existing.Field.Cycle < f.Cycle)
                    byTime[f.Times[t]] = (f, t);
            }
        }
        int plane = first.Ni * first.Nj, nk = first.LevelCount, nt = byTime.Count;
        var level = new float[]?[LevelVariables];
        var surface = new float[]?[SurfaceVariables];
        for (int v = 0; v < LevelVariables; v++)
        {
            if (!fields.All(f => f.Arrays.Level[v] is not null))
                continue;
            var a = new float[nt * nk * plane];
            int t = 0;
            foreach (var (_, (f, index)) in byTime)
            {
                Array.Copy(f.Arrays.Level[v]!, index * nk * plane, a, t * nk * plane, nk * plane);
                t++;
            }
            level[v] = a;
        }
        for (int v = 0; v < SurfaceVariables; v++)
        {
            if (!fields.All(f => f.Arrays.Surface[v] is not null))
                continue;
            var a = new float[nt * plane];
            int t = 0;
            foreach (var (_, (f, index)) in byTime)
            {
                Array.Copy(f.Arrays.Surface[v]!, index * plane, a, t * plane, plane);
                t++;
            }
            surface[v] = a;
        }
        var cycle = fields.Min(f => f.Cycle);
        return new WeatherField(first.Source, first.Attribution, cycle, [.. byTime.Keys], first.SouthDeg, first.WestDeg, first.StepDeg,
            first.Ni, first.Nj, first.Pressures, level, surface);
    }

    /// <summary>Specific humidity q = εe/(p − (1 − ε)e), kg/kg.</summary>
    public static double SpecificHumidity(double vaporPressure, double pressure) =>
        Humidity.Epsilon * vaporPressure / (pressure - (1 - Humidity.Epsilon) * vaporPressure);

    /// <summary>Vapour pressure e = qp/(ε + (1 − ε)q), Pa: the inverse of <see cref="SpecificHumidity"/>.</summary>
    public static double VaporPressure(double specificHumidity, double pressure) =>
        specificHumidity * pressure / (Humidity.Epsilon + (1 - Humidity.Epsilon) * specificHumidity);

    private static bool AllPresent(Dictionary<(int Var, double P, DateTime T), Grib2Field> map, int v, List<double> pressures, List<DateTime> times)
    {
        foreach (var t in times)
        {
            foreach (double p in pressures)
            {
                if (!map.ContainsKey((v, p, t)))
                    return false;
            }
        }
        return true;
    }

    private static bool AllPresent(Dictionary<(double P, DateTime T), Grib2Field> map, List<double> pressures, List<DateTime> times)
    {
        foreach (var t in times)
        {
            foreach (double p in pressures)
            {
                if (!map.ContainsKey((p, t)))
                    return false;
            }
        }
        return true;
    }

    private static void ToGeopotentialHeight(Dictionary<(int Var, double P, DateTime T), Grib2Field> level, List<double> pressures,
        List<DateTime> times, float[] a, int plane)
    {
        int nk = pressures.Count;
        for (int t = 0; t < times.Count; t++)
        {
            for (int k = 0; k < nk; k++)
            {
                if (level[((int)FieldLevelVariable.GeopotentialHeight, pressures[k], times[t])].Parameter.Number != 4)
                    continue;
                var span = a.AsSpan((t * nk + k) * plane, plane);
                for (int i = 0; i < plane; i++)
                    span[i] = (float)(span[i] / StandardAtmosphere.G0);
            }
        }
    }

    /// <summary>
    /// Decodes <paramref name="field"/> and copies the window into <paramref name="destination"/>, rows south to north,
    /// columns west to east.
    /// </summary>
    private static void Fill(Grib2Field field, in Window w, float[] scratch, Span<float> destination)
    {
        field.Decode(scratch);
        var grid = field.Grid;
        int gni = grid.Ni, gnj = grid.Nj;
        for (int r = 0; r < w.Nj; r++)
        {
            int j = w.J0 + r;                                   // south-to-north index in the full grid
            int row = grid.JPositive ? j : gnj - 1 - j;          // row in the message
            var dst = destination.Slice(r * w.Ni, w.Ni);
            int rowStart = row * gni;
            for (int c = 0; c < w.Ni; c++)
            {
                int i = (w.I0 + c) % gni;                       // west-to-east index in the full grid
                dst[c] = scratch[rowStart + (grid.IPositive ? i : gni - 1 - i)];
            }
        }
    }

    /// <summary>The part of a grid kept: first column and row (west-to-east, south-to-north indices) and size.</summary>
    private readonly record struct Window(int I0, int J0, int Ni, int Nj, double WestDeg, double SouthDeg)
    {
        public static Window Of(Grib2Grid grid, WeatherFieldRegion? region)
        {
            double d = grid.IncrementIDeg;
            double west = grid.IPositive ? grid.FirstLongitudeDeg : grid.FirstLongitudeDeg - (grid.Ni - 1) * d;
            double south = grid.JPositive ? grid.FirstLatitudeDeg : grid.FirstLatitudeDeg - (grid.Nj - 1) * d;
            if (region is not { } r)
                return new Window(0, 0, grid.Ni, grid.Nj, west, south);
            bool global = Math.Abs(grid.Ni * d - 360) < 1e-6;
            int j0 = Math.Max(0, (int)Math.Floor((r.SouthDeg - south) / d + 1e-9));
            int j1 = Math.Min(grid.Nj - 1, (int)Math.Ceiling((r.NorthDeg - south) / d - 1e-9));
            double dw = ((r.WestDeg - west) % 360 + 360) % 360;
            int i0 = (int)Math.Floor(dw / d + 1e-9);
            int width = (int)Math.Ceiling(r.WidthDeg / d - 1e-9) + 1;
            if (!global)
            {
                if (dw > 180)
                    i0 = 0; // the region starts west of the grid
                i0 = Math.Clamp(i0, 0, grid.Ni - 1);
                width = Math.Min(width, grid.Ni - i0);
            }
            if (j1 - j0 < 1 || width < 2)
                throw new InvalidDataException($"The region {r} does not overlap the GRIB2 grid.");
            return new Window(i0, j0, width, j1 - j0 + 1, west + i0 * d, south + j0 * d);
        }
    }
}

/// <summary>A latitude/longitude box, degrees (west and east may cross the antimeridian).</summary>
/// <param name="SouthDeg">Southern edge, °.</param>
/// <param name="NorthDeg">Northern edge, °.</param>
/// <param name="WestDeg">Western edge, °.</param>
/// <param name="EastDeg">Eastern edge, °.</param>
public readonly record struct WeatherFieldRegion(double SouthDeg, double NorthDeg, double WestDeg, double EastDeg)
{
    /// <summary>Width of the box in longitude, ° (0–360).</summary>
    public double WidthDeg => ((EastDeg - WestDeg) % 360 + 360) % 360;

    /// <summary>
    /// A box of about <paramref name="halfSizeMetres"/> each way around a point, snapped outwards to a grid of
    /// <paramref name="stepDeg"/> with <paramref name="marginCells"/> extra cells (the cache's gradient stencil).
    /// </summary>
    public static WeatherFieldRegion Around(double latDeg, double lonDeg, double halfSizeMetres, double stepDeg = 0.25, int marginCells = 2)
    {
        double dLat = halfSizeMetres / 111_195.0;
        double dLon = dLat / Math.Max(Math.Cos(latDeg * Math.PI / 180), 0.1);
        double m = marginCells * stepDeg;
        double south = Math.Max(-90, Math.Floor((latDeg - dLat) / stepDeg) * stepDeg - m);
        double north = Math.Min(90, Math.Ceiling((latDeg + dLat) / stepDeg) * stepDeg + m);
        double west = Math.Floor((lonDeg - dLon) / stepDeg) * stepDeg - m;
        double east = Math.Ceiling((lonDeg + dLon) / stepDeg) * stepDeg + m;
        return new WeatherFieldRegion(south, north, Wrap(west), Wrap(east));
    }

    /// <summary>True when the point is inside the box.</summary>
    public bool Contains(double latDeg, double lonDeg) =>
        latDeg >= SouthDeg && latDeg <= NorthDeg && ((lonDeg - WestDeg) % 360 + 360) % 360 <= WidthDeg;

    /// <summary>True when <paramref name="other"/> lies entirely inside this box.</summary>
    public bool Covers(WeatherFieldRegion other) =>
        other.SouthDeg >= SouthDeg - 1e-9 && other.NorthDeg <= NorthDeg + 1e-9
        && ((other.WestDeg - WestDeg) % 360 + 360) % 360 + other.WidthDeg <= WidthDeg + 1e-9;

    private static double Wrap(double lon) => ((lon + 180) % 360 + 360) % 360 - 180;
}
