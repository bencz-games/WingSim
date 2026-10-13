using WingSim.Core.Mathematics;
using WingSim.FlightDynamics.Initialization;
using Xunit.Abstractions;

namespace WingSim.Tests;

/// <summary>
/// Speedbrake and ground-spoiler effectiveness. Spoilers are modelled as a lift decrement plus their own
/// drag (doc 01 §3.8 / P0-4): the flight detent must add ΔCD ≈ +0.015…+0.025 at constant lift in every
/// configuration, and on the ground the lever UP position must dump lift onto the main gear.
/// </summary>
public sealed class B737SpeedbrakeTests(ITestOutputHelper output)
{
    /// <summary>Probe: ΔCD of the flight detent at constant CL is positive and of transport magnitude.</summary>
    [Theory]
    [InlineData(3048, 250, 148, 0)]   // 250 KIAS / 10 000 ft clean
    [InlineData(600, 150, 79, 7)]     // 150 KIAS flaps 30
    public void FlightDetentAddsDragAtConstantLift(double altM, double ias, double tas, int flaps)
    {
        using var sim = StabilityDerivativeTests.Trim(altM, ias, tas, flaps, flaps > 0);
        var probe = sim.Probe();
        var clean = probe.Evaluate();
        var open = probe.WithSurfaces(StabilityDerivativeTests.SpeedbrakeFlightDetent());
        double dAlpha = -(open.Lift - clean.Lift) / probe.CLalpha();
        var trimmed = probe.WithSurfacesAt(dAlpha, StabilityDerivativeTests.SpeedbrakeFlightDetent());
        double dcd = trimmed.Drag - clean.Drag;
        output.WriteLine($"{ias} KIAS flaps {flaps}: ΔCL at constant α {open.Lift - clean.Lift:0.000}, ΔCD at constant CL {dcd:0.0000} " +
                         $"(+{100 * dcd / clean.Drag:0}% of CD {clean.Drag:0.0000}), Δα to hold lift {dAlpha * MathUtil.RadToDeg:0.00}°");
        Assert.InRange(dcd, 0.015, 0.03);
        Assert.True(open.Lift < clean.Lift, "spoilers must reduce lift at constant α");
    }

    /// <summary>
    /// 250 KIAS / 10 000 ft, idle thrust, speed held by pitch: the flight detent must clearly steepen the
    /// descent. 737 practice (FCTM descent planning) is that the speedbrake roughly doubles the idle descent
    /// capability; with ΔCD ≈ +0.02 on a clean CD ≈ 0.03 the drag rises ~60–80 %.
    /// </summary>
    [Fact]
    public void FlightDetentSteepensIdleDescent()
    {
        double Descent(double lever)
        {
            using var sim = StabilityDerivativeTests.Trim(3048, 250, 148, 0, false, 60);
            sim["controls.throttle.1"] = sim["controls.throttle.2"] = 0;
            sim["controls.speedbrake.lever"] = lever;
            double vs = 0;
            int n = 0;
            sim.Run(50, () =>
            {
                double target = Math.Clamp(sim["attitude.pitch_deg"] + 0.5 * (sim["airdata.ias_kt"] - 250), -15, 10);
                sim.HoldPitch(target);
            });
            sim.Run(20, () =>
            {
                double target = Math.Clamp(sim["attitude.pitch_deg"] + 0.5 * (sim["airdata.ias_kt"] - 250), -15, 10);
                sim.HoldPitch(target);
                vs += sim["airdata.vs_fpm"];
                n++;
            });
            output.WriteLine($"speedbrake {lever}: IAS {sim["airdata.ias_kt"]:0} kt, VS {vs / n:0} fpm, spoiler R2 {sim["surfaces.spoiler.R2.deg"]:0.0}°");
            return vs / n;
        }

        double clean = Descent(0), open = Descent(1);
        double ratio = open / clean;
        output.WriteLine($"idle descent ratio speedbrake/clean = {ratio:0.00}");
        Assert.True(clean < -1000, "idle descent at 250 KIAS should be well over 1000 fpm");
        Assert.InRange(ratio, 1.4, 2.4);
    }

    /// <summary>
    /// Landing roll, flaps 30, ~130 kt: raising the lever to UP deploys the ground spoilers (60°/52°) and
    /// flight spoilers; the wing's lift collapses (doc 01 §3.8: ΔCL ≈ −0.8…−1.0 with flaps 30), the weight
    /// goes onto the main gear and the aerodynamic drag rises.
    /// </summary>
    [Fact]
    public void GroundSpoilersDumpLiftAndAddDrag()
    {
        using var sim = new SimHarness();
        sim.Aircraft.PlaceOnGround(SimHarness.Airport, Math.PI / 2);
        sim["controls.flaps.lever"] = 7;
        sim["controls.parking_brake"] = 1;
        sim.Run(40);
        sim["controls.parking_brake"] = 0;
        sim["controls.throttle.1"] = sim["controls.throttle.2"] = 0;
        var s = sim.Aircraft.State;
        sim.Aircraft.SetState(s with { VelocityEcef = s.BodyToEcef.Rotate(new Vec3d(67, 0, 0)) });
        sim.Run(3);

        double Load() => sim["gear.main.L.load_n"] + sim["gear.main.R.load_n"];
        double load0 = Load(), lift0 = sim["aero.wing.lift_n"], ias0 = sim["airdata.ias_kt"];
        sim.Run(1);
        double decel0 = (ias0 - sim["airdata.ias_kt"]) / 1.0;

        sim["controls.speedbrake.lever"] = 1.2;
        sim.Run(2);
        double load1 = Load(), lift1 = sim["aero.wing.lift_n"], ias1 = sim["airdata.ias_kt"];
        sim.Run(1);
        double decel1 = (ias1 - sim["airdata.ias_kt"]) / 1.0;
        double weight = sim["mass.total_kg"] * 9.80665;
        output.WriteLine($"{ias0:0} kt: main gear load {load0 / 1000:0} → {load1 / 1000:0} kN (weight {weight / 1000:0} kN), " +
                         $"wing lift {lift0 / 1000:0} → {lift1 / 1000:0} kN, deceleration {decel0:0.00} → {decel1:0.00} kt/s (no brakes), " +
                         $"ground spoiler L1 {sim["surfaces.spoiler.L1.deg"]:0}°, L6 {sim["surfaces.spoiler.L6.deg"]:0}°");
        Assert.True(load1 - load0 > 0.25 * weight, "lift dump should transfer at least a quarter of the weight onto the main gear");
        Assert.True(lift1 < 0.4 * lift0, "most of the wing lift should be dumped");
        Assert.True(decel1 > decel0 + 0.3, "spoiler drag should add clearly to the deceleration");
    }

    /// <summary>
    /// Owner report: "the speedbrake does not reduce speed". Level flight at 10 000 ft, idle, from 300 KIAS: the
    /// time from 290 to 250 KIAS. Clean, the 737 bleeds ≈ 0.8–1 kt/s (the line pilots' "10 kt per NM" at
    /// ≈ 280 kt over the ground); the flight detent (ΔCD ≈ 0.02, JSBSim 737 CDsb = 0.02) adds ≈ 30 kN at 290 kt
    /// and nearly doubles it; UP (38°/33°, with the buffet the FCOM warns of) more.
    /// </summary>
    [Fact]
    public void SpeedbrakeDecelaratesInLevelFlight()
    {
        double Decel(double lever)
        {
            using var sim = new SimHarness();
            var trim = sim.Aircraft.PlaceInAir(SimHarness.Airport with { Height = 3048 }, Math.PI / 2, TrimSpeed.Kcas(300));
            Assert.True(trim.Converged);
            sim["controls.throttle.1"] = sim["controls.throttle.2"] = 0;
            sim["controls.speedbrake.lever"] = lever;
            double t = 0, t290 = -1, t250 = -1;
            while (t < 120 && t250 < 0)
            {
                sim.Run(0.1, () => sim.HoldAltitudeAndSpeed(3048, 0, autoThrottle: false));
                t += 0.1;
                if (t290 < 0 && sim["airdata.ias_kt"] <= 290) t290 = t;
                if (t250 < 0 && sim["airdata.ias_kt"] <= 250) t250 = t;
            }
            Assert.InRange(sim["airdata.altitude_msl_m"], 3048 - 60, 3048 + 60);
            return 40 / (t250 - t290);
        }
        double clean = Decel(0), detent = Decel(1), up = Decel(1.2);
        output.WriteLine($"level idle deceleration 290→250 KIAS at 10 000 ft: clean {clean:0.00} kt/s, flight detent {detent:0.00} kt/s, UP {up:0.00} kt/s");
        Assert.InRange(clean, 0.6, 1.2);
        Assert.InRange(detent / clean, 1.6, 2.4);
        Assert.True(up > detent * 1.2, "UP raises the flight spoilers further");
    }

    /// <summary>
    /// Automatic speedbrake (FCOM 9.10): with the lever ARMED, touchdown with the thrust levers at idle drives
    /// the lever to UP (ground spoilers 60°/52°, lift dumped); advancing a thrust lever stows it. With the lever
    /// DOWN, a rejected take-off above 60 kt (idle + reverse levers) deploys it too.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AutoSpeedbrakeDeploysOnLandingAndInARejectedTakeoff(bool landing)
    {
        using var sim = new SimHarness();
        sim.Aircraft.PlaceOnGround(SimHarness.Airport, Math.PI / 2);
        sim["controls.flaps.lever"] = landing ? 7 : 3;
        sim["controls.parking_brake"] = 1;
        sim.Run(landing ? 40 : 20);
        sim["controls.parking_brake"] = 0;
        sim["controls.speedbrake.lever"] = landing ? -1 : 0;
        if (landing)
        {
            sim["controls.throttle.1"] = sim["controls.throttle.2"] = 0;
            var s = sim.Aircraft.State;
            sim.Aircraft.SetState(s with { VelocityEcef = s.BodyToEcef.Rotate(new Vec3d(67, 0, 0)) });
        }
        else
        {
            sim["controls.throttle.1"] = sim["controls.throttle.2"] = 1;
            for (int i = 0; i < 600 && sim["airdata.ias_kt"] < 100; i++)
                sim.Run(0.1);
            Assert.Equal(0, sim["controls.speedbrake.lever"]); // nothing happens during the take-off roll
            sim["controls.throttle.1"] = sim["controls.throttle.2"] = 0;
            sim["controls.reverser.1"] = sim["controls.reverser.2"] = 1;
        }
        sim.Run(2);
        output.WriteLine($"{(landing ? "landing, ARMED" : "RTO, DOWN")}: lever {sim["controls.speedbrake.lever"]:0.0}, ground spoiler L1 {sim["surfaces.spoiler.L1.deg"]:0}°, " +
                         $"flight spoiler L2 {sim["surfaces.spoiler.L2.deg"]:0}°, wing lift {sim["aero.wing.lift_n"] / 1000:0} kN");
        Assert.Equal(1.2, sim["controls.speedbrake.lever"], 6);
        Assert.Equal(60, sim["surfaces.spoiler.L1.deg"], 1);
        if (landing)
        {
            // Go-around / thrust lever advanced: the lever stows.
            sim["controls.throttle.1"] = 0.5;
            sim.Run(0.5);
            Assert.Equal(0, sim["controls.speedbrake.lever"], 6);
        }
    }

    /// <summary>ARMED is not DOWN: the take-off configuration warning sounds (FCOM 15.20).</summary>
    [Fact]
    public void ArmedSpeedbrakeTriggersTheTakeoffConfigurationWarning()
    {
        using var sim = new SimHarness();
        sim.Aircraft.PlaceOnGround(SimHarness.Airport, Math.PI / 2);
        sim["controls.flaps.lever"] = 3;
        sim["controls.stab_trim"] = 5.5;
        sim["controls.parking_brake"] = 1;
        sim.Run(20);
        sim["controls.parking_brake"] = 0;
        sim["controls.speedbrake.lever"] = -1;
        sim["controls.throttle.1"] = sim["controls.throttle.2"] = 0.7;
        sim.Run(0.2);
        Assert.Equal(3, sim["warnings.takeoff_config_reason"]);
        Assert.Equal(0, sim["surfaces.spoiler.L2.deg"]); // armed = stowed
    }

    /// <summary>With the take-off trim entered (CG known), the green band is ±1 u around it: 5.5 u against 3.6 u sounds the horn.</summary>
    [Fact]
    public void GreenBandFollowsTheComputedTakeoffTrim()
    {
        using var sim = new SimHarness();
        sim.Aircraft.PlaceOnGround(SimHarness.Airport, Math.PI / 2);
        sim["controls.flaps.lever"] = 3;
        sim["controls.parking_brake"] = 1;
        sim.Run(20);
        sim["controls.parking_brake"] = 0;
        sim["fmc.takeoff.stab_trim"] = 3.6;
        sim["controls.stab_trim"] = 5.5;
        sim["controls.throttle.1"] = sim["controls.throttle.2"] = 0.7;
        sim.Run(0.2);
        Assert.Equal(2, sim["warnings.takeoff_config_reason"]);
        sim["controls.stab_trim"] = 3.75;
        sim.Run(0.2);
        Assert.Equal(0, sim["warnings.takeoff_config_reason"]);
    }
}
