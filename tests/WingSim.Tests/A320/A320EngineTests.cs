using WingSim.Core.Units;
using WingSim.FlightDynamics.Initialization;
using WingSim.FlightDynamics.Propulsion;
using WingSim.Tests.Performance;
using Xunit.Abstractions;

namespace WingSim.Tests.A320;

/// <summary>
/// The A320-214's CFM56-5B4/3 against its type certificate and the ICAO emissions databank: the take-off rating (EASA
/// TCDS E.003: 12 010 daN, constant below 30 °C; maximum continuous 10 840 daN), the A320 thrust-lever detents (CL,
/// FLX/MCT, TOGA, FCOM DSC-70) with a FLEX temperature, the four ICAO LTO fuel flows (EEDB UID 01P08CM105), cruise
/// TSFC, spool-up times (14 CFR 33.73 / CS-E 745) and the reverser.
/// </summary>
public sealed class A320EngineTests(ITestOutputHelper output)
{
    private const double RatedThrust = 120_100;

    /// <summary>Static thrust and N1 of engine 1 on the brakes at a lever position (after a 12 s spool-up).</summary>
    private static (double Thrust, double N1, double RatingMode) Static(TakeoffConditions c, double lever, double flexC = -99)
    {
        using var sim = TakeoffHarness.Prepare(c, profile: A320Takeoff.Profile);
        sim["fmc.takeoff.assumed_temp_c"] = flexC;
        sim.Run(12, () => A320Harness.SetLevers(sim, lever));
        return (sim["engines.1.thrust_n"], sim["engines.1.n1_pct"], sim["engines.1.rating_mode"]);
    }

    [Fact]
    public void TogaThrustIsTheTcdsRatingFlatTo30C()
    {
        double[] oats = [-10, 15, 30, 40];
        var thrust = new double[oats.Length];
        var n1 = new double[oats.Length];
        for (int i = 0; i < oats.Length; i++)
            (thrust[i], n1[i], _) = Static(new TakeoffConditions(0, oats[i], 65000, 1), A320Harness.LeverToga);
        for (int i = 0; i < oats.Length; i++)
            output.WriteLine($"OAT {oats[i],3:0} °C: TOGA {thrust[i] / 1000:0.0} kN ({thrust[i] / RatedThrust:P1}), N1 {n1[i]:0.0} %");
        for (int i = 0; i <= 2; i++)
            Assert.InRange(thrust[i] / RatedThrust, 0.99, 1.01);
        Assert.True(n1[2] > n1[1] && n1[1] > n1[0], "the FADEC raises N1 with temperature to hold the flat-rated thrust");
        Assert.True(n1[2] < 104, "N1 within the red line (5 200 rpm = 104 %)");
        Assert.InRange((thrust[2] - thrust[3]) / thrust[2] / 10, 0.006, 0.012);
    }

    [Fact]
    public void LeverDetentsSelectClimbFlexAndMaxContinuous()
    {
        var c = new TakeoffConditions(0, 15, 65000, 1);
        var toga = Static(c, A320Harness.LeverToga);
        var mct = Static(c, A320Harness.LeverFlexMct);
        var flex = Static(c, A320Harness.LeverFlexMct, flexC: 40);
        var hot = Static(new TakeoffConditions(0, 40, 65000, 1), A320Harness.LeverToga);
        var climb = Static(c, A320Harness.LeverClimb);
        output.WriteLine($"SL ISA: TOGA {toga.Thrust / 1000:0.0} kN (N1 {toga.N1:0.0}), MCT {mct.Thrust / 1000:0.0} kN (N1 {mct.N1:0.0}, rating {mct.RatingMode}), " +
                         $"FLX 40 °C {flex.Thrust / 1000:0.0} kN (N1 {flex.N1:0.0}, rating {flex.RatingMode}), real 40 °C TOGA {hot.Thrust / 1000:0.0} kN, CL {climb.Thrust / 1000:0.0} kN (N1 {climb.N1:0.0})");
        // TCDS E.003: maximum continuous 10 840 daN at SL static (the A320's FLX/MCT detent without a FLEX temperature).
        Assert.InRange(mct.Thrust, 0.98 * 108_400, 1.02 * 108_400);
        Assert.Equal(2, mct.RatingMode);
        // FLEX: the thrust of the assumed day at the real one (FCOM PER-TOF), never below 75 % of TOGA (AC 25-13). (A FLEX
        // thrust below the CL rating is floored at CL by the lever map, so the check uses 40 °C, 10 % below TOGA.)
        Assert.InRange(flex.Thrust / hot.Thrust, 0.98, 1.02);
        Assert.InRange(flex.Thrust / toga.Thrust, 0.75, 0.95);
        Assert.Equal(0, flex.RatingMode);
        Assert.True(climb.Thrust < mct.Thrust && climb.Thrust > 0.7 * toga.Thrust, "CL between 70 % of TOGA and MCT at SL static");
    }

    /// <summary>
    /// ICAO Engine Emissions Databank, CFM56-5B4/3 (UID 01P08CM105): fuel flow 1.142 / 0.939 / 0.316 / 0.102 kg/s at
    /// 100 / 85 / 30 / 7 % of 120.1 kN, sea-level static ISA. Criterion ±5 % (±10 % at the 7 % idle point, which the FADEC
    /// idle schedule sets, not the thrust).
    /// </summary>
    [Theory]
    [InlineData(1.00, 1.142, 0.05)]
    [InlineData(0.85, 0.939, 0.05)]
    [InlineData(0.30, 0.316, 0.05)]
    [InlineData(0.07, 0.102, 0.10)]
    public void IcaoLtoFuelFlow(double thrustFraction, double eedbKgPerS, double tolerance)
    {
        var rig = new PropulsionRig(A320Harness.Id, [1], onGround: true);
        rig.SetCondition(0, 0);
        double lo = 0, hi = 1;
        for (int k = 0; k < 30; k++)
        {
            double lever = 0.5 * (lo + hi);
            rig["controls.throttle.1"] = lever;
            rig.Settle();
            if (rig["engines.1.thrust_n"] < thrustFraction * RatedThrust) lo = lever; else hi = lever;
        }
        rig["controls.throttle.1"] = 0.5 * (lo + hi);
        rig.Settle();
        double ff = rig["engines.1.ff_kgph"] / 3600;
        output.WriteLine($"{thrustFraction:P0} thrust ({rig["engines.1.thrust_n"] / 1000:0.0} kN, N1 {rig["engines.1.n1_pct"]:0.0} %): fuel flow {ff:0.000} kg/s, EEDB {eedbKgPerS:0.000} ({100 * (ff / eedbKgPerS - 1):+0.0;-0.0} %)");
        if (thrustFraction > 0.1)
            Assert.InRange(rig["engines.1.thrust_n"] / RatedThrust, thrustFraction - 0.005, thrustFraction + 0.005);
        Assert.InRange(ff / eedbKgPerS, 1 - tolerance, 1 + tolerance);
    }

    /// <summary>
    /// Cruise TSFC at FL350, M0.78 and cruise thrust: 0.53–0.58 lb/(lbf·h) (CFM56-5B cruise SFC ≈ 0.545 at 35 000 ft,
    /// M0.8: CFM product data as quoted by Jane's Aero-Engines; the FlightGear deck uses the same value).
    /// </summary>
    [Fact]
    public void CruiseTsfc()
    {
        var rig = new PropulsionRig(A320Harness.Id, [1]);
        double tas = 0.78 * Math.Sqrt(1.4 * 287.053 * 218.81);
        rig.SetCondition(35000 * Units.FeetToMeters, tas, 2);
        double lo = 0, hi = 1;
        for (int k = 0; k < 30; k++)
        {
            double lever = 0.5 * (lo + hi);
            rig["controls.throttle.1"] = lever;
            rig.Settle();
            if (rig["engines.1.thrust_n"] < 19_500) lo = lever; else hi = lever;
        }
        double ff = rig["engines.1.ff_kgph"];
        double tsfc = ff * 2.20462 / (rig["engines.1.thrust_n"] / 4.44822);
        output.WriteLine($"FL350 M0.78: thrust {rig["engines.1.thrust_n"] / 1000:0.0} kN at N1 {rig["engines.1.n1_pct"]:0.0} %, fuel flow {ff:0} kg/h, TSFC {tsfc:0.000} lb/(lbf·h)");
        Assert.InRange(tsfc, 0.53, 0.58);
    }

    [Fact]
    public void SpoolUpFromGroundIdleAndFlightIdle()
    {
        using var ground = TakeoffHarness.Prepare(new TakeoffConditions(0, 15, 65000, 1), profile: A320Takeoff.Profile);
        ground.Run(5, () => A320Harness.SetLevers(ground, 0));
        double tGround = SlamToToga(ground, null);
        using var air = A320Harness.Create();
        A320Harness.Load(air, 60000, 28);
        var trim = A320Harness.Trim(air, 600, TrimSpeed.Kcas(220));
        Assert.True(trim.Converged, trim.ToString());
        air.Run(15, () => { A320Harness.SetLevers(air, 0); air.HoldPitch(0); });
        double idle = air["engines.1.n1_pct"];
        Assert.Equal((double)IdleMode.Flight, air["engines.1.idle_mode"]);
        double tAir = SlamToToga(air, () => air.HoldPitch(0));
        output.WriteLine($"ground idle → 95 % TOGA thrust {tGround:0.00} s; flight idle ({idle:0.0} % N1) → 95 % {tAir:0.00} s");
        Assert.InRange(tGround, 5, 8);
        Assert.True(tAir <= 5.0, $"14 CFR 33.73(b): flight idle → 95 % rated thrust within 5 s (was {tAir:0.00} s)");
    }

    /// <summary>Levers to TOGA; seconds until the thrust reaches 95 % of where it settles 20 s later.</summary>
    private static double SlamToToga(SimHarness sim, Action? perStep)
    {
        var thrust = new List<double>();
        A320Harness.SetLevers(sim, A320Harness.LeverToga);
        sim.Run(20, () =>
        {
            perStep?.Invoke();
            thrust.Add(sim["engines.1.thrust_n"]);
        });
        double final = thrust[^1];
        int i = thrust.FindIndex(t => t >= 0.95 * final);
        return (i + 1) * SimHarness.Dt;
    }

    /// <summary>
    /// Maximum reverse at 100 kt on the ground: the thrust turns rearwards, ≈ 15–35 % of the take-off thrust [est: the
    /// CFM56-5B cascade reverser's effectiveness; the AC's reverse thrust is not published].
    /// </summary>
    [Fact]
    public void MaximumReverseThrust()
    {
        var rig = new PropulsionRig(A320Harness.Id, [1], onGround: true);
        rig.SetCondition(0, 100 * Units.KnotsToMps);
        rig["controls.throttle.1"] = 0;
        rig["controls.reverser.1"] = 1;
        rig.Run(8);
        double thrust = rig["engines.1.thrust_n"];
        output.WriteLine($"max reverse at 100 kt: {thrust / 1000:0.0} kN, N1 {rig["engines.1.n1_pct"]:0.0} %, sleeves {rig["engines.1.reverser_pct"]:0} %");
        Assert.InRange(-thrust / RatedThrust, 0.15, 0.35);
    }
}
