using WingSim.Sdk.Scripting;
using WingSim.Sdk.Variables;

namespace WingSim.Scripting;

/// <summary>
/// Owns the script instances of one aircraft and drives their lifecycle.
/// Exceptions thrown by a script are wrapped with the script's name so package authors see the culprit.
/// </summary>
public sealed class ScriptHost : IDisposable
{
    private readonly CompiledScripts _compiled;
    private readonly AircraftScript[] _scripts;

    /// <summary>Compiles the package scripts and instantiates one of each, attached to the bus (nothing runs yet).</summary>
    /// <param name="packageId">Package folder name, used in the assembly name and log prefixes.</param>
    /// <param name="bus">The aircraft's variable bus (still open for registration).</param>
    /// <param name="sourceFiles">Script source paths in declaration order.</param>
    /// <param name="log">Log sink for <see cref="IAircraftContext.Log"/>; null discards.</param>
    public ScriptHost(string packageId, VariableBus bus, IEnumerable<string> sourceFiles, Action<string>? log = null)
    {
        _compiled = ScriptCompiler.Compile($"wingsim.package.{packageId}", sourceFiles);
        _scripts = new AircraftScript[_compiled.ScriptTypes.Count];
        for (int i = 0; i < _scripts.Length; i++)
        {
            var type = _compiled.ScriptTypes[i];
            var script = (AircraftScript)(Activator.CreateInstance(type)
                ?? throw new InvalidOperationException($"Cannot create script {type.Name}."));
            script.Attach(new Context(packageId, bus, type.Name, log ?? (_ => { })));
            _scripts[i] = script;
        }
    }

    /// <summary>The script instances, in declaration order.</summary>
    public IReadOnlyList<AircraftScript> Scripts => _scripts;

    /// <summary>Calls <see cref="AircraftScript.OnLoad"/> on every script (bus not frozen yet).</summary>
    public void Load() => Invoke(s => s.OnLoad(), nameof(AircraftScript.OnLoad));

    /// <summary>Calls <see cref="AircraftScript.OnStart"/> on every script (bus frozen).</summary>
    public void Start() => Invoke(s => s.OnStart(), nameof(AircraftScript.OnStart));

    /// <summary>One fixed step of every script (<see cref="AircraftScript.OnSimulate"/>), in order; exceptions propagate unwrapped.</summary>
    /// <param name="dt">Step length, s.</param>
    public void Simulate(double dt)
    {
        foreach (var s in _scripts)
            s.OnSimulate(dt);
    }

    /// <summary>
    /// Calls <see cref="AircraftScript.OnReset"/> on every script, in order: the aircraft was placed for a new flight
    /// and the scripts' internal states (actuators, filters, timers, latches) go back to a fresh aircraft's.
    /// </summary>
    public void Reset() => Invoke(s => s.OnReset(), nameof(AircraftScript.OnReset));

    /// <summary>
    /// Calls <see cref="AircraftScript.OnPlaced"/> on every script, in order: the placement is complete and the flight
    /// model has published the start state.
    /// </summary>
    public void Placed() => Invoke(s => s.OnPlaced(), nameof(AircraftScript.OnPlaced));

    /// <summary>Per-frame visual logic of every script (<see cref="AircraftScript.OnFrame"/>).</summary>
    /// <param name="dt">Frame time, s.</param>
    public void Frame(double dt)
    {
        foreach (var s in _scripts)
            s.OnFrame(dt);
    }

    /// <summary>Unloads the script assembly.</summary>
    public void Dispose() => _compiled.Dispose();

    private void Invoke(Action<AircraftScript> action, string phase)
    {
        foreach (var s in _scripts)
        {
            try
            {
                action(s);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                throw new InvalidOperationException($"Script {s.GetType().Name} failed in {phase}: {ex.Message}", ex);
            }
        }
    }

    private sealed class Context(string packageId, VariableBus bus, string owner, Action<string> log) : IAircraftContext
    {
        public string PackageId => packageId;
        public VariableBus Variables => bus;

        public VarRef DefineVar(string name, string unit = "", double initial = 0.0, string description = "") =>
            new(bus, bus.Register(name, unit, initial, owner, description));

        public VarRef GetVar(string name) => new(bus, bus.Resolve(name));

        public void Log(string message) => log($"[{packageId}/{owner}] {message}");
    }
}
