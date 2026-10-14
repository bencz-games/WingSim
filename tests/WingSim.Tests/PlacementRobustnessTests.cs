using WingSim.Core.Geodesy;
using WingSim.Core.Units;
using WingSim.Environment.Atmosphere;
using WingSim.Environment.Weather;
using WingSim.FlightDynamics.Initialization;
using Xunit.Abstractions;

namespace WingSim.Tests;

/// <summary>
/// Air placement at conditions no trim exists for (far above the ceiling): the start must not leave a NaN anywhere on
/// the bus (a NaN stabiliser crashed the 737's trim actuator, <c>Math.Sign(NaN)</c>), the result must say why it is
/// untrimmed, and the aircraft must then fly (fall) without an exception.
/// </summary>
public sealed class PlacementRobustnessTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData("b737-max8", 130_000, 0.78, false)]
    [InlineData("b737-max8", 130_000, 0.78, true)]
    [InlineData("a320-214", 130_000, 0.78, true)]
    [InlineData("b737-max8", 60_000, 0.78, true)]
    public void AnUntrimmableStartIsPlacedUntrimmedWithoutNaN(string id, double altitudeFt, double mach, bool gameWeather)
    {
        var atmosphere = new AtmosphereModel();
        if (gameWeather)
            atmosphere.SetColumn(GameColumn());
        using var sim = SimHarness.ForPackage(id, 0, atmosphere);
        // The game's order: the setup's runway start first (take-off trim set), then --position's cruise state.
        sim.Aircraft.PlaceOnGround(SimHarness.Airport, Math.PI / 2);
        ApplyStartState(sim, "runway");
        ApplyStartState(sim, "cruise");
        var start = GeodeticPosition.FromDegrees(-23.43, -46.47, altitudeFt * Units.FeetToMeters);
        var result = sim.Aircraft.PlaceInAir(start, 74 * Math.PI / 180, TrimSpeed.FromMach(mach));
        output.WriteLine(result.ToString());
        Assert.False(result.Converged);
        Assert.False(string.IsNullOrWhiteSpace(result.Message));
        AssertNoNaN(sim, "after placement");
        Assert.True(double.IsFinite(result.StabilizerDeg) && double.IsFinite(result.Throttle) && double.IsFinite(result.AlphaRad));

        sim.Run(5);
        AssertNoNaN(sim, "after 5 s");
        output.WriteLine($"5 s later: {sim["airdata.altitude_msl_m"] * Units.MetersToFeet:0} ft, M{sim["airdata.mach"]:0.00}, stab {sim["surfaces.stabilizer.deg"]:0.00}°");
    }

    /// <summary>
    /// The game's column at the coordinator's crash: the setup's default preset (few clouds) mapped to soundings over
    /// SBGR (field 742 m): humidity layers aloft, an atmosphere anchored by QNH at the field.
    /// </summary>
    private static AtmosphereColumn GameColumn()
    {
        var presets = WeatherPresets.LoadAll(Path.Combine(AppContext.BaseDirectory, "data", "weather"));
        var preset = presets.Single(p => p.Id == "few-clouds");
        return WeatherScenarioMapper.Build(preset.ScenarioFor(90), 742).Atmosphere;
    }

    /// <summary>Every weather preset's column answers with finite air up to 86 km (the top of US-1976).</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(742)]
    public void TheWeatherColumnIsFiniteUpTo86Km(double field)
    {
        var presets = WeatherPresets.LoadAll(Path.Combine(AppContext.BaseDirectory, "data", "weather"));
        foreach (var preset in presets)
        {
            var column = WeatherScenarioMapper.Build(preset.ScenarioFor(90), field).Atmosphere;
            for (double h = 0; h <= 86_000; h += 500)
            {
                var a = column.Sample(h);
                Assert.True(double.IsFinite(a.Density) && a.Density > 0 && double.IsFinite(a.SpeedOfSound) && double.IsFinite(a.Pressure),
                    $"{preset.Id} at {h:0} m: T {a.Temperature:0.0} K, p {a.Pressure:0.0} Pa, rho {a.Density}, a {a.SpeedOfSound}");
            }
        }
    }

    private static void ApplyStartState(SimHarness sim, string key)
    {
        if (!sim.Aircraft.Package.Manifest.StartStates.TryGetValue(key, out var state))
            return;
        foreach (var (name, value) in state)
        {
            if (sim.Aircraft.Instance.Variables.TryResolve(name, out var h))
                sim.Aircraft.Instance.Variables[h] = value;
        }
    }

    private static void AssertNoNaN(SimHarness sim, string when)
    {
        var bus = sim.Aircraft.Instance.Variables;
        var values = bus.Values;
        // No NaN anywhere; the physics, controls and surfaces also finite. (The A320's imported systems graph divides by
        // inputs nobody feeds yet, e.g. fdm.inertia.zfwcg_x_in = Σm·x/Σm with Σm = 0; JSBSim's quotient gives HUGE_VAL
        // there, and so does the graph: that infinity is not from the placement.)
        string[] physics = ["airdata.", "attitude.", "motion.", "position.", "surfaces.", "controls.", "engines.", "mass.", "fuel.", "aero.", "gear."];
        var bad = new List<string>();
        for (int i = 0; i < values.Length; i++)
        {
            string name = bus.Variables[i].Name;
            if (double.IsNaN(values[i]) || (!double.IsFinite(values[i]) && physics.Any(p => name.StartsWith(p, StringComparison.Ordinal))))
                bad.Add(name);
        }
        Assert.True(bad.Count == 0, $"{when}: {bad.Count} non-finite bus variable(s): {string.Join(", ", bad.Take(20))}");
    }
}
