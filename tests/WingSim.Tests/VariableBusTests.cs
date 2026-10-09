using WingSim.Sdk.Variables;

namespace WingSim.Tests;

public class VariableBusTests
{
    [Fact]
    public void RegisterResolveReadWrite()
    {
        var bus = new VariableBus();
        var a = bus.Register("a.b", "deg", 3.0);
        var c = bus.Register("c", "m");
        bus.Freeze();
        Assert.Equal(3.0, bus[a]);
        bus[c] = 2.5;
        Assert.Equal(2.5, bus["c"]);
        Assert.Equal(a, bus.Resolve("a.b"));
    }

    [Fact]
    public void ReRegisteringReturnsSameHandleButRejectsDifferentUnit()
    {
        var bus = new VariableBus();
        var a = bus.Register("x", "deg");
        Assert.Equal(a, bus.Register("x", "deg"));
        Assert.Throws<InvalidOperationException>(() => bus.Register("x", "rad"));
    }

    [Fact]
    public void FrozenBusRejectsNewVariables()
    {
        var bus = new VariableBus();
        bus.Register("x");
        bus.Freeze();
        Assert.Throws<InvalidOperationException>(() => bus.Register("y"));
    }

    [Fact]
    public void GrowsBeyondInitialCapacity()
    {
        var bus = new VariableBus();
        for (int i = 0; i < 500; i++)
            bus[bus.Register($"v{i}", initial: i)] += 0;
        bus.Freeze();
        Assert.Equal(499.0, bus["v499"]);
    }
}
