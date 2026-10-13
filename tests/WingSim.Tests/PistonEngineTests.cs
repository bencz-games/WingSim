using WingSim.Environment.Atmosphere;
using WingSim.FlightDynamics.Propulsion;
using Xunit.Abstractions;

namespace WingSim.Tests;

/// <summary>
/// Pratt &amp; Whitney R-4360-59B (C-97G / KC-97) on the engine test stand, for the C-97 package to come. Ratings from
/// the Boeing C-97G flight engineer's operating guide (enginehistory.org, "Operating the Pratt &amp; Whitney
/// R-4360-59B"): take-off dry 3 250 bhp at 60 inHg / 2 700 rpm (230 psi torque pressure), METO 198 psi at 50.5 inHg /
/// 2 550 rpm, climb 187 psi at 45 inHg / 2 350 rpm; take-off fuel flow about 3 000 lb/h per engine. Torque pressure is
/// proportional to torque, so METO and climb power follow as 3 250 · (psi/230) · (rpm/2 700).
/// </summary>
public sealed class PistonEngineTests(ITestOutputHelper output)
{
    /// <summary>
    /// The R-4360-59B as the C-97 package will describe it: internal blower 6.375 : 1 and a General Electric BH-4
    /// turbosupercharger with intercooler (operating guide); the high internal gear (8.1) exercises the two-speed
    /// option the component offers [est]. Turbo limits and intercooler effectiveness [est].
    /// </summary>
    public const string R4360 = """
    {
      "components": [
        { "type": "propulsion.piston", "name": "engine1", "index": 1, "position": [-12, -5, 0], "direction": [1, 0, 0],
          "displacement": 71.49, "compressionRatio": 6.7, "ratedPower": 3250, "ratedRpm": 2700, "ratedManifoldPressure": 60,
          "gearRatio": 0.375, "rotorInertia": 8, "blowerRatios": [6.375, 8.1], "volumetricEfficiency": 0.95,
          "turboMaxPressureRatio": 2.6, "turboDeckPressure": 31, "intercoolerEffectiveness": 0.6,
          "mixtureSchedule": [[0.0, 0.0], [0.05, 0.75], [0.5, 1.0], [0.75, 1.15], [1.0, 1.6]],
          "throttleVar": "controls.throttle.1", "mixtureVar": "controls.mixture.1", "propLeverVar": "controls.prop.1",
          "blowerVar": "controls.blower.1", "carbHeatVar": "controls.carb_heat.1", "magnetoVar": "controls.magnetos.1",
          "starterVar": "controls.engine.1.start" },
        { "type": "propulsion.propeller", "name": "prop1", "index": 1, "position": [-9, -5, 0], "direction": [1, 0, 0],
          "rotation": "clockwise", "diameter": 5.08, "blades": 4, "hubRatio": 0.18, "inertia": 420, "ratedRpm": 1012.5,
          "blade": { "activityFactor": 120, "designPitchRatio": 1.6 },
          "pitch": { "control": "constantSpeed", "reverse": -15, "feather": 88, "lowPitchStop": 12 } }
      ]
    }
    """;

    private static AtmosphereSample Isa(double altitude) => new AtmosphereModel().Sample(altitude);

    private static PistonComponent Engine() => PropulsionRig.FromJson(R4360).Component<PistonComponent>("engine1");

    /// <summary>Throttle that gives <paramref name="mapInHg"/> at the given rpm (low blower, carb heat off).</summary>
    private static double ThrottleFor(PistonComponent engine, in AtmosphereSample air, double rpm, double mapInHg, double mixture)
    {
        double lo = 0, hi = 1;
        for (int i = 0; i < 50; i++)
        {
            double mid = 0.5 * (lo + hi);
            if (engine.Evaluate(air, 0, rpm, mid, 0, false, mixture).ManifoldPressure < mapInHg) lo = mid; else hi = mid;
        }
        return 0.5 * (lo + hi);
    }

    [Theory]
    [InlineData(2700, 60.0, 3250, 1.0)]                 // take-off (dry), AUTO RICH
    [InlineData(2550, 50.5, 3250 * 198 / 230.0 * 2550 / 2700, 1.0)] // METO
    [InlineData(2350, 45.0, 3250 * 187 / 230.0 * 2350 / 2700, 1.0)]  // climb
    public void RatingsFollowTheOperatingGuide(double rpm, double map, double bhp, double mixture)
    {
        var engine = Engine();
        var sl = Isa(0);
        double throttle = ThrottleFor(engine, sl, rpm, map, mixture);
        var (hp, mapOut, ff) = engine.Evaluate(sl, 0, rpm, throttle, 0, false, mixture);
        double bsfc = ff * 2.20462 / hp;
        output.WriteLine($"{rpm} rpm {mapOut:0.0} inHg: {hp:0} bhp (guide {bhp:0}), fuel {ff * 2.20462:0} lb/h, BSFC {bsfc:0.00}, η_i {engine.IndicatedEfficiency:0.000}");
        Assert.InRange(hp, bhp * 0.95, bhp * 1.05);
        if (rpm == 2700)
        {
            Assert.InRange(ff * 2.20462, 2400, 3300);                  // ≈ 3 000 lb/h at take-off
            Assert.InRange(engine.IndicatedEfficiency, 0.3, 0.45);     // Otto efficiency at r = 6.7 is 0.53
        }
    }

    [Fact]
    public void ManifoldPressureFallsWithAltitudeAndTheHighBlowerRestoresIt()
    {
        var engine = Engine();
        double sl = engine.Evaluate(Isa(0), 0, 2700, 1, 0, false, 1).ManifoldPressure;
        double lowAlt = engine.Evaluate(Isa(4572), 0, 2700, 1, 0, false, 1).ManifoldPressure;
        double highAlt = engine.Evaluate(Isa(4572), 0, 2700, 1, 1, false, 1).ManifoldPressure;
        var (hpLow, _, _) = engine.Evaluate(Isa(4572), 0, 2550, 1, 0, false, 1);
        var (hpHigh, _, _) = engine.Evaluate(Isa(4572), 0, 2550, 1, 1, false, 1);
        output.WriteLine($"full throttle 2 700 rpm: SL {sl:0.0} inHg, 15 000 ft low blower {lowAlt:0.0}, high blower {highAlt:0.0}; 2 550 rpm bhp low {hpLow:0} high {hpHigh:0}");
        Assert.InRange(sl, 58, 68);                  // turbo deck pressure + internal blower: ≥ 60 inHg at sea level
        Assert.InRange(lowAlt, 0.9 * sl, 1.02 * sl); // the turbo holds the deck pressure to its critical altitude
        Assert.True(highAlt > lowAlt * 1.2, "the high gear raises the manifold pressure at altitude");
        Assert.True(hpHigh > hpLow, "and the power, despite driving the blower harder");
    }

    [Fact]
    public void CarburettorHeatAndMixtureBehaveLikeTheRealEngine()
    {
        var engine = Engine();
        var sl = Isa(0);
        double throttle = ThrottleFor(engine, sl, 2350, 40, 0.75);
        var cruise = engine.Evaluate(sl, 0, 2350, throttle, 0, false, 0.75);
        var heated = engine.Evaluate(sl, 0, 2350, throttle, 0, true, 0.75);
        var lean = engine.Evaluate(sl, 0, 2350, throttle, 0, false, 0.5);
        var cut = engine.Evaluate(sl, 0, 2350, throttle, 0, false, 0.0);
        double drop = 1 - heated.Horsepower / cruise.Horsepower;
        double bsfcRich = cruise.FuelFlowKgph / cruise.Horsepower, bsfcLean = lean.FuelFlowKgph / lean.Horsepower;
        output.WriteLine($"cruise {cruise.Horsepower:0} bhp, carb heat {heated.Horsepower:0} bhp (−{drop * 100:0.0} %), lean {lean.Horsepower:0} bhp; " +
                         $"BSFC best power {bsfcRich * 2.20462:0.000} → lean {bsfcLean * 2.20462:0.000} lb/hp/h");
        Assert.InRange(drop, 0.04, 0.2);             // hot induction air at a fixed throttle: lower density and MAP [est]
        Assert.True(bsfcLean < 0.92 * bsfcRich, "leaning to stoichiometric saves fuel");
        Assert.InRange(lean.Horsepower / cruise.Horsepower, 0.9, 1.0);
        Assert.Equal(0.0, cut.FuelFlowKgph);
    }

    [Fact]
    public void GovernedEngineHoldsTheLeverRpm()
    {
        var rig = PropulsionRig.FromJson(R4360);
        rig.SetCondition(1500, 90);
        rig["controls.throttle.1"] = 0.8;
        rig["controls.mixture.1"] = 0.75;
        rig["controls.prop.1"] = 0.7;
        rig.Settle();
        rig.Run(20);
        double rpm = rig["engines.1.rpm"];
        output.WriteLine($"rpm {rpm:0} MAP {rig["engines.1.map_inhg"]:0.0} bhp {rig["engines.1.bhp"]:0} thrust {rig["engines.1.thrust_n"] / 1000:0.0} kN CHT {rig["engines.1.cht_c"]:0} °C");
        Assert.InRange(rpm, 1500 + 0.7 * 1200 - 25, 1500 + 0.7 * 1200 + 25);

        rig["controls.mixture.1"] = 0;   // idle cut-off
        rig.Run(5);
        Assert.Equal(0.0, rig["engines.1.running"]);
    }
}
