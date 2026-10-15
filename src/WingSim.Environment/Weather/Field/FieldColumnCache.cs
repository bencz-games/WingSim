using System.Diagnostics;
using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;
using WingSim.Environment.Atmosphere;

namespace WingSim.Environment.Weather.Field;

/// <summary>The air at a point from a <see cref="FieldColumnCache"/>.</summary>
/// <param name="Air">Thermodynamic state (humidity included).</param>
/// <param name="WindNed">Mean wind of the field (horizontal and vertical), NED, m/s.</param>
public readonly record struct FieldAir(AtmosphereSample Air, Vec3d WindNed);

/// <summary>
/// "The field's column at the aircraft" (research 14 B1 §3.2): one per aircraft. At each <b>rebuild</b> it builds the
/// <see cref="FieldColumn"/> at the aircraft's position P₀ and time t₀ and the horizontal and time derivatives of
/// temperature, ln p, vapour pressure and the three wind components at the column's node heights (central differences
/// over ±0.1 grid cell, a forward difference of 10 min in time). <b>Per step</b> (240 Hz, no allocation) a quantity is
/// X(P, h, t) = X_col(h) + ∂X/∂x·Δx + ∂X/∂y·Δy + ∂X/∂t·(t − t₀), the derivatives interpolated linearly in height.
/// </summary>
/// <remarks>
/// <para><b>Rebuild policy</b> (a slow rate group): when the aircraft has moved more than <see cref="MaximumDistance"/>
/// or <see cref="MaximumAge"/> has passed, at most once per <see cref="MinimumInterval"/> of simulation time; at once on a
/// new field state or a jump (placement). Allocation happens only there.</para>
/// <para><b>Continuity.</b> Bilinear interpolation is linear inside a grid cell, so the first-order model is exact there
/// except for the cross term and the change of gradient at a cell edge; what remains at a rebuild is carried on as an
/// offset that decays linearly to zero over <see cref="RebuildBlend"/> (2 s), and over <see cref="SwapBlend"/> (120 s)
/// when the field or its METAR analysis is replaced. <c>WeatherFieldTests.GradientCacheIsContinuousAcross1000Km</c>
/// measures both.</para>
/// <para><b>Outside the field</b> the position is clamped to the grid (the field is extended flat beyond its edge rather
/// than switching to another source); <see cref="Clamped"/> tells the caller, which asks for a new region.</para>
/// </remarks>
public sealed class FieldColumnCache
{
    private const int Quantities = 6; // T, ln p, e, u (east), v (north), w (up)
    private const double MetresPerDegree = 111_195; // mean sphere: for the jump test only
    private const int MaxNodes = 96;
    private const double TimeStep = 600; // s, finite difference in time

    private readonly double[] _heights = new double[MaxNodes];
    private readonly double[] _gx = new double[Quantities * MaxNodes];
    private readonly double[] _gy = new double[Quantities * MaxNodes];
    private readonly double[] _gt = new double[Quantities * MaxNodes];
    private readonly double[] _offset = new double[Quantities];
    private int _nodes;
    private int _hint;
    private WeatherFieldState? _state;
    private FieldColumn? _column;
    private double _lat0, _lon0, _t0, _kx, _ky;
    private double _blendStart, _blendDuration;
    private double _lastLat = double.NaN, _lastLon = double.NaN;

    /// <summary>Shortest simulation time between two ordinary rebuilds, s.</summary>
    public double MinimumInterval { get; set; } = 1;

    /// <summary>Rebuild after this much simulation time, s.</summary>
    public double MaximumAge { get; set; } = 30;

    /// <summary>Rebuild after moving this far from the last rebuild point, m.</summary>
    public double MaximumDistance { get; set; } = 2_000;

    /// <summary>Decay of the rebuild offset, s.</summary>
    public double RebuildBlend { get; set; } = 2;

    /// <summary>Decay of the offset when the field or its analysis changes (a new METAR, a new model cycle), s.</summary>
    public double SwapBlend { get; set; } = 120;

    /// <summary>
    /// Half-width of the central differences of the horizontal gradients, in grid cells. Small enough to stay inside the
    /// aircraft's grid cell (bilinear interpolation is linear there, so the first-order model is then exact but for the
    /// cross term), large enough to stay clear of round-off.
    /// </summary>
    public double StencilCells { get; set; } = 0.1;

    /// <summary>A move larger than this between two steps is a placement: rebuild without blending, m.</summary>
    public double JumpDistance { get; set; } = 20_000;

    /// <summary>The column at the last rebuild point (its wind profile and atmosphere feed the turbulence models).</summary>
    public FieldColumn? Column => _column;

    /// <summary>The field state the cache was built from.</summary>
    public WeatherFieldState? State => _state;

    /// <summary>Rebuilds so far.</summary>
    public int Rebuilds { get; private set; }

    /// <summary>Wall-clock duration of the last rebuild, ms (cost budget: below 0.5 ms).</summary>
    public double LastRebuildMilliseconds { get; private set; }

    /// <summary>True when the last sample was outside the grid and was clamped to its edge.</summary>
    public bool Clamped { get; private set; }

    /// <summary>The blend offsets left from the last rebuild (T, ln p, e, u, v, w), for tests and diagnostics.</summary>
    public ReadOnlySpan<double> RebuildOffset => _offset;

    /// <summary>Forgets everything: the next sample rebuilds without blending.</summary>
    public void Reset()
    {
        _state = null;
        _column = null;
        _nodes = 0;
        Array.Clear(_offset);
        _blendDuration = 0;
        _lastLat = _lastLon = double.NaN;
    }

    /// <summary>
    /// The air at the aircraft for one step. Allocation free except at a rebuild.
    /// </summary>
    /// <param name="state">The field in force.</param>
    /// <param name="latitude">Geodetic latitude, rad.</param>
    /// <param name="longitude">Longitude, rad.</param>
    /// <param name="altitudeMsl">Geometric height above mean sea level (the geoid), m.</param>
    /// <param name="heightAboveGround">Height above the real ground, m (boundary-layer profile).</param>
    /// <param name="simTime">Simulation time, s.</param>
    public FieldAir Sample(WeatherFieldState state, double latitude, double longitude, double altitudeMsl, double heightAboveGround, double simTime)
    {
        ArgumentNullException.ThrowIfNull(state);
        var field = state.Field;
        double latDeg = latitude * MathUtil.RadToDeg, lonDeg = longitude * MathUtil.RadToDeg;
        Clamped = ClampToField(field, ref latDeg, ref lonDeg);
        double h = Geopotential.ConversionAt(latitude).ToStandard(altitudeMsl);

        if (_column is null || !ReferenceEquals(state, _state))
        {
            // A new field blends in from the old column, unless the aircraft has also jumped (another airport's field
            // after a reposition): the old column's gradients extrapolated across the jump give nonsense (ln p off by tens,
            // a NaN density), and there is nothing to blend from.
            double lastLat = double.IsNaN(_lastLat) ? _lat0 : _lastLat, lastLon = double.IsNaN(_lastLon) ? _lon0 : _lastLon;
            bool jumped = _column is null
                          || (Math.Abs(latDeg - lastLat) + Math.Abs(WrapDeg(lonDeg - lastLon)) * Math.Cos(latDeg * MathUtil.DegToRad)) * MetresPerDegree > JumpDistance;
            Rebuild(state, latDeg, lonDeg, h, heightAboveGround, simTime, jumped ? 0 : SwapBlend);
        }
        else
        {
            double dx = (WrapDeg(lonDeg - _lon0)) * _kx, dy = (latDeg - _lat0) * _ky;
            double moved = Math.Sqrt(dx * dx + dy * dy);
            double stepMove = double.IsNaN(_lastLat) ? 0 : Math.Abs(latDeg - _lastLat) * _ky + Math.Abs(WrapDeg(lonDeg - _lastLon)) * _kx;
            double age = simTime - _t0;
            if (stepMove > JumpDistance || age < 0)
                Rebuild(state, latDeg, lonDeg, h, heightAboveGround, simTime, 0);
            else if (age >= MinimumInterval && (moved > MaximumDistance || age >= MaximumAge))
                Rebuild(state, latDeg, lonDeg, h, heightAboveGround, simTime, RebuildBlend);
        }
        _lastLat = latDeg;
        _lastLon = lonDeg;

        Span<double> x = stackalloc double[Quantities];
        Evaluate(latDeg, lonDeg, h, heightAboveGround, simTime, x, includeOffset: true);
        double t = x[0], p = Math.Exp(x[1]);
        double e = Math.Clamp(x[2], 0, Humidity.SaturationVaporPressure(t));
        var air = StandardAtmosphere.FromTemperaturePressure(t, p, e);
        return new FieldAir(air, new Vec3d(x[4], x[3], -x[5]));
    }

    /// <summary>
    /// QNH (Pa) a station at <paramref name="groundMsl"/> (m above MSL) would report under the aircraft: the pressure of
    /// the cached column at that height (with the same horizontal and time corrections) reduced by the ICAO standard
    /// atmosphere. Call after <see cref="Sample"/> in the same step.
    /// </summary>
    public double LocalQnh(double latitude, double longitude, double groundMsl, double simTime)
    {
        if (_column is null)
            return StandardAtmosphere.SeaLevelPressure;
        double latDeg = latitude * MathUtil.RadToDeg, lonDeg = longitude * MathUtil.RadToDeg;
        if (_state is { } s)
            ClampToField(s.Field, ref latDeg, ref lonDeg);
        double h = Geopotential.ConversionAt(latitude).ToStandard(groundMsl);
        Span<double> x = stackalloc double[Quantities];
        Evaluate(latDeg, lonDeg, h, 0, simTime, x, includeOffset: true);
        double p = Math.Exp(x[1]);
        return StandardAtmosphere.Pressure(StandardAtmosphere.PressureAltitude(p) - groundMsl);
    }

    private void Evaluate(double latDeg, double lonDeg, double h, double heightAboveGround, double simTime, Span<double> x, bool includeOffset)
    {
        var column = _column!;
        column.Atmosphere.State(h, out double t, out double p, out double e);
        var wind = column.Wind.VelocityNed(h, heightAboveGround);
        double w = column.VerticalWind(h);
        x[0] = t;
        x[1] = Math.Log(p);
        x[2] = e;
        x[3] = wind.Y;
        x[4] = wind.X;
        x[5] = w;

        double dx = WrapDeg(lonDeg - _lon0) * _kx, dy = (latDeg - _lat0) * _ky, dt = simTime - _t0;
        int n = _nodes;
        int lo, hi;
        double a;
        if (h <= _heights[0])
        {
            lo = hi = 0;
            a = 0;
        }
        else if (h >= _heights[n - 1])
        {
            lo = hi = n - 1;
            a = 0;
        }
        else
        {
            lo = Math.Clamp(_hint, 0, n - 2);
            while (lo > 0 && _heights[lo] > h)
                lo--;
            while (lo < n - 2 && _heights[lo + 1] <= h)
                lo++;
            _hint = lo;
            hi = lo + 1;
            a = (h - _heights[lo]) / (_heights[hi] - _heights[lo]);
        }
        for (int q = 0; q < Quantities; q++)
        {
            int i0 = q * MaxNodes + lo, i1 = q * MaxNodes + hi;
            double gx = _gx[i0] + (_gx[i1] - _gx[i0]) * a;
            double gy = _gy[i0] + (_gy[i1] - _gy[i0]) * a;
            double gt = _gt[i0] + (_gt[i1] - _gt[i0]) * a;
            x[q] += gx * dx + gy * dy + gt * dt;
        }
        if (includeOffset && _blendDuration > 0)
        {
            double f = 1 - (simTime - _blendStart) / _blendDuration;
            if (f > 0)
            {
                for (int q = 0; q < Quantities; q++)
                    x[q] += _offset[q] * Math.Min(f, 1);
            }
        }
    }

    private void Rebuild(WeatherFieldState state, double latDeg, double lonDeg, double h, double heightAboveGround, double simTime, double blend)
    {
        long start = Stopwatch.GetTimestamp();
        Span<double> old = stackalloc double[Quantities];
        bool carry = blend > 0 && _column is not null;
        if (carry)
            Evaluate(latDeg, lonDeg, h, heightAboveGround, simTime, old, includeOffset: true);

        var field = state.Field;
        var utc = state.UtcAt(simTime);
        var analysis = state.Analysis;
        var center = FieldColumnBuilder.Build(field, latDeg, lonDeg, utc, analysis);

        // Metres per degree on the ellipsoid at P₀ (meridian and prime-vertical radii of curvature).
        double phi = latDeg * MathUtil.DegToRad, s = Math.Sin(phi);
        double w2 = 1 - Wgs84.EccentricitySquared * s * s;
        double primeVertical = Wgs84.SemiMajorAxis / Math.Sqrt(w2);
        double meridian = Wgs84.SemiMajorAxis * (1 - Wgs84.EccentricitySquared) / (w2 * Math.Sqrt(w2));
        _kx = primeVertical * Math.Cos(phi) * MathUtil.DegToRad;
        _ky = meridian * MathUtil.DegToRad;

        var heights = center.NodeHeights;
        int n = Math.Min(heights.Length, MaxNodes);
        heights[..n].CopyTo(_heights);
        _nodes = n;

        // Neighbour columns at ±½ cell (one-sided at the edge of the grid).
        double half = StencilCells * field.StepDeg;
        double east = Math.Min(lonDeg + half, LonLimit(field, east: true, lonDeg));
        double west = Math.Max(lonDeg - half, LonLimit(field, east: false, lonDeg));
        double north = Math.Min(latDeg + half, field.NorthDeg);
        double south = Math.Max(latDeg - half, field.SouthDeg);
        var ce = east > lonDeg ? FieldColumnBuilder.Build(field, latDeg, east, utc, analysis) : center;
        var cw = west < lonDeg ? FieldColumnBuilder.Build(field, latDeg, west, utc, analysis) : center;
        var cn = north > latDeg ? FieldColumnBuilder.Build(field, north, lonDeg, utc, analysis) : center;
        var cs = south < latDeg ? FieldColumnBuilder.Build(field, south, lonDeg, utc, analysis) : center;
        double spanX = WrapDeg(east - west) * _kx, spanY = (north - south) * _ky;

        // Time derivative: forward 10 min (backward at the end of the field; none when the field is frozen there).
        double tau = TimeStep;
        if (utc.AddSeconds(tau) > field.LastTime)
            tau = -TimeStep;
        bool timeVaries = field.Times.Length > 1 && utc.AddSeconds(tau) >= field.FirstTime && utc.AddSeconds(tau) <= field.LastTime
            && utc >= field.FirstTime && utc <= field.LastTime;
        var ct = timeVaries ? FieldColumnBuilder.Build(field, latDeg, lonDeg, utc.AddSeconds(tau), analysis) : center;

        Span<double> xc = stackalloc double[Quantities];
        Span<double> xa = stackalloc double[Quantities];
        Span<double> xb = stackalloc double[Quantities];
        for (int k = 0; k < n; k++)
        {
            double hk = _heights[k];
            Values(center, hk, xc);
            Difference(ce, cw, hk, spanX, xa, xb, _gx, k);
            Difference(cn, cs, hk, spanY, xa, xb, _gy, k);
            if (timeVaries)
            {
                Values(ct, hk, xa);
                for (int q = 0; q < Quantities; q++)
                    _gt[q * MaxNodes + k] = (xa[q] - xc[q]) / tau;
            }
            else
            {
                for (int q = 0; q < Quantities; q++)
                    _gt[q * MaxNodes + k] = 0;
            }
        }

        _state = state;
        _column = center;
        _lat0 = latDeg;
        _lon0 = lonDeg;
        _t0 = simTime;
        _hint = 0;
        if (carry)
        {
            Span<double> fresh = stackalloc double[Quantities];
            Evaluate(latDeg, lonDeg, h, heightAboveGround, simTime, fresh, includeOffset: false);
            for (int q = 0; q < Quantities; q++)
                _offset[q] = old[q] - fresh[q];
            _blendStart = simTime;
            _blendDuration = blend;
        }
        else
        {
            Array.Clear(_offset);
            _blendDuration = 0;
        }
        Rebuilds++;
        LastRebuildMilliseconds = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
    }

    private static void Difference(FieldColumn plus, FieldColumn minus, double h, double span, Span<double> a, Span<double> b, double[] target, int k)
    {
        if (span <= 0 || ReferenceEquals(plus, minus))
        {
            for (int q = 0; q < Quantities; q++)
                target[q * MaxNodes + k] = 0;
            return;
        }
        Values(plus, h, a);
        Values(minus, h, b);
        for (int q = 0; q < Quantities; q++)
            target[q * MaxNodes + k] = (a[q] - b[q]) / span;
    }

    /// <summary>The six quantities of a column at a height (wind with the height above that column's model ground).</summary>
    private static void Values(FieldColumn c, double h, Span<double> x)
    {
        c.Atmosphere.State(h, out double t, out double p, out double e);
        double agl = double.IsNaN(c.GroundHeight) ? h : Math.Max(h - c.GroundHeight, 0.1);
        var wind = c.Wind.VelocityNed(h, agl);
        x[0] = t;
        x[1] = Math.Log(p);
        x[2] = e;
        x[3] = wind.Y;
        x[4] = wind.X;
        x[5] = c.VerticalWind(h);
    }

    /// <summary>Clamps a position into the grid; true when it had to.</summary>
    private static bool ClampToField(WeatherField field, ref double latDeg, ref double lonDeg)
    {
        bool clamped = false;
        if (latDeg < field.SouthDeg || latDeg > field.NorthDeg)
        {
            latDeg = Math.Clamp(latDeg, field.SouthDeg, field.NorthDeg);
            clamped = true;
        }
        double dw = WrapDeg(lonDeg - field.WestDeg);
        if (dw < 0)
        {
            lonDeg = field.WestDeg;
            clamped = true;
        }
        else if (dw > field.EastDeg - field.WestDeg)
        {
            lonDeg = field.EastDeg;
            clamped = true;
        }
        return clamped;
    }

    private static double LonLimit(WeatherField field, bool east, double lonDeg)
    {
        // The grid edge expressed near lonDeg (no wrap surprises across the antimeridian).
        double edge = east ? field.EastDeg : field.WestDeg;
        return lonDeg + WrapDeg(edge - lonDeg);
    }

    private static double WrapDeg(double d) => ((d + 180) % 360 + 360) % 360 - 180;
}
