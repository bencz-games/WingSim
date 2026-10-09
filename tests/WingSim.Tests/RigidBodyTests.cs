using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;
using WingSim.Physics.RigidBody;

namespace WingSim.Tests;

public class RigidBodyTests
{
    private sealed class ConstantLoads(Wrench loads) : IForceModel
    {
        public Wrench ComputeLoads(in RigidBodyState state, double time, bool isFirstStage) => loads;
        public Vec3d InternalAngularMomentumBody => Vec3d.Zero;
    }

    [Fact]
    public void FreeFallFromRestFollowsLocalGravity()
    {
        var start = RigidBodyState.FromGeodetic(GeodeticPosition.FromDegrees(45, 10, 1000), 0, 0, 0, Vec3d.Zero);
        var mass = new MassProperties(1000, Mat3d.Diagonal(1000, 1000, 1000));
        var s = start;
        const double dt = 1.0 / 240.0;
        for (int i = 0; i < 240; i++)
            s = RigidBodyIntegrator.Step(s, mass, new ConstantLoads(default), i * dt, dt);

        double drop = start.Geodetic.Height - s.Geodetic.Height;
        Assert.InRange(drop, 0.5 * 9.80 * 0.999, 0.5 * 9.81 * 1.001); // ~4.9 m in 1 s
    }

    [Fact]
    public void ConstantBodyRateRotatesAttitude()
    {
        var start = RigidBodyState.FromGeodetic(GeodeticPosition.FromDegrees(0, 0, 0), 0, 0, 0, Vec3d.Zero,
            new Vec3d(Math.PI / 2, 0, 0)); // 90°/s roll rate
        var mass = new MassProperties(1, Mat3d.Identity);
        // Cancel gravity and the fictitious forces so only the rotation matters.
        var s = start;
        const double dt = 1.0 / 240.0;
        for (int i = 0; i < 240; i++)
            s = RigidBodyIntegrator.Step(s, mass, new ConstantLoads(default), i * dt, dt);

        var (roll, _, _) = s.BodyToNed(s.Geodetic).ToEuler();
        Assert.Equal(Math.PI / 2, roll, 1e-3);
    }
}
