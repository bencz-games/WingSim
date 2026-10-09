namespace WingSim.Tests;

/// <summary>Package-level behaviour of the real 737 MAX 8 package (scripts, schedules, sequencing).</summary>
public sealed class B737PackageTests : IDisposable
{
    private readonly SimHarness _sim = new();

    public B737PackageTests() => _sim.Aircraft.PlaceOnGround(SimHarness.Airport, Math.PI / 2);

    public void Dispose() => _sim.Dispose();

    [Fact]
    public void PackageLoadsAndBusIsFrozen()
    {
        Assert.Equal("b737-max8", _sim.Aircraft.Package.Id);
        Assert.True(_sim.Aircraft.Instance.Variables.IsFrozen);
        Assert.True(_sim.Aircraft.Package.Animations.Bindings.Count > 50);
    }

    [Fact]
    public void FlapsFollowLeverAtActuatorRate()
    {
        _sim["controls.flaps.lever"] = 3; // flaps 5: segments UP→1 8 s, 1→2 3 s, 2→5 4 s
        _sim.Run(8.0);
        Assert.Equal(1.0, _sim["surfaces.flap.L.deg"], 2);
        _sim.Run(7.0);
        Assert.Equal(5.0, _sim["surfaces.flap.R.deg"], 2);
        Assert.Equal(50.0, _sim["surfaces.slat.L.pct"], 6);
    }

    [Fact]
    public void RightWheelRaisesRightSpoilersAndLeftAileronDown()
    {
        _sim["controls.roll"] = 1.0;
        _sim.Run(2.0);
        Assert.Equal(15.0, _sim["surfaces.aileron.L.deg"], 6);
        Assert.Equal(-20.0, _sim["surfaces.aileron.R.deg"], 6);
        Assert.True(_sim["surfaces.spoiler.R2.deg"] > 30);      // flight spoiler
        Assert.Equal(0.0, _sim["surfaces.spoiler.R1.deg"], 6);  // outermost panel is a ground spoiler
        Assert.Equal(0.0, _sim["surfaces.spoiler.L2.deg"], 6);
    }

    [Fact]
    public void WingFlexesUnderLiftAndSettles()
    {
        _sim["structure.wing.lift_load"] = 1.0;
        _sim.Run(20.0);
        double tipSlope = 0;
        for (int i = 1; i <= 10; i++)
            tipSlope += _sim[$"structure.wing.L.bend.{i:00}"];
        Assert.Equal(0.6 * 4.0 / 3.0 / 15.0, tipSlope, 2); // 0.6 m tip deflection per g over a 15 m semi-span
    }
}
