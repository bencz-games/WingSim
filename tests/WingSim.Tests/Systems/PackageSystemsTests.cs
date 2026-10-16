using WingSim.Packages;
using WingSim.Simulation;

namespace WingSim.Tests.Systems;

/// <summary>
/// A package's systems graph inside <see cref="AircraftInstance"/> (research 14 A2 §3.2): registered before the
/// scripts, bound after them (a script can produce a graph input), stepped before them, reset with them.
/// </summary>
public sealed class PackageSystemsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "wingsim-pkg-" + Guid.NewGuid().ToString("N"), "systest");

    public PackageSystemsTests()
    {
        Directory.CreateDirectory(Path.Combine(_dir, "systems"));
        Directory.CreateDirectory(Path.Combine(_dir, "scripts"));
        Directory.CreateDirectory(Path.Combine(_dir, "model"));
        File.WriteAllText(Path.Combine(_dir, "model", "model.glb"), "");
        File.WriteAllText(Path.Combine(_dir, "variables.json"), """[ { "name": "controls.lever", "unit": "ratio" } ]""");
        File.WriteAllText(Path.Combine(_dir, "animations.json"), """{ "bindings": [] }""");
        File.WriteAllText(Path.Combine(_dir, "package.json"), """
            { "id": "systest", "name": "Systems test", "category": "test",
              "scripts": ["scripts/Pump.cs"],
              "systems": { "files": ["systems/sys.json"], "interface": "systems/interface.json" } }
            """);
        // A JSBSim-style channel: the pump runs when the lever (a WingSim input, mapped) is up and the script's switch is on.
        File.WriteAllText(Path.Combine(_dir, "systems", "sys.json"), """
            { "schema": "wingsim.systems/1", "name": "sys", "kind": "jsbsim", "baseRateHz": 120,
              "channels": [ { "name": "pump", "blocks": [
                { "op": "switch", "name": "run", "out": ["systems.pump.run"], "default": 0,
                  "tests": [ { "value": 1, "condition": { "and": ["fdm.lever_norm gt 0.5", "systems.pump.switch eq 1"] } } ] },
                { "op": "actuator", "name": "psi", "in": ["systems.pump.run"], "out": ["systems.pump.psi"], "rateUp": 1500, "rateDown": 3000 },
                { "op": "fcs_function", "name": "scaled", "out": ["systems.pump.scaled"], "function": ["product", "systems.pump.psi", 3000] }
              ] } ] }
            """);
        File.WriteAllText(Path.Combine(_dir, "systems", "interface.json"), """
            { "schema": "wingsim.systems-interface/1",
              "inputs": [ { "var": "fdm.lever_norm", "wingSim": "controls.lever" } ],
              "pending": [ { "var": "systems.pump.switch", "initial": 0, "writer": "nasal" } ] }
            """);
        // The script produces the graph's pending input and reads the graph's output.
        File.WriteAllText(Path.Combine(_dir, "scripts", "Pump.cs"), """
            using WingSim.Sdk.Scripting;
            public sealed class Pump : AircraftScript
            {
                private VarRef _switch, _psi, _seen;
                public override void OnLoad()
                {
                    _switch = Context.DefineVar("systems.pump.switch", "", 1, "pump switch (rewritten from Nasal)");
                    _psi = Context.GetVar("systems.pump.psi");
                    _seen = Context.DefineVar("test.seen_psi");
                }
                public override void OnSimulate(double dt) => _seen.Value = _psi.Value;
            }
            """);
    }

    public void Dispose()
    {
        string root = Path.GetDirectoryName(_dir)!;
        if (Directory.Exists(root))
            Directory.Delete(root, true);
    }

    [Fact]
    public void GraphRunsBeforeTheScriptsAndAScriptProducesItsPendingInput()
    {
        var package = AircraftPackage.Load(_dir);
        using var instance = AircraftInstance.Create(package);
        Assert.NotNull(instance.Systems);
        var bus = instance.Variables;
        Assert.Equal(1, bus["systems.pump.switch"]);   // the script's value, not the pending entry's 0
        bus["controls.lever"] = 1;
        for (int i = 0; i < 2; i++)
            instance.Simulate(1.0 / 240);
        Assert.Equal(1, bus["systems.pump.run"]);
        double psi = bus["systems.pump.psi"];
        Assert.True(psi > 0);
        Assert.Equal(psi, bus["test.seen_psi"]);        // the script ran after the graph in the same step
        Assert.Equal(psi * 3000, bus["systems.pump.scaled"]);
        for (int i = 0; i < 480; i++)
            instance.Simulate(1.0 / 240);
        Assert.Equal(1, bus["systems.pump.psi"]);
        // A new flight with the lever down: initial values, then JSBSim's IC passes (an actuator starts at its input).
        bus["controls.lever"] = 0;
        instance.Reset();
        Assert.Equal(0, bus["systems.pump.run"]);
        Assert.Equal(0, bus["systems.pump.psi"]);
        Assert.Equal(0, bus["systems.pump.scaled"]);
    }

    /// <summary>
    /// One producer per variable (FECHA 2.1): a graph output on a variable the package (or the flight model, the cockpit)
    /// registered first would overwrite it every step, so the load fails and names it.
    /// </summary>
    [Fact]
    public void AGraphOutputOnAnotherProducersVariableFailsTheLoad()
    {
        File.WriteAllText(Path.Combine(_dir, "systems", "sys.json"), """
            { "schema": "wingsim.systems/1", "name": "sys", "kind": "jsbsim", "baseRateHz": 120,
              "channels": [ { "name": "pump", "blocks": [
                { "op": "switch", "name": "run", "out": ["systems.pump.run", "controls.lever"], "default": 0,
                  "tests": [ { "value": 1, "condition": "systems.pump.switch eq 1" } ] }
              ] } ] }
            """);
        File.WriteAllText(Path.Combine(_dir, "scripts", "Pump.cs"), """
            using WingSim.Sdk.Scripting;
            public sealed class Pump : AircraftScript { public override void OnLoad() => Context.DefineVar("systems.pump.switch"); }
            """);
        var package = AircraftPackage.Load(_dir);
        var ex = Assert.Throws<PackageException>(() => AircraftInstance.Create(package));
        Assert.Contains("controls.lever (written by systems:sys, produced by package)", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AnUnproducedGraphInputFailsTheLoadNamingIt()
    {
        File.WriteAllText(Path.Combine(_dir, "systems", "interface.json"), """
            { "schema": "wingsim.systems-interface/1", "inputs": [ { "var": "fdm.lever_norm", "wingSim": "controls.lever" } ] }
            """);
        File.WriteAllText(Path.Combine(_dir, "scripts", "Pump.cs"), """
            using WingSim.Sdk.Scripting;
            public sealed class Pump : AircraftScript { public override void OnLoad() { } }
            """);
        var package = AircraftPackage.Load(_dir);
        var ex = Assert.Throws<PackageException>(() => AircraftInstance.Create(package));
        Assert.Contains("systems.pump.switch", ex.Message, StringComparison.Ordinal);
    }
}
