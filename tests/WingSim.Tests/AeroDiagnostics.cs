using WingSim.Aircraft.FlightModel;
using WingSim.Core.Mathematics;
using WingSim.Physics.RigidBody;
using Xunit.Abstractions;

namespace WingSim.Tests;

/// <summary>Static aerodynamic sweeps (diagnostic output): lift and pitching moment versus alpha.</summary>
public sealed class AeroDiagnostics(ITestOutputHelper output)
{
    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    [InlineData(7)]
    public void LiftCurve(int flapLever)
    {
        using var sim = new SimHarness();
        sim.Aircraft.PlaceInAir(SimHarness.Airport with { Height = 3000 }, Math.PI / 2, 80, 0, 60);
        sim["controls.flaps.lever"] = flapLever;
        sim["controls.gear.lever"] = 0;
        sim.Run(45, () => sim.HoldPitch(5)); // let flaps/slats reach their detent
        var fm = sim.Aircraft.FlightModel;
        double S = fm.Document.Reference.WingArea;
        var line = new System.Text.StringBuilder($"lever {flapLever} flap {sim["surfaces.flap.L.deg"]:0}° slat {sim["surfaces.slat.L.pct"]:0}%: ");
        foreach (double alphaDeg in new[] { -2.0, 0, 2, 4, 6, 8, 10, 12, 14, 16 })
        {
            var geo = SimHarness.Airport with { Height = 3000 };
            double a = alphaDeg * MathUtil.DegToRad, v = 80;
            var state = RigidBodyState.FromGeodetic(geo, 0, a, Math.PI / 2, new Vec3d(v * Math.Cos(a), 0, v * Math.Sin(a)));
            fm.BeginStep(state, 0, SimHarness.Dt);
            var loads = fm.ComputeLoads(state, 0, true);
            double q = 0.5 * fm.CurrentStep.Air.Density * v * v;
            // Lift = force perpendicular to the airflow in the body XZ plane.
            double lift = -loads.Force.Z * Math.Cos(a) + loads.Force.X * Math.Sin(a);
            double cm = loads.Moment.Y / (q * S * fm.Document.Reference.Chord);
            line.Append(System.Globalization.CultureInfo.InvariantCulture, $"{alphaDeg:0}:{lift / (q * S):0.00}/{cm:+0.00;-0.00} ");
        }
        output.WriteLine(line.ToString());
    }
}
