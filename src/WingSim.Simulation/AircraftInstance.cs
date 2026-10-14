using WingSim.Packages;
using WingSim.Scripting;
using WingSim.Sdk.Variables;

namespace WingSim.Simulation;

/// <summary>
/// One aircraft in the world: its package, its variable bus and its scripts.
/// (Flight dynamics components plug in here as they come online; the bus is how they talk.)
/// </summary>
public sealed class AircraftInstance : IDisposable
{
    private readonly ScriptHost _scripts;

    private AircraftInstance(AircraftPackage package, VariableBus variables, ScriptHost scripts)
    {
        Package = package;
        Variables = variables;
        _scripts = scripts;
    }

    /// <summary>The package this runtime was built from.</summary>
    public AircraftPackage Package { get; }

    /// <summary>The aircraft's variable bus (frozen).</summary>
    public VariableBus Variables { get; }

    /// <summary>
    /// Builds the runtime: registers package variables, compiles and loads scripts, validates that every
    /// variable used by animations, lights, engine controls and the failure catalogue exists, freezes the bus and starts
    /// the scripts.
    /// </summary>
    /// <param name="package">The loaded package.</param>
    /// <param name="log">Log sink for scripts, or null.</param>
    /// <param name="bindComponents">Registers engine-side producers (flight model components) before scripts load.</param>
    public static AircraftInstance Create(AircraftPackage package, Action<string>? log = null, Action<VariableBus>? bindComponents = null)
    {
        var bus = new VariableBus();
        foreach (var v in package.Variables)
            bus.Register(v.Name, v.Unit, v.Initial, "package", v.Description);
        // Host-standard variables every aircraft has (the input layer writes them; HUD and tests read them).
        bus.Register(EngineSelectVariable, "mask", 0, "host",
            "Thrust levers the engine-select keys act on: bit n-1 = engine n; 0 = all (research 14 A1 §2.2)");
        bindComponents?.Invoke(bus);

        var scripts = new ScriptHost(package.Id, bus, package.ScriptPaths, log);
        try
        {
            scripts.Load();
            var missing = package.AnimationVariables().Where(n => !bus.TryResolve(n, out _)).Distinct().ToList();
            if (missing.Count > 0)
                throw new PackageException($"{package.Id}: animations reference undeclared variables: {string.Join(", ", missing)}");
            missing = package.Lights.Variables.Where(n => !bus.TryResolve(n, out _)).ToList();
            if (missing.Count > 0)
                throw new PackageException($"{package.Id}: lights reference undeclared variables: {string.Join(", ", missing)}");
            missing = package.EngineControlVariables().Where(n => !bus.TryResolve(n, out _)).Distinct().ToList();
            if (missing.Count > 0)
                throw new PackageException($"{package.Id}: cockpit.engineControls reference undeclared variables: {string.Join(", ", missing)}");
            missing = package.Failures.Variables.Where(n => !bus.TryResolve(n, out _)).ToList();
            if (missing.Count > 0)
                throw new PackageException($"{package.Id}: failures.json names failures nobody registers: {string.Join(", ", missing)}");
            bus.Freeze();
            scripts.Start();
        }
        catch
        {
            scripts.Dispose();
            throw;
        }
        return new AircraftInstance(package, bus, scripts);
    }

    /// <summary>Selected thrust levers of the engine-select keys (bit n−1 = engine n, 0 = all).</summary>
    public const string EngineSelectVariable = "input.engine_select";

    /// <summary>One fixed simulation step.</summary>
    public void Simulate(double dt) => _scripts.Simulate(dt);

    /// <summary>Resets the scripts' internal states for a new flight (<see cref="Sdk.Scripting.AircraftScript.OnReset"/>).</summary>
    public void Reset() => _scripts.Reset();

    /// <summary>Once per rendered frame (visual-only logic).</summary>
    public void Frame(double dt) => _scripts.Frame(dt);

    /// <summary>Unloads the scripts.</summary>
    public void Dispose() => _scripts.Dispose();
}
