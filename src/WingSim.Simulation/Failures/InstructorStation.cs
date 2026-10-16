using WingSim.Core.Mathematics;
using WingSim.Core.Units;
using WingSim.Environment.Weather;
using WingSim.Environment.Weather.Gusts;
using WingSim.Environment.Weather.Metar;
using WingSim.Packages;
using WingSim.Simulation.Scenarios;

namespace WingSim.Simulation.Failures;

/// <summary>
/// Applies a scenario's or the instructor's METAR to the host's weather (the game's weather director, so the sky and the
/// menus follow it). Without a host the METAR goes straight to the aircraft's own weather system.
/// </summary>
public interface IScenarioWeather
{
    /// <summary>Makes <paramref name="metar"/> the weather in force.</summary>
    /// <param name="metar">The report.</param>
    void ApplyMetar(string metar);
}

/// <summary>An instructor's action and the fixed step it was taken before (the scheduler's step index).</summary>
/// <param name="Step">Fixed steps run since the placement when the action was taken.</param>
/// <param name="Action">The action, in the scenario format.</param>
public readonly record struct InstructorEntry(long Step, ScenarioAction Action);

/// <summary>
/// The instructor station of one aircraft (research 14 A1 §5, FECHA 3.2): every instructor action — fail now, arm with a
/// trigger, repair, repair all, disarm, clear the armed list, the freezes (<c>sim.freeze.position|altitude|fuel</c>), a
/// gust, a METAR — goes through here, is applied through the same code a scenario's action runs
/// (<see cref="ScenarioRunner"/>), and is logged with the fixed step it happened before. "Save as scenario"
/// (<see cref="SaveAsScenario"/>) turns the log into events at those steps, so the saved scenario, flown from the same
/// start with the same seed, replays the instructor's flight bit for bit. A placement (a new flight) clears the log.
/// </summary>
public sealed class InstructorStation
{
    private readonly AircraftEntity _aircraft;
    private readonly List<InstructorEntry> _history = [];

    internal InstructorStation(AircraftEntity aircraft) => _aircraft = aircraft;

    /// <summary>The host's weather for METAR actions (the game's director); null: the aircraft's own weather system.</summary>
    public IScenarioWeather? Weather { get; set; }

    /// <summary>The instructor's actions since the placement, in order.</summary>
    public IReadOnlyList<InstructorEntry> History => _history;

    /// <summary>Arms a failure (see <see cref="FailureScheduler.Arm"/>).</summary>
    /// <param name="variable">Failure variable.</param>
    /// <param name="value">Value written when it triggers.</param>
    /// <param name="trigger">When.</param>
    /// <param name="duration">How long it lasts, s (null: until repaired).</param>
    /// <returns>The armed failure.</returns>
    public ArmedFailure Arm(string variable, double value, FailureTrigger trigger, double? duration = null)
    {
        ArgumentNullException.ThrowIfNull(trigger);
        var action = new ScenarioAction { Arm = variable, Value = value, Trigger = ToDocument(trigger), Duration = duration };
        var armed = _aircraft.Failures.Arm(variable, value, trigger, duration);
        Log(action);
        return armed;
    }

    /// <summary>Fails <paramref name="variable"/> at once.</summary>
    public void FailNow(string variable, double value = 1) => Run(new ScenarioAction { Set = variable, Value = value });

    /// <summary>Repairs a failure and drops what is armed for it.</summary>
    public void Repair(string variable) => Run(new ScenarioAction { Repair = variable });

    /// <summary>Repairs every failure and drops every armed one.</summary>
    public void RepairAll() => Run(new ScenarioAction { RepairAll = true });

    /// <summary>Drops an armed failure by its scheduler id.</summary>
    public void Disarm(int id) => Run(new ScenarioAction { Disarm = id });

    /// <summary>Drops every armed failure.</summary>
    public void ClearArmed() => Run(new ScenarioAction { ClearArmed = true });

    /// <summary>Sets an instructor freeze (<see cref="AircraftInstance.FreezePositionVariable"/> and the others).</summary>
    public void SetFreeze(string freezeVariable, bool on)
    {
        if (freezeVariable is not (AircraftInstance.FreezePositionVariable or AircraftInstance.FreezeAltitudeVariable or AircraftInstance.FreezeFuelVariable))
            throw new ArgumentException($"'{freezeVariable}' is not an instructor freeze.", nameof(freezeVariable));
        Run(new ScenarioAction { Set = freezeVariable, Value = on ? 1 : 0 });
    }

    /// <summary>A (1 − cos) gust of <paramref name="speedKt"/> from <paramref name="fromDeg"/> (null: head-on) over <paramref name="durationS"/>.</summary>
    public void Gust(double speedKt, double? fromDeg, double durationS) =>
        Run(new ScenarioAction { Weather = "gust", SpeedKt = speedKt, FromDeg = fromDeg, DurationS = durationS });

    /// <summary>Makes a METAR the weather in force.</summary>
    public void ApplyMetar(string metar) => Run(new ScenarioAction { Weather = "metar", Metar = metar });

    /// <summary>
    /// The instructor's flight as a scenario: <paramref name="header"/> (name, aircraft, start, weather, load sheet, seed)
    /// with one event per logged action at the step it was taken (a scenario's step k runs at scenario time
    /// k·<paramref name="stepSeconds"/>, before the failure scheduler, where the instructor's action took effect too),
    /// after the events of the scenario that ran (if any).
    /// </summary>
    /// <param name="header">The scenario's header; its events are kept first.</param>
    /// <param name="stepSeconds">The fixed step, s.</param>
    /// <returns>A new document.</returns>
    public ScenarioDocument SaveAsScenario(ScenarioDocument header, double stepSeconds)
    {
        ArgumentNullException.ThrowIfNull(header);
        var events = new List<ScenarioEvent>(header.Events);
        for (int i = 0; i < _history.Count; i++)
        {
            var e = _history[i];
            events.Add(new ScenarioEvent
            {
                Id = $"instructor-{i + 1}",
                When = new ScenarioConditionDocument { Time = e.Step * stepSeconds },
                Do = [e.Action],
            });
        }
        return new ScenarioDocument
        {
            Schema = "wingsim.scenario/1",
            Name = header.Name,
            Description = header.Description,
            Aircraft = header.Aircraft,
            Start = header.Start,
            Weather = header.Weather,
            Loadsheet = header.Loadsheet,
            Seed = header.Seed,
            Events = events,
            Record = header.Record,
            End = header.End,
            Expect = header.Expect,
        };
    }

    /// <summary>A new flight: the log is cleared and the gust events dropped.</summary>
    internal void Reset()
    {
        _history.Clear();
        _aircraft.FlightModel.Weather.ClearEvents();
    }

    private void Run(ScenarioAction action)
    {
        Execute(action);
        Log(action);
    }

    private void Log(ScenarioAction action) => _history.Add(new InstructorEntry(_aircraft.Failures.StepIndex, action));

    /// <summary>
    /// Applies an action of the scheduler's and the weather's kinds (arm, disarm, clear armed, repair, repair all, set,
    /// weather); the scenario runner calls it for those kinds, so the two paths are one.
    /// </summary>
    internal void Execute(ScenarioAction action)
    {
        var failures = _aircraft.Failures;
        var bus = _aircraft.Instance.Variables;
        if (action.Set is { } set)
        {
            bus[bus.Resolve(set)] = action.Value ?? throw new PackageException($"set {set} needs a value.");
        }
        else if (action.Repair is { } repair)
        {
            foreach (var name in VariablePattern.Expand(bus, repair))
                failures.Repair(name);
        }
        else if (action.Arm is { } arm)
        {
            failures.Arm(arm, action.Value ?? 1, FromDocument(action.Trigger ?? throw new PackageException($"arm {arm} needs a trigger.")),
                action.Duration);
        }
        else if (action.Disarm is { } id)
        {
            failures.Disarm(id);
        }
        else if (action.ClearArmed == true)
        {
            failures.ClearArmed();
        }
        else if (action.RepairAll == true)
        {
            failures.RepairAll();
        }
        else if (action.Weather == "gust")
        {
            AddGust(action);
        }
        else if (action.Weather == "metar")
        {
            string metar = action.Metar ?? throw new PackageException("a metar weather action needs 'metar'.");
            if (Weather is { } host)
                host.ApplyMetar(metar);
            else
                ApplyMetarToAircraft(metar);
        }
        else
        {
            throw new PackageException("not an instructor action.");
        }
    }

    private void AddGust(ScenarioAction action)
    {
        double speed = (action.SpeedKt ?? throw new PackageException("a gust needs speedKt.")) * Units.KnotsToMps;
        double duration = action.DurationS ?? throw new PackageException("a gust needs durationS.");
        if (!(duration > 0))
            throw new PackageException("a gust's durationS must be positive.");
        double from = (action.FromDeg ?? _aircraft.Instance.Variables["attitude.heading_deg"]) * MathUtil.DegToRad;
        // A wind from θ blows towards θ + 180°: its NED velocity is −V·(cos θ, sin θ, 0).
        var amplitude = new Vec3d(-speed * Math.Cos(from), -speed * Math.Sin(from), 0);
        double third = duration / 3;
        _aircraft.FlightModel.Weather.AddEvent(new CosineGustEvent(amplitude, _aircraft.Time, third, third, third));
    }

    /// <summary>The METAR's weather on the aircraft's own weather system (headless runs, tests): its surface layer at the field under the aircraft.</summary>
    private void ApplyMetarToAircraft(string metar)
    {
        var scenario = MetarScenarioBuilder.Build(MetarParser.Parse(metar)) with { RealWeather = false };
        var step = _aircraft.FlightModel.CurrentStep;
        double field = step.AltitudeMsl - step.HeightAboveGround;
        _aircraft.FlightModel.Weather.Submit(WeatherScenarioMapper.Build(scenario, field));
    }

    /// <summary>The scenario form of a trigger.</summary>
    public static ScenarioTriggerDocument ToDocument(FailureTrigger trigger)
    {
        ArgumentNullException.ThrowIfNull(trigger);
        return trigger.Kind switch
        {
            FailureTriggerKind.Now => new ScenarioTriggerDocument { Now = true },
            FailureTriggerKind.AtTime => new ScenarioTriggerDocument { At = trigger.Time },
            FailureTriggerKind.RandomWithin => new ScenarioTriggerDocument { Within = [trigger.Time, trigger.TimeTo] },
            FailureTriggerKind.Mtbf => new ScenarioTriggerDocument { MtbfHours = trigger.MtbfHours },
            _ => new ScenarioTriggerDocument { When = trigger.Condition!.Source, Description = trigger.Description },
        };
    }

    /// <summary>The trigger of a scenario's <c>arm</c> action, compiled against the aircraft's bus.</summary>
    private FailureTrigger FromDocument(ScenarioTriggerDocument d)
    {
        int shapes = (d.Now == true ? 1 : 0) + (d.At is null ? 0 : 1) + (d.Within is null ? 0 : 1) + (d.MtbfHours is null ? 0 : 1) + (d.When is null ? 0 : 1);
        if (shapes != 1)
            throw new PackageException("a trigger is exactly one of now, at, within, mtbfHours, when.");
        if (d.Now == true)
            return FailureTrigger.Now;
        if (d.At is { } at)
            return FailureTrigger.At(at);
        if (d.Within is { } within)
            return within is [var from, var to] && to >= from ? FailureTrigger.Within(from, to) : throw new PackageException("trigger.within is [from, to].");
        if (d.MtbfHours is { } hours)
            return FailureTrigger.WithMtbf(hours);
        return FailureTrigger.On(ScenarioCondition.Compile(d.When!, _aircraft.Instance.Variables), d.Description ?? "");
    }
}
