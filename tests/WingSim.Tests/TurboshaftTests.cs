using WingSim.Core.Units;
using WingSim.FlightDynamics.Propulsion;
using Xunit.Abstractions;

namespace WingSim.Tests;

/// <summary>
/// Allison T56-A-14 with the Hamilton Standard 54H60-77 propeller (the archived P-3C's engine 1, test fixture
/// <c>Fixtures/Propulsion/t56-54h60.flight_model.json</c>) on the engine test stand,
/// against published data: rating 4 600 SHP / 4 910 ESHP, 13 820 / 1 020 rpm (13.54 : 1), airflow 14.7 kg/s
/// (Allison data, Jane's Aero-Engines), specific fuel consumption ≈ 0.50 lb/ESHP/h, and the P-3 NATOPS
/// operating limits and ranges (TIT bands at flight idle, ground idle and reverse; start light-off, starter
/// cut-out and start time; NTS action; TIT limits).
/// </summary>
public sealed class TurboshaftTests(ITestOutputHelper output)
{
    private const string T56 = "t56-54h60";

    private static PropulsionRig GroundRig() => PropulsionRig.FromFixture(T56, onGround: true);

    private void Report(PropulsionRig rig, string what) => output.WriteLine(
        $"{what}: state {rig["engines.1.state"]} rpm {rig["engines.1.rpm_pct"]:0.0}% prop {rig["engines.1.prop_rpm"]:0} rpm β {rig["engines.1.blade_angle_deg"]:0.0}° " +
        $"SHP {rig["engines.1.shp"]:0} ESHP {rig["engines.1.eshp"]:0} TQ {rig["engines.1.torque_pct"]:0}% TIT {rig["engines.1.tit_c"]:0} °C FF {rig["engines.1.ff_kgph"]:0} kg/h " +
        $"thrust {rig["engines.1.thrust_n"] / 1000:0.00} kN (jet {rig["engines.1.jet_thrust_n"] / 1000:0.00}) PLA {rig["engines.1.pla_deg"]:0}");

    [Fact]
    public void TakeoffPowerMatchesTheRating()
    {
        var rig = GroundRig();
        rig["controls.throttle.1"] = 1;
        rig.Run(15);
        Report(rig, "SL static take-off");
        var engine = rig.Component<TurboshaftComponent>("engine1");
        output.WriteLine($"calibrated airflow {engine.RatedAirflow:0.00} kg/s");
        Assert.InRange(engine.RatedAirflow, 13.2, 16.2);                       // 14.7 kg/s (32.4 lb/s) ±10 %
        Assert.InRange(rig["engines.1.shp"], 4500, 4700);                       // 4 600 SHP at 1 077 °C
        Assert.InRange(rig["engines.1.eshp"], 4800, 5020);                      // 4 910 ESHP
        Assert.InRange(rig["engines.1.tit_c"], 1067, 1080);                     // TD temperature limiting 1 077 (+6/−10)
        Assert.InRange(rig["engines.1.rpm_pct"], 99, 101);                      // normal governing 99–101 %
        Assert.InRange(rig["engines.1.prop_rpm"], 1010, 1031);                  // 1 020 rpm
        double sfc = rig["engines.1.ff_kgph"] * Units.KgToPounds / rig["engines.1.eshp"];
        output.WriteLine($"SFC {sfc:0.000} lb/ESHP/h");
        Assert.InRange(sfc, 0.46, 0.56);
        // Static thrust per power against momentum theory: a heavily loaded (C_P ≈ 0.49), partly stalled propeller
        // has a figure of merit well below the 0.7–0.8 of a lightly loaded one [est].
        double thrust = rig["engines.1.prop_thrust_n"], power = rig["engines.1.shp"] * Units.HorsepowerToWatts;
        double ideal = Math.Pow(2 * 1.225 * Math.PI * 4.115 * 4.115 / 4 * power * power, 1.0 / 3.0);
        double fm = Math.Pow(thrust / ideal, 1.5);
        output.WriteLine($"static thrust {thrust / 1000:0.0} kN, ideal {ideal / 1000:0.0} kN, figure of merit {fm:0.00}");
        Assert.InRange(fm, 0.42, 0.8);
    }

    [Fact]
    public void IdleAndReverseStayInTheNatopsBands()
    {
        var rig = GroundRig();
        rig.Run(15);
        Report(rig, "ground idle");
        Assert.InRange(rig["engines.1.tit_c"], 445, 645);                       // normal rpm ground idle TIT
        Assert.InRange(rig["engines.1.rpm_pct"], 96.3, 99.1);                   // ground start normal 96.3–99.1 %
        Assert.InRange(rig["engines.1.thrust_n"], -3000, 5000);                 // ground idle: about zero prop thrust + residual jet [est]

        rig["controls.reverser.1"] = 1;
        rig.Run(10);
        Report(rig, "max reverse");
        Assert.InRange(rig["engines.1.tit_c"], 580, 790);                       // max reverse TIT
        Assert.InRange(rig["engines.1.rpm_pct"], 96.7, 104.9);                  // max reverse rpm
        Assert.True(rig["engines.1.thrust_n"] < -15000, "full reverse gives a large negative thrust");
        Assert.Equal(1.0, rig["engines.1.prop_reverse"]);

        // In flight at the flight-idle gate.
        var air = PropulsionRig.FromFixture(T56);
        air.SetCondition(1500, 75);
        air.Settle();
        air.Run(15);
        Report(air, "flight idle 146 KTAS");
        Assert.InRange(air["engines.1.tit_c"], 430, 705);                       // flight idle TIT
        Assert.InRange(air["engines.1.rpm_pct"], 94.5, 101);                    // flight idle rpm 94.5–98.4 % (governing)
    }

    [Fact]
    public void PowerRespondsInAboutTwoSecondsAtConstantSpeed()
    {
        var rig = PropulsionRig.FromFixture(T56);
        rig.SetCondition(300, 70);
        rig.Settle();
        rig.Run(15);
        double start = rig["engines.1.shp"];
        rig["controls.throttle.1"] = 1;
        double t95 = double.NaN, time = 0, maxRpm = 0;
        var shp = new List<double>();
        rig.Run(10, () =>
        {
            shp.Add(rig["engines.1.shp"]);
            maxRpm = Math.Max(maxRpm, rig["engines.1.rpm_pct"]);
        });
        double final = shp[^1];
        int i = shp.FindIndex(s => s >= start + 0.95 * (final - start));
        t95 = (i + 1) * PropulsionRig.Dt;
        time = t95;
        output.WriteLine($"flight idle {start:0} SHP → {final:0} SHP, 95 % in {time:0.00} s, peak rpm {maxRpm:0.0} %");
        Assert.InRange(time, 0.8, 4.0);
        Assert.InRange(maxRpm, 99, 104);                                        // no overspeed past pitchlock (103.5 %)
    }

    [Fact]
    public void GroundStartFollowsTheNatopsSequence()
    {
        var rig = GroundRig();
        foreach (var c in rig.Model.Components.OfType<IStartableEngine>())
            c.SetColdAndDark();
        rig.Run(1);
        Assert.Equal((double)TurboshaftState.Off, rig["engines.1.state"]);
        rig["controls.engine.1.condition"] = 2;   // RUN
        rig["controls.engine.1.start"] = 1;
        double lightOff = double.NaN, cutout = double.NaN, peakTit = 0, time = 0, running = double.NaN;
        rig.Run(90, () =>
        {
            time += PropulsionRig.Dt;
            double n = rig["engines.1.rpm_pct"];
            if (double.IsNaN(lightOff) && rig["engines.1.state"] >= 2 && rig["engines.1.state"] != 4) lightOff = n;
            if (double.IsNaN(cutout) && rig["controls.engine.1.start"] < 0.5) cutout = n;
            if (double.IsNaN(running) && rig["engines.1.state"] == 3) running = time;
            peakTit = Math.Max(peakTit, rig["engines.1.tit_c"]);
        });
        Report(rig, "after start");
        output.WriteLine($"light-off at {lightOff:0.0} %, starter cut-out {cutout:0.0} %, running at {running:0.0} s, peak TIT {peakTit:0} °C");
        Assert.InRange(lightOff, 16, 33);                                       // light-off 16–33 % (nominal 24)
        Assert.InRange(cutout, 57, 64);                                         // start button pops out 57–64 %
        Assert.InRange(running, 25, 60);                                        // to low rpm 30–45 s normal, 60 s max
        Assert.InRange(peakTit, 600, 850);                                      // start limiting 830; hot start above 850
        Assert.InRange(rig["engines.1.rpm_pct"], 96.3, 99.1);
    }

    [Fact]
    public void WindmillingEngineIsHeldByNtsAndFeatheringStopsIt()
    {
        var rig = PropulsionRig.FromFixture(T56);
        rig.SetCondition(3000, 95);       // ≈ 185 KTAS, the NATOPS NTS check speed range
        rig["controls.throttle.1"] = 0.3;
        rig.Settle();
        rig.Run(10);
        rig["controls.engine.1.condition"] = 1;   // GROUND STOP: fuel off, propeller unfeathered
        double minShp = 0, ntsTime = 0, dragSum = 0;
        int samples = 0;
        rig.Run(20, () =>
        {
            minShp = Math.Min(minShp, rig["engines.1.shp"]);
            if (rig["engines.1.nts"] > 0.5) ntsTime += PropulsionRig.Dt;
            dragSum -= rig["engines.1.thrust_n"];
            samples++;
        });
        Report(rig, "windmilling, NTS");
        double windmillDrag = dragSum / samples;
        output.WriteLine($"lowest SHP {minShp:0}, NTS active {ntsTime:0.0} s of 20, mean drag {windmillDrag / 1000:0.0} kN");
        Assert.True(ntsTime > 0.5, "NTS acts on a windmilling engine");
        Assert.Equal(0.0, rig["engines.1.decoupled"]);                          // NTS keeps it above the decoupler (−500…−1 700 SHP)
        Assert.InRange(rig["engines.1.shp"], -900, 0);

        rig["controls.engine.1.condition"] = 0;   // FEATHER
        rig.Run(20);
        Report(rig, "feathered");
        Assert.Equal(1.0, rig["engines.1.prop_feathered"]);
        Assert.InRange(rig["engines.1.prop_rpm"], 0, 60);
        double featheredDrag = -rig["engines.1.thrust_n"];
        output.WriteLine($"feathered drag {featheredDrag / 1000:0.00} kN");
        Assert.True(featheredDrag < windmillDrag, "feathering removes the windmilling drag NTS only limits");
        // Feathered drag on the disc area: a few hundredths of q·A.
        double q = 0.5 * rig.Model.CurrentStep.Air.Density * 95 * 95;
        Assert.InRange(featheredDrag / (q * Math.PI * 4.115 * 4.115 / 4), 0, 0.04);
    }

    [Fact]
    public void PowerLapsesWithAltitude()
    {
        // Normal rated (TIT 1 010 °C, ~ coordinator 82°) at FL250, 330 KTAS: the core breathes 45 % of the SL air.
        var rig = PropulsionRig.FromFixture(T56);
        rig.SetCondition(7620, 170);
        rig["controls.throttle.1"] = 1;
        rig.Settle();
        rig.Run(15);
        Report(rig, "FL250 330 KTAS max");
        Assert.InRange(rig["engines.1.shp"], 2000, 3600);
        Assert.InRange(rig["engines.1.prop_efficiency"], 0.75, 0.9);
    }
}
