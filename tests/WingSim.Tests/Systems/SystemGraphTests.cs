using WingSim.Sdk.Variables;
using WingSim.Systems.Document;
using WingSim.Systems.Runtime;

namespace WingSim.Tests.Systems;

/// <summary>
/// The JSBSim components of <see cref="SystemGraph"/> against JSBSim's formulas and analytic responses (research 14 A2
/// §4.4 <c>JsbsimComponentSemantics</c>): each test imports a minimal <c>&lt;system&gt;</c> with the real importer and
/// checks the output frame by frame. JSBSim runs at 120 Hz: one frame = two 240 Hz steps; the initial-condition pass
/// (<see cref="SystemGraph.Initialize"/>) runs every channel twice, as <c>FGFDMExec::RunIC</c> does.
/// </summary>
public sealed class SystemGraphTests
{
    private const double Dt = 1.0 / 120.0;

    private static string System(string channel, string execrate = "") =>
        $"<system name=\"t\"><channel name=\"c\"{execrate}>{channel}</channel></system>";

    /// <summary>
    /// FECHA 2.2: a write into a variable whose source node is an int, a long or a bool converts as SimGear's
    /// <c>SGPropertyNode::setDoubleValue</c> does (props.cxx: <c>set_int(int(value))</c>, <c>set_long(long(value))</c>,
    /// <c>set_bool(value != 0)</c>): C++'s conversion truncates toward zero; a double node keeps the value.
    /// </summary>
    [Theory]
    [InlineData(2.7, 2, 2, 1, 2.7)]
    [InlineData(-2.7, -2, -2, 1, -2.7)]
    [InlineData(0.3, 0, 0, 1, 0.3)]
    [InlineData(0.0, 0, 0, 0, 0.0)]
    [InlineData(1e10 + 0.5, int.MaxValue, 10000000000, 1, 1e10 + 0.5)]
    public void WritesIntoTypedNodesConvertAsSimGear(double input, double asInt, double asLong, double asBool, double asDouble)
    {
        var doc = SystemJson.ParseDocument("""
            { "schema": "wingsim.systems/1", "name": "t", "kind": "jsbsim", "baseRateHz": 120,
              "channels": [ { "name": "c", "blocks": [
                { "op": "fcs_function", "name": "i", "out": ["t.int"], "function": ["product", "t.in", 1] },
                { "op": "fcs_function", "name": "l", "out": ["t.long"], "function": ["product", "t.in", -1] },
                { "op": "fcs_function", "name": "b", "out": ["t.bool"], "function": ["product", "t.in", 1] },
                { "op": "fcs_function", "name": "d", "out": ["t.double"], "function": ["product", "t.in", 1] }
              ] } ] }
            """);
        var iface = new SystemInterfaceDocument
        {
            Pending = [new PendingInput { Var = "t.in", Writer = "test" }],
            Types = [new VariableType { Var = "t.int", Type = "int" }, new VariableType { Var = "t.long", Type = "long" }, new VariableType { Var = "t.bool", Type = "bool" }],
        };
        var graph = new SystemGraph([doc], iface);
        var bus = new VariableBus();
        graph.Register(bus);
        graph.Bind();
        bus.Freeze();
        bus["t.in"] = input;
        graph.Initialize();
        graph.Step(1.0 / 240);
        graph.Step(1.0 / 240);
        Assert.Equal(asInt, bus["t.int"]);
        Assert.Equal(-asLong, bus["t.long"]);   // the long node gets −input
        Assert.Equal(asBool, bus["t.bool"]);
        Assert.Equal(asDouble, bus["t.double"]);
    }

    [Fact]
    public void LagFilterIsJsbsimsTustinLagStartingFromThePreviousInput()
    {
        var h = SystemsHarness.Jsbsim(System("<lag_filter name=\"lag\"><input>/in</input><c1>2</c1></lag_filter>"));
        h["in"] = 1;
        h.Graph.Initialize();
        double ca = Dt * 2 / (2 + Dt * 2), cb = (2 - Dt * 2) / (2 + Dt * 2);
        // IC pass 1: the filter starts from its previous input (0); pass 2 filters the step.
        double y = (1 + 0) * ca + 0 * cb;
        Assert.Equal(y, h["fdm.fcs.lag"]);
        for (int k = 0; k < 60; k++)
        {
            h.Frame();
            y = (1 + 1) * ca + y * cb;
            Assert.Equal(y, h["fdm.fcs.lag"]);
        }
        // τ = 1/c1 = 0.5 s. The step entered in the second IC pass, which Tustin averages over that frame: the response
        // is the exact lag's 1 − e^(−t/τ) from half a frame later, within 2e-3 at 120 Hz.
        Assert.Equal(1 - Math.Exp(-(60.5 * Dt) / 0.5), h["fdm.fcs.lag"], 0.002);
    }

    [Fact]
    public void WashoutLeadLagAndSecondOrderFiltersFollowFgFilter()
    {
        const double w = 4, zeta = 0.5;
        var h = SystemsHarness.Jsbsim(System(
            "<washout_filter name=\"wo\"><input>/in</input><c1>1</c1></washout_filter>" +
            "<lead_lag_filter name=\"ll\"><input>/in</input><c1>0.5</c1><c2>1</c2><c3>0.1</c3><c4>1</c4></lead_lag_filter>" +
            $"<second_order_filter name=\"so\"><input>/in</input><c1>0</c1><c2>0</c2><c3>{w * w}</c3><c4>1</c4><c5>{2 * zeta * w}</c5><c6>{w * w}</c6></second_order_filter>"));
        h["in"] = 1;
        h.Graph.Initialize();
        // Washout: ca = 2/(2 + dt c1), cb = (2 − dt c1)/(2 + dt c1).
        double wa = 2 / (2 + Dt), wb = (2 - Dt) / (2 + Dt);
        double wo = 1 * wa - 0 * wa + 0 * wb;
        // Lead-lag.
        double den = 2 * 0.1 + Dt * 1;
        double la = (2 * 0.5 + Dt * 1) / den, lb = (Dt * 1 - 2 * 0.5) / den, lc = (2 * 0.1 - Dt * 1) / den;
        double ll = 1 * la + 0 * lb + 0 * lc;
        // Second order.
        double d2 = 4 * 1 + 2 * (2 * zeta * w) * Dt + w * w * Dt * Dt;
        double sa = (4 * 0 + 2 * 0 * Dt + w * w * Dt * Dt) / d2, sb = (2 * (w * w) * Dt * Dt - 8 * 0) / d2;
        double sc = (4 * 0 - 2 * 0 * Dt + w * w * Dt * Dt) / d2, sd = (2 * (w * w) * Dt * Dt - 8 * 1) / d2;
        double se = (4 * 1 - 2 * (2 * zeta * w) * Dt + w * w * Dt * Dt) / d2;
        double so1 = 1 * sa, so2 = 0, si1 = 1, si2 = 0;
        Assert.Equal(wo, h["fdm.fcs.wo"]);
        Assert.Equal(ll, h["fdm.fcs.ll"]);
        Assert.Equal(so1, h["fdm.fcs.so"]);
        for (int k = 0; k < 600; k++)
        {
            h.Frame();
            wo = 1 * wa - 1 * wa + wo * wb;
            ll = 1 * la + 1 * lb + ll * lc;
            double so = 1 * sa + si1 * sb + si2 * sc - so1 * sd - so2 * se;
            (so2, so1, si2, si1) = (so1, so, si1, 1);
            Assert.Equal(wo, h["fdm.fcs.wo"]);
            Assert.Equal(ll, h["fdm.fcs.ll"], 15);
            Assert.Equal(so, h["fdm.fcs.so"], 15);
        }
        // Analytic limits: the washout removes the step, lead-lag and second order have unit DC gain.
        Assert.True(Math.Abs(h["fdm.fcs.wo"]) < 0.01);
        Assert.Equal(1, h["fdm.fcs.ll"], 6);
        Assert.Equal(1, h["fdm.fcs.so"], 4);
    }

    [Fact]
    public void ActuatorRateLimitsBiasAndClipInJsbsimsOrder()
    {
        var h = SystemsHarness.Jsbsim(System(
            "<actuator name=\"act\"><input>/cmd</input><rate_limit sense=\"incr\">2</rate_limit><rate_limit sense=\"decr\">4</rate_limit>" +
            "<bias>0.1</bias><clipto><min>-1</min><max>1</max></clipto></actuator>"));
        h.Graph.Initialize();
        // The first pass is not rate limited; the bias is added after the rate limit, the clip last.
        Assert.Equal(0.1, h["fdm.fcs.act"]);
        h["cmd"] = 1;
        double rate = 0;
        for (int k = 0; k < 80; k++)
        {
            h.Frame();
            if (1 - rate > Dt * 2)
                rate += 2 * Dt;
            else
                rate = 1;
            Assert.Equal(Math.Min(1, rate + 0.1), h["fdm.fcs.act"]);
        }
        h["cmd"] = -1;
        for (int k = 0; k < 80; k++)
        {
            h.Frame();
            if (-1 - rate < Dt * -4)
                rate += -4 * Dt;
            else
                rate = -1;
            Assert.Equal(Math.Clamp(rate + 0.1, -1, 1), h["fdm.fcs.act"]);
        }
    }

    [Fact]
    public void ActuatorLagDeadbandAndHysteresis()
    {
        var h = SystemsHarness.Jsbsim(System(
            "<actuator name=\"lag\"><input>/cmd</input><lag>10</lag></actuator>" +
            "<actuator name=\"db\"><input>/cmd</input><deadband_width>0.2</deadband_width></actuator>" +
            "<actuator name=\"hy\"><input>/cmd</input><hysteresis_width>0.2</hysteresis_width></actuator>"));
        h.Graph.Initialize();
        h["cmd"] = 1;
        h.Frame();
        double ca = Dt * 10 / (2 + Dt * 10), cb = (2 - Dt * 10) / (2 + Dt * 10);
        Assert.Equal(ca * (1 + 0) + 0 * cb, h["fdm.fcs.lag"]);
        Assert.Equal(0.9, h["fdm.fcs.db"], 15);
        Assert.Equal(0.9, h["fdm.fcs.hy"], 15);
        h["cmd"] = 0.95;
        h.Frame();
        Assert.Equal(0.9, h["fdm.fcs.hy"], 15);   // within the backlash: holds
        h["cmd"] = 0.5;
        h.Frame();
        Assert.Equal(0.6, h["fdm.fcs.hy"], 15);   // reversal: follows 0.1 behind
        h["cmd"] = 0.05;
        h.Frame();
        Assert.Equal(0.0, h["fdm.fcs.db"]);
    }

    [Fact]
    public void ActuatorFailuresFollowTheFailureVariable()
    {
        var doc = new SystemDocument
        {
            Name = "t",
            Channels =
            [
                new ChannelSpec
                {
                    Name = "c",
                    Blocks =
                    [
                        new BlockSpec
                        {
                            Op = "actuator", Name = "act", In = ["cmd"], Out = ["act"], RateUp = new Param(1.0), RateDown = new Param(1.0),
                            Clip = new ClipSpec { Min = new Param(-2.0), Max = new Param(2.0) }, Failure = "failures.test.act.mode",
                        },
                    ],
                },
            ],
        };
        var bus = new VariableBus();
        bus.Register("cmd");
        bus.Register("failures.test.act.mode", "enum");
        var graph = new SystemGraph([doc]);
        graph.Register(bus);
        graph.Bind();
        bus.Freeze();
        graph.Initialize();
        bus["cmd"] = 1;
        for (int i = 0; i < 120; i++)
            graph.Step(1.0 / 240);
        double moving = bus["act"];
        bus["failures.test.act.mode"] = 3;   // stuck
        for (int i = 0; i < 48; i++)
            graph.Step(1.0 / 240);
        Assert.Equal(moving, bus["act"]);
        // Hard-over: the command becomes the clip on its side, still through the rate limit (FGActuator::Run).
        bus["failures.test.act.mode"] = 2;
        graph.Step(1.0 / 240);
        graph.Step(1.0 / 240);
        Assert.Equal(moving + Dt, bus["act"], 12);
        // Zero: the command is lost; the actuator drives back to 0 at its rate.
        bus["failures.test.act.mode"] = 1;
        graph.Step(1.0 / 240);
        graph.Step(1.0 / 240);
        Assert.Equal(moving, bus["act"], 12);
    }

    [Fact]
    public void SwitchTakesTheFirstPassingTestWithNestedLogicAndSignedProperties()
    {
        var h = SystemsHarness.Jsbsim(System("""
            <switch name="sw">
              <default value="-1"/>
              <test logic="OR" value="10">
                /a eq 1
                /b gt 20
              </test>
              <test value="/c">
                /a eq 2
                <test logic="OR">
                  /b lt 0
                  /b ge 5
                </test>
              </test>
              <test value="-/c">
                -/b == 3
              </test>
            </switch>
            """));
        (double a, double b, double c, double expected)[] cases =
        [
            (1, 0, 7, 10), (0, 21, 7, 10), (2, -1, 7, 7), (2, 5, 7, 7), (2, 3, 7, -1), (0, -3, 7, -7), (0, 0, 7, -1),
        ];
        foreach (var (a, b, c, expected) in cases)
        {
            h["a"] = a;
            h["b"] = b;
            h["c"] = c;
            h.Frame();
            Assert.Equal(expected, h["fdm.fcs.sw"]);
        }
    }

    [Fact]
    public void SwitchDelayFillsWithAConstantDefault()
    {
        var h = SystemsHarness.Jsbsim(System("""
            <switch name="sw"><default value="5"/><test value="1">/a eq 1</test><delay type="frames">3</delay></switch>
            """));
        h["a"] = 1;
        h.Graph.Initialize();
        // FGSwitch fills the delay line with a constant default except its last slot (which starts at 0).
        // IC passes 1 and 2 read slots 1 and 2 (5, 0); then the frames read 0 (slot 0 holds the first output, 1), …
        Assert.Equal(0.0, h["fdm.fcs.sw"]);
        h.Frame();
        Assert.Equal(1.0, h["fdm.fcs.sw"]);
        h["a"] = 0;
        h.Frame();
        Assert.Equal(1.0, h["fdm.fcs.sw"]);
        h.Frame();
        Assert.Equal(1.0, h["fdm.fcs.sw"]);
        h.Frame();
        Assert.Equal(5.0, h["fdm.fcs.sw"]);
    }

    [Fact]
    public void FunctionOperationsMatchFgFunction()
    {
        var h = SystemsHarness.Jsbsim(System("""
            <fcs_function name="ifthen"><function><ifthen><gt><property>/x</property><value>1</value></gt><value>3</value><property>-/x</property></ifthen></function></fcs_function>
            <fcs_function name="quotient"><function><quotient><value>1</value><property>/zero</property></quotient></function></fcs_function>
            <fcs_function name="and"><function><and><property>/one</property><gt><property>/x</property><value>0</value></gt></and></function></fcs_function>
            <fcs_function name="or"><function><or><property>/zero</property><not><property>/zero</property></not></or></function></fcs_function>
            <fcs_function name="interp"><function><interpolate1d><property>/x</property><v>0</v><v>0</v><v>2</v><v>10</v><v>4</v><v>30</v></interpolate1d></function></fcs_function>
            <fcs_function name="sw"><function><switch><property>/x</property><v>100</v><v>200</v><v>300</v></switch></function></fcs_function>
            <fcs_function name="mix"><function><difference><sum><property>/x</property><product><v>2</v><pow><property>/x</property><v>2</v></pow></product></sum><abs><v>-1</v></abs><floor><v>0.5</v></floor></difference></function></fcs_function>
            <fcs_function name="wrap"><function><property>/angle</property></function><clipto type="cyclic"><min>0</min><max>360</max></clipto></fcs_function>
            <fcs_function name="scaled"><input>/x</input><function><value>3</value></function></fcs_function>
            """));
        h["x"] = 2;
        h["one"] = 1;
        h["angle"] = -30;
        h.Frame();
        Assert.Equal(3, h["fdm.fcs.ifthen"]);
        Assert.Equal(double.PositiveInfinity, h["fdm.fcs.quotient"]);
        Assert.Equal(1, h["fdm.fcs.and"]);
        Assert.Equal(1, h["fdm.fcs.or"]);
        Assert.Equal(10, h["fdm.fcs.interp"]);
        Assert.Equal(300, h["fdm.fcs.sw"]);
        Assert.Equal(2 + 2 * 4 - 1 - 0, h["fdm.fcs.mix"]);
        Assert.Equal(330, h["fdm.fcs.wrap"]);
        Assert.Equal(6, h["fdm.fcs.scaled"]);
        h["x"] = 0.5;
        h["angle"] = 725;
        h.Frame();
        Assert.Equal(-0.5, h["fdm.fcs.ifthen"]);
        Assert.Equal(2.5, h["fdm.fcs.interp"]);
        Assert.Equal(200, h["fdm.fcs.sw"]);
        Assert.Equal(5, h["fdm.fcs.wrap"], 12);
    }

    [Fact]
    public void TablesInterpolateLikeFgTableIn1D2DAnd3D()
    {
        var h = SystemsHarness.Jsbsim(System("""
            <fcs_function name="t1"><function><table><independentVar>/x</independentVar>
              <tableData>
                0 0
                1 10
                2 15
              </tableData></table></function></fcs_function>
            <fcs_function name="t2"><function><table><independentVar lookup="row">/x</independentVar><independentVar lookup="column">/y</independentVar>
              <tableData>
                     0   10
                0    0   100
                2   20   300
              </tableData></table></function></fcs_function>
            <fcs_function name="t3"><function><table><independentVar lookup="row">/x</independentVar><independentVar lookup="column">/y</independentVar><independentVar lookup="table">/z</independentVar>
              <tableData breakPoint="0">
                     0   10
                0    0   100
                2   20   300
              </tableData>
              <tableData breakPoint="1">
                     0   10
                0    1   101
                2   21   301
              </tableData></table></function></fcs_function>
            """));
        (double x, double y, double z, double t1, double t2, double t3)[] cases =
        [
            (-1, -5, -1, 0, 0, 0),             // held below every breakpoint
            (0.5, 5, 0.5, 5, 77.5, 78),       // rows: 0.25 of the way; columns: half
            (1, 10, 1, 10, 200, 201),
            (3, 20, 2, 15, 300, 301),          // held above
        ];
        foreach (var (x, y, z, t1, t2, t3) in cases)
        {
            h["x"] = x;
            h["y"] = y;
            h["z"] = z;
            h.Frame();
            Assert.Equal(t1, h["fdm.fcs.t1"], 12);
            Assert.Equal(t2, h["fdm.fcs.t2"], 12);
            Assert.Equal(t3, h["fdm.fcs.t3"], 12);
        }
    }

    [Fact]
    public void KinematicTraversesEachSegmentInItsTime()
    {
        var h = SystemsHarness.Jsbsim(System("""
            <kinematic name="flap"><input>/cmd</input><traverse>
              <setting><position>0</position><time>0</time></setting>
              <setting><position>10</position><time>2</time></setting>
              <setting><position>20</position><time>5</time></setting>
            </traverse></kinematic>
            """));
        h.Graph.Initialize();
        h["cmd"] = 1;   // scaled by the last detent: 20
        h.Frames(120);
        Assert.Equal(5, h["fdm.fcs.flap"], 9);
        h.Frames(120);
        Assert.Equal(10, h["fdm.fcs.flap"], 9);
        h.Frames(300);
        Assert.Equal(15, h["fdm.fcs.flap"], 9);   // the second segment: 10 → 20 in 5 s
        h.Frames(300);
        Assert.Equal(20, h["fdm.fcs.flap"], 9);
        h["cmd"] = 0.25;   // 5: back down through the second segment at 2 /s
        h.Frames(60);
        Assert.Equal(19, h["fdm.fcs.flap"], 9);
    }

    [Theory]
    [InlineData("rect")]
    [InlineData("trap")]
    [InlineData("ab2")]
    [InlineData("ab3")]
    public void PidIntegratesWithJsbsimsRules(string rule)
    {
        var h = SystemsHarness.Jsbsim(System(
            $"<pid name=\"pid\"><input>/e</input><kp>0</kp><ki type=\"{rule}\">2</ki><kd>0</kd><trigger>/hold</trigger></pid>"));
        h.Graph.Initialize();
        h["e"] = 1;
        double i = 0, prev = 0, prev2 = 0;
        for (int k = 0; k < 30; k++)
        {
            h.Frame();
            double delta = rule switch
            {
                "rect" => 1,
                "trap" => 0.5 * (1 + prev),
                "ab2" => 1.5 * 1 - 0.5 * prev,
                _ => (23.0 * 1 - 16.0 * prev + 5.0 * prev2) / 12.0,
            };
            i += 2 * Dt * delta;
            (prev2, prev) = (prev, 1);
            Assert.Equal(i, h["fdm.fcs.pid"], 13);
        }
        h["hold"] = 1;          // |trigger| ≥ 1e-6: the integrator holds
        h.Frames(10);
        Assert.Equal(i, h["fdm.fcs.pid"], 13);
        h["hold"] = -1;         // trigger < 0: reset
        h.Frame();
        Assert.Equal(0, h["fdm.fcs.pid"]);
    }

    [Fact]
    public void SensorQuantisesAfterGainAndBias()
    {
        var h = SystemsHarness.Jsbsim(System("""
            <sensor name="s"><input>/x</input><gain>2</gain><bias>0.5</bias>
              <quantization name="s-count"><bits>4</bits><min>0</min><max>16</max></quantization></sensor>
            """));
        h["x"] = 3.3;
        h.Frame();
        Assert.Equal(7, h["fdm.fcs.s"]);           // 3.3·2 + 0.5 = 7.1 → 7 (granularity 1)
        Assert.Equal(7, h["fdm.fcs.s_count"]);
        h["x"] = 20;
        h.Frame();
        Assert.Equal(16, h["fdm.fcs.s"]);          // clamped to the top of the range (2^4 steps of 1)
    }

    [Fact]
    public void GainsSummerAndDeadband()
    {
        var h = SystemsHarness.Jsbsim(System("""
            <pure_gain name="g"><input>-/x</input><gain>3</gain></pure_gain>
            <aerosurface_scale name="as"><input>/x</input><range><min>-20</min><max>10</max></range></aerosurface_scale>
            <aerosurface_scale name="asn"><input>/x</input><domain><min>0</min><max>1</max></domain><range><min>-10</min><max>10</max></range><zero_centered>false</zero_centered></aerosurface_scale>
            <scheduled_gain name="sg"><input>/x</input><table><independentVar>/y</independentVar><tableData>0 1
            10 3</tableData></table></scheduled_gain>
            <summer name="sum"><input>/x</input><input>-/y</input><bias>1</bias><clipto><min>-5</min><max>5</max></clipto></summer>
            <deadband name="db"><input>/x</input><width>1</width><gain>2</gain></deadband>
            """));
        h["x"] = -0.5;
        h["y"] = 5;
        h.Frame();
        Assert.Equal(1.5, h["fdm.fcs.g"]);
        Assert.Equal(-10, h["fdm.fcs.as"]);       // negative side scales to range.min
        Assert.Equal(-20, h["fdm.fcs.asn"]);      // −10 + (−0.5 − 0)/(1 − 0)·20
        Assert.Equal(-1, h["fdm.fcs.sg"]);        // gain 2 at y = 5
        Assert.Equal(-4.5, h["fdm.fcs.sum"]);
        Assert.Equal(0, h["fdm.fcs.db"]);
        h["x"] = 2;
        h.Frame();
        Assert.Equal(20, h["fdm.fcs.as"]);        // no clamp to the domain: 2/1 · 10
        Assert.Equal(-2, h["fdm.fcs.sum"]);
        Assert.Equal(3, h["fdm.fcs.db"]);         // (2 − 0.5)·2
    }

    [Fact]
    public void AngleDistributorAndWaypoint()
    {
        var h = SystemsHarness.Jsbsim(System("""
            <angle name="err" unit="DEG"><source_angle unit="DEG">/hdg</source_angle><target_angle unit="DEG">/tgt</target_angle></angle>
            <distributor name="d" type="exclusive">
              <case><test>/a eq 1</test><property value="1">/o1</property></case>
              <case><test>/a ge 1</test><property value="/a">/o2</property></case>
              <case><property value="9">/o3</property></case>
            </distributor>
            <waypoint_heading name="brg" unit="DEG"><target_latitude unit="DEG">/lat2</target_latitude><target_longitude unit="DEG">/lon2</target_longitude>
              <source_latitude unit="DEG">/lat1</source_latitude><source_longitude unit="DEG">/lon1</source_longitude></waypoint_heading>
            <waypoint_distance name="dist" unit="M"><target_latitude unit="DEG">/lat2</target_latitude><target_longitude unit="DEG">/lon2</target_longitude>
              <source_latitude unit="DEG">/lat1</source_latitude><source_longitude unit="DEG">/lon1</source_longitude></waypoint_distance>
            """));
        h["hdg"] = 350;
        h["tgt"] = 10;
        h["a"] = 1;
        // Paris CDG (49.0097, 2.5479) → London LHR (51.4700, −0.4543) on WGS-84 (Vincenty, computed independently):
        // 347 448.0 m, initial course −36.90079° (JSBSim's degree factor 0.017453293 moves it by < 1e-6°).
        h["lat1"] = 49.0097;
        h["lon1"] = 2.5479;
        h["lat2"] = 51.4700;
        h["lon2"] = -0.4543;
        h.Frame();
        Assert.Equal(20, h["fdm.fcs.err"], 4);     // shortest way, across north (JSBSim's 0.017453293 factor: 1e-6 rel)
        Assert.Equal(1, h["o1"]);
        Assert.Equal(0, h["o2"]);                  // exclusive: the second passing case is skipped
        Assert.Equal(9, h["o3"]);                  // a case without a test always applies
        Assert.Equal(347_448.0, h["fdm.fcs.dist"], 5.0);
        Assert.Equal(-36.90079, h["fdm.fcs.brg"], 1e-4);
    }

    [Fact]
    public void ExecRateGroupsRunAtTheirPeriod()
    {
        var h = SystemsHarness.Jsbsim(System(
            "<summer name=\"count\"><input>fcs/count</input><bias>1</bias></summer>" +
            "<fcs_function name=\"dt\"><function><property>simulation/channel-dt</property></function></fcs_function>",
            " execrate=\"8\""));
        h.Graph.Initialize();
        Assert.Equal(2, h["fdm.fcs.count"]);       // RunIC: every channel twice
        Assert.Equal(0, h["fdm.fcs.dt"]);          // with the integration suspended
        int runs = 2;
        for (int step = 1; step <= 64; step++)
        {
            h.Graph.Step(1.0 / 240);
            if (step % 16 == 0)
                runs++;
            Assert.Equal(runs, h["fdm.fcs.count"]);
        }
        // 120 Hz × execrate 8 = 15 Hz: every 16 steps of 240 Hz, with dt = 1/15 s.
        Assert.Equal(1.0 / 120.0 * 8, h["fdm.fcs.dt"]);
    }

    [Fact]
    public void ChannelExecutePropertyGatesTheChannel()
    {
        var h = SystemsHarness.Jsbsim("""
            <system name="t"><channel name="c" execute="/on"><summer name="n"><input>fcs/n</input><bias>1</bias></summer></channel></system>
            """);
        h.Graph.Initialize();
        Assert.Equal(0, h["fdm.fcs.n"]);
        h["on"] = 1;
        h.Frames(3);
        Assert.Equal(3, h["fdm.fcs.n"]);
    }

    [Fact]
    public void ResetRestoresInitialValuesAndStates()
    {
        var h = SystemsHarness.Jsbsim("""
            <system name="t"><property value="5">/declared</property>
              <channel name="c"><summer name="n"><input>fcs/n</input><input>/declared</input></summer></channel></system>
            """);
        h.Graph.Initialize();
        Assert.Equal(10, h["fdm.fcs.n"]);
        h.Frames(2);
        Assert.Equal(20, h["fdm.fcs.n"]);
        h.Graph.Reset();
        Assert.Equal(10, h["fdm.fcs.n"]);
    }

    [Fact]
    public void AnInputWithoutProducerIsALoadErrorListingIt()
    {
        var doc = new SystemDocument
        {
            Name = "t",
            Channels = [new ChannelSpec { Name = "c", Blocks = [new BlockSpec { Op = "summer", Name = "s", In = ["nobody.writes.this", "nor.this"], Out = ["out"] }] }],
        };
        var bus = new VariableBus();
        var graph = new SystemGraph([doc]);
        graph.Register(bus);
        var ex = Assert.Throws<InvalidDataException>(graph.Bind);
        Assert.Contains("nobody.writes.this", ex.Message, StringComparison.Ordinal);
        Assert.Contains("nor.this", ex.Message, StringComparison.Ordinal);
    }
}
