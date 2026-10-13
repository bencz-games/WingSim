namespace WingSim.Tests;

/// <summary>
/// The runway condition reaches the tyres through the ground provider (<c>GroundSample.Rwycc</c> and
/// <c>ContaminantDepth</c>), per wheel and per step, with the same effect as the bus inputs it replaces.
/// </summary>
public sealed class GroundConditionTests
{
    private const double DepthMetres = 1.0 / 256; // 3.90625 mm: exact in binary, so both routes give identical bits

    private static (double Distance, Physics.RigidBody.RigidBodyState State) RollAndBrake(Action<SimHarness> setUp)
    {
        using var sim = new SimHarness();
        setUp(sim);
        sim.Aircraft.PlaceOnGround(SimHarness.Airport, Math.PI / 2);
        double start = sim.DistanceFromOrigin;
        sim["controls.throttle.1"] = sim["controls.throttle.2"] = 0.97;
        sim.Run(20);
        sim["controls.throttle.1"] = sim["controls.throttle.2"] = 0;
        sim["controls.brakes.left"] = sim["controls.brakes.right"] = 1;
        sim.Run(15);
        return (sim.DistanceFromOrigin - start, sim.Aircraft.State);
    }

    [Fact]
    public void GroundReportedConditionActsLikeTheBusOverride()
    {
        var ground = RollAndBrake(sim =>
        {
            sim.World.PavementRwycc = 2;
            sim.World.PavementContaminantDepth = DepthMetres;
        });
        var bus = RollAndBrake(sim =>
        {
            sim["runway.rwycc"] = 2;
            sim["runway.contaminant_depth_mm"] = DepthMetres * 1000;
        });
        var dry = RollAndBrake(_ => { });

        Assert.Equal(bus.State, ground.State); // bit-identical: same friction through either route
        Assert.True(ground.Distance > dry.Distance + 50,
            $"RWYCC 2 with {DepthMetres * 1000:0.0} mm of water must lengthen the roll: {ground.Distance:0} m vs {dry.Distance:0} m dry");
    }
}
