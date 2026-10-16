using WingSim.Core.Units;
using WingSim.Environment.Weather;
using WingSim.FlightDynamics.Initialization;
using WingSim.Packages;
using WingSim.Simulation;
using WingSim.Simulation.Failures;
using WingSim.Simulation.Scenarios;
using WingSim.Simulation.Setup;
using WingSim.World.Airports;
using Xunit.Abstractions;

namespace WingSim.Tests;

/// <summary>
/// The instructor station and its scenarios (research 14 A1 §4–§5, FECHA 3.2): "save as scenario" turns the instructor's
/// actions into events that, flown from the same start with the same seed, replay the flight bit for bit; the
/// instructor's freezes; the weather actions (gust, METAR); a scenario's start, weather and load applied to a flight
/// setup and written back.
/// </summary>
public sealed class InstructorScenarioTests(ITestOutputHelper output)
{
    private const double Dt = SimHarness.Dt;
    private const ulong Seed = 0x5EED;

    /// <summary>The 737 trimmed at 3 000 m and 250 KCAS, held there by the harness autopilot.</summary>
    private static SimHarness Cruise()
    {
        var sim = new SimHarness();
        var trim = sim.Aircraft.PlaceInAir(SimHarness.Airport with { Height = 3000 }, Math.PI / 2, TrimSpeed.Kcas(250));
        Assert.True(trim.Converged, trim.ToString());
        return sim;
    }

    private static readonly string[] Traced =
    [
        "position.lat_deg", "position.lon_deg", "airdata.altitude_msl_m", "airdata.ias_kt", "attitude.pitch_deg",
        "attitude.roll_deg", "attitude.heading_deg", "engines.1.n1_pct", "engines.2.n1_pct", "fuel.total_kg",
        "failures.engine.1.flameout", "failures.engine.1.thrust_loss", "failures.engine.2.seize", "failures.pitot.capt.inlet_blocked",
    ];

    /// <summary>Flies 40 s, calling <paramref name="atStep"/> before each step; returns every traced value at every step.</summary>
    private static double[] Fly(SimHarness sim, Action<int>? atStep)
    {
        var handles = Traced.Select(n => sim.Aircraft.Instance.Variables.Resolve(n)).ToArray();
        var trace = new List<double>();
        int steps = (int)Math.Round(40 / Dt);
        for (int i = 0; i < steps; i++)
        {
            atStep?.Invoke(i);
            sim.HoldAltitudeAndSpeed(3000, 250);
            sim.Aircraft.Step(Dt);
            foreach (var h in handles)
                trace.Add(sim.Aircraft.Instance.Variables[h]);
            var p = sim.Aircraft.State.PositionEcef;
            trace.Add(p.X);
            trace.Add(p.Y);
            trace.Add(p.Z);
        }
        return [.. trace];
    }

    /// <summary>
    /// A flight with the instructor at work — arming at a time, failing now, a random failure in a window, a condition
    /// trigger later disarmed, a repair, the fuel freeze, a gust and a METAR — saved as a scenario, written to JSON and read
    /// back, then flown from the same start: the two flights agree to the last bit at every step.
    /// </summary>
    [Fact]
    public void SavedScenarioReplaysTheInstructorsFlightBitForBit()
    {
        double[] original;
        string json;
        using (var sim = Cruise())
        {
            var ios = sim.Aircraft.Instructor;
            sim.Aircraft.Failures.Seed = Seed;
            int seizeId = 0;
            original = Fly(sim, i =>
            {
                double t = i * Dt;
                switch (i)
                {
                    case 2 * 240:
                        ios.Arm("failures.engine.1.flameout", 1, FailureTrigger.At(sim.Aircraft.Failures.Time + 5), duration: 10);
                        break;
                    case 3 * 240:
                        ios.FailNow("failures.pitot.capt.inlet_blocked");
                        break;
                    case 4 * 240:
                        ios.SetFreeze(AircraftInstance.FreezeFuelVariable, true);
                        break;
                    case 6 * 240:
                        ios.Gust(15, 200, 6);
                        break;
                    case 8 * 240:
                        ios.Arm("failures.engine.1.thrust_loss", 0.5, FailureTrigger.Within(t + 2, t + 12));
                        break;
                    case 9 * 240:
                        seizeId = ios.Arm("failures.engine.2.seize", 1, FailureTrigger.On(
                            ScenarioCondition.Compile(new ScenarioConditionDocument { Var = "airdata.ias_kt", Lt = 200 }, sim.Aircraft.Instance.Variables),
                            "IAS < 200 kt")).Id;
                        break;
                    case 12 * 240:
                        ios.Repair("failures.pitot.capt.inlet_blocked");
                        break;
                    case 14 * 240:
                        ios.Disarm(seizeId);
                        break;
                    case 16 * 240:
                        ios.ApplyMetar("SBGR 160600Z 27015KT 9999 FEW030 30/18 Q1008");
                        break;
                }
            });
            Assert.Equal(9, ios.History.Count);
            var header = new ScenarioDocument { Name = "replay", Aircraft = SimHarness.DefaultPackage, Seed = Seed };
            json = ios.SaveAsScenario(header, Dt).ToJson();
        }
        output.WriteLine(json);

        double[] replay;
        using (var sim = Cruise())
        {
            sim.Aircraft.Scenario = new ScenarioRunner(ScenarioDocument.Parse(json), sim.Aircraft, Dt);
            replay = Fly(sim, null);
        }
        Assert.Equal(original.Length, replay.Length);
        int first = -1;
        for (int i = 0; i < original.Length && first < 0; i++)
        {
            if (BitConverter.DoubleToInt64Bits(original[i]) != BitConverter.DoubleToInt64Bits(replay[i]))
                first = i;
        }
        int width = Traced.Length + 3;
        Assert.True(first < 0, first < 0 ? "" : $"first difference at step {first / width}, column {first % width}: {original[first]:R} vs {replay[first]:R}");
        // The effects happened: the flame-out came and went, the throttling failure fired, the seizure never did.
        Assert.Contains(1.0, Column(original, 10));
        Assert.Contains(0.5, Column(original, 11));
        Assert.DoesNotContain(1.0, Column(original, 12));
    }

    private static IEnumerable<double> Column(double[] trace, int column)
    {
        int width = Traced.Length + 3;
        for (int i = column; i < trace.Length; i += width)
            yield return trace[i];
    }

    /// <summary>
    /// The instructor's freezes: with the position frozen the aircraft flies on at 250 KCAS without moving over the
    /// ground; with the altitude frozen its height stays in a climb; with the fuel frozen no fuel leaves the tanks while
    /// the engines run. Released, the aircraft moves again from where it was held.
    /// </summary>
    [Fact]
    public void FreezesHoldPositionHeightAndFuel()
    {
        using var sim = Cruise();
        var ios = sim.Aircraft.Instructor;
        ios.SetFreeze(AircraftInstance.FreezePositionVariable, true);
        ios.SetFreeze(AircraftInstance.FreezeFuelVariable, true);
        var g0 = sim.Aircraft.State.Geodetic;
        double fuel0 = sim["fuel.total_kg"];
        sim.Run(20, () => sim.HoldAltitudeAndSpeed(3000, 250));
        var g1 = sim.Aircraft.State.Geodetic;
        output.WriteLine($"position frozen 20 s: Δlat {(g1.Latitude - g0.Latitude) * 6.4e6:0.000} m, Δlon {(g1.Longitude - g0.Longitude) * 6.4e6:0.000} m, " +
                         $"IAS {sim["airdata.ias_kt"]:0} kt, fuel {fuel0 - sim["fuel.total_kg"]:0.000} kg used, FF {sim["engines.1.ff_kgph"]:0} kg/h");
        Assert.Equal(g0.Latitude, g1.Latitude, 12);
        Assert.Equal(g0.Longitude, g1.Longitude, 12);
        Assert.InRange(sim["airdata.ias_kt"], 240, 260);
        Assert.Equal(fuel0, sim["fuel.total_kg"]);
        Assert.True(sim["engines.1.ff_kgph"] > 500, "the engines still burn on the gauges");

        ios.SetFreeze(AircraftInstance.FreezePositionVariable, false);
        ios.SetFreeze(AircraftInstance.FreezeAltitudeVariable, true);
        double h0 = sim.Aircraft.State.Geodetic.Height;
        sim.Run(10, () => sim.HoldPitch(8));
        var g2 = sim.Aircraft.State.Geodetic;
        double moved = Math.Sqrt(Math.Pow((g2.Latitude - g1.Latitude) * 6.4e6, 2) + Math.Pow((g2.Longitude - g1.Longitude) * 6.4e6 * Math.Cos(g1.Latitude), 2));
        output.WriteLine($"altitude frozen 10 s at 8° pitch: Δh {g2.Height - h0:0.000000} m, VS {sim["airdata.vs_fpm"]:0} ft/min, moved {moved:0} m");
        Assert.Equal(h0, g2.Height, 6);
        Assert.True(moved > 1000, "free to move horizontally");
    }

    /// <summary>
    /// The weather actions: a 20 kt gust from the north rises over a third of its 9 s, holds, decays and leaves the wind
    /// as it was; a METAR becomes the weather at the aircraft (its temperature and QNH at the field).
    /// </summary>
    [Fact]
    public void WeatherActionsGustAndMetar()
    {
        using var sim = Cruise();
        var ios = sim.Aircraft.Instructor;
        sim.Run(1, () => sim.HoldAltitudeAndSpeed(3000, 250));
        var calm = sim.Aircraft.FlightModel.CurrentStep.WindNed;
        ios.Gust(20, 0, 9);
        double peak = 0;
        sim.Run(12, () =>
        {
            sim.HoldAltitudeAndSpeed(3000, 250);
            var w = sim.Aircraft.FlightModel.CurrentStep.WindNed - calm;
            peak = Math.Max(peak, -w.X);
        });
        var after = sim.Aircraft.FlightModel.CurrentStep.WindNed - calm;
        output.WriteLine($"gust 20 kt from 360°: peak southward {peak * Units.MpsToKnots:0.00} kt, after {after.Length:0.000000} m/s, events left {sim.Aircraft.FlightModel.Weather.Events.Length}");
        Assert.Equal(20, peak * Units.MpsToKnots, 0.05);
        Assert.True(after.Length < 1e-9, "the gust is over");
        Assert.Empty(sim.Aircraft.FlightModel.Weather.Events);

        ios.ApplyMetar("SBGR 160600Z 27015KT 9999 FEW030 35/20 Q1002");
        sim.Run(1, () => sim.HoldAltitudeAndSpeed(3000, 250));
        var atmosphere = sim.Aircraft.FlightModel.Weather.Atmosphere;
        double field = sim.Aircraft.FlightModel.CurrentStep.AltitudeMsl - sim.Aircraft.FlightModel.CurrentStep.HeightAboveGround;
        var surface = atmosphere.Sample(field);
        output.WriteLine($"METAR 35/20 Q1002 at the field ({field:0} m): {surface.Temperature - 273.15:0.0} °C, QNH {atmosphere.Qnh / 100:0.0} hPa");
        Assert.Equal(35, surface.Temperature - 273.15, 0.5);
        Assert.Equal(1002, atmosphere.Qnh / 100, 0.5);
    }

    /// <summary>
    /// A scenario's start, time, weather and load applied to a flight setup (Scenarios menu), and the setup written back
    /// as the header of "save as scenario": the same airport, runway, start, time, weather and load per station and tank.
    /// </summary>
    [Fact]
    public void ScenarioSetupRoundTrip()
    {
        var catalog = new SyntheticAirportCatalog();
        var mass = WingSim.FlightDynamics.Executive.FlightDynamicsModel.Load(Path.Combine(AppContext.BaseDirectory, "data", "aircraft", "a320-214", "flight_model.json")).Document.Mass;
        var scenario = new ScenarioDocument
        {
            Schema = "wingsim.scenario/1",
            Name = "hot day",
            Aircraft = "a320-214",
            Start = new ScenarioStart { Airport = SyntheticAirportCatalog.Ident, Runway = catalog.GetRunways(SyntheticAirportCatalog.Ident)[1].Designator, Utc = "2026-01-15T17:00:00Z", State = "runway" },
            Weather = new ScenarioWeather { Metar = "XWSF 151700Z 09012KT 9999 FEW040 32/18 Q1012" },
            Loadsheet = new ScenarioLoadsheet { GrossMassKg = 70000, CgPctMac = 30, FuelKg = 9000 },
        };
        var setup = new FlightSetup();
        ScenarioSetup.Apply(scenario, setup, catalog, mass, []);
        var sheet = new FlightDynamics.MassBalance.LoadSheet(mass);
        var payload = mass.Payload.Select(p => setup.Payload[p.Name]).ToArray();
        var fuel = mass.Tanks.Select(t => setup.FuelTanks[t.Name]).ToArray();
        var load = sheet.Condition(payload, fuel);
        output.WriteLine($"setup: {setup.AircraftId} {setup.Airport.Ident} {setup.RunwayDesignator} {setup.Start} {setup.Utc:o}, {setup.Weather.SurfaceTemperatureC:0} °C QNH {setup.Weather.QnhHpa:0}, " +
                         $"{load.Mass:0} kg at {load.CgPercentMac:0.00} % MAC, fuel {fuel.Sum():0} kg");
        Assert.Equal("a320-214", setup.AircraftId);
        Assert.Equal(scenario.Start.Runway, setup.RunwayDesignator);
        Assert.Equal(StartKind.Runway, setup.Start);
        Assert.Equal(new DateTime(2026, 1, 15, 17, 0, 0, DateTimeKind.Utc), setup.Utc);
        Assert.False(setup.Weather.RealWeather);
        Assert.Equal(WingSim.Environment.Weather.Field.WeatherFieldSource.Scenario, setup.WeatherModel);
        Assert.Equal(1012, setup.Weather.QnhHpa, 1e-9);
        Assert.Equal(70000, load.Mass, 1e-6);
        Assert.Equal(30, load.CgPercentMac, 1e-6);
        Assert.Equal(9000, fuel.Sum(), 1e-6);

        var header = ScenarioSetup.Header(setup, "saved", null, setup.Payload, setup.FuelTanks, Seed);
        var again = new FlightSetup();
        ScenarioSetup.Apply(ScenarioDocument.Parse(header.ToJson()), again, catalog, mass, []);
        Assert.Equal(setup.RunwayDesignator, again.RunwayDesignator);
        Assert.Equal(setup.Utc, again.Utc);
        Assert.Equal(WeatherPresets.Serialize(setup.Weather), WeatherPresets.Serialize(again.Weather));
        foreach (var p in mass.Payload)
            Assert.Equal(setup.Payload[p.Name], again.Payload[p.Name]);
        foreach (var t in mass.Tanks)
            Assert.Equal(setup.FuelTanks[t.Name], again.FuelTanks[t.Name]);
    }

    /// <summary>A scenario asking for what the installation lacks fails with the name of what is missing.</summary>
    [Fact]
    public void ScenarioSetupNamesWhatIsMissing()
    {
        var catalog = new SyntheticAirportCatalog();
        var scenario = new ScenarioDocument { Name = "x", Aircraft = "a320-214", Start = new ScenarioStart { Airport = "ZZZZ" } };
        var ex = Assert.Throws<PackageException>(() => ScenarioSetup.Apply(scenario, new FlightSetup(), catalog, null, []));
        Assert.Contains("ZZZZ", ex.Message, StringComparison.Ordinal);
    }
}
