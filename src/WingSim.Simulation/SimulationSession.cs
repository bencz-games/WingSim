using WingSim.Sdk.Variables;

namespace WingSim.Simulation;

/// <summary>
/// The simulation loop, independent of any window or renderer: turns real (or captured) time into fixed 240 Hz steps
/// of the flown aircraft, holds the simulation still while paused, frozen by the host or after the airframe crashed,
/// and exposes the interpolation factor the renderer blends the last two states with. The game, the headless
/// <c>--sim-seconds</c> runs and tools drive the same object, so "what a step is" exists once.
/// </summary>
public sealed class SimulationSession
{
    private AircraftEntity? _aircraft;
    private VarHandle _crashed = VarHandle.Invalid;

    /// <summary>Creates a session with a fixed-step clock.</summary>
    /// <param name="stepHz">Physics rate, Hz (240 by convention).</param>
    public SimulationSession(double stepHz = 240.0) => Clock = new FixedStepClock(stepHz);

    /// <summary>The fixed-step clock (step length, simulated time, interpolation factor).</summary>
    public FixedStepClock Clock { get; }

    /// <summary>The flown aircraft, or null between flights.</summary>
    public AircraftEntity? Aircraft
    {
        get => _aircraft;
        set
        {
            _aircraft = value;
            _crashed = VarHandle.Invalid;
            if (value is not null && value.Instance.Variables.TryResolve("damage.crashed", out var crashed))
                _crashed = crashed;
        }
    }

    /// <summary>True after the airframe hit the ground beyond survivable limits: the simulation stops until a reset.</summary>
    public bool Crashed => _aircraft is not null && _crashed.IsValid && _aircraft.Instance.Variables[_crashed] >= 0.5;

    /// <summary>Interpolation factor between the previous and the current state for rendering, [0, 1).</summary>
    public double Alpha => Clock.Alpha;

    /// <summary>
    /// Advances by a frame of <paramref name="realDt"/> seconds: the whole number of fixed steps it contains are run
    /// unless the session is not <paramref name="running"/> (menu, pause, loading), the host holds it
    /// (<paramref name="hold"/>: a fixed viewer pose, terrain still streaming in for a capture) or the aircraft crashed.
    /// </summary>
    /// <returns>The number of steps run.</returns>
    public int Advance(double realDt, bool running, bool hold = false)
    {
        int steps = Clock.Accumulate(realDt, !running || Crashed || hold ? 0 : 1);
        if (_aircraft is not null)
        {
            for (int i = 0; i < steps; i++)
                _aircraft.Step(Clock.Step);
        }
        return steps;
    }

    /// <summary>Runs exactly one fixed step (headless runs that interleave input, traces and steps themselves).</summary>
    public void StepOnce() => _aircraft?.Step(Clock.Step);
}
