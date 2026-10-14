namespace WingSim.Environment.Atmosphere;

/// <summary>
/// One level of a sounding: geometric altitude above MSL (m), temperature (K) and dew point (K).
/// A <see cref="double.NaN"/> dew point means dry air at that level.
/// </summary>
public readonly record struct AtmosphereLevel(double AltitudeMsl, double Temperature, double DewPoint = double.NaN);

/// <summary>
/// Immutable vertical column of the atmosphere: a piecewise-linear temperature / dew-point profile in
/// geopotential height (inversions, isothermal layers, any sounding) with the pressure integrated
/// hydrostatically and exactly, layer by layer, and humidity entering through the virtual temperature.
/// </summary>
/// <remarks>
/// <para>
/// Hydrostatics: dp/dz = −p·g0/(R_d·T_v) in geopotential height z. With T_v linear in each layer
/// (lapse Γ) the solution is closed form (US-1976, NASA-TM-X-74335, eqs. 33a/33b):
/// Γ ≠ 0: p = p_b·[T_b/(T_b + Γ(z − z_b))]^(g0/(R_d·Γ)); Γ = 0: p = p_b·exp(−g0(z − z_b)/(R_d·T_b)).
/// Using the base pressures of every layer (the "pressure breakpoints", as JSBSim's
/// <c>FGStandardAtmosphere</c> recalculates them) makes each query one <c>Math.Pow</c>.
/// </para>
/// <para>
/// Above the highest level the column continues as ISA shifted by the deviation of that level, with that level's
/// water-vapour mixing ratio; below the lowest level the first layer's lapse rate is extrapolated. Humidity: the virtual-temperature profile
/// used for the hydrostatics is linear between levels with T_v evaluated at each level (vapour pressure
/// over pressure is computed from a dry first pass); the local density and speed of sound use the exact
/// local T_v. The resulting pressure error is far below a metre of altitude.
/// </para>
/// <para>Instances are immutable and thread-safe: build a new column to change the weather.</para>
/// </remarks>
public sealed class AtmosphereColumn
{
    private const double R = StandardAtmosphere.GasConstant;
    private const double G0 = StandardAtmosphere.G0;

    private readonly double[] _z;        // layer base, geopotential m (ascending)
    private readonly double[] _t;        // temperature at base, K
    private readonly double[] _lapse;    // dT/dz, K/m
    private readonly double[] _tv;       // virtual temperature at base, K
    private readonly double[] _tvLapse;  // dTv/dz
    private readonly double[] _p;        // pressure at base, Pa
    private readonly double[] _td;       // dew point at base, K (NaN = dry)
    private readonly double[] _tdLapse;
    private readonly AtmosphereLevel[] _levels;

    /// <summary>Standard day (ISA, 1013.25 hPa).</summary>
    public static AtmosphereColumn Standard { get; } = Isa();

    private AtmosphereColumn(AtmosphereLevel[] levels, PressureAnchor anchor)
    {
        if (levels.Length == 0)
            throw new ArgumentException("A column needs at least one level.", nameof(levels));
        Array.Sort(levels, static (a, b) => a.AltitudeMsl.CompareTo(b.AltitudeMsl));
        for (int i = 0; i < levels.Length; i++)
        {
            if (!(levels[i].Temperature > 0))
                throw new ArgumentException("Temperatures must be positive kelvin.", nameof(levels));
            if (i > 0 && levels[i].AltitudeMsl - levels[i - 1].AltitudeMsl < 1e-3)
                throw new ArgumentException("Levels must have distinct altitudes.", nameof(levels));
        }
        _levels = levels;

        // Nodes: user levels, then the ISA breakpoints above the top level shifted by its deviation.
        var top = levels[^1];
        double zTop = StandardAtmosphere.GeometricToGeopotential(top.AltitudeMsl);
        double bias = top.Temperature - StandardAtmosphere.TemperatureAtGeopotential(zTop);
        double depression = double.IsNaN(top.DewPoint) ? double.NaN : top.Temperature - top.DewPoint;
        var z = new List<double>();
        var t = new List<double>();
        var td = new List<double>();
        foreach (var l in levels)
        {
            z.Add(StandardAtmosphere.GeometricToGeopotential(l.AltitudeMsl));
            t.Add(l.Temperature);
            td.Add(double.IsNaN(l.DewPoint) ? double.NaN : Math.Min(l.DewPoint, l.Temperature));
        }
        foreach (double hb in StandardAtmosphere.LayerBaseHeights)
        {
            if (hb <= zTop + 1.0)
                continue;
            double tb = StandardAtmosphere.TemperatureAtGeopotential(hb) + bias;
            z.Add(hb);
            t.Add(tb);
            td.Add(tb - depression); // provisional (the dry pass ignores it): replaced by the mixing-ratio continuation below
        }
        if (z.Count == 1)
        {
            // A single level above the ISA model's top: isothermal continuation.
            z.Add(z[0] + 10000);
            t.Add(t[0]);
            td.Add(td[0]);
        }

        int n = z.Count;
        _z = [.. z];
        _t = [.. t];
        _td = [.. td];
        _lapse = new double[n];
        _tdLapse = new double[n];
        _tv = new double[n];
        _tvLapse = new double[n];
        _p = new double[n];
        for (int i = 0; i < n - 1; i++)
        {
            double dz = _z[i + 1] - _z[i];
            _lapse[i] = (_t[i + 1] - _t[i]) / dz;
            _tdLapse[i] = double.IsNaN(_td[i]) || double.IsNaN(_td[i + 1]) ? 0 : (_td[i + 1] - _td[i]) / dz;
        }
        _lapse[n - 1] = 0;  // isothermal above the last ISA breakpoint (84.852 km)
        _tdLapse[n - 1] = 0;

        // Pass 1 integrates with dry temperature; pass 2 with T_v from the vapour pressure at each node.
        Array.Copy(_t, _tv, n);
        Array.Copy(_lapse, _tvLapse, n);
        Integrate(anchor);
        if (HasHumidity)
        {
            // Above the sounding the air keeps the top level's water-vapour mixing ratio (e ∝ p): that is how the
            // stratosphere holds its few ppm of water. Carrying the top level's dew-point depression up instead (the old
            // continuation) followed the stratospheric warming to more vapour than air above ≈ 33 km (e > p): NaN
            // pressure, density and speed of sound there, which reached the trim solver at 130 000 ft.
            int topNode = levels.Length - 1;
            if (!double.IsNaN(_td[topNode]))
            {
                double mixing = Humidity.SaturationVaporPressure(_td[topNode]) / _p[topNode];
                for (int i = topNode + 1; i < n; i++)
                    _td[i] = Math.Min(Humidity.DewPoint(mixing * _p[i]), _t[i]);
                for (int i = topNode; i < n - 1; i++)
                    _tdLapse[i] = (_td[i + 1] - _td[i]) / (_z[i + 1] - _z[i]);
            }
            for (int i = 0; i < n; i++)
                _tv[i] = Humidity.VirtualTemperature(_t[i], _p[i], VaporPressureAtNode(i));
            for (int i = 0; i < n - 1; i++)
                _tvLapse[i] = (_tv[i + 1] - _tv[i]) / (_z[i + 1] - _z[i]);
            _tvLapse[n - 1] = 0;
            Integrate(anchor);
        }
        SeaLevelPressure = PressureAtGeopotential(0);
    }

    /// <summary>The levels the column was built from, sorted by altitude.</summary>
    public IReadOnlyList<AtmosphereLevel> Levels => _levels;

    /// <summary>True pressure at mean sea level, Pa (this is <i>not</i> QNH unless the day is ISA).</summary>
    public double SeaLevelPressure { get; }

    /// <summary>True if any level carries a dew point.</summary>
    public bool HasHumidity => Array.Exists(_td, static d => !double.IsNaN(d));

    /// <summary>ISA with a uniform temperature deviation (K) and a sea-level pressure (Pa).</summary>
    public static AtmosphereColumn Isa(double isaDeviation = 0, double seaLevelPressure = StandardAtmosphere.SeaLevelPressure) =>
        new([new AtmosphereLevel(0, StandardAtmosphere.SeaLevelTemperature + isaDeviation)], PressureAnchor.AtSeaLevel(seaLevelPressure));

    /// <summary>A column through the given levels, anchored by a known pressure.</summary>
    public static AtmosphereColumn FromLevels(IEnumerable<AtmosphereLevel> levels, PressureAnchor anchor) =>
        new([.. levels], anchor);

    /// <summary>
    /// A column anchored by a METAR QNH at an aerodrome: the station pressure is the one an altimeter set
    /// to QNH needs to read the field elevation (ICAO Doc 8896 reduction through the ISA), and the real
    /// temperature profile is then integrated from the station — so true altitudes away from the field
    /// differ from indicated ones exactly as in a real cold or hot day.
    /// </summary>
    public static AtmosphereColumn FromQnh(IEnumerable<AtmosphereLevel> levels, double qnh, double fieldElevation)
    {
        double stationPressure = StandardAtmosphere.Pressure(fieldElevation + StandardAtmosphere.PressureAltitude(qnh));
        return new([.. levels], PressureAnchor.AtStation(fieldElevation, stationPressure));
    }

    /// <summary>The QNH (Pa) a station at <paramref name="fieldElevation"/> would report in this column.</summary>
    public double Qnh(double fieldElevation) =>
        StandardAtmosphere.Pressure(StandardAtmosphere.PressureAltitude(Pressure(fieldElevation)) - fieldElevation);

    /// <summary>Temperature (K) at a geometric altitude above MSL.</summary>
    public double Temperature(double altitudeMsl)
    {
        double z = StandardAtmosphere.GeometricToGeopotential(altitudeMsl);
        int i = LayerOf(z);
        return _t[i] + _lapse[i] * (z - _z[i]);
    }

    /// <summary>Pressure (Pa) at a geometric altitude above MSL.</summary>
    public double Pressure(double altitudeMsl) => PressureAtGeopotential(StandardAtmosphere.GeometricToGeopotential(altitudeMsl));

    /// <summary>Temperature deviation from ISA (K) at a geometric altitude.</summary>
    public double IsaDeviation(double altitudeMsl) => Temperature(altitudeMsl) - StandardAtmosphere.Temperature(altitudeMsl);

    /// <summary>Full thermodynamic state at a geometric altitude above MSL. Allocation free.</summary>
    public AtmosphereSample Sample(double altitudeMsl)
    {
        double z = StandardAtmosphere.GeometricToGeopotential(altitudeMsl);
        int i = LayerOf(z);
        double dz = z - _z[i];
        double t = _t[i] + _lapse[i] * dz;
        double p = LayerPressure(i, dz);
        double e = 0;
        if (!double.IsNaN(_td[i]))
        {
            double td = Math.Min(_td[i] + _tdLapse[i] * dz, t);
            e = Humidity.SaturationVaporPressure(td);
        }
        return StandardAtmosphere.FromTemperaturePressure(t, p, e);
    }

    /// <summary>
    /// Temperature (K), pressure (Pa) and vapour pressure (Pa, 0 = dry) at a geometric altitude: the state
    /// <see cref="Sample"/> derives density, speed of sound and viscosity from, for callers that correct it first (the
    /// weather field's per-aircraft cache). Allocation free.
    /// </summary>
    public void State(double altitudeMsl, out double temperature, out double pressure, out double vaporPressure)
    {
        double z = StandardAtmosphere.GeometricToGeopotential(altitudeMsl);
        int i = LayerOf(z);
        double dz = z - _z[i];
        temperature = _t[i] + _lapse[i] * dz;
        pressure = LayerPressure(i, dz);
        vaporPressure = double.IsNaN(_td[i]) ? 0 : Humidity.SaturationVaporPressure(Math.Min(_td[i] + _tdLapse[i] * dz, temperature));
    }

    private double VaporPressureAtNode(int i) =>
        double.IsNaN(_td[i]) ? 0 : Humidity.SaturationVaporPressure(_td[i]);

    private double PressureAtGeopotential(double z)
    {
        int i = LayerOf(z);
        return LayerPressure(i, z - _z[i]);
    }

    private double LayerPressure(int i, double dz)
    {
        double tvb = _tv[i], l = _tvLapse[i];
        return l == 0.0
            ? _p[i] * Math.Exp(-G0 * dz / (R * tvb))
            : _p[i] * Math.Pow(tvb / (tvb + l * dz), G0 / (R * l));
    }

    /// <summary>Largest i with z_i ≤ z (0 below the first node): binary search, no state.</summary>
    private int LayerOf(double z)
    {
        int lo = 0, hi = _z.Length - 1;
        if (z <= _z[0])
            return 0;
        if (z >= _z[hi])
            return hi;
        while (hi - lo > 1)
        {
            int mid = (lo + hi) >> 1;
            if (_z[mid] <= z) lo = mid;
            else hi = mid;
        }
        return lo;
    }

    /// <summary>Base pressures: ln p relative to node 0, then shifted so the anchor pressure holds.</summary>
    private void Integrate(PressureAnchor anchor)
    {
        _p[0] = 1.0;
        for (int i = 1; i < _p.Length; i++)
            _p[i] = LayerPressure(i - 1, _z[i] - _z[i - 1]);
        double zAnchor = StandardAtmosphere.GeometricToGeopotential(anchor.AltitudeMsl);
        double scale = anchor.Pressure / PressureAtGeopotential(zAnchor);
        for (int i = 0; i < _p.Length; i++)
            _p[i] *= scale;
    }
}

/// <summary>A pressure known at one geometric altitude, from which the column is integrated up and down.</summary>
public readonly record struct PressureAnchor(double AltitudeMsl, double Pressure)
{
    /// <summary>True mean-sea-level pressure (e.g. the MSLP of a GRIB field).</summary>
    public static PressureAnchor AtSeaLevel(double pressure) => new(0, pressure);

    /// <summary>Station pressure (QFE) measured at <paramref name="elevation"/>.</summary>
    public static PressureAnchor AtStation(double elevation, double pressure) => new(elevation, pressure);
}
