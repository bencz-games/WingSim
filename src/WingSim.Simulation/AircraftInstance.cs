using WingSim.Core.Diagnostics;
using WingSim.Packages;
using WingSim.Scripting;
using WingSim.Sdk.Variables;
using WingSim.Systems.Runtime;

namespace WingSim.Simulation;

/// <summary>
/// One aircraft in the world: its package, its variable bus and its scripts.
/// (Flight dynamics components plug in here as they come online; the bus is how they talk.)
/// </summary>
public sealed class AircraftInstance : IDisposable
{
    private readonly ScriptHost _scripts;

    private AircraftInstance(AircraftPackage package, VariableBus variables, ScriptHost scripts, SystemGraph? systems)
    {
        Package = package;
        Variables = variables;
        _scripts = scripts;
        Systems = systems;
    }

    /// <summary>The package's data-defined systems (<c>package.json</c> <c>systems</c>), or null when it has none.</summary>
    public SystemGraph? Systems { get; }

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
        foreach (var v in package.FlightDeck?.Variables ?? [])
            bus.Register(v.Name, v.Unit, v.Initial, "cockpit", v.Description);
        // Host-standard variables every aircraft has (the input layer writes them; HUD and tests read them).
        bus.Register(EngineSelectVariable, "mask", 0, "host",
            "Thrust levers the engine-select keys act on: bit n-1 = engine n; 0 = all (research 14 A1 §2.2)");
        // The instructor's freezes (research 14 A1 §5, FECHA 3.2), applied by AircraftEntity on the fixed step.
        bus.Register(FreezePositionVariable, "bool", 0, "host", "Instructor freeze: the aircraft keeps its latitude and longitude while it flies");
        bus.Register(FreezeAltitudeVariable, "bool", 0, "host", "Instructor freeze: the aircraft keeps its height while it flies");
        bus.Register(FreezeFuelVariable, "bool", 0, "host", "Instructor freeze: no fuel is burned or lost");
        bindComponents?.Invoke(bus);

        // Systems graphs (research 14 A2): their outputs exist before the scripts load (scripts read them), their inputs
        // are resolved after (scripts may produce them, e.g. the C# rewrite of logic FlightGear did in Nasal).
        SystemGraph? systems = null;
        if (package.Manifest.Systems is { Files.Count: > 0 })
        {
            try
            {
                using (LoadProfile.Measure("systems graph: read JSON"))
                    systems = SystemGraph.Load(package.SystemsPaths, package.SystemsInterfacePath);
                using (LoadProfile.Measure("systems graph: register"))
                    systems.Register(bus);
            }
            catch (Exception ex) when (ex is InvalidDataException or System.Text.Json.JsonException)
            {
                throw new PackageException($"{package.Id}: systems: {ex.Message}", ex);
            }
        }

        ScriptHost scripts;
        using (LoadProfile.Measure("scripts: Roslyn compile"))
            scripts = new ScriptHost(package.Id, bus, package.ScriptPaths, log);
        try
        {
            using (LoadProfile.Measure("scripts: OnLoad"))
                scripts.Load();
            try
            {
                using (LoadProfile.Measure("systems graph: bind and compile"))
                    systems?.Bind();
            }
            catch (InvalidDataException ex)
            {
                throw new PackageException($"{package.Id}: systems: {ex.Message}", ex);
            }
            var missing = package.AnimationVariables().Where(n => !bus.TryResolve(n, out _)).Distinct().ToList();
            if (missing.Count > 0)
                throw new PackageException($"{package.Id}: animations reference undeclared variables: {string.Join(", ", missing)}");
            // An exterior animation reads WingSim's variables, never an imported systems graph's own state: the graph's
            // flap position, gear doors or wipers stand still when their FlightGear inputs are pending (Nasal), and the
            // model would show it. The graph reaches WingSim through interface.json "exports".
            var exterior = package.ExteriorAnimationVariables().ToHashSet(StringComparer.Ordinal);
            var internals = bus.Variables
                .Where(i => exterior.Contains(i.Name) && i.Owner.StartsWith(SystemsOwnerPrefix, StringComparison.Ordinal))
                .Select(i => i.Name).ToList();
            if (internals.Count > 0)
                throw new PackageException($"{package.Id}: exterior animations read systems-graph variables WingSim does not produce: {string.Join(", ", internals)}");
            missing = package.Lights.Variables.Where(n => !bus.TryResolve(n, out _)).ToList();
            if (missing.Count > 0)
                throw new PackageException($"{package.Id}: lights reference undeclared variables: {string.Join(", ", missing)}");
            missing = package.EngineControlVariables().Where(n => !bus.TryResolve(n, out _)).Distinct().ToList();
            if (missing.Count > 0)
                throw new PackageException($"{package.Id}: cockpit.engineControls reference undeclared variables: {string.Join(", ", missing)}");
            missing = package.Failures.Variables.Where(n => !bus.TryResolve(n, out _)).ToList();
            if (missing.Count > 0)
                throw new PackageException($"{package.Id}: failures.json names failures nobody registers: {string.Join(", ", missing)}");
            missing = package.FlightDeckVariables().Where(n => !bus.TryResolve(n, out _)).Distinct().ToList();
            if (missing.Count > 0)
                throw new PackageException($"{package.Id}: {package.Manifest.FlightDeck} references undeclared variables: {string.Join(", ", missing)}");
            bus.Freeze();
            using (LoadProfile.Measure("systems: initialise (IC) and OnStart"))
            {
                systems?.Initialize();
                scripts.Start();
            }
        }
        catch
        {
            scripts.Dispose();
            throw;
        }
        return new AircraftInstance(package, bus, scripts, systems);
    }

    /// <summary>Owner prefix of the variables a systems graph registers (<c>SystemGraphOptions.OwnerPrefix</c>).</summary>
    private const string SystemsOwnerPrefix = "systems:";

    /// <summary>Selected thrust levers of the engine-select keys (bit n−1 = engine n, 0 = all).</summary>
    public const string EngineSelectVariable = "input.engine_select";

    /// <summary>Instructor freeze of the horizontal position (bool).</summary>
    public const string FreezePositionVariable = "sim.freeze.position";

    /// <summary>Instructor freeze of the height (bool).</summary>
    public const string FreezeAltitudeVariable = "sim.freeze.altitude";

    /// <summary>Instructor freeze of the fuel quantity (bool).</summary>
    public const string FreezeFuelVariable = "sim.freeze.fuel";

    /// <summary>One fixed simulation step: the systems graph (at its rate groups), then the scripts.</summary>
    public void Simulate(double dt)
    {
        Systems?.Step(dt);
        _scripts.Simulate(dt);
    }

    /// <summary>
    /// A new flight: the systems graph back to its initial values and states (<see cref="SystemGraph.Reset"/>), the
    /// scripts' internal states reset (<see cref="Sdk.Scripting.AircraftScript.OnReset"/>).
    /// </summary>
    public void Reset()
    {
        Systems?.Reset();
        _scripts.Reset();
    }

    /// <summary>
    /// The placement is complete and the flight model published its start state: the scripts may initialise what
    /// follows the measurements (<see cref="Sdk.Scripting.AircraftScript.OnPlaced"/>).
    /// </summary>
    public void Placed() => _scripts.Placed();

    /// <summary>Once per rendered frame (visual-only logic).</summary>
    public void Frame(double dt) => _scripts.Frame(dt);

    /// <summary>Unloads the scripts.</summary>
    public void Dispose() => _scripts.Dispose();
}
