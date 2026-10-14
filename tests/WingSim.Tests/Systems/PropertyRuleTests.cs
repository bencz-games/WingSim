namespace WingSim.Tests.Systems;

/// <summary>
/// FlightGear property rules in <see cref="WingSim.Systems.Runtime.SystemGraph"/> against the laws of FlightGear's
/// <c>src/Autopilot</c> (research 14 A2 §4.4 <c>FgPropertyRuleSemantics</c>). The rules run in a 60 Hz rate group: one
/// rule frame every four 240 Hz steps, with dt = 1/60 s.
/// </summary>
public sealed class PropertyRuleTests
{
    private const double Dt = 1.0 / 60.0;

    private static SystemsHarness Rules(string body) => SystemsHarness.Rules($"<PropertyList>{body}</PropertyList>");

    private static void RuleFrame(SystemsHarness h, int n = 1)
    {
        for (int i = 0; i < 4 * n; i++)
            h.Graph.Step(1.0 / 240);
    }

    [Fact]
    public void GainFilterTakesTheFirstEnabledInputAndClampsLikeAnalogComponent()
    {
        var h = Rules("""
            <filter><name>g</name><type>gain</type><gain>2</gain>
              <input><condition><equals><property>/sel</property><value>1</value></equals></condition><property>/a</property></input>
              <input><property>/b</property><scale>10</scale><offset>1</offset></input>
              <output>/out</output>
              <max>100</max>
            </filter>
            """);
        h["sel"] = 1;
        h["a"] = 3;
        RuleFrame(h);
        Assert.Equal(6, h["out"]);
        h["sel"] = 0;
        h["b"] = 2;
        RuleFrame(h);
        Assert.Equal(42, h["out"]);       // (2·10 + 1)·2
        h["b"] = 10;
        RuleFrame(h);
        Assert.Equal(100, h["out"]);
        // FlightGear clamps with both lists once either is given: an absent <min> is 0.
        h["b"] = -5;
        RuleFrame(h);
        Assert.Equal(0, h["out"]);
    }

    [Fact]
    public void NoiseSpikeLimitsTheRateAndStartsAtItsInput()
    {
        var h = Rules("<filter><name>n</name><type>noise-spike</type><input>/x</input><output>/y</output><max-rate-of-change>6</max-rate-of-change></filter>");
        h["x"] = 0.5;
        RuleFrame(h);
        Assert.Equal(0.5, h["y"]);        // initialize-to input: the first update outputs the input
        h["x"] = 1.5;
        double y = 0.5;
        for (int k = 0; k < 12; k++)
        {
            RuleFrame(h);
            double delta = 1.5 - y;
            y = Math.Abs(delta) <= 6 * Dt ? 1.5 : y + Math.CopySign(6 * Dt, delta);
            Assert.Equal(y, h["y"]);
        }
        Assert.Equal(1.5, h["y"]);
    }

    [Fact]
    public void ExponentialAndDoubleExponentialFiltersFollowDigitalFilter()
    {
        var h = Rules("""
            <filter><name>e</name><type>exponential</type><input>/x</input><output>/e</output><filter-time>0.5</filter-time></filter>
            <filter><name>e2</name><type>double-exponential</type><input>/x</input><output>/e2</output><filter-time>0.5</filter-time></filter>
            <filter><name>d</name><type>derivative</type><input>/x</input><output>/d</output><filter-time>2</filter-time></filter>
            """);
        RuleFrame(h);
        Assert.Equal(0, h["e"]);
        double alpha = 1 / ((0.5 / Dt) + 1);
        double e = 0, e2a = 0, e2b = 0;
        for (int k = 1; k <= 30; k++)
        {
            h["x"] = 0.1 * k;
            RuleFrame(h);
            e = alpha * h["x"] + (1 - alpha) * e;
            double e2 = alpha * alpha * h["x"] + 2 * (1 - alpha) * e2a - (1 - alpha) * (1 - alpha) * e2b;
            (e2b, e2a) = (e2a, e2);
            Assert.Equal(e, h["e"], 14);
            Assert.Equal(e2, h["e2"], 14);
            Assert.Equal(0.1 * 2 * 1 / Dt, h["d"], 9);   // (x − x₋₁)·Tf·gain/dt
        }
    }

    [Fact]
    public void MovingAverageAveragesTheLastSamples()
    {
        var h = Rules("<filter><name>m</name><type>moving-average</type><input>/x</input><output>/m</output><samples>3</samples></filter>");
        h["x"] = 3;
        RuleFrame(h);                     // initialised to the input: the queue fills with 3
        Assert.Equal(3, h["m"]);
        double[] inputs = [6, 9, 0, 0, 0];
        double[] expected = [4, 6, 5, 3, 0];   // means of the last three inputs
        for (int i = 0; i < inputs.Length; i++)
        {
            h["x"] = inputs[i];
            RuleFrame(h);
            Assert.Equal(expected[i], h["m"], 12);
        }
    }

    [Fact]
    public void FlipFlopsSetResetAndMonostable()
    {
        var h = Rules("""
            <flipflop><name>rs</name><type>RS</type><S><property>/s</property></S><R><property>/r</property></R><output>/rs</output></flipflop>
            <flipflop><name>sr</name><type>SR</type><S><property>/s</property></S><R><property>/r</property></R><output>/sr</output></flipflop>
            <flipflop><name>mono</name><type>monostable</type><S><property>/s</property></S><time>0.1</time><output>/mono</output></flipflop>
            <flipflop><name>monoinv</name><type>monostable</type><inverted>true</inverted><S><property>/s</property></S><time>0.1</time><output>/monoinv</output></flipflop>
            """);
        RuleFrame(h);
        Assert.Equal(0, h["rs"]);
        Assert.Equal(1, h["monoinv"]);    // inverted: q = 0 reads as 1
        h["s"] = 1;
        h["r"] = 1;
        RuleFrame(h);
        Assert.Equal(0, h["rs"]);         // reset dominant
        Assert.Equal(1, h["sr"]);         // set dominant
        Assert.Equal(1, h["mono"]);
        Assert.Equal(0, h["monoinv"]);
        h["s"] = 0;
        h["r"] = 0;
        RuleFrame(h, 5);
        Assert.Equal(1, h["mono"]);       // 0.1 s = 6 rule frames
        Assert.Equal(1, h["sr"]);         // holds
        RuleFrame(h, 2);
        Assert.Equal(0, h["mono"]);
        Assert.Equal(1, h["monoinv"]);
    }

    [Fact]
    public void ClockedFlipFlopsActOnRisingEdges()
    {
        var h = Rules("""
            <flipflop><name>jk</name><type>JK</type><J><property>/j</property></J><K><property>/k</property></K><clock><property>/clk</property></clock><output>/jk</output></flipflop>
            <flipflop><name>d</name><type>D</type><D><property>/d</property></D><clock><property>/clk</property></clock><output>/dq</output></flipflop>
            <flipflop><name>t</name><type>T</type><clock><property>/clk</property></clock><output>/t</output></flipflop>
            """);
        void Clock()
        {
            h["clk"] = 1;
            RuleFrame(h);
            h["clk"] = 0;
            RuleFrame(h);
        }
        h["j"] = 1;
        h["d"] = 1;
        RuleFrame(h);
        Assert.Equal(0, h["jk"]);          // no edge yet
        Clock();
        Assert.Equal(1, h["jk"]);
        Assert.Equal(1, h["dq"]);
        Assert.Equal(1, h["t"]);
        h["k"] = 1;                         // J and K: toggle
        h["d"] = 0;
        Clock();
        Assert.Equal(0, h["jk"]);
        Assert.Equal(0, h["dq"]);
        Assert.Equal(0, h["t"]);
        Clock();
        Assert.Equal(1, h["jk"]);
    }

    [Fact]
    public void LogicUsesItsFirstInputByName()
    {
        var h = Rules("""
            <logic><name>l</name>
              <input><name>b</name><property>/b</property></input>
              <input><name>a</name><and><property>/a</property><not><property>/c</property></not></and></input>
              <output><property>/l</property><inverted>true</inverted></output>
            </logic>
            """);
        h["a"] = 1;
        RuleFrame(h);
        Assert.Equal(0, h["l"]);           // input "a" (the first by name) is true; the output is inverted
        h["c"] = 1;
        h["b"] = 1;
        RuleFrame(h);
        Assert.Equal(1, h["l"]);
    }

    [Fact]
    public void PredictSimpleExtrapolatesTheRate()
    {
        var h = Rules("<predict-simple><name>p</name><input>/x</input><output>/p</output><seconds>2</seconds><filter-gain>1</filter-gain></predict-simple>");
        RuleFrame(h);
        for (int k = 1; k <= 5; k++)
        {
            h["x"] = 0.1 * k;
            RuleFrame(h);
            Assert.Equal(0.1 * k + 0.1 / Dt * 2, h["p"], 9);
        }
    }

    [Fact]
    public void UpdateIntervalAccumulatesTime()
    {
        var h = Rules("<filter><name>g</name><type>gain</type><input>/x</input><output>/y</output><update-interval-secs>0.05</update-interval-secs></filter>");
        for (int k = 1; k <= 9; k++)
        {
            h["x"] = k;
            RuleFrame(h);
            Assert.Equal(k / 3 * 3, h["y"]);   // runs every third 60 Hz frame
        }
    }

    [Fact]
    public void EnableConditionAndFirstTimeInitialisation()
    {
        var h = Rules("""
            <filter><name>e</name><type>exponential</type><filter-time>1</filter-time><input>/x</input><output>/y</output>
              <enable><condition><property>/on</property></condition></enable></filter>
            """);
        h["x"] = 4;
        RuleFrame(h, 3);
        Assert.Equal(0, h["y"]);           // disabled: nothing written
        h["on"] = 1;
        RuleFrame(h);
        Assert.Equal(4, h["y"], 12);       // enabled: initialised to the input, so the output starts there
    }

    [Fact]
    public void PidControllerVelocityFormAndPiSimple()
    {
        var h = Rules("""
            <pid-controller><name>pid</name><input>/y</input><reference>/r</reference><output>/u</output>
              <config><Kp>2</Kp><Ti>1</Ti><Td>0</Td><u_min>-10</u_min><u_max>10</u_max></config></pid-controller>
            <pi-simple-controller><name>pi</name><input>/y</input><reference>/r</reference><output>/v</output>
              <config><Kp>1</Kp><Ki>1</Ki><u_min>-0.5</u_min><u_max>0.5</u_max></config></pi-simple-controller>
            """);
        h["r"] = 1;
        RuleFrame(h);
        // First update: ep₋₁ = 0, u₋₁ = 0 → Δu = Kp·(ep + Ts/Ti·e).
        double u = 2 * (1 + Dt * 1);
        Assert.Equal(u, h["u"], 12);
        RuleFrame(h);
        u += 2 * ((1 - 1) + Dt * 1);
        Assert.Equal(u, h["u"], 12);
        // PI: proportional part clamped to 0.5, the integrator anti-winds up to keep the sum at the limit.
        Assert.Equal(0.5, h["v"]);
    }

    [Fact]
    public void ExpressionsAndPrecisionComparisons()
    {
        var h = Rules("""
            <filter><name>t</name><type>gain</type><output>/t</output>
              <input><expression><table><property>/x</property><entry><ind>0</ind><dep>0</dep></entry><entry><ind>10</ind><dep>100</dep></entry></table></expression></input></filter>
            <filter><name>n</name><type>gain</type><output>/n</output>
              <input><expression><table><mode>nearest</mode><property>/x</property><entry><ind>0</ind><dep>0</dep></entry><entry><ind>10</ind><dep>100</dep></entry></table></expression></input></filter>
            <filter><name>m</name><type>gain</type><output>/m</output>
              <input><expression><sum><div><property>/x</property><value>4</value></div><rad2deg><value>3.141592653589793</value></rad2deg><clip><clipMin>0</clipMin><clipMax>1</clipMax><property>/x</property></clip></sum></expression></input></filter>
            <filter><name>p</name><type>gain</type><output>/p</output>
              <input><condition><equals><property>/x</property><value>3</value><precision-value>0.5</precision-value></equals></condition><value>1</value></input>
              <input><value>0</value></input></filter>
            """);
        h["x"] = 3.2;
        RuleFrame(h);
        Assert.Equal(32, h["t"], 12);
        Assert.Equal(0, h["n"]);           // 3.2 is nearer 0
        Assert.Equal(3.2 / 4 + 180 + 1, h["m"], 12);
        Assert.Equal(1, h["p"]);           // |3.2 − 3| ≤ 0.25
        h["x"] = 3.3;
        RuleFrame(h);
        Assert.Equal(0, h["p"]);
    }
}
