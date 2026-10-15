using WingSim.Core.Mathematics;
using WingSim.FlightDynamics.Propulsion;
using Xunit.Abstractions;

namespace WingSim.Tests;

/// <summary>
/// Loads a propeller puts on the airframe, by sign and order of magnitude: torque reaction, P-factor and normal
/// force at angle of attack, gyroscopic angular momentum, the slipstream, and zero allocation per step.
/// A clockwise (seen from behind) propeller, as on the T56/54H60 and most American engines.
/// </summary>
public sealed class PropellerLoadsTests(ITestOutputHelper output)
{
    private const string T56 = "t56-54h60";   // Fixtures/Propulsion: the T56/54H60 of the archived P-3C

    private static PropulsionRig Climb(double alphaDeg, double betaDeg = 0)
    {
        var rig = PropulsionRig.FromFixture(T56);
        rig.SetCondition(300, 75, alphaDeg, betaDeg);
        rig["controls.throttle.1"] = 1;
        rig.Settle();
        rig.Run(3);
        return rig;
    }

    [Fact]
    public void TorqueReactionRollsTheAirframeAgainstTheRotation()
    {
        var rig = Climb(0);
        var prop = rig.Component<PropellerComponent>("prop1");
        // Rotation +X (right-hand about the thrust axis): the reaction is a left (negative) rolling moment of the shaft torque.
        output.WriteLine($"shaft torque {prop.DriveTorque:0} N·m, rolling moment {rig.Loads.Moment.X:0} N·m");
        Assert.Equal(1.0, prop.SpinAxis.X, 9);
        Assert.InRange(rig.Loads.Moment.X, -1.05 * prop.DriveTorque, -0.95 * prop.DriveTorque);
    }

    [Fact]
    public void PFactorYawsLeftAtHighAngleOfAttack()
    {
        // Thrust and position on the centre line effects are separated by differencing two angles of attack.
        var level = Climb(0);
        var high = Climb(10);
        double dN = high.Loads.Moment.Z - level.Loads.Moment.Z;
        var prop = high.Component<PropellerComponent>("prop1");
        double lever = prop.Thrust * 0.1 * 2.0575; // a 10 % radius thrust-centre shift
        output.WriteLine($"ΔN (α 0 → 10°) {dN:0} N·m; 10 % R thrust offset would be {lever:0} N·m");
        Assert.True(dN < 0, "the descending (right) blade carries more thrust: nose-left yaw");
        Assert.InRange(-dN, 0.01 * lever, 5 * lever);
    }

    [Fact]
    public void GyroscopicMomentumFollowsTheRotor()
    {
        var rig = Climb(0);
        var prop = rig.Component<PropellerComponent>("prop1");
        double omega = prop.Rpm * Core.Units.Units.RpmToRadPerSec;
        double inertia = prop.Definition.Inertia + rig["engines.1.drive_inertia"];
        var h = prop.AngularMomentumBody;
        output.WriteLine($"H = {h.X:0} kg·m²/s ({inertia:0} kg·m² × {omega:0.0} rad/s)");
        Assert.Equal(inertia * omega, h.X, 3);
        Assert.Equal(0, h.Y, 9);
    }

    [Fact]
    public void SlipstreamBlowsOnlyBehindTheDisc()
    {
        var rig = Climb(0);
        var prop = rig.Component<PropellerComponent>("prop1");
        var hub = new Vec3d(prop.Definition.Position[0], prop.Definition.Position[1], prop.Definition.Position[2]);
        var wake = prop.Wake;
        double k = prop.Definition.SlipstreamEfficiency;
        var behind = prop.SlipstreamVelocity(hub + new Vec3d(-3, 0.5, 0), 0.3) / k;
        var far = prop.SlipstreamVelocity(hub + new Vec3d(-25, 0, 0), 0.3);
        var outside = prop.SlipstreamVelocity(hub + new Vec3d(-3, 4, 0), 0.3);
        var ahead = prop.SlipstreamVelocity(hub + new Vec3d(10, 0, 0), 0.3);
        output.WriteLine($"vᵢ {wake.InducedVelocity:0.0} m/s; behind {behind}, 25 m behind {far}, outside {outside}, ahead {ahead}");
        Assert.InRange(behind.X, 1.4 * wake.InducedVelocity, 2.0 * wake.InducedVelocity); // develops towards 2vᵢ
        Assert.True(far.X < behind.X && far.X > 0, "mixes out downstream");
        Assert.Equal(Vec3d.Zero, outside);
        Assert.Equal(Vec3d.Zero, ahead);
        // Swirl turns with the propeller: above the axis (−Z) the air moves to +Y... the strip moves against it.
        var above = prop.SlipstreamVelocity(hub + new Vec3d(-3, 0, -1.2), 0.3);
        Assert.True(above.Y < 0, "a point above the axis sees air swirling to the right (clockwise from behind)");
        // Momentum theory at this condition: vᵢ = ½(−V + √(V² + 2T/ρA)).
        double v = 75, a = Math.PI * 2.0575 * 2.0575, rho = rig.Model.CurrentStep.Air.Density;
        double vi = 0.5 * (-v + Math.Sqrt(v * v + 2 * prop.Thrust / (rho * a)));
        Assert.Equal(vi, wake.InducedVelocity, 1);
    }

    [Fact]
    public void PropulsionStepAllocatesNothing()
    {
        var rig = Climb(5, 3);
        long bytes = AllocationAssert.SteadyState(() => rig.Run(1));
        Assert.Equal(0, bytes);
    }
}
