using WingSim.Core.Mathematics;
using WingSim.Core.Units;
using WingSim.Environment.Stochastic;

namespace WingSim.Environment.Weather.Metar;

/// <summary>The forecast conditions of a TAF at one instant (blended where the forecast is changing).</summary>
/// <param name="WindEast">Mean wind towards east, m/s (NaN for a variable wind of unknown direction).</param>
/// <param name="WindNorth">Mean wind towards north, m/s (NaN likewise).</param>
/// <param name="SpeedKt">Mean wind speed, kt.</param>
/// <param name="GustKt">Gust, kt (0 = none).</param>
/// <param name="VisibilityM">Prevailing visibility, m.</param>
/// <param name="Weather">The decoded part whose discrete elements (clouds, present weather, CAVOK) are in force.</param>
public readonly record struct TafState(double WindEast, double WindNorth, double SpeedKt, double GustKt, double VisibilityM, MetarReport Weather)
{
    /// <summary>Direction the wind blows from, ° true (NaN for VRB or calm).</summary>
    public double FromDirectionDeg => double.IsNaN(WindEast) || SpeedKt <= 0
        ? double.NaN
        : MathUtil.Wrap2Pi(WindProfile.FromDirectionOf(WindNorth, WindEast)) * MathUtil.RadToDeg;
}

/// <summary>
/// A TAF as a timeline (research 14 B1 §3.4): the forecast state at any instant of its validity.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item><b>FM:</b> a complete new state from its time, reached over <see cref="FromTransition"/> (10 min).</item>
/// <item><b>BECMG:</b> the elements it gives change linearly over its period (wind as a vector, visibility in log space;
/// clouds and weather switch at the middle); the others carry on.</item>
/// <item><b>TEMPO and PROB:</b> intermittent. Within the period the temporary conditions hold in blocks of 20–40 min that
/// together occupy at most half of it (ICAO Annex 3 App. 5 §1.3.2: each spell under an hour, together under half the
/// period), each ramping in and out over <see cref="TemporaryRamp"/>. A PROB group happens at all with its probability.
/// The draw is deterministic: <see cref="CounterRng"/> keyed by the station and the start of validity, so two runs (and
/// the replay) see the same spells.</item>
/// <item><b>TX/TN:</b> the temperature between consecutive extremes follows a half cosine (a diurnal cycle's shape).</item>
/// </list>
/// Immutable and thread-safe.
/// </remarks>
public sealed class TafTimeline
{
    /// <summary>Time over which an FM change completes.</summary>
    public static readonly TimeSpan FromTransition = TimeSpan.FromMinutes(10);

    /// <summary>Ramp in and out of a temporary spell.</summary>
    public static readonly TimeSpan TemporaryRamp = TimeSpan.FromMinutes(5);

    private readonly List<(TafGroup Group, List<(DateTime Start, DateTime End)> Spells)> _temporary = [];

    /// <summary>Builds the timeline of <paramref name="report"/>.</summary>
    public TafTimeline(TafReport report)
    {
        Report = report ?? throw new ArgumentNullException(nameof(report));
        ulong seed = StationSeed(report.Station) ^ (ulong)report.ValidFrom.Ticks;
        for (int g = 0; g < report.Groups.Count; g++)
        {
            var group = report.Groups[g];
            if (group.Kind is not (TafChange.Temporary or TafChange.Probable))
                continue;
            var spells = new List<(DateTime, DateTime)>();
            bool happens = group.Kind == TafChange.Temporary || CounterRng.Uniform(seed, (ulong)g, 0, 0) < group.Probability / 100.0;
            if (happens)
                spells = Spells(group.Start, group.End, seed, (ulong)g);
            _temporary.Add((group, spells));
        }
    }

    /// <summary>The forecast.</summary>
    public TafReport Report { get; }

    /// <summary>The temporary spells drawn for each TEMPO/PROB group (tests, the instructor station).</summary>
    public IEnumerable<(TafGroup Group, IReadOnlyList<(DateTime Start, DateTime End)> Spells)> TemporarySpells
    {
        get
        {
            foreach (var (g, s) in _temporary)
                yield return (g, s);
        }
    }

    /// <summary>True when <paramref name="utc"/> is within the TAF's validity.</summary>
    public bool IsValid(DateTime utc) => utc >= Report.ValidFrom && utc <= Report.ValidTo;

    /// <summary>The forecast state at <paramref name="utc"/> (clamped to the validity).</summary>
    public TafState At(DateTime utc)
    {
        var state = FromReport(Report.Base, null);
        foreach (var g in Report.Groups)
        {
            switch (g.Kind)
            {
                case TafChange.From when utc >= g.Start:
                    var next = FromReport(g.Conditions, null);
                    double f = (utc - g.Start) / FromTransition;
                    state = f >= 1 ? next : Blend(state, next, f);
                    break;
                case TafChange.Becoming when utc > g.Start:
                    var target = FromReport(g.Conditions, state);
                    double b = g.End > g.Start ? (utc - g.Start) / (g.End - g.Start) : 1;
                    state = b >= 1 ? target : Blend(state, target, b);
                    break;
            }
        }
        foreach (var (group, spells) in _temporary)
        {
            foreach (var (start, end) in spells)
            {
                if (utc <= start || utc >= end)
                    continue;
                double w = Math.Min(Math.Min((utc - start) / TemporaryRamp, (end - utc) / TemporaryRamp), 1);
                state = Blend(state, FromReport(group.Conditions, state), w);
            }
        }
        return state;
    }

    /// <summary>Forecast wind (east, north) at <paramref name="utc"/>, m/s; null for a variable wind or outside the validity.</summary>
    public (double East, double North)? WindAt(DateTime utc)
    {
        if (!IsValid(utc))
            return null;
        var s = At(utc);
        return double.IsNaN(s.WindEast) ? null : (s.WindEast, s.WindNorth);
    }

    /// <summary>
    /// Forecast surface temperature (°C) at <paramref name="utc"/> between two consecutive TX/TN extremes (half-cosine
    /// interpolation); null outside them.
    /// </summary>
    public double? TemperatureAt(DateTime utc)
    {
        var x = Report.Temperatures;
        if (x.Count < 2)
            return null;
        TafTemperature? before = null, after = null;
        foreach (var t in x)
        {
            if (t.Time <= utc && (before is null || t.Time > before.Value.Time))
                before = t;
            if (t.Time >= utc && (after is null || t.Time < after.Value.Time))
                after = t;
        }
        if (before is not { } a || after is not { } b)
            return null;
        if (b.Time == a.Time)
            return a.TemperatureC;
        double s = (utc - a.Time) / (b.Time - a.Time);
        return a.TemperatureC + (b.TemperatureC - a.TemperatureC) * (1 - Math.Cos(Math.PI * s)) / 2;
    }

    private static TafState FromReport(MetarReport r, TafState? previous)
    {
        double east = previous?.WindEast ?? 0, north = previous?.WindNorth ?? 0, speed = previous?.SpeedKt ?? 0, gust = previous?.GustKt ?? 0;
        if (r.Wind is { } w)
        {
            speed = w.SpeedKt;
            gust = w.GustKt ?? 0;
            if (w.DirectionDeg is { } dir && !w.Variable)
            {
                double from = dir * MathUtil.DegToRad, mps = speed * Units.KnotsToMps;
                east = -Math.Sin(from) * mps;
                north = -Math.Cos(from) * mps;
            }
            else if (speed <= 0)
            {
                east = north = 0;
            }
            else
            {
                east = north = double.NaN;
            }
        }
        double visibility = previous?.VisibilityM ?? 10_000;
        if (r.Visibility is { } v)
            visibility = v.Meters;
        // Discrete elements: the group's when it gives any, else the previous ones.
        var weather = r;
        if (previous is { } p && r.Clouds.Count == 0 && r.Weather.Count == 0 && !r.Cavok && r.NoClouds == NoCloudReason.None && !r.Unparsed.Contains("NSW"))
            weather = p.Weather;
        return new TafState(east, north, speed, gust, visibility, weather);
    }

    private static TafState Blend(in TafState a, in TafState b, double f)
    {
        f = Math.Clamp(f, 0, 1);
        double east = MathUtil.Lerp(a.WindEast, b.WindEast, f), north = MathUtil.Lerp(a.WindNorth, b.WindNorth, f);
        if (double.IsNaN(a.WindEast) || double.IsNaN(b.WindEast))
        {
            east = f < 0.5 ? a.WindEast : b.WindEast;
            north = f < 0.5 ? a.WindNorth : b.WindNorth;
        }
        double visibility = Math.Exp(MathUtil.Lerp(Math.Log(Math.Max(a.VisibilityM, 1)), Math.Log(Math.Max(b.VisibilityM, 1)), f));
        return new TafState(east, north, MathUtil.Lerp(a.SpeedKt, b.SpeedKt, f), MathUtil.Lerp(a.GustKt, b.GustKt, f), visibility,
            f < 0.5 ? a.Weather : b.Weather);
    }

    /// <summary>Spells of 20–40 min separated by gaps of 20–80 min, at most half of the period in total.</summary>
    private static List<(DateTime, DateTime)> Spells(DateTime start, DateTime end, ulong seed, ulong group)
    {
        var spells = new List<(DateTime, DateTime)>();
        double period = (end - start).TotalMinutes, budget = 0.5 * period, used = 0;
        double t = 20 + 60 * CounterRng.Uniform(seed, group, 1, 0) * 0.5;
        for (ulong k = 0; k < 64; k++)
        {
            double length = 20 + 20 * CounterRng.Uniform(seed, group, 2 + k, 1);
            if (t + length > period || used + length > budget)
                break;
            spells.Add((start.AddMinutes(t), start.AddMinutes(t + length)));
            used += length;
            t += length + 20 + 60 * CounterRng.Uniform(seed, group, 2 + k, 2);
        }
        return spells;
    }

    private static ulong StationSeed(string station)
    {
        ulong h = 1469598103934665603UL;
        foreach (char c in station)
            h = (h ^ c) * 1099511628211UL;
        return h;
    }
}
