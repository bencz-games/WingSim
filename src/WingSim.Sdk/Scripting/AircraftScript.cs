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

    /// <summary>The aircraft's variable bus (for inspection; prefer <see cref="DefineVar"/> and <see cref="GetVar"/>).</summary>
    VariableBus Variables { get; }

    /// <summary>Declares (or gets) a variable owned by the calling script.</summary>
    /// <param name="name">Hierarchical name, e.g. <c>surfaces.flap.L.deg</c>.</param>
    /// <param name="unit">Unit label; must match an existing registration of the same name.</param>
    /// <param name="initial">Value at load and after a reset.</param>
    /// <param name="description">One line for inspectors and the generated variable list.</param>
    /// <returns>The resolved variable.</returns>
    VarRef DefineVar(string name, string unit = "", double initial = 0.0, string description = "");

    /// <summary>Gets a variable declared by someone else (package data, components, other scripts).</summary>
    /// <param name="name">Hierarchical name; throws if nobody declared it.</param>
    /// <returns>The resolved variable.</returns>
    VarRef GetVar(string name);

    /// <summary>Writes a line to the simulator log, prefixed with the package and script.</summary>
    /// <param name="message">Text to log.</param>
    void Log(string message);

    /// <summary>
    /// Declares the play, stop and parameter variables of a scripted sound (<see cref="Audio.ISoundControl"/>), owned by
    /// the calling script; the package's <c>sounds.json</c> binds a sound to them.
    /// </summary>
    /// <param name="name">The sound's name: the variables are <c>sound.&lt;name&gt;.play</c>, <c>.stop</c>, <c>.param1</c>…<c>.param4</c>.</param>
    /// <returns>The control.</returns>
    Audio.SoundControl DefineSound(string name) => new(this, name);
}

/// <summary>Strongly named, resolved variable for scripts: <c>_flap.Value = 15;</c>.</summary>
public readonly struct VarRef
{
    private readonly VariableBus _bus;

    /// <summary>Binds a resolved handle to its bus.</summary>
    /// <param name="bus">The aircraft's variable bus.</param>
    /// <param name="handle">Handle resolved on that bus.</param>
    public VarRef(VariableBus bus, VarHandle handle)
    {
        _bus = bus;
        Handle = handle;
    }

    /// <summary>The resolved handle (array index on the bus).</summary>
    public VarHandle Handle { get; }

    /// <summary>Current value, in the variable's unit.</summary>
    public double Value
    {
        get => _bus[Handle];
        set => _bus[Handle] = value;
    }

    /// <summary>
    /// Puts the variable back to the initial value its producer declared (<see cref="IAircraftContext.DefineVar"/>): the
    /// position of an actuator or the state of an output on a freshly loaded aircraft, for <see cref="AircraftScript.OnReset"/>.
    /// </summary>
    public void Reset() => _bus[Handle] = _bus.Variables[Handle.Index].Initial;

    /// <summary>The value as a switch: reads true from 0.5 up; writes 1 or 0.</summary>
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
/// <item><see cref="OnReset"/>: the aircraft is being placed for a new flight; internal states back to a fresh aircraft's.</item>
/// <item><see cref="OnPlaced"/>: the placement is complete and its start state published; states that follow the
/// measurements may initialise from it.</item>
/// <item><see cref="OnSimulate"/>: fixed physics rate (deterministic). Must not allocate.</item>
/// <item><see cref="OnFrame"/>: render rate, for purely visual or audio logic.</item>
/// </list>
/// Scripts run in declaration order inside a package (see <c>package.json</c>).
/// </summary>
public abstract class AircraftScript
{
    /// <summary>Services of the hosting aircraft; set by <see cref="Attach"/> before <see cref="OnLoad"/>.</summary>
    protected IAircraftContext Context { get; private set; } = null!;

    /// <summary>Called by the host once, before <see cref="OnLoad"/>.</summary>
    /// <param name="context">The aircraft's services.</param>
    public void Attach(IAircraftContext context) => Context = context;

    /// <summary>Declare owned variables and resolve the ones read; the bus is still open for registration.</summary>
    public abstract void OnLoad();

    /// <summary>Called once after every script and component has loaded and the bus is frozen.</summary>
    public virtual void OnStart()
    {
    }

    /// <summary>
    /// The aircraft was placed for a new flight (reset, reposition, scenario start), after the bus was set to the start
    /// state: put every internal state (actuators, filters, integrators, timers, latches) back where a freshly loaded
    /// aircraft has it, so a reset flight repeats a new one bit for bit (research 14 A0 §5.2). The default does nothing,
    /// which is right for a script without internal state.
    /// </summary>
    public virtual void OnReset()
    {
    }

    /// <summary>
    /// The placement that followed <see cref="OnReset"/> is complete: the aircraft stands at its start state (parked, or
    /// trimmed in flight) and the flight model has published it (air data, sensors, engines). While the placement settled
    /// the systems and inverted the control law, the scripts ran on a flight model that was not stepping, so anything
    /// that follows a measurement (a filter, an avionics data link, an integrator of a control law, a setting chosen from
    /// the flight condition) may initialise here from the published start state instead of from what the settling left.
    /// Called once per placement, before the first step of the flight. The default does nothing.
    /// </summary>
    public virtual void OnPlaced()
    {
    }

    /// <summary>One fixed physics step (240 Hz), before the flight model runs. Deterministic; must not allocate.</summary>
    /// <param name="dt">Step length, s.</param>
    public virtual void OnSimulate(double dt)
    {
    }

    /// <summary>Once per rendered frame, for visual or audio logic only (never physics).</summary>
    /// <param name="dt">Frame time, s (0 while paused).</param>
    public virtual void OnFrame(double dt)
    {
    }
}
