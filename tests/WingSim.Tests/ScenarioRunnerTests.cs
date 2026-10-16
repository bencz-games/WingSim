using WingSim.Packages;
using WingSim.Sdk.Variables;
using WingSim.Simulation;
using WingSim.Simulation.Failures;
using WingSim.Simulation.Scenarios;
using Xunit.Abstractions;

namespace WingSim.Tests;

/// <summary>
/// The failure scheduler and the JSON scenarios (research 14 A1 §4, doc 10 §3.1): rising-edge triggers, repeats,
/// durations, repeatable randomness, and a scenario that flies the same trace, bit for bit, as the equivalent C# test.
/// </summary>
public sealed class ScenarioRunnerTests(ITestOutputHelper output)
{
    private const double Dt = SimHarness.Dt;
    private static readonly string ScenarioDir = Path.Combine(AppContext.BaseDirectory, "data", "scenarios");

    private static VariableBus Bus()
    {
        var bus = new VariableBus();
        bus.Register("failures.test.a", "bool");
        bus.Register("failures.test.b", "bool");
        bus.Register("x", "ratio");
        bus.Freeze();
        return bus;
    }

    /// <summary>
    /// A condition held true for 10 s fires its failure once (rising edge), a scenario event with <c>repeat</c> re-arms
    /// on the falling edge, <c>repeat.every</c> fires periodically up to <c>times</c>, and a failure with a duration repairs
    /// itself (an intermittent failure).
    /// </summary>
    [Fact]
    public void ScheduledFailureFiresOnRisingEdgeOnce()
    {
        var bus = Bus();
        var scheduler = new FailureScheduler(bus);
        var condition = ScenarioCondition.Compile(new ScenarioConditionDocument { Var = "x", Ge = 1 }, bus);
        var armed = scheduler.Arm("failures.test.a", 1, FailureTrigger.On(condition, "x ≥ 1"));
        var intermittent = scheduler.Arm("failures.test.b", 1, FailureTrigger.At(1.0), duration: 2.0);
        int writes = 0;
        double previous = 0, bOn = double.NaN, bOff = double.NaN;
        for (int i = 0; i < 20 * 240; i++)
        {
            double t = i * Dt;
            bus["x"] = t is >= 2 and < 12 or >= 14 ? 1 : 0;
            if (i == 5 * 240)
                bus["failures.test.a"] = 0; // the instructor repairs it while the condition still holds
            scheduler.Step(Dt);
            if (bus["failures.test.a"] > previous)
                writes++;
            previous = bus["failures.test.a"];
            if (double.IsNaN(bOn) && bus["failures.test.b"] > 0) bOn = t;
            if (!double.IsNaN(bOn) && double.IsNaN(bOff) && bus["failures.test.b"] == 0) bOff = t;
        }
        Assert.Equal(1, writes);                                     // once: not again while true, nor at the second edge
        Assert.Equal(ArmedFailureState.Done, armed.State);
        Assert.Equal(2.0, armed.FiredAt, 1e-9);
        Assert.Equal(0.0, bus["failures.test.a"]);
        Assert.Equal(1.0, bOn, 1.5 * Dt);
        Assert.Equal(3.0, bOff, 1.5 * Dt);
        Assert.Equal(ArmedFailureState.Done, intermittent.State);

        // Scenario events on a real aircraft's bus (stepped by hand: only the runner runs).
        using var sim = new SimHarness();
        var doc = ScenarioDocument.Parse("""
            { "schema": "wingsim.scenario/1", "aircraft": "b737-max8",
              "events": [
                { "id": "once", "when": { "var": "controls.autobrake", "ge": 1 }, "do": [ { "set": "failures.engine.1.thrust_loss", "value": 0.5 } ] },
                { "id": "rearm", "when": { "var": "controls.autobrake", "ge": 1 }, "repeat": {}, "do": [ { "set": "controls.rudder_trim", "value": 1 } ] },
                { "id": "periodic", "when": { "var": "controls.autobrake", "ge": 1 }, "repeat": { "every": 2, "times": 3 },
                  "do": [ { "ramp": "controls.stab_trim", "to": 8, "seconds": 0.5 } ] },
                { "id": "follow", "after": { "event": "rearm", "seconds": 0.5 }, "do": [ { "repair": "failures.engine.*.thrust_loss" } ] }
              ] }
            """);
        var runner = new ScenarioRunner(doc, sim.Aircraft);
        for (int i = 0; i < 20 * 240; i++)
        {
            double t = i * Dt;
            sim["controls.autobrake"] = t is >= 1 and < 11 or >= 12 and < 15 ? 1 : 0;
            runner.Step(Dt);
        }
        output.WriteLine($"firings: once {runner.Firings("once")}, rearm {runner.Firings("rearm")}, periodic {runner.Firings("periodic")}, follow {runner.Firings("follow")}");
        Assert.Equal(1, runner.Firings("once"));
        Assert.Equal(2, runner.Firings("rearm"));
        Assert.Equal(3, runner.Firings("periodic"));                 // t = 1, 3, 5 and no more
        Assert.Equal(2, runner.Firings("follow"));                   // after each firing of "rearm"
        Assert.Equal(0.0, sim["failures.engine.1.thrust_loss"]);     // set once, repaired by "follow"
        Assert.Equal(8.0, sim["controls.stab_trim"], 12);
    }

    /// <summary>
    /// Random triggers are pure functions of the seed: the same seed gives the same instant and the same failure, another
    /// seed another instant (random windows, MTBF draws, scenario pools).
    /// </summary>
    [Fact]
    public void RandomFailuresAreRepeatable()
    {
        (double FiresAt, long MtbfStep) Run(ulong seed)
        {
            var bus = Bus();
            var s = new FailureScheduler(bus) { Seed = seed };
            var window = s.Arm("failures.test.a", 1, FailureTrigger.Within(60, 600));
            s.Arm("failures.test.b", 1, FailureTrigger.WithMtbf(0.05)); // 3 min mean
            long fired = -1;
            for (long i = 0; i < 3600 * 240 && fired < 0; i++)
            {
                s.Step(Dt);
                if (bus["failures.test.b"] > 0)
                    fired = i;
            }
            return (window.FiresAt, fired);
        }
        var a = Run(42);
        var b = Run(42);
        var c = Run(7);
        output.WriteLine($"seed 42: window {a.FiresAt:0.000} s, MTBF step {a.MtbfStep}; seed 7: {c.FiresAt:0.000} s, step {c.MtbfStep}");
        Assert.Equal(a, b);
        Assert.InRange(a.FiresAt, 60, 600);
        Assert.True(a.MtbfStep > 0);
        Assert.NotEqual(a.FiresAt, c.FiresAt);
        Assert.NotEqual(a.MtbfStep, c.MtbfStep);

        // A scenario's random failure: the same pool member at the same time for the same seed.
        (string Variable, double FiresAt) Pick(ulong seed)
        {
            using var sim = new SimHarness();
            var doc = ScenarioDocument.Parse("""
                { "schema": "wingsim.scenario/1", "aircraft": "b737-max8", "seed": 0,
                  "events": [ { "id": "r", "do": [ { "randomFailure": { "pool": ["failures.engine.*.flameout", "failures.engine.*.seize"], "within": [60, 600] } } ] } ] }
                """);
            doc.Seed = seed;
            var runner = new ScenarioRunner(doc, sim.Aircraft);
            runner.Step(Dt);
            var armed = Assert.Single(sim.Aircraft.Failures.Armed);
            return (armed.Variable, armed.FiresAt);
        }
        var p1 = Pick(42);
        Assert.Equal(p1, Pick(42));
        Assert.StartsWith("failures.engine.", p1.Variable, StringComparison.Ordinal);
        Assert.InRange(p1.FiresAt, 60, 600);
        Assert.NotEqual(p1, Pick(43));
    }

    /// <summary>The 737 lined up on the runway as the game resets it (package start state, then the placement).</summary>
    private static SimHarness Runway()
    {
        var sim = new SimHarness();
        ScenarioRunner.ApplyStartState(sim.Aircraft, "runway");
        sim.Aircraft.PlaceOnGround(sim.Origin, Math.PI / 2);
        return sim;
    }

    /// <summary>
    /// Doc 10 §3.1: the scenario "engine 1 fuel CUTOFF at 120 KIAS" (data/scenarios/b737-max8-v1-cut.scenario.json) and a
    /// C# test that makes the same writes at the same steps give bit-identical traces; the scenario's expectations hold.
    /// </summary>
    [Fact]
    public void ScenarioAndCSharpTestGiveTheSameTrace()
    {
        var doc = ScenarioDocument.Load(Path.Combine(ScenarioDir, "b737-max8-v1-cut.scenario.json"));
        Assert.Equal("b737-max8", doc.Aircraft);

        // 1. The scenario.
        using var scripted = Runway();
        var runner = new ScenarioRunner(doc, scripted.Aircraft);
        scripted.Aircraft.Scenario = runner;
        int steps = 0;
        while (!runner.Finished)
        {
            scripted.Aircraft.Step(Dt);
            steps++;
        }
        var unmet = runner.CheckExpectations();
        Assert.True(unmet.Count == 0, string.Join("; ", unmet));

        // 2. The same flight written by hand.
        using var sim = Runway();
        var columns = runner.RecordedVariables.Select(n => sim.Aircraft.Instance.Variables.Resolve(n)).ToArray();
        var bus = sim.Aircraft.Instance.Variables;
        var trace = new List<double>();
        bool cutPrevious = false, cutFired = false, rotatePrevious = false, rotateFired = false;
        double rudderDue = double.NaN, cutTime = double.NaN, rotateTime = double.NaN;
        (double Start, int Step, bool Active) rudder = default, pitch = default;
        int rudderSteps = (int)Math.Round(2.0 / Dt), pitchSteps = (int)Math.Round(2.5 / Dt);
        for (int k = 0; ; k++)
        {
            double time = k * Dt;
            if (k == 0)
            {
                sim["controls.parking_brake"] = 0;
                sim["controls.throttle.1"] = 0.95;
                sim["controls.throttle.2"] = 0.95;
            }
            bool cut = sim["airdata.ias_kt"] >= 120 && sim["gear.main.L.wow"] == 1;
            if (cut && !cutPrevious && !cutFired)
            {
                cutFired = true;
                cutTime = time;
                sim["controls.engine.1.fuel_control"] = 0;
                rudderDue = time + 1;
            }
            cutPrevious = cut;
            if (!double.IsNaN(rudderDue) && time >= rudderDue - 1e-9)
            {
                rudder = (sim["controls.yaw"], 0, true);
                rudderDue = double.NaN;
            }
            bool rotate = sim["airdata.ias_kt"] >= 145;
            if (rotate && !rotatePrevious && !rotateFired)
            {
                rotateFired = true;
                rotateTime = time;
                pitch = (sim["controls.pitch"], 0, true);
            }
            rotatePrevious = rotate;
            if (rudder.Active)
            {
                rudder.Step++;
                sim["controls.yaw"] = rudder.Start + (0.45 - rudder.Start) * (rudder.Step / (double)rudderSteps);
                rudder.Active = rudder.Step < rudderSteps;
            }
            if (pitch.Active)
            {
                pitch.Step++;
                sim["controls.pitch"] = pitch.Start + (0.4 - pitch.Start) * (pitch.Step / (double)pitchSteps);
                pitch.Active = pitch.Step < pitchSteps;
            }
            if (k % 12 == 0)
            {
                trace.Add(time);
                foreach (var h in columns)
                    trace.Add(bus[h]);
            }
            bool end = time >= 45;
            sim.Aircraft.Step(Dt);
            if (end)
            {
                Assert.Equal(steps, k + 1);
                break;
            }
        }

        output.WriteLine($"cut at {cutTime:0.00} s, rotation at {rotateTime:0.00} s; {runner.SampleCount} samples × {columns.Length + 1} columns, {steps} steps; " +
                         $"at 45 s IAS {sim["airdata.ias_kt"]:0.0} kt, heading {sim["attitude.heading_deg"]:0.0}°, N1 {sim["engines.1.n1_pct"]:0.0}/{sim["engines.2.n1_pct"]:0.0} %");
        Assert.True(cutFired && rotateFired);
        Assert.Equal(runner.SampleCount * (columns.Length + 1), trace.Count);
        for (int i = 0; i < runner.SampleCount; i++)
        {
            var row = runner.Sample(i);
            for (int c = 0; c < row.Length; c++)
            {
                double expected = trace[i * row.Length + c];
                Assert.True(BitConverter.DoubleToInt64Bits(expected) == BitConverter.DoubleToInt64Bits(row[c]),
                    $"sample {i} column {c} ({(c == 0 ? "time" : runner.RecordedVariables[c - 1])}): C# {expected:R} vs scenario {row[c]:R}");
            }
        }
        // And the whole aircraft ends in the same state.
        Assert.Equal(sim.Aircraft.State, scripted.Aircraft.State);
        using var csv = new StringWriter();
        runner.WriteCsv(csv);
        Assert.StartsWith("time_s,airdata.ias_kt,", csv.ToString(), StringComparison.Ordinal);
    }

    /// <summary>A scenario that names something the aircraft lacks fails at load, naming it.</summary>
    [Fact]
    public void ScenarioErrorsNameTheProblem()
    {
        using var sim = new SimHarness();
        void Fails(string json, string expected)
        {
            var ex = Assert.Throws<PackageException>(() => new ScenarioRunner(ScenarioDocument.Parse(json), sim.Aircraft));
            Assert.Contains(expected, ex.Message, StringComparison.Ordinal);
        }
        Fails("""{ "schema": "wingsim.scenario/1", "name": "bad", "events": [ { "id": "a", "do": [ { "set": "no.such.var", "value": 1 } ] } ] }""", "no.such.var");
        Fails("""{ "schema": "wingsim.scenario/1", "events": [ { "id": "a", "after": { "event": "nope", "seconds": 1 }, "do": [ { "set": "controls.yaw", "value": 1 } ] } ] }""", "nope");
        Fails("""{ "schema": "wingsim.scenario/1", "events": [ { "id": "a", "when": { "var": "airdata.ias_kt" }, "do": [ { "set": "controls.yaw", "value": 1 } ] } ] }""", "exactly one of eq");
        Fails("""{ "schema": "wingsim.scenario/1", "events": [ { "id": "a", "do": [ { "randomFailure": { "pool": ["controls.yaw"], "within": [0, 1] } } ] } ] }""", "failures.*");
        Fails("""{ "schema": "wingsim.scenario/1", "events": [ { "id": "a", "do": [ { "weather": "gust" } ] } ] }""", "speedKt");
        Fails("""{ "schema": "wingsim.scenario/1", "events": [ { "id": "a", "do": [ { "weather": "snow" } ] } ] }""", "'snow'");
        Fails("""{ "schema": "wingsim.scenario/1", "events": [ { "id": "a", "do": [ { "arm": "failures.engine.1.flameout" } ] } ] }""", "trigger");
        Assert.Throws<System.Text.Json.JsonException>(() => ScenarioDocument.Parse("""{ "schema": "wingsim.scenario/1", "events": [ { "id": "a", "do": [ { "sound": "bell" } ] } ] }"""));
    }
}
