using WingSim.FlightDynamics.Initialization;
using Xunit.Abstractions;

namespace WingSim.Tests;

/// <summary>737 MAX 8 fuel feed: tank priority, pumps, suction feed, crossfeed and unusable fuel.</summary>
public sealed class FuelSystemTests(ITestOutputHelper output) : IDisposable
{
    private readonly SimHarness _sim = new();
    public void Dispose() => _sim.Dispose();

    private void Cruise() =>
        _sim.Aircraft.PlaceInAir(SimHarness.Airport with { Height = 3000 }, Math.PI / 2, TrimSpeed.Kcas(250));

    [Fact]
    public void CentreTankBurnsFirstThenMains()
    {
        _sim["fuel.center.kg"] = 2030;
        Cruise();
        double c0 = _sim["fuel.center.kg"], l0 = _sim["fuel.left.kg"], r0 = _sim["fuel.right.kg"];
        _sim.Run(60, () => _sim.HoldAltitudeAndSpeed(3000, 250));
        double burned = c0 - _sim["fuel.center.kg"];
        output.WriteLine($"60 s: centre −{burned:0.0} kg, left −{l0 - _sim["fuel.left.kg"]:0.000} kg, right −{r0 - _sim["fuel.right.kg"]:0.000} kg");
        Assert.InRange(burned, 20, 60);
        Assert.Equal(l0, _sim["fuel.left.kg"], 9);
        Assert.Equal(r0, _sim["fuel.right.kg"], 9);

        // Centre pumps off: each engine goes back to its own main tank.
        _sim["controls.fuel.pump.ctr_l"] = _sim["controls.fuel.pump.ctr_r"] = 0;
        c0 = _sim["fuel.center.kg"];
        _sim.Run(30, () => _sim.HoldAltitudeAndSpeed(3000, 250));
        Assert.Equal(c0, _sim["fuel.center.kg"], 9);
        Assert.True(_sim["fuel.left.kg"] < l0 && _sim["fuel.right.kg"] < r0);
        Assert.Equal(_sim["fuel.left.kg"], _sim["fuel.right.kg"], 1);
    }

    [Fact]
    public void MainPumpsOffSuctionFeedsOwnEngineButNotThroughCrossfeed()
    {
        Cruise();
        _sim["controls.fuel.pump.l_fwd"] = _sim["controls.fuel.pump.l_aft"] = 0;
        double l0 = _sim["fuel.left.kg"], r0 = _sim["fuel.right.kg"];
        _sim.Run(20, () => _sim.HoldAltitudeAndSpeed(3000, 250));
        Assert.Equal(1.0, _sim["engines.1.running"]);   // suction feed
        Assert.True(_sim["fuel.left.kg"] < l0);

        // Crossfeed open with the left pumps off: the pressurised right manifold feeds both engines (fuel balancing).
        _sim["controls.fuel.crossfeed"] = 1;
        l0 = _sim["fuel.left.kg"];
        r0 = _sim["fuel.right.kg"];
        _sim.Run(20, () => _sim.HoldAltitudeAndSpeed(3000, 250));
        output.WriteLine($"crossfeed, left pumps off: left −{l0 - _sim["fuel.left.kg"]:0.000} kg, right −{r0 - _sim["fuel.right.kg"]:0.00} kg");
        Assert.Equal(l0, _sim["fuel.left.kg"], 9);
        Assert.True(r0 - _sim["fuel.right.kg"] > 5);
        Assert.Equal(1.0, _sim["fuel.crossfeed_open"]);
    }

    [Fact]
    public void UnusableFuelIsNeverBurnedAndGrossMassCanBeSet()
    {
        var mass = _sim.Aircraft.FlightModel.Mass;
        double achieved = mass.SetGrossMass(70_000);
        Assert.Equal(70_000, achieved, 6);
        output.WriteLine($"70 t: centre {_sim["fuel.center.kg"]:0} kg, left {_sim["fuel.left.kg"]:0} kg, right {_sim["fuel.right.kg"]:0} kg");
        Assert.Equal(3890, _sim["fuel.left.kg"], 6);   // mains are filled before the centre tank
        Assert.Equal(_sim["fuel.left.kg"], _sim["fuel.right.kg"], 9);
        Assert.True(_sim["fuel.center.kg"] > 30);

        Cruise();
        _sim["fuel.center.kg"] = 30;
        _sim["fuel.left.kg"] = _sim["fuel.right.kg"] = 20.2;
        _sim.Run(10, () => _sim.HoldAltitudeAndSpeed(3000, 250));
        Assert.Equal(30, _sim["fuel.center.kg"], 9);
        Assert.Equal(20, _sim["fuel.left.kg"], 9);
        Assert.Equal(0.0, _sim["fuel.usable_kg"], 9);
        Assert.Equal(70, _sim["fuel.total_kg"], 6);
        Assert.Equal(0.0, _sim["engines.1.running"]);
        Assert.Equal(0.0, _sim["engines.2.running"]);
    }
}
