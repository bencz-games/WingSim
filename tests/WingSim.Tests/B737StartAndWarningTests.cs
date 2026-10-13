using WingSim.FlightDynamics.Initialization;

namespace WingSim.Tests;

/// <summary>Start configurations, the take-off configuration warning, and repair on a new placement.</summary>
public class B737StartAndWarningTests
{
    [Fact]
    public void PackageStartsOnTheRunwayInTakeoffConfiguration()
    {
        using var sim = new SimHarness();
        var runway = sim.Aircraft.Package.Manifest.StartStates["runway"];
        Assert.Equal(3, runway["controls.flaps.lever"]);        // flaps 5
        Assert.Equal(5, runway["surfaces.flap.L.deg"]);
        Assert.Equal(-1, runway["controls.autobrake"]);         // RTO
        Assert.InRange(runway["controls.stab_trim"], 2.5, 8.5); // take-off green band
        Assert.Equal(7, sim.Aircraft.Package.Manifest.StartStates["approach"]["controls.flaps.lever"]);
    }

    [Theory]
    [InlineData(0.0, 5.5, 0, 0, 1)]   // flaps up
    [InlineData(5.0, 12.0, 0, 0, 2)]  // trim out of the green band
    [InlineData(5.0, 5.5, 1, 0, 3)]   // speedbrake not down
    [InlineData(5.0, 5.5, 0, 1, 4)]   // parking brake set
    [InlineData(5.0, 5.5, 0, 0, 0)]   // correct configuration
    public void TakeoffConfigWarningSoundsOnlyWhenMisconfigured(double flaps, double trim, double speedbrake, double parking, int reason)
    {
        using var sim = new SimHarness();
        sim.Aircraft.PlaceOnGround(SimHarness.Airport, Math.PI / 2, settleSeconds: 2);
        sim["controls.flaps.lever"] = flaps > 0 ? 3 : 0;
        sim["surfaces.flap.L.deg"] = sim["surfaces.flap.R.deg"] = flaps;
        sim["controls.stab_trim"] = trim;
        sim["controls.speedbrake.lever"] = speedbrake;
        sim["controls.parking_brake"] = parking;
        sim["controls.throttle.1"] = sim["controls.throttle.2"] = 0.3;
        sim.Run(0.2);
        Assert.Equal(0, sim["warnings.takeoff_config"]); // thrust not yet advanced
        sim["controls.throttle.1"] = sim["controls.throttle.2"] = 0.97;
        sim.Run(0.2);
        Assert.Equal(reason, (int)sim["warnings.takeoff_config_reason"]);
        Assert.Equal(reason != 0 ? 1 : 0, sim["warnings.takeoff_config"]);
    }

    [Fact]
    public void NewPlacementRepairsACrashedAirframe()
    {
        using var sim = new SimHarness();
        // Fly it into the ground: 30 ft/s descent, gear up.
        sim.Aircraft.PlaceInAir(SimHarness.Airport with { Height = 30 }, Math.PI / 2, TrimSpeed.Kcas(160));
        var s = sim.Aircraft.State;
        var geo = s.Geodetic;
        var down = WingSim.Core.Geodesy.Wgs84.NedToEcef(geo.Latitude, geo.Longitude).Rotate(new WingSim.Core.Mathematics.Vec3d(0, 0, 9));
        sim.Aircraft.SetState(s with { VelocityEcef = s.VelocityEcef + down });
        sim.Run(6);
        Assert.Equal(1, sim["damage.crashed"]);

        sim.Aircraft.PlaceOnGround(SimHarness.Airport, Math.PI / 2, settleSeconds: 2);
        Assert.Equal(0, sim["damage.crashed"]);
        foreach (var v in sim.Aircraft.Instance.Variables.Variables)
        {
            if (v.Name.StartsWith("damage.", StringComparison.Ordinal) && v.Unit == "bool")
                Assert.True(sim[v.Name] == 0, $"{v.Name} still set after repair");
        }
    }
}
