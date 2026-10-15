using WingSim.Core.Geodesy;
using WingSim.Environment.Weather;
using WingSim.Environment.Weather.Field;
using WingSim.Environment.Weather.Metar;
using WingSim.Environment.Weather.RealWeather;
using WingSim.FlightDynamics.Performance;
using WingSim.Simulation.Performance;
using WingSim.Simulation.Weather;
using WingSim.Tests.A320;
using WingSim.Tests.Weather;
using WingSim.World.Airports;
using Xunit.Abstractions;

namespace WingSim.Tests.Performance;

/// <summary>
/// Owner report (2026-10-15): the take-off plan (V1/VR/V2, FLEX, trim) kept a fixed base temperature: it did not follow a
/// change of the temperature or the airport's METAR. The plan now takes its weather from the source in force
/// (<see cref="TakeoffWeather.Resolve"/>: manual, METAR or the global field) at the departure runway, and the speeds follow
/// the take-off thrust. These tests check that every input reaches the plan, and the direction of the effects.
/// </summary>
public sealed class TakeoffPlanWeatherTests(ITestOutputHelper output)
{
    private static readonly Lazy<TakeoffPerformanceModel> s_a320 = new(A320PerformanceTests.Model);

    /// <summary>SBGR 10L (3 700 m), the threshold at 750 m: the runway of the default runway start.</summary>
    private static RunwayEndInfo Runway(double length = 3700) =>
        new("10L", GeodeticPosition.FromDegrees(-23.4256, -46.4875, 750), 96.0 * Math.PI / 180, length, 45, "ASP", true, 3.0, "28R");

    private static TakeoffResult Plan(TakeoffWeather weather, double mass, double length = 3700)
    {
        var runway = Runway(length);
        return s_a320.Value.Compute(TakeoffPlanning.Input(runway, [runway], weather, mass));
    }

    private static TakeoffWeather Manual(double oatC, double qnh = 1013.25, double windFrom = 0, double windKt = 0) =>
        TakeoffWeather.FromScenario(WeatherScenario.Standard with
        {
            SurfaceTemperatureC = oatC,
            DewPointC = Math.Min(5, oatC),
            QnhHpa = qnh,
            SurfaceWind = new SurfaceWindSpec(windFrom, windKt),
        }, TakeoffWeatherSource.Manual);

    private void Print(string label, TakeoffResult r) =>
        output.WriteLine($"{label}: OAT {r.Input.OatC:0} °C PA {r.Input.PressureAltitudeFt:0} ft, CONF {r.Selected.Flap.Name}, V1/VR/V2 {r.Selected.V1:0.0}/{r.Selected.Vr:0.0}/{r.Selected.V2:0.0}, " +
                         $"FLEX {(r.AssumedTemperatureC is { } a ? a.ToString("0", System.Globalization.CultureInfo.InvariantCulture) : "TOGA")}, thrust {r.TakeoffThrust / 1000:0.0} of {r.FullThrust / 1000:0.0} kN, " +
                         $"required {r.Selected.Required:0} m, limit {r.Selected.LimitMass / 1000:0.0} t");

    /// <summary>
    /// 15 → 35 °C at SBGR (A320): the plan's OAT follows, and the plan is the calculator's answer for that OAT. The assumed
    /// temperature (AC 25-13) is the hottest day on which the take-off still meets its limits, so it depends on the runway,
    /// the mass, the QNH and the wind, not on the OAT, which only has to stay below it:
    /// - heavy (74 t, 2 400 m): FLEX 28 °C at 15 °C; at 35 °C no reduction is possible, full thrust, which on the hot day
    ///   is below the flat rating; with less excess thrust VR moves up towards V2 (the rotation spread shrinks) and V2 stays;
    /// - performance-limited (68 t, 2 600 m): the same FLEX on both days, above 35 °C;
    /// - light (60 t, 3 700 m): the engine's largest reduction (TMAX FLEX) on both days.
    /// </summary>
    [Fact]
    public void HotterDayChangesFlexAndSpeedsAndMatchesTheCalculator()
    {
        var model = s_a320.Value;
        foreach (var (mass, length) in new[] { (60_000.0, 3700.0), (68_000.0, 2600.0), (74_000.0, 2400.0) })
        {
            var cool = Plan(Manual(15), mass, length);
            var hot = Plan(Manual(35), mass, length);
            Print($"{mass / 1000:0} t, {length:0} m, 15 °C", cool);
            Print($"{mass / 1000:0} t, {length:0} m, 35 °C", hot);
            Assert.Equal(15, cool.Input.OatC);
            Assert.Equal(35, hot.Input.OatC);

            // The plan is the calculator called directly with the same entries (an EFB's page).
            var direct = model.Compute(new TakeoffInput(length - TakeoffPlanning.LineUpDistance, hot.Input.PressureAltitudeFt, 35, 0, 0, 6, mass));
            Assert.Equal(direct.AssumedTemperatureC, hot.AssumedTemperatureC);
            Assert.Equal(direct.Selected.Flap.Name, hot.Selected.Flap.Name);
            Assert.Equal((direct.Selected.V1, direct.Selected.Vr, direct.Selected.V2), (hot.Selected.V1, hot.Selected.Vr, hot.Selected.V2));
            Assert.Equal(direct.Selected.Required, hot.Selected.Required);

            // Directions: never an assumed temperature at or below the OAT; full thrust is lower on the hot day.
            Assert.True(hot.FullThrust < cool.FullThrust);
            if (hot.AssumedTemperatureC is { } t)
                Assert.True(t > 35);
        }

        // Heavy weight, shorter runway: reduced thrust at 15 °C, none left at 35 °C; VR up, V2 unchanged.
        var heavyCool = Plan(Manual(15), 74_000, 2400);
        var heavyHot = Plan(Manual(35), 74_000, 2400);
        Assert.NotNull(heavyCool.AssumedTemperatureC);
        Assert.InRange(heavyCool.AssumedTemperatureC!.Value, 16, 34);
        Assert.Null(heavyHot.AssumedTemperatureC);
        Assert.Equal(heavyHot.FullThrust, heavyHot.TakeoffThrust);
        Assert.True(heavyHot.TakeoffThrust < heavyCool.TakeoffThrust);
        Assert.Equal(heavyCool.Selected.Flap.Name, heavyHot.Selected.Flap.Name);
        Assert.True(heavyHot.Selected.Vr > heavyCool.Selected.Vr);
        Assert.True(heavyHot.Selected.V1 > heavyCool.Selected.V1);
        Assert.Equal(heavyCool.Selected.V2, heavyHot.Selected.V2, 9);
        // Against full thrust at 15 °C too: the hot day's VR is higher.
        var (_, vrToga15, _) = model.Speeds(heavyCool.Selected.Flap, 74_000, heavyCool.FullThrust);
        Assert.True(heavyHot.Selected.Vr > vrToga15);

        // Performance-limited reduction: the same assumed temperature on both days.
        var midCool = Plan(Manual(15), 68_000, 2600);
        var midHot = Plan(Manual(35), 68_000, 2600);
        Assert.NotNull(midCool.AssumedTemperatureC);
        Assert.InRange(midCool.AssumedTemperatureC!.Value, 36, 49);
        Assert.Equal(midCool.AssumedTemperatureC, midHot.AssumedTemperatureC);

        // Light weight, long runway: the engine's largest reduction on both days, and the speeds of that reduced thrust
        // (VR closer to V2 than at full thrust).
        var lightCool = Plan(Manual(15), 60_000);
        var lightHot = Plan(Manual(35), 60_000);
        Assert.Equal(lightCool.AssumedTemperatureC, lightHot.AssumedTemperatureC);
        var (_, vrToga, _) = model.Speeds(lightCool.Selected.Flap, 60_000, lightCool.FullThrust);
        Assert.True(lightCool.Selected.Vr > vrToga);
    }

    /// <summary>QNH, wind and runway condition reach the plan: a low QNH raises the pressure altitude, a tailwind lengthens the run, a wet runway removes the reduction.</summary>
    [Fact]
    public void QnhWindAndRunwayConditionReachThePlan()
    {
        var calm = Plan(Manual(20), 70_000, 2600);
        var lowQnh = Plan(Manual(20, qnh: 990), 70_000, 2600);
        var tail = Plan(Manual(20, windFrom: 276, windKt: 10), 70_000, 2600); // from behind runway 10L (096°)
        Assert.Equal(calm.Input.PressureAltitudeFt + TakeoffPlanning.PressureAltitudeFt(0, 990) - TakeoffPlanning.PressureAltitudeFt(0, 1013.25),
            lowQnh.Input.PressureAltitudeFt, 6);
        Assert.InRange(lowQnh.Input.PressureAltitudeFt - calm.Input.PressureAltitudeFt, 600, 680); // ≈ 27.6 ft/hPa × 23.25 hPa
        Assert.Equal(-10, tail.Input.HeadwindKt, 9);
        Assert.True(tail.Selected.Required > calm.Selected.Required);
        var wet = TakeoffWeather.FromScenario(WeatherScenario.Standard with { SurfaceTemperatureC = 20, RunwayCondition = new RunwayConditionSpec(Environment.Surface.RunwayContaminant.Wet) },
            TakeoffWeatherSource.Manual);
        Assert.Equal(5, wet.Rwycc);
        Assert.Null(Plan(wet, 70_000, 2600).AssumedTemperatureC);
    }

    /// <summary>
    /// Real weather: before the METAR arrives the set-up's weather stands in (and says so); once the director has applied the
    /// station's report, the plan uses its temperature, QNH and wind; the tracker notices the new report by itself.
    /// </summary>
    [Fact]
    public void MetarReachesThePlan()
    {
        const string metar = "SBGR 151200Z 27012KT 9999 FEW030 33/18 Q1006";
        var setup = WeatherScenario.Standard with { RealWeather = true };
        var reported = MetarScenarioBuilder.Build(MetarParser.Parse(metar)) with { RealWeather = true };
        var source = new FixedAreaWeather(new RealWeatherResult(reported, [], RealWeatherOrigin.Live, "test"));
        var director = new WeatherDirector(750, null, setup) { RealWeatherSource = source };
        var threshold = Runway().Threshold;
        var tracker = new TakeoffWeatherTracker();

        var pending = tracker.Current(setup, director, threshold, 0);
        Assert.Equal(TakeoffWeatherSource.MetarPending, pending.Source);
        Assert.Equal(15, pending.OatC);

        director.RequestRealWeather();
        Assert.True(director.WaitForRealWeather(TimeSpan.FromSeconds(10)));
        var wx = tracker.Current(setup, director, threshold, 0);
        Assert.Equal(TakeoffWeatherSource.Metar, wx.Source);
        Assert.Equal(33, wx.OatC);
        Assert.Equal(1006, wx.QnhHpa);
        Assert.Equal((270.0, 12.0), (wx.WindFromDeg, wx.WindKt));
        Assert.Contains("SBGR 151200Z", wx.Report, StringComparison.Ordinal);

        var plan = Plan(wx, 70_000);
        Assert.Equal(33, plan.Input.OatC);
        Assert.Equal(12 * Math.Cos((270 - 96) * Math.PI / 180), plan.Input.HeadwindKt, 9); // a tailwind on 10L
        Assert.True(plan.Input.PressureAltitudeFt > 750 * 3.28084 + 150);
    }

    /// <summary>
    /// The global field (research 14 B1): with a field in the director, the plan takes the field's surface weather at the
    /// runway threshold, sampled as the aircraft samples it (<see cref="FieldColumnCache"/>), and it changes with the field.
    /// </summary>
    [Fact]
    public void FieldReachesThePlan()
    {
        var field = WeatherFieldTests.Corridor; // GFS 2026-10-14 00Z, São Paulo → Brasília
        var setup = WeatherScenario.Standard with { RealWeather = true };
        var director = new WeatherDirector(750, null, setup);
        var threshold = Runway().Threshold;
        var state = new WeatherFieldState(field, field.FirstTime);
        director.SetField(state);

        var wx = TakeoffWeather.Resolve(setup, director, threshold, 0);
        Assert.Equal(TakeoffWeatherSource.Field, wx.Source);
        var cache = new FieldColumnCache();
        var air = cache.Sample(state, threshold.Latitude, threshold.Longitude, threshold.Height + 2, 2, 0);
        var wind = cache.Sample(state, threshold.Latitude, threshold.Longitude, threshold.Height + 10, 10, 0).WindNed;
        output.WriteLine($"field at SBGR 10L: {wx.OatC:0.0} °C, QNH {wx.QnhHpa:0.0} hPa, wind {wx.WindFromDeg:000}/{wx.WindKt:0.0} kt ({wx.Report})");
        Assert.Equal(air.Air.Temperature - 273.15, wx.OatC, 9);
        Assert.Equal(Math.Sqrt(wind.X * wind.X + wind.Y * wind.Y) / 0.514444, wx.WindKt, 3);
        Assert.Equal(cache.LocalQnh(threshold.Latitude, threshold.Longitude, threshold.Height, 0) / 100, wx.QnhHpa, 9);
        Assert.InRange(wx.QnhHpa, 1000, 1030);
        Assert.InRange(wx.OatC, 5, 35);
        Assert.NotEqual(15, wx.OatC);

        var plan = Plan(wx, 70_000);
        Assert.Equal(wx.OatC, plan.Input.OatC);
        Assert.Equal(wx.HeadwindKt(96), plan.Input.HeadwindKt, 9);

        // An hour later the field has moved on: the tracker re-samples it.
        var tracker = new TakeoffWeatherTracker();
        var now = tracker.Current(setup, director, threshold, 0);
        var later = tracker.Current(setup, director, threshold, 3600);
        output.WriteLine($"+1 h: {later.OatC:0.0} °C, QNH {later.QnhHpa:0.0} hPa, wind {later.WindFromDeg:000}/{later.WindKt:0.0} kt");
        Assert.NotEqual(now, later);
    }

    /// <summary>Manual weather: the director's target wins over the set-up's (the scripted --metar), and the tracker allocates nothing when nothing changed.</summary>
    [Fact]
    public void ManualWeatherAndTrackerCost()
    {
        var setup = WeatherScenario.Standard with { SurfaceTemperatureC = 25 };
        var director = new WeatherDirector(750, null, setup);
        var tracker = new TakeoffWeatherTracker();
        var threshold = Runway().Threshold;
        Assert.Equal(25, tracker.Current(setup, director, threshold, 0).OatC);
        var hotter = setup with { SurfaceTemperatureC = 30 };
        director.SetScenario(hotter);
        Assert.Equal(30, tracker.Current(hotter, director, threshold, 0).OatC);
        Assert.Equal(30, tracker.Current(setup, director, threshold, 0).OatC); // the director's weather is the one in force
        Assert.Equal(25, tracker.Current(setup, null, threshold, 0).OatC);     // another airport's world: the set-up's
        Assert.Equal(0, AllocationAssert.SteadyState(() => tracker.Current(setup, null, threshold, 0)));
    }

    private sealed class FixedAreaWeather(RealWeatherResult result) : IAreaWeatherSource
    {
        public Task<RealWeatherResult> FetchAreaAsync(GeodeticPosition position, DateTime utc, WeatherScenario fallback, CancellationToken cancellationToken = default) =>
            Task.FromResult(result);
    }
}
