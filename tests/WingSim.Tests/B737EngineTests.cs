namespace WingSim.Tests;

public sealed class B737EngineTests : IDisposable
{
    private readonly SimHarness _sim = new();
    public void Dispose() => _sim.Dispose();

    [Fact]
    public void FuelStarvationFlamesOutAndWindmills()
    {
        _sim.Aircraft.PlaceInAir(SimHarness.Airport with { Height = 3000 }, Math.PI / 2, 140, 3 * Math.PI / 180, 70);
        _sim["controls.throttle.1"] = _sim["controls.throttle.2"] = 0.7;
        _sim.Run(2);
        Assert.Equal(1.0, _sim["engines.1.running"]);

        _sim["fuel.left.kg"] = _sim["fuel.right.kg"] = _sim["fuel.center.kg"] = 0;
        _sim.Run(20, () => _sim.HoldPitch(0));
        Assert.Equal(0.0, _sim["engines.1.running"]);
        Assert.Equal(0.0, _sim["engines.2.ff_kgph"]);
        Assert.True(_sim["engines.1.thrust_n"] < 0, "a windmilling fan produces drag");
        Assert.InRange(_sim["engines.1.n1_pct"], 5, 20);     // windmill N1 at ~270 kt TAS
    }
}
