using WingSim.FlightDynamics.Initialization;
using Xunit.Abstractions;

namespace WingSim.Tests.A320;

/// <summary>
/// What the A320 does standing on its wheels (owner's reports from the E1 phase 2 test flight): the ground spoilers
/// stay retracted after a placement with the spoilers armed for take-off, and retract when the lever is disarmed
/// (FCOM DSC-27-40); the landing gear cannot be retracted with a main shock absorber compressed (FCOM DSC-32-30,
/// LGCIU ground logic), and does retract in flight.
/// </summary>
public sealed class A320GroundInterlockTests(ITestOutputHelper output)
{
    private static readonly string[] Spoilers =
        [.. Enumerable.Range(1, 5).SelectMany(i => new[] { $"surfaces.spoiler.L{i}.deg", $"surfaces.spoiler.R{i}.deg" })];

    private static double MaxSpoiler(SimHarness sim) => Spoilers.Max(s => sim[s]);

    /// <summary>
    /// The runway start (package.json startStates "runway": spoilers ARMED, levers idle, parking brake set): the placement
    /// drops the airplane onto its struts, which once counted as a touchdown and extended all ten panels to 50°.
    /// </summary>
    [Fact]
    public void GroundSpoilersStayRetractedAfterARunwayPlacement()
    {
        using var sim = A320Harness.Create();
        A320Harness.Load(sim, 64000, 28);
        A320Harness.SetConf(sim, "1+F");
        sim["controls.speedbrake.lever"] = -1;
        sim["controls.parking_brake"] = 1;
        A320Harness.SetLevers(sim, 0);
        sim.Aircraft.PlaceOnGround(SimHarness.Airport, Math.PI / 2, settleSeconds: 2);
        double worst = 0;
        sim.Run(10, () => worst = Math.Max(worst, MaxSpoiler(sim)));
        output.WriteLine($"after a runway placement: highest spoiler {worst:0.0}°, ground spoilers {sim["fctl.ground_spoilers"]}");
        Assert.Equal(0, worst, 6);
        Assert.Equal(0, sim["fctl.ground_spoilers"]);
    }

    /// <summary>
    /// A rejected take-off (levers to idle above 72 kt, spoilers armed) extends the ground spoilers; pushing the lever down
    /// (disarmed) retracts them, as advancing a thrust lever does.
    /// </summary>
    [Fact]
    public void GroundSpoilersExtendOnARejectedTakeoffAndRetractWhenDisarmed()
    {
        using var sim = A320Harness.Create();
        A320Harness.Load(sim, 64000, 28);
        A320Harness.SetConf(sim, "1+F");
        sim["controls.speedbrake.lever"] = -1;
        sim["controls.parking_brake"] = 0;
        sim.Aircraft.PlaceOnGround(SimHarness.Airport, Math.PI / 2, settleSeconds: 2);
        A320Harness.SetLevers(sim, A320Harness.LeverFlexMct);
        double t = 0;
        while (sim["gear.main.L.wheel_speed_mps"] < 80 * 1852.0 / 3600 && t < 60)
        {
            sim.Run(0.25);
            t += 0.25;
        }
        Assert.True(t < 60, "the take-off roll never reached 80 kt");
        A320Harness.SetLevers(sim, 0);
        sim.Run(3);
        output.WriteLine($"RTO at {t:0.0} s: highest spoiler {MaxSpoiler(sim):0.0}°");
        Assert.Equal(1, sim["fctl.ground_spoilers"]);
        Assert.True(MaxSpoiler(sim) > 45, $"ground spoilers {MaxSpoiler(sim):0.0}° after the RTO");
        sim["controls.speedbrake.lever"] = 0;
        sim.Run(3);
        output.WriteLine($"disarmed: highest spoiler {MaxSpoiler(sim):0.0}°");
        Assert.Equal(0, sim["fctl.ground_spoilers"]);
        Assert.True(MaxSpoiler(sim) < 0.5, $"spoilers still at {MaxSpoiler(sim):0.0}° with the lever down");
    }

    /// <summary>Gear UP selected while parked: the lever goes back to DOWN, the gear stays down and locked, nothing breaks.</summary>
    [Fact]
    public void GearCannotBeRetractedOnTheGround()
    {
        using var sim = A320Harness.Create();
        A320Harness.Load(sim, 64000, 28);
        sim["controls.parking_brake"] = 1;
        sim.Aircraft.PlaceOnGround(SimHarness.Airport, Math.PI / 2, settleSeconds: 2);
        double lowest = 1;
        sim.Run(20, () =>
        {
            sim["controls.gear.lever"] = 0; // the pilot holds G
            lowest = Math.Min(lowest, sim["gear.position"]);
        });
        output.WriteLine($"lever UP held 20 s on the ground: gear.position min {lowest:0.000}, lever {sim["controls.gear.lever"]}, inhibited {sim["gear.retraction_inhibited"]}");
        Assert.Equal(1, lowest, 9);
        Assert.Equal(1, sim["gear.retraction_inhibited"]);
        Assert.Equal(0, sim["damage.crashed"]);
        sim.Run(0.1);
        Assert.Equal(1, sim["controls.gear.lever"]);
    }

    /// <summary>In flight the lever is free and the gear retracts (main gear 9 s, nose 10.5 s).</summary>
    [Fact]
    public void GearRetractsInFlight()
    {
        using var sim = A320Harness.Create();
        A320Harness.Load(sim, 64000, 28);
        A320Harness.SetConf(sim, "1+F");
        var trim = A320Harness.Trim(sim, 600, TrimSpeed.Kcas(170), gearDown: true);
        Assert.True(trim.Converged, trim.ToString());
        sim["controls.gear.lever"] = 0;
        sim.Run(12, () => sim.HoldAltitudeAndSpeed(600, 170));
        output.WriteLine($"lever UP in flight: gear.position {sim["gear.position"]:0.000}");
        Assert.Equal(0, sim["gear.position"], 6);
        Assert.Equal(0, sim["gear.retraction_inhibited"]);
    }
}
