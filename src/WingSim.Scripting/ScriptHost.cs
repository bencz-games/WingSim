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

    public IReadOnlyList<AircraftScript> Scripts => _scripts;

    /// <summary>Calls <see cref="AircraftScript.OnLoad"/> on every script (bus not frozen yet).</summary>
    public void Load() => Invoke(s => s.OnLoad(), nameof(AircraftScript.OnLoad));

    public void Start() => Invoke(s => s.OnStart(), nameof(AircraftScript.OnStart));

    public void Simulate(double dt)
    {
        foreach (var s in _scripts)
            s.OnSimulate(dt);
    }

    public void Frame(double dt)
    {
        foreach (var s in _scripts)
            s.OnFrame(dt);
    }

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
