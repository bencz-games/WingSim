using WingSim.Core.Units;
using WingSim.FlightDynamics.Initialization;
using Xunit.Abstractions;

namespace WingSim.Tests;

/// <summary>
/// The physical effect of the failures of research 14 A1 §3.3 that FECHA 3.1 closed, each produced by the component (or
/// the package system) that suffers it, set only through its <c>failures.*</c> variable as the instructor station and
/// the scenarios do: the gear uplock (the gear sequencing scripts), burst tyres and lost brakes (<c>gear.strut</c>), a
/// fuel leak and a boost pump (the mass model), a hung EEC and an unlocked reverser (<c>propulsion.turbofan</c>).
/// </summary>
public sealed class FailureEffectsTests(ITestOutputHelper output)
{
    /// <summary>An uplock that does not release: the leg stays up and locked while the others come down.</summary>
    [Theory]
    [InlineData(SimHarness.DefaultPackage)]
    [InlineData("a320-214")]
    public void JammedUplockKeepsItsLegUp(string package)
    {
        using var sim = SimHarness.ForPackage(package);
        var trim = sim.Aircraft.PlaceInAir(SimHarness.Airport with { Height = 1500 }, Math.PI / 2, TrimSpeed.Kcas(180), gearDown: false);
        Assert.True(trim.Converged, trim.ToString());
        Assert.Equal(0.0, sim["gear.main.L.position"]);
        sim["failures.gear.main.L.jam_up"] = 1;
        sim["controls.gear.lever"] = 1;
        sim.Run(30, () => sim.HoldPitch(sim["attitude.pitch_deg"]));
        output.WriteLine($"{package}: nose {sim["gear.nose.position"]:0.00}, left {sim["gear.main.L.position"]:0.00}, right {sim["gear.main.R.position"]:0.00}, overall {sim["gear.position"]:0.00}");
        Assert.Equal(0.0, sim["gear.main.L.position"]);
        Assert.Equal(1.0, sim["gear.main.R.position"]);
        Assert.Equal(1.0, sim["gear.nose.position"]);
        Assert.Equal(0.0, sim["gear.position"]);
    }

    /// <summary>The 737 rolling at 40 kt, idle, hands off the rudder and tiller, then coasting for 20 s.</summary>
    private static (double HeadingChange, double Distance, double TyreDeflection) Coast(string? failure, double value)
    {
        using var sim = new SimHarness();
        sim.Aircraft.PlaceOnGround(SimHarness.Airport, Math.PI / 2);
        if (failure is not null)
            sim[failure] = value;
        sim["controls.parking_brake"] = 0;
        sim["controls.throttle.1"] = sim["controls.throttle.2"] = 0.5;
        double t = 0;
        while (sim["motion.groundspeed_kt"] < 40 && t < 60)
        {
            sim.Run(0.1, () => sim["controls.yaw"] = Math.Clamp(0.05 * (90 - sim["attitude.heading_deg"]), -1, 1));
            t += 0.1;
        }
        sim["controls.throttle.1"] = sim["controls.throttle.2"] = 0;
        sim["controls.yaw"] = 0;
        double h0 = sim["attitude.heading_deg"], d0 = sim.DistanceFromOrigin, deflection = 0;
        int n = 0;
        sim.Run(20, () =>
        {
            deflection += sim["gear.main.L.tyre_deflection_m"];
            n++;
        });
        return (sim["attitude.heading_deg"] - h0, sim.DistanceFromOrigin - d0, deflection / n);
    }

    /// <summary>
    /// Both tyres of the left main leg burst: they run deflated on the rims (a deeper deflection, three times the rolling
    /// resistance), so the leg drags and the coasting aircraft turns left and rolls a shorter distance.
    /// </summary>
    [Fact]
    public void BurstTyresDragTheirLeg()
    {
        var intact = Coast(null, 0);
        var burst = Coast("failures.gear.main.L.tyre_burst", 2);
        output.WriteLine($"intact: Δψ {intact.HeadingChange:0.00}°, {intact.Distance:0} m, left tyres {intact.TyreDeflection * 1000:0} mm; " +
                         $"burst: Δψ {burst.HeadingChange:0.00}°, {burst.Distance:0} m, left tyres {burst.TyreDeflection * 1000:0} mm");
        Assert.True(burst.TyreDeflection > 1.5 * intact.TyreDeflection, "a deflated tyre deflects more");
        Assert.True(burst.HeadingChange < intact.HeadingChange - 0.2, "the dragging left leg turns the aircraft left");
        Assert.True(burst.Distance < intact.Distance, "more rolling drag, shorter coast");
    }

    /// <summary>The 737 braking with full pedals from 80 kt, idle, hands off the rudder: distance and heading change.</summary>
    private static (double Distance, double HeadingChange) Stop(string? failure)
    {
        using var sim = new SimHarness();
        sim.Aircraft.PlaceOnGround(SimHarness.Airport, Math.PI / 2);
        if (failure is not null)
            sim[failure] = 1;
        sim["controls.parking_brake"] = 0;
        sim["controls.throttle.1"] = sim["controls.throttle.2"] = 0.8;
        double t = 0;
        while (sim["airdata.ias_kt"] < 80 && t < 90)
        {
            sim.Run(0.1, () => sim["controls.yaw"] = Math.Clamp(0.05 * (90 - sim["attitude.heading_deg"]), -1, 1));
            t += 0.1;
        }
        sim["controls.throttle.1"] = sim["controls.throttle.2"] = 0;
        sim["controls.yaw"] = 0;
        sim["controls.brakes.left"] = sim["controls.brakes.right"] = 1;
        double h0 = sim["attitude.heading_deg"], d0 = sim.DistanceFromOrigin;
        for (int i = 0; i < 600 && sim["motion.groundspeed_kt"] > 1; i++)
            sim.Run(0.1);
        return (sim.DistanceFromOrigin - d0, sim["attitude.heading_deg"] - h0);
    }

    /// <summary>
    /// The left main brakes lost: no pressure reaches them, so full pedal braking stops on the right leg alone, longer,
    /// and the braked right leg turns the aircraft right.
    /// </summary>
    [Fact]
    public void LostBrakesStopLongerAndPullToTheOtherSide()
    {
        var intact = Stop(null);
        var lost = Stop("failures.gear.main.L.brake_loss");
        output.WriteLine($"intact: {intact.Distance:0} m, Δψ {intact.HeadingChange:0.0}°; left brakes lost: {lost.Distance:0} m, Δψ {lost.HeadingChange:0.0}°");
        Assert.True(lost.Distance > 1.3 * intact.Distance, "half the brakes, a much longer stop");
        Assert.True(lost.HeadingChange > intact.HeadingChange + 2, "the braked right leg turns the aircraft right");
    }

    /// <summary>A leak of 0.5 kg/s from main tank 1 for 60 s: 30 kg more gone from it than from tank 2, which burns alike.</summary>
    [Fact]
    public void FuelLeakDrainsItsTank()
    {
        using var sim = new SimHarness();
        sim.Aircraft.PlaceOnGround(SimHarness.Airport, Math.PI / 2);
        double left0 = sim["fuel.left.kg"], right0 = sim["fuel.right.kg"];
        sim["failures.fuel.left.leak_kgps"] = 0.5;
        sim.Run(60);
        double left = left0 - sim["fuel.left.kg"], right = right0 - sim["fuel.right.kg"];
        output.WriteLine($"60 s at idle: main 1 −{left:0.0} kg, main 2 −{right:0.0} kg");
        Assert.Equal(30.0, left - right, 0.5);
    }

    /// <summary>
    /// The centre tank's left override pump fails: centre fuel no longer reaches engine 1 (crossfeed closed), which then
    /// burns from main tank 1, while engine 2 still burns centre fuel.
    /// </summary>
    [Fact]
    public void FailedCentrePumpMovesItsEngineToTheMainTank()
    {
        (double Centre, double Left, double Right) Burn(bool failed)
        {
            using var sim = new SimHarness();
            sim.Aircraft.PlaceOnGround(SimHarness.Airport, Math.PI / 2);
            sim["fuel.center.kg"] = 5000;
            sim.Run(1);
            if (failed)
                sim["failures.fuel.pump.ctr_l"] = 1;
            double c0 = sim["fuel.center.kg"], l0 = sim["fuel.left.kg"], r0 = sim["fuel.right.kg"];
            sim.Run(120);
            return (c0 - sim["fuel.center.kg"], l0 - sim["fuel.left.kg"], r0 - sim["fuel.right.kg"]);
        }
        var intact = Burn(false);
        var failed = Burn(true);
        output.WriteLine($"120 s at idle, burned (centre, main 1, main 2): intact {intact.Centre:0.0} / {intact.Left:0.0} / {intact.Right:0.0} kg; " +
                         $"CTR L pump failed {failed.Centre:0.0} / {failed.Left:0.0} / {failed.Right:0.0} kg");
        Assert.Equal(0.0, intact.Left, 1e-6);
        Assert.True(failed.Left > 0.4 * intact.Centre, "engine 1 burns from main tank 1");
        Assert.InRange(failed.Centre, 0.4 * intact.Centre, 0.6 * intact.Centre);
        Assert.Equal(0.0, failed.Right, 1e-6);
    }

    /// <summary>
    /// A hung EEC holds the N1 it had: with both levers advanced engine 1 stays at idle while engine 2 spools up; once
    /// repaired it follows its lever again.
    /// </summary>
    [Fact]
    public void HungEecHoldsItsN1()
    {
        using var sim = new SimHarness();
        sim.Aircraft.PlaceOnGround(SimHarness.Airport, Math.PI / 2);
        sim["controls.parking_brake"] = 1;
        sim.Run(5);
        sim["failures.engine.1.eec_hang"] = 1;
        sim.Run(0.5);
        double hung = sim["engines.1.n1_pct"];
        sim["controls.throttle.1"] = sim["controls.throttle.2"] = 0.5;
        sim.Run(15);
        double n1 = sim["engines.1.n1_pct"], n2 = sim["engines.2.n1_pct"];
        sim["failures.engine.1.eec_hang"] = 0;
        sim.Run(15);
        output.WriteLine($"hung at {hung:0.0} %: lever 0.5 → engine 1 {n1:0.0} %, engine 2 {n2:0.0} %; repaired: engine 1 {sim["engines.1.n1_pct"]:0.0} %");
        Assert.Equal(hung, n1, 0.1);
        Assert.True(n2 > hung + 20, "the healthy engine follows its lever");
        Assert.Equal(sim["engines.2.n1_pct"], sim["engines.1.n1_pct"], 0.5);
    }

    /// <summary>
    /// A reverser unlocks in the climb (Lauda Air 004, 1991): the sleeves of engine 1 open in their transit time with the
    /// lever still at climb thrust, its thrust turns rearwards and, hands off, the aircraft yaws and rolls towards it.
    /// </summary>
    [Fact]
    public void UnlockedReverserReversesItsThrustInFlight()
    {
        (double Thrust, double Sleeves, double HeadingChange, double Roll) Fly(bool unlock)
        {
            using var sim = new SimHarness();
            var trim = sim.Aircraft.PlaceInAir(SimHarness.Airport with { Height = 3000 }, Math.PI / 2, TrimSpeed.Kcas(250));
            Assert.True(trim.Converged, trim.ToString());
            if (unlock)
                sim["failures.engine.1.reverser_unlock"] = 1;
            double h0 = sim["attitude.heading_deg"];
            sim.Run(6);
            return (sim["engines.1.thrust_n"], sim["engines.1.reverser_pct"], sim["attitude.heading_deg"] - h0, sim["attitude.roll_deg"]);
        }
        var normal = Fly(false);
        var unlocked = Fly(true);
        output.WriteLine($"6 s hands off at 250 KCAS: normal thrust {normal.Thrust / 1000:0.0} kN, Δψ {normal.HeadingChange:0.0}°, φ {normal.Roll:0.0}°; " +
                         $"reverser unlocked: sleeves {unlocked.Sleeves:0} %, thrust {unlocked.Thrust / 1000:0.0} kN, Δψ {unlocked.HeadingChange:0.0}°, φ {unlocked.Roll:0.0}°");
        Assert.Equal(100.0, unlocked.Sleeves, 0.5);
        Assert.True(unlocked.Thrust < 0, "the fan flow leaves through the cascades: reverse thrust");
        Assert.True(unlocked.HeadingChange < normal.HeadingChange - 2, "yaw towards the left engine");
        Assert.True(unlocked.Roll < normal.Roll - 5, "roll towards the left engine");
    }
}
