using WingSim.Core.Mathematics;

namespace WingSim.Environment.Weather;

/// <summary>
/// A change of weather in flight, spread over <see cref="Duration"/> seconds of simulation time so that
/// nothing pops: temperatures, pressure and wind blend continuously; cloud layers of the same genus morph
/// (cover, base, top), the others fade in or out through a continuous cover; fog and precipitation fade
/// through their extinction; visibility blends in log space (what the eye perceives). Discrete parts that
/// cannot fade (turbulence level, runway contaminant, precipitation type) switch at the midpoint.
/// </summary>
public sealed class WeatherTransition
{
    /// <summary>Starts a transition from <paramref name="from"/> to <paramref name="to"/> at <paramref name="startTime"/> (s).</summary>
    public WeatherTransition(WeatherScenario from, WeatherScenario to, double startTime, double duration)
    {
        From = from ?? throw new ArgumentNullException(nameof(from));
        To = to ?? throw new ArgumentNullException(nameof(to));
        StartTime = startTime;
        Duration = Math.Max(duration, 0);
    }

    /// <summary>Scenario at the start of the transition.</summary>
    public WeatherScenario From { get; }

    /// <summary>Scenario reached at the end.</summary>
    public WeatherScenario To { get; }

    /// <summary>Simulation time the transition starts, s.</summary>
    public double StartTime { get; }

    /// <summary>Length of the transition, s.</summary>
    public double Duration { get; }

    /// <summary>Progress 0–1 at simulation time <paramref name="time"/> (smoothstep-eased).</summary>
    public double Progress(double time) =>
        Duration <= 0 ? 1 : MathUtil.SmoothStep(0, 1, (time - StartTime) / Duration);

    /// <summary>True once the target is reached.</summary>
    public bool IsComplete(double time) => Progress(time) >= 1;

    /// <summary>The blended scenario at <paramref name="time"/>.</summary>
    public WeatherScenario At(double time) => Blend(From, To, Progress(time));

    /// <summary>Blend of two scenarios, <paramref name="t"/> = 0 → <paramref name="a"/>, 1 → <paramref name="b"/>.</summary>
    public static WeatherScenario Blend(WeatherScenario a, WeatherScenario b, double t)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        t = MathUtil.Clamp01(t);
        if (t <= 0) return a;
        if (t >= 1) return b;
        var discrete = t < 0.5 ? a : b;
        return discrete with
        {
            SurfaceTemperatureC = MathUtil.Lerp(a.SurfaceTemperatureC, b.SurfaceTemperatureC, t),
            DewPointC = MathUtil.Lerp(a.DewPointC, b.DewPointC, t),
            QnhHpa = MathUtil.Lerp(a.QnhHpa, b.QnhHpa, t),
            SurfaceWind = BlendWind(a.SurfaceWind, b.SurfaceWind, t),
            WindsAloft = BlendWindsAloft(a.WindsAloft, b.WindsAloft, t),
            Clouds = BlendClouds(a.Clouds, b.Clouds, t),
            VisibilityM = Math.Exp(MathUtil.Lerp(Math.Log(Math.Max(WeatherScenarioMapper.EffectiveVisibility(a), 1)),
                Math.Log(Math.Max(WeatherScenarioMapper.EffectiveVisibility(b), 1)), t)),
            Fog = BlendFog(a.Fog ?? WeatherScenarioMapper.AutomaticFog(a), b.Fog ?? WeatherScenarioMapper.AutomaticFog(b), t),
            Precipitation = BlendPrecipitation(a.Precipitation, b.Precipitation, t),
            UpperAirIceHumidityPct = Lerp(a.UpperAirIceHumidityPct, b.UpperAirIceHumidityPct, t),
            RunwayVisualRangeM = a.RunwayVisualRangeM is { } ra && b.RunwayVisualRangeM is { } rb ? MathUtil.Lerp(ra, rb, t) : discrete.RunwayVisualRangeM,
            CloudSeed = b.CloudSeed,
        };
    }

    private static double? Lerp(double? a, double? b, double t) =>
        a is null && b is null ? null : MathUtil.Lerp(a ?? WeatherScenarioMapper.DefaultUpperIceHumidity * 100, b ?? WeatherScenarioMapper.DefaultUpperIceHumidity * 100, t);

    private static (double North, double East) Components(double fromDeg, double speed)
    {
        double r = fromDeg * MathUtil.DegToRad;
        return (-Math.Cos(r) * speed, -Math.Sin(r) * speed);
    }

    private static (double FromDeg, double Speed) Polar(double north, double east)
    {
        double speed = Math.Sqrt(north * north + east * east);
        double from = MathUtil.Wrap2Pi(Math.Atan2(-east, -north)) * MathUtil.RadToDeg;
        return (from, speed);
    }

    // Vector blend (component-wise): calm-safe and takes the short way round.
    private static SurfaceWindSpec BlendWind(SurfaceWindSpec a, SurfaceWindSpec b, double t)
    {
        var (na, ea) = Components(a.FromDirectionDeg, a.SpeedKt);
        var (nb, eb) = Components(b.FromDirectionDeg, b.SpeedKt);
        var (from, speed) = Polar(MathUtil.Lerp(na, nb, t), MathUtil.Lerp(ea, eb, t));
        if (speed < 1e-6)
            from = t < 0.5 ? a.FromDirectionDeg : b.FromDirectionDeg;
        return (t < 0.5 ? a : b) with { FromDirectionDeg = from, SpeedKt = speed, GustKt = MathUtil.Lerp(a.GustKt, b.GustKt, t) };
    }

    private static IReadOnlyList<WindLayerSpec> BlendWindsAloft(IReadOnlyList<WindLayerSpec> a, IReadOnlyList<WindLayerSpec> b, double t)
    {
        if (a.Count == 0) return t < 0.5 ? a : b;
        if (b.Count == 0) return t < 0.5 ? a : b;
        // Sample both profiles at the union of their altitudes.
        var altitudes = new SortedSet<double>();
        foreach (var l in a) altitudes.Add(l.AltitudeFt);
        foreach (var l in b) altitudes.Add(l.AltitudeFt);
        var result = new List<WindLayerSpec>(altitudes.Count);
        foreach (double alt in altitudes)
        {
            var (na, ea) = Sample(a, alt);
            var (nb, eb) = Sample(b, alt);
            var (from, speed) = Polar(MathUtil.Lerp(na, nb, t), MathUtil.Lerp(ea, eb, t));
            result.Add(new WindLayerSpec(alt, from, speed));
        }
        return result;
    }

    private static (double North, double East) Sample(IReadOnlyList<WindLayerSpec> layers, double altFt)
    {
        WindLayerSpec? below = null, above = null;
        foreach (var l in layers)
        {
            if (l.AltitudeFt <= altFt && (below is null || l.AltitudeFt > below.AltitudeFt)) below = l;
            if (l.AltitudeFt >= altFt && (above is null || l.AltitudeFt < above.AltitudeFt)) above = l;
        }
        var lo = below ?? above!;
        var hi = above ?? below!;
        var (n0, e0) = Components(lo.FromDirectionDeg, lo.SpeedKt);
        var (n1, e1) = Components(hi.FromDirectionDeg, hi.SpeedKt);
        double f = hi.AltitudeFt > lo.AltitudeFt ? (altFt - lo.AltitudeFt) / (hi.AltitudeFt - lo.AltitudeFt) : 0;
        return (MathUtil.Lerp(n0, n1, f), MathUtil.Lerp(e0, e1, f));
    }

    private static double Cover(CloudLayerSpec c) => c.CoverageFraction ?? Math.Clamp(c.CoverageOktas, 0, 8) / 8.0;

    /// <summary>Layers of the same genus morph pairwise (nearest base); unmatched layers fade through their cover.</summary>
    public static IReadOnlyList<CloudLayerSpec> BlendClouds(IReadOnlyList<CloudLayerSpec> a, IReadOnlyList<CloudLayerSpec> b, double t)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        var result = new List<CloudLayerSpec>();
        var used = new bool[b.Count];
        foreach (var la in a)
        {
            int best = -1;
            double bestDistance = double.MaxValue;
            for (int j = 0; j < b.Count; j++)
            {
                if (used[j] || b[j].Type != la.Type)
                    continue;
                double d = Math.Abs(b[j].BaseFtAgl - la.BaseFtAgl);
                if (double.IsNaN(d)) d = 0;
                if (d < bestDistance)
                {
                    bestDistance = d;
                    best = j;
                }
            }
            if (best >= 0)
            {
                used[best] = true;
                var lb = b[best];
                double cover = MathUtil.Lerp(Cover(la), Cover(lb), t);
                result.Add(new CloudLayerSpec(la.Type, (int)Math.Round(cover * 8),
                    MathUtil.Lerp(la.BaseFtAgl, lb.BaseFtAgl, t), MathUtil.Lerp(la.TopFtAgl, lb.TopFtAgl, t)) { CoverageFraction = cover });
            }
            else
            {
                double cover = Cover(la) * (1 - t);
                result.Add(la with { CoverageOktas = Math.Max(1, (int)Math.Round(cover * 8)), CoverageFraction = cover });
            }
        }
        for (int j = 0; j < b.Count; j++)
        {
            if (used[j])
                continue;
            double cover = Cover(b[j]) * t;
            result.Add(b[j] with { CoverageOktas = Math.Max(1, (int)Math.Round(cover * 8)), CoverageFraction = cover });
        }
        return result;
    }

    private static FogSpec? BlendFog(FogSpec? a, FogSpec? b, double t)
    {
        if (a is null && b is null)
            return null;
        // Fade through extinction: a missing fog is the same layer at near-zero density.
        const double ClearVisibility = 200_000;
        var fa = a ?? (b! with { VisibilityM = ClearVisibility });
        var fb = b ?? (a! with { VisibilityM = ClearVisibility });
        double sigma = MathUtil.Lerp(1 / fa.VisibilityM, 1 / fb.VisibilityM, t);
        return (t < 0.5 ? fa : fb) with
        {
            VisibilityM = 1 / sigma,
            TopFtAgl = MathUtil.Lerp(fa.TopFtAgl, fb.TopFtAgl, t),
            Patchiness = MathUtil.Lerp(fa.Patchiness, fb.Patchiness, t),
        };
    }

    private static PrecipitationSpec? BlendPrecipitation(PrecipitationSpec? a, PrecipitationSpec? b, double t)
    {
        if (a is null && b is null)
            return null;
        double ra = a is null ? 0 : a.RateMmPerHour ?? Atmosphere.Visibility.TypicalRate(a.Type, a.Intensity, a.IsShowery);
        double rb = b is null ? 0 : b.RateMmPerHour ?? Atmosphere.Visibility.TypicalRate(b.Type, b.Intensity, b.IsShowery);
        var kind = a is null ? b! : b is null ? a : t < 0.5 ? a : b;
        double rate = MathUtil.Lerp(ra, rb, t);
        return rate <= 0.01 ? null : kind with { RateMmPerHour = rate };
    }
}
