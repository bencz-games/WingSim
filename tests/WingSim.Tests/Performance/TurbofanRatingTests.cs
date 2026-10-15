using WingSim.Core.Units;
using WingSim.Environment.Atmosphere;
using WingSim.FlightDynamics.Propulsion;
using Xunit.Abstractions;

namespace WingSim.Tests.Performance;

/// <summary>
/// The flat-rated LEAP-1B on the 737 MAX 8: static take-off thrust versus OAT and pressure altitude, the EEC N1
/// limit, derate / assumed temperature and humidity, against the corner-point structure of the EASA TCDS E.115
/// rating (130.41 kN SL static, sea-level corner point), the high-bypass thrust lapse of Mattingly, Heiser &amp; Pratt
/// (<i>Aircraft Engine Design</i>, 2nd ed., AIAA 2002, ch. 2: α = δ₀(1 − 0.49√M) below the throttle ratio, minus
/// 3(θ₀ − TR)/(1.5 + M) above it) and the JSBSim CFM56 deck (references/jsbsim/engine/CFM56.xml) as cross-checks.
/// </summary>
public sealed class TurbofanRatingTests(ITestOutputHelper output)
{
    private const double RatedThrust = 130_400;

    /// <summary>Static take-off thrust per engine and the EEC N1, on the brakes after the spool-up.</summary>
    private static (double Thrust, double N1, double N1Limit, double N1Max, double Density) StaticTakeoff(
        TakeoffConditions c, double assumedTempC = -99, double derate = 0)
    {
        using var sim = TakeoffHarness.Prepare(c);
        sim["fmc.takeoff.assumed_temp_c"] = assumedTempC;
        sim["fmc.takeoff.derate"] = derate;
        sim["fmc.thrust_rating"] = 0;
        var engine = sim.Aircraft.FlightModel.Components.OfType<TurbofanComponent>().First();
        sim.Run(1);
        sim.Run(12, () => sim["controls.throttle.1"] = sim["controls.throttle.2"] = engine.ThrottleForN1(engine.N1Limit));
        return (sim["engines.1.thrust_n"], sim["engines.1.n1_pct"], sim["engines.1.n1_limit_pct"], sim["engines.1.n1_max_pct"],
            sim.Aircraft.FlightModel.CurrentStep.Air.Density);
    }

    [Fact]
    public void SeaLevelThrustIsFlatToTheCornerThenLapses()
    {
        double[] oats = [-20, 0, 15, 30, 40, 50];
        var thrust = new double[oats.Length];
        var n1 = new double[oats.Length];
        Parallel.For(0, oats.Length, i => (thrust[i], n1[i], _, _, _) = StaticTakeoff(new TakeoffConditions(0, oats[i], 70000)));
        for (int i = 0; i < oats.Length; i++)
            output.WriteLine($"OAT {oats[i],4:0} °C: thrust {thrust[i] / 1000:0.0} kN ({thrust[i] / RatedThrust:P1}), N1 {n1[i]:0.0} %");

        // Flat rated: the TCDS thrust from the coldest day up to ISA + 15 (30 °C), with N1 rising as √θ.
        for (int i = 0; i <= 3; i++)
            Assert.InRange(thrust[i] / RatedThrust, 0.99, 1.01);
        Assert.True(n1[3] > n1[2] && n1[2] > n1[1] && n1[1] > n1[0], "the EEC raises N1 with temperature to hold the thrust");
        Assert.InRange(n1[3], 101.5, 103.5); // 100 % corrected at 30 °C ≈ 102.6 % physical (TCDS red line 104.3 %)

        // Above the corner the hot section limits it: ≈ 1 %/K (task spec; Mattingly 0.6–0.7 %/K static).
        double per40 = (thrust[3] - thrust[4]) / thrust[3] / 10, per50 = (thrust[3] - thrust[5]) / thrust[3] / 20;
        output.WriteLine($"lapse above the corner: {per40:P2}/K to 40 °C, {per50:P2}/K to 50 °C");
        Assert.InRange(per40, 0.006, 0.012);
        Assert.InRange(per50, 0.006, 0.012);
    }

    [Theory]
    // Pressure altitude (ft), ISA day: flat-rated thrust falls with δ, a little less than δ because the rated
    // corrected N1 rises with altitude (≈ 0.79 at 8 000 ft; Mattingly's δ₀ gives 0.74, JSBSim's CFM56 table at
    // the same density altitude 0.80).
    [InlineData(4000, 0.856, 0.90)]
    [InlineData(8000, 0.74, 0.81)]
    [InlineData(13325, 0.60, 0.68)]
    public void ThrustLapsesWithPressureAltitude(double altitudeFt, double min, double max)
    {
        var (thrust, n1, _, _, _) = StaticTakeoff(TakeoffConditions.Isa(altitudeFt, 0, 65000));
        double delta = StandardAtmosphere.Pressure(altitudeFt * Units.FeetToMeters) / StandardAtmosphere.SeaLevelPressure;
        output.WriteLine($"{altitudeFt} ft ISA: {thrust / RatedThrust:P1} of SL static (δ = {delta:0.000}), N1 {n1:0.0} %");
        Assert.InRange(thrust / RatedThrust, min, max);
        Assert.True(thrust / RatedThrust > delta, "a flat-rated engine lapses slightly less than the pressure ratio");
    }

    [Fact]
    public void DerateAndAssumedTemperatureReduceTheN1Limit()
    {
        var c = new TakeoffConditions(0, 15, 70000);
        var full = StaticTakeoff(c);
        var derated = StaticTakeoff(c, derate: 0.10);           // TO-1 style fixed derate
        var assumed = StaticTakeoff(c, assumedTempC: 45);        // ATM / "FLEX 45"
        var hot = StaticTakeoff(new TakeoffConditions(0, 45, 70000)); // the day the assumed temperature pretends
        output.WriteLine($"full {full.Thrust / 1000:0.0} kN N1 {full.N1:0.0}; TO-10 % {derated.Thrust / 1000:0.0} kN N1 {derated.N1:0.0}; " +
                         $"assumed 45 °C {assumed.Thrust / 1000:0.0} kN N1 {assumed.N1:0.0} (limit {assumed.N1Limit:0.0}, max {assumed.N1Max:0.0}); real 45 °C {hot.Thrust / 1000:0.0} kN");
        Assert.InRange(derated.Thrust / full.Thrust, 0.89, 0.91);
        Assert.True(assumed.N1Limit < assumed.N1Max - 1);
        // ATM: the FMC sets the N1 that gives the assumed day's thrust at the real temperature (the FCOM "%N1
        // adjustment for assumed − OAT"); the reduction never exceeds 25 % of the full rating (AC 25-13).
        Assert.InRange(assumed.Thrust / hot.Thrust, 0.99, 1.01);
        Assert.InRange(assumed.Thrust / full.Thrust, 0.75, 0.95);
    }

    [Fact]
    public void HumidAirCostsALittleThrustAndDensity()
    {
        var dry = StaticTakeoff(new TakeoffConditions(0, 35, 70000));
        var humid = StaticTakeoff(new TakeoffConditions(0, 35, 70000, DewPointC: 28)); // tropical afternoon, RH ≈ 67 %
        double thrustLoss = 1 - humid.Thrust / dry.Thrust, densityLoss = 1 - humid.Density / dry.Density;
        output.WriteLine($"35 °C, dew point 28 °C: thrust −{thrustLoss:P2}, density −{densityLoss:P2}");
        // Virtual temperature: T_v/T ≈ 1.014 → ρ −1.4 %; the fan's corrected speed −0.7 % → thrust ≈ −2 %, the
        // order of the humidity corrections applied to engine test-cell thrust at hot, near-saturated conditions.
        Assert.InRange(densityLoss, 0.010, 0.020);
        Assert.InRange(thrustLoss, 0.005, 0.03);
    }
}

/// <summary>An engine package without a reverse thrust lever simply has no reverser (the CFM56/F108 installation of a KC-135R has none).</summary>
public sealed class TurbofanReverserTests
{
    [Fact]
    public void ReverserIsOptional()
    {
        var bus = new Sdk.Variables.VariableBus();
        var engine = new TurbofanComponent(new TurbofanDefinition { Name = "e1", Index = 1, RatedThrust = 100_000, ThrottleVar = "controls.throttle.1" });
        engine.Bind(bus);
        Assert.False(engine.HasReverser);
        Assert.DoesNotContain(bus.Variables, v => v.Name.StartsWith("controls.reverser", StringComparison.Ordinal) || v.Name.Length == 0);

        var withLever = new TurbofanComponent(new TurbofanDefinition { Name = "e2", Index = 2, RatedThrust = 100_000, ThrottleVar = "controls.throttle.2", ReverserVar = "controls.reverser.2" });
        withLever.Bind(bus);
        Assert.True(withLever.HasReverser);
    }
}
