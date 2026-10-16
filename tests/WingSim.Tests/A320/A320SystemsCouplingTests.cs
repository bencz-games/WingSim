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

    /// <summary>
    /// One producer per variable (FECHA 2.1): no output of the imported graph lands on a variable another producer
    /// registered (the flight model, the package, the cockpit, the scripts). FlightGear's ignition wrote its own state into
    /// <c>/engines/engine[n]/state</c>, whose mechanical bus name is the turbofan's <c>engines.N.state</c>; it is now
    /// <c>fg.engines.N.state</c> (the map's renames), and scripts read the turbofan's state again: Running, then Shutdown
    /// when the ENG MASTER goes off, while FlightGear's own state follows its own encoding.
    /// </summary>
    [Fact]
    public void TheGraphWritesOnlyItsOwnVariablesAndEnginesStateIsTheTurbofans()
    {
        using var sim = A320Harness.Create();
        var bus = sim.Aircraft.Instance.Variables;
        var graph = sim.Aircraft.Instance.Systems!;
        int outputs = 0;
        foreach (var doc in graph.Documents)
        {
            foreach (var ch in doc.Channels)
                foreach (var b in ch.Blocks)
                    foreach (string o in b.Out ?? [])
                    {
                        outputs++;
                        string owner = bus.Variables[bus.Resolve(o).Index].Owner;
                        Assert.True(owner.StartsWith("systems:", StringComparison.Ordinal), $"{o} is written by the graph and produced by {owner}");
                    }
        }
        output.WriteLine($"{outputs} graph outputs, all owned by the graph");
        Assert.True(outputs > 1000);
        Assert.StartsWith("engine1", bus.Variables[bus.Resolve("engines.1.state").Index].Owner, StringComparison.Ordinal);

        sim.Aircraft.PlaceOnGround(SimHarness.Airport, Math.PI / 2);
        sim.Run(2);
        Assert.Equal((double)WingSim.FlightDynamics.Propulsion.TurbofanState.Running, sim["engines.1.state"]);
        Assert.Equal(3, sim["fg.engines.1.state"]);   // FlightGear's "running"
        sim["controls.engine.1.master"] = 0;
        sim.Run(2);
        output.WriteLine($"master off: engines.1.state {sim["engines.1.state"]}, fg.engines.1.state {sim["fg.engines.1.state"]}, N2 {sim["engines.1.n2_pct"]:0.0} %");
        Assert.Equal((double)WingSim.FlightDynamics.Propulsion.TurbofanState.Shutdown, sim["engines.1.state"]);
        Assert.Equal((double)WingSim.FlightDynamics.Propulsion.TurbofanState.Running, sim["engines.2.state"]);
    }
}
