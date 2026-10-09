using WingSim.Sdk.Variables;

namespace WingSim.Sdk.Scripting;

/// <summary>
/// Services available to package scripts. Deliberately small: everything else flows through variables,
/// which keeps scripts decoupled from engine internals and from each other.
/// </summary>
public interface IAircraftContext
{
    /// <summary>Package identifier (folder name, e.g. "b737-max8").</summary>
    string PackageId { get; }

    VariableBus Variables { get; }

    /// <summary>Declares (or gets) a variable owned by the calling script.</summary>
    VarRef DefineVar(string name, string unit = "", double initial = 0.0, string description = "");

    /// <summary>Gets a variable declared by someone else (package data, components, other scripts).</summary>
    VarRef GetVar(string name);

    void Log(string message);
}

/// <summary>Strongly named, resolved variable for scripts: <c>_flap.Value = 15;</c>.</summary>
public readonly struct VarRef
{
    private readonly VariableBus _bus;

    public VarRef(VariableBus bus, VarHandle handle)
    {
        _bus = bus;
        Handle = handle;
    }

    public VarHandle Handle { get; }

    public double Value
    {
        get => _bus[Handle];
        set => _bus[Handle] = value;
    }

    public bool AsBool
    {
        get => _bus[Handle] >= 0.5;
        set => _bus[Handle] = value ? 1.0 : 0.0;
    }
}

/// <summary>
/// Base class for package scripts (systems logic: flaps, gear, hydraulics, FBW, autopilot…).
/// <list type="bullet">
/// <item><see cref="OnLoad"/>: declare and resolve variables. Called once, before the bus is frozen.</item>
/// <item><see cref="OnStart"/>: called once after every script and component has loaded.</item>
/// <item><see cref="OnSimulate"/>: fixed physics rate (deterministic). Must not allocate.</item>
/// <item><see cref="OnFrame"/>: render rate, for purely visual or audio logic.</item>
/// </list>
/// Scripts run in declaration order inside a package (see <c>package.json</c>).
/// </summary>
public abstract class AircraftScript
{
    protected IAircraftContext Context { get; private set; } = null!;

    public void Attach(IAircraftContext context) => Context = context;

    public abstract void OnLoad();

    public virtual void OnStart()
    {
    }

    public virtual void OnSimulate(double dt)
    {
    }

    public virtual void OnFrame(double dt)
    {
    }
}
