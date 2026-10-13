using WingSim.FlightDynamics.Executive;
using WingSim.Physics.RigidBody;
using Xunit.Abstractions;

namespace WingSim.Tests;

public sealed class DebugBreakdownTests(ITestOutputHelper output)
{
    [Fact]
    public void PrintGroundForceBreakdown()
    {
        using var sim = new SimHarness();
        sim.Aircraft.PlaceOnGround(SimHarness.Airport, Math.PI / 2);
        sim["controls.parking_brake"] = 1;
        sim.Run(5);
        var fm = sim.Aircraft.FlightModel;
        var s = sim.Aircraft.State;
        fm.BeginStep(s, 0, SimHarness.Dt);
        var windEcef = fm.CurrentStep.NedToEcef.Rotate(fm.CurrentStep.WindNed);
        var air = s.BodyToEcef.InverseRotate(s.VelocityEcef - windEcef);
        var ctx = new LoadContext(s, fm.CurrentStep, air, s.AngularVelocityRelativeToEarthBody);
        foreach (var c in fm.Components)
        {
            var w = new Wrench();
            c.AddLoads(ctx, ref w, false);
            output.WriteLine($"{c.Name,-12} F=({w.Force.X,9:0} {w.Force.Y,9:0} {w.Force.Z,9:0})  M=({w.Moment.X,9:0} {w.Moment.Y,9:0} {w.Moment.Z,9:0})");
        }
        var down = s.BodyToEcef.InverseRotate(WingSim.Core.Geodesy.Wgs84.GravitationEcef(s.PositionEcef));
        output.WriteLine($"gravity body {down}  |v| {s.VelocityEcef.Length:0.0000}  mass {fm.Mass.Properties.Mass}");
    }
}
