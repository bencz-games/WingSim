using System.Globalization;
using System.Text;
using WingSim.Core.Mathematics;
using WingSim.Core.Units;
using WingSim.FlightDynamics.Analysis;
using WingSim.FlightDynamics.Initialization;
using WingSim.Physics.RigidBody;
using Xunit.Abstractions;

namespace WingSim.Tests.A320;

/// <summary>
/// Static aerodynamic sweeps of the A320 (diagnostic output for the calibration recorded in the package README): the
/// lift curve of each configuration and the drag breakdown by component in cruise. They assert only sanity
/// (lift rises with α in the linear range, drag positive).
/// </summary>
public sealed class A320AeroDiagnostics(ITestOutputHelper output)
{
    [Theory]
    [InlineData("0")]
    [InlineData("1")]
    [InlineData("1+F")]
    [InlineData("2")]
    [InlineData("3")]
    [InlineData("FULL")]
    public void LiftCurvePerConf(string conf)
    {
        using var sim = A320Harness.Create();
        A320Harness.Load(sim, 60000, 25);
        A320Harness.SetConf(sim, conf);
        for (int i = 0; i < 240; i++)
            sim.Aircraft.Instance.Simulate(SimHarness.Dt);
        var fm = sim.Aircraft.FlightModel;
        var line = new StringBuilder(FormattableString.Invariant($"CONF {conf,-4} CL (wing+body, all) per α: "));
        double previous = double.NegativeInfinity;
        foreach (double alphaDeg in new[] { -2.0, 0, 2, 4, 6, 8, 10, 12, 14, 16, 18, 20 })
        {
            double a = alphaDeg * MathUtil.DegToRad, v = 70;
            var state = RigidBodyState.FromGeodetic(SimHarness.Airport with { Height = 1500 }, 0, a, Math.PI / 2, new Vec3d(v * Math.Cos(a), 0, v * Math.Sin(a)));
            var probe = new AeroProbe(fm, sim.Aircraft.Instance.Variables, state);
            var all = probe.Evaluate();
            probe.Include = c => c.Name is "wing" or "fuselage" or "nacelles";
            var wing = probe.Evaluate();
            line.Append(CultureInfo.InvariantCulture, $"{alphaDeg:0}:{wing.Lift:0.00}/{all.Lift:0.00} ");
            if (alphaDeg <= 8)
            {
                Assert.True(wing.Lift > previous, $"CONF {conf}: lift does not rise at α {alphaDeg}°");
                previous = wing.Lift;
            }
        }
        output.WriteLine(line.ToString());
    }

    [Fact]
    public void CruiseDragBreakdown()
    {
        using var sim = A320Harness.Create();
        A320Harness.Load(sim, 64000, 30);
        A320Harness.SetConf(sim, "0");
        var trim = A320Harness.Trim(sim, 35000 * Units.FeetToMeters, TrimSpeed.FromMach(0.78));
        output.WriteLine(trim.ToString());
        var fm = sim.Aircraft.FlightModel;
        var probe = new AeroProbe(fm, sim.Aircraft.Instance.Variables, trim.State);
        var total = probe.Evaluate();
        var line = new StringBuilder(FormattableString.Invariant($"CL {total.Lift:0.000} CD {total.Drag:0.0000} L/D {total.Lift / total.Drag:0.0}; by component CD: "));
        foreach (string name in new[] { "wing", "stabilizer", "fin", "fuselage", "nacelles" })
        {
            probe.Include = c => c.Name == name;
            var part = probe.Evaluate();
            line.Append(CultureInfo.InvariantCulture, $"{name} {part.Drag:0.0000} (CL {part.Lift:0.000}) ");
            Assert.True(part.Drag > 0, $"{name}: drag {part.Drag}");
        }
        output.WriteLine(line.ToString());
    }
}
