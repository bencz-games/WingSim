using WingSim.FlightDynamics.Initialization;
using Xunit.Abstractions;

namespace WingSim.Tests.A320;

/// <summary>
/// The A320 package's scripts and the flight model together: the gear lever retracts the struts in flight
/// (scripts/LandingGear.cs → <c>gear.*.position</c> → the struts' drag and contact) within the A320 gear's travel times
/// (main 9 s, nose 10.5 s, the imported FlightGear gear system's rates).
/// </summary>
public sealed class A320SystemsCouplingTests(ITestOutputHelper output)
{
    [Fact]
    public void GearRetractsWithTheLeverInFlight()
    {
        using var sim = A320Harness.Create();
        A320Harness.Load(sim, 60000, 25);
        A320Harness.SetConf(sim, "1+F");
        var trim = A320Harness.Trim(sim, 1000, TrimSpeed.Kcas(170), gearDown: true);
        Assert.True(trim.Converged, trim.ToString());
        Assert.Equal(1.0, sim["gear.position"]);
        sim["controls.gear.lever"] = 0;
        double t = 0;
        while (t < 30 && sim["gear.position"] > 0.001 || t < 11)
        {
            sim.Run(0.5, () => sim.HoldAltitudeAndSpeed(1000, 170));
            t += 0.5;
        }
        output.WriteLine($"gear up after {t:0.0} s: nose {sim["gear.nose.position"]:0.00}, main {sim["gear.main.L.position"]:0.00}/{sim["gear.main.R.position"]:0.00}");
        Assert.True(sim["gear.main.L.position"] < 0.001 && sim["gear.main.R.position"] < 0.001 && sim["gear.nose.position"] < 0.001);
        Assert.InRange(t, 10.5, 12);
    }
}
