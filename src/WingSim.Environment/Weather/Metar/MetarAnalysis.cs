using WingSim.Core.Mathematics;
using WingSim.Core.Units;
using WingSim.Environment.Atmosphere;
using WingSim.Environment.Weather.Field;
using WingSim.Environment.Weather.RealWeather;

namespace WingSim.Environment.Weather.Metar;

/// <summary>An analysis increment at the surface: observation minus model (K, K, m/s, m/s, Δln p).</summary>
/// <param name="Temperature">2 m temperature increment, K.</param>
/// <param name="DewPoint">2 m dew-point increment, K.</param>
/// <param name="WindEast">10 m wind increment towards east, m/s.</param>
/// <param name="WindNorth">10 m wind increment towards north, m/s.</param>
/// <param name="LogPressure">Increment of ln p, applied uniformly to the column (a different QNH moves every isobar).</param>
public readonly record struct SurfaceIncrement(double Temperature, double DewPoint, double WindEast, double WindNorth, double LogPressure)
{
    /// <summary>True when every component is zero.</summary>
    public bool IsZero => Temperature == 0 && DewPoint == 0 && WindEast == 0 && WindNorth == 0 && LogPressure == 0;
}

/// <summary>A station of a <see cref="MetarAnalysis"/> with the innovation (observation − field) of its METAR.</summary>
/// <param name="Station">ICAO identifier.</param>
/// <param name="LatitudeDeg">Latitude, °.</param>
/// <param name="LongitudeDeg">Longitude, °.</param>
/// <param name="ObservedUtc">Observation time.</param>
/// <param name="Innovation">Observation minus the field at the station (NaN where the report lacks the quantity).</param>
/// <param name="Forecast">The station's TAF, or null.</param>
public sealed record AnalysedStation(string Station, double LatitudeDeg, double LongitudeDeg, DateTime ObservedUtc, SurfaceIncrement Innovation,
    TafTimeline? Forecast);

/// <summary>
/// Surface analysis of METAR observations on top of a <see cref="WeatherField"/> (research 14 B1 §3.3, §3.4): the
/// observed 2 m temperature and dew point, 10 m wind and QNH pull the model's boundary layer to the observation near each
/// station, and fade to the model away from the stations, above the boundary layer and as the report ages. Beyond the
/// report the station's TAF takes over (wind, and temperature from TX/TN).
/// </summary>
/// <remarks>
/// <para><b>Horizontal spread: optimal interpolation</b> (Gandin 1963; Daley 1991, ch. 4) with a Gaussian correlation
/// ρ(d) = exp(−d²/L²), L = 75 km (the decorrelation scale of surface temperature and wind innovations over land; estimate):
/// δ(P) = Σₛ aₛ ρ(P, s) with (C + εI)a = δ, C = ρ between stations, ε = σ_o²/σ_b² = 0.01. Unlike the Barnes weights of the
/// spec draft (δ = Σwδ/(Σw + 0.2), which gives only 83 % of the innovation at the station) the analysis reproduces each
/// observation within 1 % at its station and tends to zero away from all stations; neighbouring stations share the
/// innovation consistently. ρ is cut at 4L = 300 km (ρ = 10⁻⁷, invisible).</para>
/// <para><b>Time:</b> a METAR counts fully within 30 min of its observation time and fades linearly to zero at 3 h (both
/// ways: the session's clock is the user's, not necessarily now); the TAF fills the remainder (1 − weight). The coefficients are solved at 10 min knots and interpolated linearly in time,
/// so the analysis is continuous in time; queries are allocation free once a knot is solved.</para>
/// <para><b>Vertical</b> weighting and the uniform ln p shift are applied by <see cref="FieldColumnBuilder"/>.</para>
/// </remarks>
public sealed class MetarAnalysis
{
    /// <summary>Correlation length L of the Gaussian, m.</summary>
    public const double CorrelationLength = 75_000;

    /// <summary>Distance beyond which a station has no influence, m (4L).</summary>
    public const double CutoffDistance = 4 * CorrelationLength;

    /// <summary>Observation-to-background error variance ratio ε.</summary>
    public const double ObservationErrorRatio = 0.01;

    /// <summary>A METAR counts fully for this long after its time.</summary>
    public static readonly TimeSpan FullWeightAge = TimeSpan.FromMinutes(30);

    /// <summary>A METAR no longer counts after this age.</summary>
    public static readonly TimeSpan ZeroWeightAge = TimeSpan.FromHours(3);

    /// <summary>Spacing of the time knots of the solved coefficients, s.</summary>
    public const double KnotSeconds = 600;

    private const int Variables = 5;
    private const double EarthRadius = 6_371_008.8;

    private readonly AnalysedStation[] _stations;
    private readonly double[] _lat;      // rad
    private readonly double[] _lon;      // rad
    private readonly double[] _cosLat;
    private readonly int[][] _members;   // per variable: stations that observe it
    private readonly double[][] _factor; // per variable: Cholesky factor of C + εI over its members
    private readonly WeatherField? _field;
    private readonly DateTime _epoch;
    private readonly Lock _gate = new();
    private readonly Dictionary<long, double[][]> _knots = [];
    private readonly Dictionary<long, SurfaceIncrement[]> _tafKnots = [];

    private MetarAnalysis(AnalysedStation[] stations, WeatherField? field, DateTime epoch)
    {
        _stations = stations;
        _field = field;
        _epoch = epoch;
        int n = stations.Length;
        _lat = new double[n];
        _lon = new double[n];
        _cosLat = new double[n];
        for (int i = 0; i < n; i++)
        {
            _lat[i] = stations[i].LatitudeDeg * MathUtil.DegToRad;
            _lon[i] = stations[i].LongitudeDeg * MathUtil.DegToRad;
            _cosLat[i] = Math.Cos(_lat[i]);
        }
        _members = new int[Variables][];
        _factor = new double[Variables][];
        for (int v = 0; v < Variables; v++)
        {
            var members = new List<int>();
            for (int i = 0; i < n; i++)
            {
                if (!double.IsNaN(Component(stations[i].Innovation, v)) || (stations[i].Forecast is not null && v is 0 or 2 or 3))
                    members.Add(i);
            }
            int m = members.Count;
            var c = new double[m * m];
            for (int a = 0; a < m; a++)
            {
                for (int b = 0; b <= a; b++)
                {
                    double r = Correlation(Distance(members[a], _lat[members[b]], _lon[members[b]], _cosLat[members[b]]));
                    c[a * m + b] = c[b * m + a] = a == b ? 1 + ObservationErrorRatio : r;
                }
            }
            if (m > 0 && !WingSim.Core.Mathematics.DenseLinearAlgebra.Cholesky(c, m))
                throw new InvalidOperationException("METAR analysis: the station correlation matrix is not positive definite.");
            _members[v] = [.. members];
            _factor[v] = c;
        }
    }

    /// <summary>An analysis without stations: zero everywhere.</summary>
    public static MetarAnalysis Empty { get; } = new([], null, default);

    /// <summary>The stations analysed, with their innovations.</summary>
    public IReadOnlyList<AnalysedStation> Stations => _stations;

    /// <summary>
    /// Innovations of the stations inside <paramref name="field"/> against the field at each report's time (the model
    /// column at the station elevation: 2 m temperature and dew point, 10 m wind, station pressure from the QNH by the
    /// ICAO reduction of <see cref="AtmosphereColumn.FromQnh"/>). Reports without a time are taken at
    /// <paramref name="nowUtc"/>; a variable wind (VRB) gives no wind innovation.
    /// </summary>
    /// <param name="field">The field the increments correct.</param>
    /// <param name="stations">Decoded observations (with the TAF as text, when known).</param>
    /// <param name="nowUtc">Reference time: the day and month of METAR times (ddhhmmZ) and the time of reports without one.</param>
    public static MetarAnalysis Build(WeatherField field, IEnumerable<StationObservation> stations, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(field);
        ArgumentNullException.ThrowIfNull(stations);
        var list = new List<AnalysedStation>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var s in stations)
        {
            if (!seen.Add(s.Station) || !field.Contains(s.LatitudeDeg, s.LongitudeDeg))
                continue;
            var metar = s.Metar;
            var observed = metar.ObservationTime(nowUtc) ?? nowUtc;
            var column = FieldColumnBuilder.Build(field, s.LatitudeDeg, s.LongitudeDeg, observed);
            double lat = s.LatitudeDeg * MathUtil.DegToRad;
            double elevation = Geopotential.ToStandardGeometric(s.ElevationM, lat);
            var air = column.Atmosphere.Sample(elevation + 2);
            double dT = double.NaN, dTd = double.NaN, dU = double.NaN, dV = double.NaN, dLnP = double.NaN;
            if (metar.TemperatureC is { } tc)
                dT = tc + Units.CelsiusToKelvinOffset - air.Temperature;
            if (metar.DewPointC is { } tdc && air.VaporPressure > 0)
                dTd = tdc + Units.CelsiusToKelvinOffset - air.DewPoint;
            if (metar.Wind is { } w && !w.Variable && (w.DirectionDeg is not null || w.SpeedKt <= 0))
            {
                double speed = w.SpeedKt * Units.KnotsToMps;
                double from = (w.DirectionDeg ?? 0) * MathUtil.DegToRad;
                var model = column.Wind.VelocityNed(elevation + 10, 10);
                dU = -Math.Sin(from) * speed - model.Y;
                dV = -Math.Cos(from) * speed - model.X;
            }
            if (metar.QnhHpa is { } qnh)
            {
                // Against the column already corrected in temperature and humidity: a warmer layer between the model's
                // ground (the pressure anchor) and the station changes the station pressure too, and the QNH must come
                // out as reported once every increment is applied.
                var corrected = double.IsNaN(dT) && double.IsNaN(dTd) ? column
                    : FieldColumnBuilder.BuildWithIncrement(field, s.LatitudeDeg, s.LongitudeDeg, observed,
                        new SurfaceIncrement(Zero(dT), Zero(dTd), 0, 0, 0));
                double station = StandardAtmosphere.Pressure(s.ElevationM + StandardAtmosphere.PressureAltitude(qnh * Units.HectopascalToPascal));
                dLnP = Math.Log(station / corrected.Atmosphere.Pressure(elevation));
            }
            var taf = s.RawTaf is { } raw ? TryTimeline(raw, nowUtc) : null;
            list.Add(new AnalysedStation(s.Station, s.LatitudeDeg, s.LongitudeDeg, observed, new SurfaceIncrement(dT, dTd, dU, dV, dLnP), taf));
        }
        return new MetarAnalysis([.. list], field, field.FirstTime);
    }

    /// <summary>An analysis of given innovations (tests): no TAF knots need the field.</summary>
    public static MetarAnalysis FromInnovations(IEnumerable<AnalysedStation> stations)
    {
        ArgumentNullException.ThrowIfNull(stations);
        return new MetarAnalysis([.. stations], null, default);
    }

    /// <summary>The increment at a point and time. Allocation free once the time knots around <paramref name="utc"/> are solved.</summary>
    public SurfaceIncrement At(double latDeg, double lonDeg, DateTime utc)
    {
        if (_stations.Length == 0)
            return default;
        double seconds = (utc - _epoch).TotalSeconds;
        long knot = (long)Math.Floor(seconds / KnotSeconds);
        double f = seconds / KnotSeconds - knot;
        var a0 = Coefficients(knot);
        var a1 = Coefficients(knot + 1);
        double lat = latDeg * MathUtil.DegToRad, lon = lonDeg * MathUtil.DegToRad, cosLat = Math.Cos(lat);
        Span<double> result = stackalloc double[Variables];
        for (int v = 0; v < Variables; v++)
        {
            var members = _members[v];
            double sum = 0;
            for (int i = 0; i < members.Length; i++)
            {
                double d = Distance(members[i], lat, lon, cosLat);
                if (d >= CutoffDistance)
                    continue;
                double coefficient = a0[v][i] + (a1[v][i] - a0[v][i]) * f;
                sum += coefficient * Correlation(d);
            }
            result[v] = sum;
        }
        return new SurfaceIncrement(result[0], result[1], result[2], result[3], result[4]);
    }

    /// <summary>
    /// The station's increment at <paramref name="utc"/> before the spatial analysis: the METAR innovation weighted by its
    /// age, plus the TAF's (forecast − field) for the rest of the weight. NaN components are not observed.
    /// </summary>
    public SurfaceIncrement StationIncrement(int index, DateTime utc)
    {
        var s = _stations[index];
        double w = AgeWeight(utc - s.ObservedUtc);
        var m = s.Innovation;
        if (s.Forecast is null || w >= 1)
            return new SurfaceIncrement(m.Temperature * w, m.DewPoint * w, m.WindEast * w, m.WindNorth * w, m.LogPressure * w);
        var taf = TafInnovation(index, utc);
        return new SurfaceIncrement(
            Mix(m.Temperature, taf.Temperature, w), m.DewPoint * w,
            Mix(m.WindEast, taf.WindEast, w), Mix(m.WindNorth, taf.WindNorth, w), m.LogPressure * w);

        static double Mix(double metar, double forecast, double w) =>
            (double.IsNaN(metar) ? 0 : metar * w) + (double.IsNaN(forecast) ? 0 : forecast * (1 - w));
    }

    /// <summary>
    /// Weight of a report <paramref name="age"/> away from its time: 1 within 30 min, linear to 0 at 3 h. Symmetric: a
    /// flight set hours before the report's time (the session clock is the user's) is not corrected by it either.
    /// </summary>
    public static double AgeWeight(TimeSpan age)
    {
        age = age.Duration();
        if (age <= FullWeightAge)
            return 1;
        if (age >= ZeroWeightAge)
            return 0;
        return (ZeroWeightAge - age) / (ZeroWeightAge - FullWeightAge);
    }

    private static TafTimeline? TryTimeline(string raw, DateTime nowUtc)
    {
        try
        {
            return new TafTimeline(TafParser.Parse(raw, nowUtc));
        }
        catch (FormatException)
        {
            return null;
        }
    }

    /// <summary>The TAF's forecast minus the field at the station, at <paramref name="utc"/> (interpolated between knots).</summary>
    private SurfaceIncrement TafInnovation(int index, DateTime utc)
    {
        if (_field is null)
            return new SurfaceIncrement(double.NaN, double.NaN, double.NaN, double.NaN, double.NaN);
        double seconds = (utc - _epoch).TotalSeconds;
        long knot = (long)Math.Floor(seconds / KnotSeconds);
        double f = seconds / KnotSeconds - knot;
        var a = TafKnot(knot)[index];
        var b = TafKnot(knot + 1)[index];
        return new SurfaceIncrement(Lerp(a.Temperature, b.Temperature, f), double.NaN, Lerp(a.WindEast, b.WindEast, f),
            Lerp(a.WindNorth, b.WindNorth, f), double.NaN);

        static double Lerp(double x, double y, double f) => x + (y - x) * f;
    }

    private SurfaceIncrement[] TafKnot(long knot)
    {
        lock (_gate)
        {
            if (_tafKnots.TryGetValue(knot, out var cached))
                return cached;
        }
        var utc = _epoch.AddSeconds(knot * KnotSeconds);
        var result = new SurfaceIncrement[_stations.Length];
        for (int i = 0; i < _stations.Length; i++)
        {
            var s = _stations[i];
            if (s.Forecast is not { } taf)
            {
                result[i] = new SurfaceIncrement(double.NaN, double.NaN, double.NaN, double.NaN, double.NaN);
                continue;
            }
            var column = FieldColumnBuilder.Build(_field!, s.LatitudeDeg, s.LongitudeDeg, utc);
            double elevation = column.GroundHeight;
            double dT = double.NaN, dU = double.NaN, dV = double.NaN;
            if (taf.TemperatureAt(utc) is { } tc)
                dT = tc + Units.CelsiusToKelvinOffset - column.Atmosphere.Temperature(elevation + 2);
            if (taf.WindAt(utc) is { } wind)
            {
                var model = column.Wind.VelocityNed(elevation + 10, 10);
                dU = wind.East - model.Y;
                dV = wind.North - model.X;
            }
            result[i] = new SurfaceIncrement(dT, double.NaN, dU, dV, double.NaN);
        }
        lock (_gate)
        {
            if (_tafKnots.Count > 64)
                _tafKnots.Clear();
            _tafKnots[knot] = result;
        }
        return result;
    }

    /// <summary>Solved coefficients a = (C + εI)⁻¹δ(t) of every variable at a time knot (cached).</summary>
    private double[][] Coefficients(long knot)
    {
        lock (_gate)
        {
            if (_knots.TryGetValue(knot, out var cached))
                return cached;
        }
        var utc = _epoch.AddSeconds(knot * KnotSeconds);
        var increments = new SurfaceIncrement[_stations.Length];
        for (int i = 0; i < increments.Length; i++)
            increments[i] = StationIncrement(i, utc);
        var result = new double[Variables][];
        for (int v = 0; v < Variables; v++)
        {
            var members = _members[v];
            var b = new double[members.Length];
            for (int i = 0; i < members.Length; i++)
            {
                double d = Component(increments[members[i]], v);
                b[i] = double.IsNaN(d) ? 0 : d;
            }
            WingSim.Core.Mathematics.DenseLinearAlgebra.ForwardSubstitute(_factor[v], members.Length, b);
            WingSim.Core.Mathematics.DenseLinearAlgebra.BackSubstituteTransposed(_factor[v], members.Length, b);
            result[v] = b;
        }
        lock (_gate)
        {
            if (_knots.Count > 64)
                _knots.Clear();
            _knots[knot] = result;
        }
        return result;
    }

    private static double Zero(double x) => double.IsNaN(x) ? 0 : x;

    private static double Component(in SurfaceIncrement s, int v) => v switch
    {
        0 => s.Temperature,
        1 => s.DewPoint,
        2 => s.WindEast,
        3 => s.WindNorth,
        _ => s.LogPressure,
    };

    private static double Correlation(double distance)
    {
        double x = distance / CorrelationLength;
        return Math.Exp(-x * x);
    }

    /// <summary>Great-circle distance from station <paramref name="i"/> to a point (haversine), m.</summary>
    private double Distance(int i, double lat, double lon, double cosLat)
    {
        double dLat = lat - _lat[i];
        if (Math.Abs(dLat) * EarthRadius >= CutoffDistance)
            return CutoffDistance;
        double dLon = lon - _lon[i];
        double s1 = Math.Sin(dLat / 2), s2 = Math.Sin(dLon / 2);
        double a = s1 * s1 + cosLat * _cosLat[i] * s2 * s2;
        return 2 * EarthRadius * Math.Asin(Math.Min(1, Math.Sqrt(a)));
    }
}
