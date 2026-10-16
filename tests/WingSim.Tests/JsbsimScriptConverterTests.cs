using WingSim.FgImport;
using WingSim.Simulation;
using WingSim.Simulation.Scenarios;
using Xunit.Abstractions;

namespace WingSim.Tests;

/// <summary>
/// The JSBSim script converter (<c>fgimport script</c>, research 14 A1 §4.2, FECHA 3.3): JSBSim's V1 cut written as a
/// JSBSim script for JSBSim's 737 (<c>Data/JsbsimScripts</c>, runs as is in JSBSim 1.3.2), converted and flown, gives the
/// same flight, bit for bit, as the hand-written scenario <c>data/scenarios/b737-max8-v1-cut.scenario.json</c>; what has
/// no WingSim equivalent is listed, never silently dropped.
/// </summary>
public sealed class JsbsimScriptConverterTests(ITestOutputHelper output)
{
    private const double Dt = SimHarness.Dt;
    private static readonly string JsbsimRoot = Path.Combine(AppContext.BaseDirectory, "Data", "JsbsimScripts");
    private static readonly string Package737 = Path.Combine(AppContext.BaseDirectory, "data", "aircraft", "b737-max8");

    private static readonly string[] Traced =
    [
        "airdata.ias_kt", "attitude.heading_deg", "attitude.pitch_deg", "attitude.roll_deg", "engines.1.n1_pct",
        "engines.2.n1_pct", "controls.yaw", "controls.pitch", "controls.throttle.1", "controls.throttle.2",
        "controls.parking_brake", "controls.engine.1.fuel_control", "gear.main.L.wow",
    ];

    /// <summary>Flies a scenario from the runway start to its end; every traced variable and the ECEF position at every step.</summary>
    private static Flight Fly(ScenarioDocument document)
    {
        using var sim = new SimHarness();
        ScenarioRunner.ApplyStartState(sim.Aircraft, "runway");
        sim.Aircraft.PlaceOnGround(sim.Origin, Math.PI / 2);
        var runner = new ScenarioRunner(document, sim.Aircraft);
        sim.Aircraft.Scenario = runner;
        var bus = sim.Aircraft.Instance.Variables;
        var handles = Traced.Select(bus.Resolve).ToArray();
        var trace = new List<double>();
        while (!runner.Finished)
        {
            sim.Aircraft.Step(Dt);
            foreach (var h in handles)
                trace.Add(bus[h]);
            var p = sim.Aircraft.State.PositionEcef;
            trace.Add(p.X);
            trace.Add(p.Y);
            trace.Add(p.Z);
        }
        return new Flight([.. trace], sim.Aircraft.State, runner.CheckExpectations(), sim["engines.1.n1_pct"], sim["engines.2.n1_pct"],
            sim["airdata.ias_kt"], sim["attitude.heading_deg"]);
    }

    private sealed record Flight(double[] Trace, Physics.RigidBody.RigidBodyState Final, IReadOnlyList<string> Unmet, double N1Left, double N1Right, double Ias,
        double Heading);

    [Fact]
    public void ConvertedJsbsimV1CutFliesLikeTheHandWrittenScenario()
    {
        var conversion = ScriptConverter.Convert(new ScriptOptions
        {
            ScriptFile = Path.Combine(JsbsimRoot, "scripts", "737_v1_cut.xml"),
            JsbsimRoot = JsbsimRoot,
            PackageDirectory = Package737,
        });
        output.WriteLine(conversion.Json);
        // Only the take-off flaps are left out (the package's lever detents are not JSBSim's; the runway start sets them).
        Assert.Equal(2, conversion.NotConverted.Count);
        Assert.All(conversion.NotConverted, n => Assert.Contains("Take-off configuration", n, StringComparison.Ordinal));
        Assert.Contains("fcs/flap-cmd-norm", conversion.NotConverted[0], StringComparison.Ordinal);

        var converted = ScenarioDocument.Parse(conversion.Json);
        Assert.Equal("b737-max8", converted.Aircraft);
        Assert.Equal("runway", converted.Start?.State);
        var handWritten = ScenarioDocument.Load(Path.Combine(AppContext.BaseDirectory, "data", "scenarios", "b737-max8-v1-cut.scenario.json"));

        var hand = Fly(handWritten);
        var conv = Fly(converted);
        double[] a = hand.Trace, b = conv.Trace;
        int width = Traced.Length + 3;
        output.WriteLine($"{a.Length / width} steps × {width} columns; at the end IAS {hand.Ias:0.0} kt, heading {hand.Heading:0.0}°, " +
                         $"N1 {hand.N1Left:0.0}/{hand.N1Right:0.0} %");
        Assert.Equal(a.Length, b.Length);
        for (int i = 0; i < a.Length; i++)
        {
            Assert.True(BitConverter.DoubleToInt64Bits(a[i]) == BitConverter.DoubleToInt64Bits(b[i]),
                $"step {i / width}, column {(i % width < Traced.Length ? Traced[i % width] : "ECEF")}: hand-written {a[i]:R} vs converted {b[i]:R}");
        }
        Assert.Equal(hand.Final, conv.Final);
        // The hand-written scenario's expectations (engine 1 cut, engine 2 at take-off N1) hold.
        Assert.True(hand.Unmet.Count == 0, string.Join("; ", hand.Unmet));
    }

    /// <summary>
    /// Every JSBSim construct without a scenario equivalent is listed (FG_EXP, FG_DELTA, a function value, a continuous
    /// event, a test against a property, a time upper bound, an unknown property, a script-local property, output groups),
    /// and what has one converts with JSBSim's semantics: OR/AND nesting, a negated map flipping the comparison, "time
    /// greater than" on the 240 Hz grid, persistent as a re-arming repeat, a delay without a partner as an action-less
    /// trigger event followed after the delay, the start lever of every engine, the recorded output.
    /// </summary>
    [Fact]
    public void UntranslatableElementsAreListedAndTheRestConverts()
    {
        string dir = Path.Combine(Path.GetTempPath(), "wingsim-jsbsim-script-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(dir, "scripts"));
        try
        {
            string script = Path.Combine(dir, "scripts", "mixed.xml");
            File.WriteAllText(script, """
                <?xml version="1.0"?>
                <runscript name="Mixed">
                  <use aircraft="737" initialize="v1_cut_init"/>
                  <run start="10" end="70" dt="0.0083333">
                    <property value="0"> test/flag </property>
                    <event name="Exp"><condition> simulation/sim-time-sec ge 10 </condition>
                      <set name="fcs/aileron-cmd-norm" action="FG_EXP" value="0.2" tc="1"/>
                      <set name="fcs/rudder-cmd-norm" type="FG_DELTA" value="0.1"/>
                      <set name="fcs/elevator-cmd-norm"><function><value>0.1</value></function></set>
                    </event>
                    <event name="Continuous" continuous="true"><condition> simulation/sim-time-sec ge 11 </condition>
                      <set name="fcs/aileron-cmd-norm" value="0.1"/></event>
                    <event name="Property bound"><condition> velocities/vc-kts ge velocities/vc-kts </condition>
                      <set name="fcs/aileron-cmd-norm" value="0.1"/></event>
                    <event name="Before"><condition> simulation/sim-time-sec le 20 </condition>
                      <set name="fcs/aileron-cmd-norm" value="0.1"/></event>
                    <event name="Unknown"><condition> fcs/yaw-damper-enable eq 1 </condition>
                      <set name="fcs/aileron-cmd-norm" value="0.1"/></event>
                    <event name="Gusty" persistent="true">
                      <condition logic="OR">
                        fcs/elevator-cmd-norm lt -0.2
                        <condition> simulation/sim-time-sec gt 30
                                    position/h-agl-ft ge 50 </condition>
                      </condition>
                      <delay> 2 </delay>
                      <set name="fcs/throttle-cmd-norm" action="FG_RAMP" value="0.5" tc="3"/>
                      <set name="propulsion/cutoff_cmd" value="0"/>
                    </event>
                  </run>
                  <output name="out.csv" type="CSV" rate="10">
                    <velocities> ON </velocities>
                    <property> velocities/vc-kts </property>
                    <property> position/h-agl-ft </property>
                  </output>
                </runscript>
                """);
            var conversion = ScriptConverter.Convert(new ScriptOptions { ScriptFile = script, JsbsimRoot = JsbsimRoot, PackageDirectory = Package737 });
            output.WriteLine(conversion.Json);
            string notConverted = string.Join("\n", conversion.NotConverted);
            foreach (string expected in new[]
                     {
                         "<run dt=\"0.0083333\">", "test/flag", "FG_EXP", "FG_DELTA", "<function>", "continuous",
                         "compares with a property", "only 'time at or after'", "fcs/yaw-damper-enable",
                         "position/h-agl-ft: not recorded", "<velocities>",
                     })
            {
                Assert.Contains(expected, notConverted, StringComparison.Ordinal);
            }
            var doc = ScenarioDocument.Parse(conversion.Json);
            // The first event lost all its actions; four more could not be expressed: the initial condition, the
            // trigger and the delayed actions remain.
            Assert.Equal("jsbsim-initial-condition,gusty-trigger,gusty", string.Join(",", doc.Events.Select(e => e.Id)));
            var trigger = doc.Events[1];
            Assert.Empty(trigger.Do);
            Assert.NotNull(trigger.Repeat);
            Assert.Null(trigger.Repeat!.Every);
            var any = trigger.When!.Any!;
            Assert.Equal("controls.pitch", any[0].Var);
            Assert.Equal(0.2, any[0].Gt); // elevator < −0.2 is the column pulled beyond 0.2
            Assert.Equal(20 + Dt / 2, any[1].All![0].Time!.Value, 12); // > 30 s of the script from its start at 10 s
            Assert.Equal("airdata.height_agl_m", any[1].All![1].Var);
            Assert.Equal(50 * 0.3048, any[1].All![1].Ge!.Value, 12);
            var gusty = doc.Events[2];
            Assert.Equal("gusty-trigger", gusty.After!.Event);
            Assert.Equal(2, gusty.After.Seconds);
            Assert.Equal("controls.throttle.1", gusty.Do[0].Ramp);
            Assert.Equal("controls.engine.*.fuel_control", gusty.Do[1].Set);
            Assert.Equal(1, gusty.Do[1].Value);
            Assert.Equal(60, doc.End!.When!.Time);
            Assert.Equal("airdata.ias_kt", Assert.Single(doc.Record!.Vars));
            Assert.Equal(10, doc.Record.RateHz);

            // And the scenario loads on the aircraft (every variable exists, the action-less trigger is followed).
            using var sim = new SimHarness();
            _ = new ScenarioRunner(doc, sim.Aircraft);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    /// <summary>
    /// An initial condition in the air has no WingSim start state of its own: without <c>--air-start</c> the scenario
    /// keeps the setup's start and says so; with it, the package's state is used and the difference is listed. On the
    /// ground, engines that JSBSim starts off (no <c>&lt;running&gt;</c>) are listed against the running runway start.
    /// </summary>
    [Fact]
    public void InitialConditionsChooseTheStartOrSayWhyNot()
    {
        string dir = Path.Combine(Path.GetTempPath(), "wingsim-jsbsim-ic-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "air.xml"), """
                <initialize name="air"><vc unit="KTS"> 250 </vc><altitude unit="FT"> 10000 </altitude></initialize>
                """);
            File.WriteAllText(Path.Combine(dir, "cold.xml"), """
                <initialize name="cold"><ubody unit="FT/SEC"> 0 </ubody><altitude unit="IN"> 49 </altitude></initialize>
                """);
            string Script(string ic)
            {
                string path = Path.Combine(dir, ic + "-script.xml");
                File.WriteAllText(path, $"""
                    <runscript name="{ic}"><use aircraft="737" initialize="{ic}"/>
                      <run start="0" end="10" dt="0.00416666666666667">
                        <event name="Go"><condition> simulation/sim-time-sec ge 1 </condition>
                          <set name="fcs/throttle-cmd-norm[1]" value="0.5"/></event>
                      </run>
                    </runscript>
                    """);
                return path;
            }
            ScenarioDocument Convert(string ic, string? airStart, out string notConverted)
            {
                var c = ScriptConverter.Convert(new ScriptOptions { ScriptFile = Script(ic), JsbsimRoot = JsbsimRoot, PackageDirectory = Package737, AirStart = airStart });
                notConverted = string.Join("\n", c.NotConverted);
                return ScenarioDocument.Parse(c.Json);
            }

            var noStart = Convert("air", null, out string listed);
            Assert.Null(noStart.Start);
            Assert.Contains("no WingSim start state chosen", listed, StringComparison.Ordinal);
            Assert.Equal("go", Assert.Single(noStart.Events).Id); // no parking brake to release in the air

            var cruise = Convert("air", "cruise", out listed);
            Assert.Equal("cruise", cruise.Start?.State);
            Assert.Contains("the package's 'cruise' start state", listed, StringComparison.Ordinal);

            var cold = Convert("cold", null, out listed);
            Assert.Equal("runway", cold.Start?.State);
            Assert.Contains("engines start off", listed, StringComparison.Ordinal);
            Assert.Equal("controls.throttle.2", cold.Events[1].Do[0].Set);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
