using WingSim.Environment.Stochastic;
using WingSim.Sdk.Variables;
using WingSim.Simulation.Scenarios;

namespace WingSim.Simulation.Failures;

/// <summary>What makes an armed failure happen.</summary>
public enum FailureTriggerKind
{
    /// <summary>At the next step.</summary>
    Now,

    /// <summary>At a scheduler time (<see cref="FailureTrigger.Time"/>, s).</summary>
    AtTime,

    /// <summary>On the rising edge of a condition (an airspeed, an altitude, a flight phase).</summary>
    When,

    /// <summary>At a time drawn uniformly in [<see cref="FailureTrigger.Time"/>, <see cref="FailureTrigger.TimeTo"/>] with the seed.</summary>
    RandomWithin,

    /// <summary>A random failure with a mean time between failures (<see cref="FailureTrigger.MtbfHours"/>), drawn every step.</summary>
    Mtbf,
}

/// <summary>A trigger of an armed failure.</summary>
/// <param name="Kind">The trigger kind.</param>
/// <param name="Time">Scheduler time for <see cref="FailureTriggerKind.AtTime"/>, the window start for <see cref="FailureTriggerKind.RandomWithin"/>, s.</param>
/// <param name="TimeTo">Window end for <see cref="FailureTriggerKind.RandomWithin"/>, s.</param>
/// <param name="MtbfHours">Mean time between failures for <see cref="FailureTriggerKind.Mtbf"/>, h.</param>
/// <param name="Condition">The condition of <see cref="FailureTriggerKind.When"/>.</param>
/// <param name="Description">How the instructor station shows the trigger ("IAS ≥ 140 kt").</param>
public sealed record FailureTrigger(FailureTriggerKind Kind, double Time = 0, double TimeTo = 0, double MtbfHours = 0,
    ScenarioCondition? Condition = null, string Description = "")
{
    /// <summary>At the next step.</summary>
    public static FailureTrigger Now { get; } = new(FailureTriggerKind.Now, Description: "now");

    /// <summary>At scheduler time <paramref name="time"/>, s.</summary>
    public static FailureTrigger At(double time) => new(FailureTriggerKind.AtTime, time);

    /// <summary>On the rising edge of <paramref name="condition"/>.</summary>
    public static FailureTrigger On(ScenarioCondition condition, string description) =>
        new(FailureTriggerKind.When, Condition: condition, Description: description);

    /// <summary>At a random scheduler time in [<paramref name="from"/>, <paramref name="to"/>], s.</summary>
    public static FailureTrigger Within(double from, double to) => new(FailureTriggerKind.RandomWithin, from, to);

    /// <summary>Randomly with a mean time between failures, h.</summary>
    public static FailureTrigger WithMtbf(double hours) => new(FailureTriggerKind.Mtbf, MtbfHours: hours);
}

/// <summary>State of an <see cref="ArmedFailure"/>.</summary>
public enum ArmedFailureState
{
    /// <summary>Waiting for its trigger.</summary>
    Armed,

    /// <summary>Failed, and will be repaired after its duration (an intermittent failure).</summary>
    Active,

    /// <summary>Triggered (and repaired, for an intermittent one): kept for the instructor's list.</summary>
    Done,
}

/// <summary>A failure waiting for its trigger.</summary>
public sealed class ArmedFailure
{
    internal ArmedFailure(int id, string variable, VarHandle handle, double value, FailureTrigger trigger, double duration, double armedAt)
    {
        Id = id;
        Variable = variable;
        Handle = handle;
        Value = value;
        Trigger = trigger;
        Duration = duration;
        ArmedAt = armedAt;
    }

    /// <summary>Identifier, unique in its scheduler (also the random stream of the failure).</summary>
    public int Id { get; }

    /// <summary>The failure variable.</summary>
    public string Variable { get; }

    /// <summary>Its handle.</summary>
    public VarHandle Handle { get; }

    /// <summary>The value written when it triggers.</summary>
    public double Value { get; }

    /// <summary>The trigger.</summary>
    public FailureTrigger Trigger { get; }

    /// <summary>How long the failure lasts before it repairs itself, s (infinite: until repaired).</summary>
    public double Duration { get; }

    /// <summary>Scheduler time it was armed at, s.</summary>
    public double ArmedAt { get; }

    /// <summary>Where it is in its life.</summary>
    public ArmedFailureState State { get; internal set; }

    /// <summary>Scheduler time it triggers at, when known in advance (time and random triggers), s; NaN otherwise.</summary>
    public double FiresAt { get; internal set; } = double.NaN;

    /// <summary>Scheduler time it triggered, s (NaN while armed).</summary>
    public double FiredAt { get; internal set; } = double.NaN;

    internal bool PreviousCondition { get; set; }
}

/// <summary>
/// The failure scheduler of one aircraft (research 14 A1 §4.1): failures armed by the instructor station, scenarios and
/// tests, each with a trigger (now, at a time, on a condition's rising edge, at a random time in a window, or randomly
/// with an MTBF) and an optional duration. It runs at the start of every fixed step, before the package scripts
/// (<see cref="AircraftEntity.Step"/>), and only writes the failure variables: the components and scripts that own
/// them produce the effects. The randomness is a pure function of the seed, the failure and the step
/// (<see cref="CounterRng"/>), so a flight repeats bit for bit. Allocation free in <see cref="Step"/>.
/// </summary>
public sealed class FailureScheduler
{
    private readonly VariableBus _bus;
    private readonly List<ArmedFailure> _armed = [];
    private readonly VarHandle[] _failureVariables;
    private int _nextId = 1;

    /// <summary>Creates the scheduler of an aircraft.</summary>
    /// <param name="bus">The aircraft's bus.</param>
    public FailureScheduler(VariableBus bus)
    {
        _bus = bus ?? throw new ArgumentNullException(nameof(bus));
        _failureVariables = bus.Variables.Where(v => v.Name.StartsWith("failures.", StringComparison.Ordinal))
            .Select(v => bus.Resolve(v.Name)).ToArray();
    }

    /// <summary>Seed of the random triggers.</summary>
    public ulong Seed { get; set; }

    /// <summary>Scheduler time: simulated seconds since the aircraft was created or placed, s.</summary>
    public double Time { get; private set; }

    /// <summary>Fixed steps run since the aircraft was created or placed.</summary>
    public long StepIndex { get; private set; }

    /// <summary>Armed, active and done failures, in arming order.</summary>
    public IReadOnlyList<ArmedFailure> Armed => _armed;

    /// <summary>Every <c>failures.*</c> variable on the bus.</summary>
    public IReadOnlyList<VarHandle> FailureVariables => _failureVariables;

    /// <summary>
    /// Arms a failure. Times of the triggers are scheduler times (<see cref="Time"/>): "in 2 minutes" is
    /// <c>FailureTrigger.At(scheduler.Time + 120)</c>.
    /// </summary>
    /// <param name="variable">Failure variable.</param>
    /// <param name="value">Value written when it triggers (1, a mode, a severity).</param>
    /// <param name="trigger">When.</param>
    /// <param name="duration">How long it lasts, s (null: until repaired).</param>
    /// <returns>The armed failure.</returns>
    public ArmedFailure Arm(string variable, double value, FailureTrigger trigger, double? duration = null)
    {
        ArgumentNullException.ThrowIfNull(trigger);
        if (!_bus.TryResolve(variable, out var handle))
            throw new KeyNotFoundException($"Unknown failure variable '{variable}'.");
        if (trigger.Kind == FailureTriggerKind.When && trigger.Condition is null)
            throw new ArgumentException("A When trigger needs a condition.", nameof(trigger));
        var armed = new ArmedFailure(_nextId++, variable, handle, value, trigger, duration ?? double.PositiveInfinity, Time);
        armed.FiresAt = trigger.Kind switch
        {
            FailureTriggerKind.Now => Time,
            FailureTriggerKind.AtTime => trigger.Time,
            FailureTriggerKind.RandomWithin => trigger.Time + (trigger.TimeTo - trigger.Time) * CounterRng.Uniform(Seed, (ulong)armed.Id, 0, 0),
            _ => double.NaN,
        };
        _armed.Add(armed);
        return armed;
    }

    /// <summary>Fails <paramref name="variable"/> at once (the instructor's "fail now" while paused: effective at the next step).</summary>
    public void FailNow(string variable, double value = 1) => _bus[_bus.Resolve(variable)] = value;

    /// <summary>Repairs a failure (writes 0) and drops what is armed for it.</summary>
    public void Repair(string variable)
    {
        _bus[_bus.Resolve(variable)] = 0;
        _armed.RemoveAll(a => a.Variable == variable);
    }

    /// <summary>Drops an armed failure (one that has not triggered stays unfailed).</summary>
    public void Disarm(int id) => _armed.RemoveAll(a => a.Id == id);

    /// <summary>Drops every armed failure (triggered ones stay failed).</summary>
    public void ClearArmed() => _armed.Clear();

    /// <summary>Repairs every failure (every <c>failures.*</c> variable back to 0) and drops every armed one.</summary>
    public void RepairAll()
    {
        foreach (var h in _failureVariables)
            _bus[h] = 0;
        _armed.Clear();
    }

    /// <summary>
    /// A new flight (the aircraft was placed): every failure repaired, nothing armed, the scheduler clock back to zero.
    /// </summary>
    public void Reset()
    {
        foreach (var h in _failureVariables)
            _bus[h] = 0;
        _armed.Clear();
        Time = 0;
        StepIndex = 0;
    }

    /// <summary>Evaluates the triggers for the coming step and advances the scheduler clock.</summary>
    /// <param name="dt">Step length, s.</param>
    public void Step(double dt)
    {
        for (int i = 0; i < _armed.Count; i++)
        {
            var a = _armed[i];
            if (a.State == ArmedFailureState.Done)
                continue;
            if (a.State == ArmedFailureState.Active)
            {
                if (Time >= a.FiredAt + a.Duration)
                {
                    _bus[a.Handle] = 0;
                    a.State = ArmedFailureState.Done;
                }
                continue;
            }
            bool fire;
            switch (a.Trigger.Kind)
            {
                case FailureTriggerKind.When:
                {
                    bool now = a.Trigger.Condition!.Evaluate(_bus, Time);
                    fire = now && !a.PreviousCondition;
                    a.PreviousCondition = now;
                    break;
                }
                case FailureTriggerKind.Mtbf:
                {
                    double p = a.Trigger.MtbfHours > 0 ? dt / (a.Trigger.MtbfHours * 3600) : 0;
                    fire = CounterRng.Uniform(Seed, (ulong)a.Id, (ulong)StepIndex, 1) < p;
                    break;
                }
                default:
                    fire = Time >= a.FiresAt;
                    break;
            }
            if (!fire)
                continue;
            _bus[a.Handle] = a.Value;
            a.FiredAt = Time;
            a.State = double.IsPositiveInfinity(a.Duration) ? ArmedFailureState.Done : ArmedFailureState.Active;
        }
        StepIndex++;
        Time = StepIndex * dt; // k·dt, not a running sum: trigger times stay exact over hours
    }
}
