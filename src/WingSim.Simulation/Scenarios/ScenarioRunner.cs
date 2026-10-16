using System.Globalization;
using WingSim.Environment.Stochastic;
using WingSim.Packages;
using WingSim.Sdk.Variables;
using WingSim.Simulation.Failures;

namespace WingSim.Simulation.Scenarios;

/// <summary>
/// Runs a <see cref="ScenarioDocument"/> on one aircraft, inside its fixed step (<see cref="AircraftEntity.Step"/> calls
/// <see cref="Step"/> before the failure scheduler and the package scripts), so a scenario and a C# test that write the
/// same values at the same steps give bit-identical traces (doc 10 §3.1). Everything named in the document is resolved
/// at construction (patterns expanded to handles, conditions compiled); <see cref="Step"/> allocates nothing except the
/// amortised growth of the trace buffer and the arming of a random failure.
/// <para>
/// Semantics (research 14 A1 §4.2): a <c>when</c> event fires on the condition's rising edge (a condition already true
/// at the start fires at the first step); <c>repeat.every</c> fires it again every N s, <c>repeat</c> without
/// <c>every</c> re-arms it on the falling edge; <c>repeat.times</c> caps the firings (the first included). An
/// <c>after</c> event fires N s after each firing of the named event; an event with neither fires at the start. A
/// <c>ramp</c> starts from the variable's value when the event fires and adds one increment per step, the first in the
/// firing step, reaching the target after round(seconds/dt) steps. Scenario time is k·dt at the k-th step.
/// </para>
/// <para>
/// The instructor station's actions (<c>arm</c> with a trigger, <c>disarm</c>, <c>clearArmed</c>, <c>repair</c>,
/// <c>repairAll</c>, the freezes as <c>set</c>, <c>weather</c> gusts and METARs) run through
/// <see cref="Failures.InstructorStation"/>, the code the instructor's clicks run, and the document's seed seeds the
/// aircraft's failure scheduler: a scenario saved from a flight (<see cref="Failures.InstructorStation.SaveAsScenario"/>)
/// replays it bit for bit from the same start (FECHA 3.2).
/// </para>
/// </summary>
public sealed class ScenarioRunner
{
    private enum ActionKind
    {
        Set,
        Ramp,
        RandomFailure,
        Repair,
        Instructor,
    }

    private sealed class Action
    {
        public ActionKind Kind;
        public VarHandle[] Handles = [];
        public string[] Names = [];
        public double Value, To, Seconds, WindowFrom, WindowTo;
        public int Steps, Step;
        public double Start;
        public bool Active;
        public ScenarioAction? Source;
    }

    private sealed class Event
    {
        public string Id = "";
        public ScenarioCondition? When;
        public int After = -1;
        public double AfterSeconds;
        public double Every = double.NaN;
        public bool Rearm;
        public int MaxTimes = 1;
        public Action[] Actions = [];
        public int Fired;
        public bool Previous;
        public double DueAt = double.NaN;
    }

    private readonly AircraftEntity _aircraft;
    private readonly VariableBus _bus;
    private readonly Event[] _events;
    private readonly Action[] _ramps;
    private readonly ScenarioCondition? _end;
    private readonly VarHandle[] _recorded;
    private readonly string[] _recordedNames;
    private readonly int _recordEvery;
    private double[] _samples = new double[4096];
    private int _sampleCount;
    private long _step;

    /// <summary>Compiles <paramref name="document"/> against <paramref name="aircraft"/>'s bus.</summary>
    /// <param name="document">The scenario.</param>
    /// <param name="aircraft">The aircraft it runs on.</param>
    /// <param name="stepSeconds">The fixed step, s (for ramps and the record rate).</param>
    /// <exception cref="PackageException">An unknown variable or event, or a malformed event or action.</exception>
    public ScenarioRunner(ScenarioDocument document, AircraftEntity aircraft, double stepSeconds = 1.0 / 240.0)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(aircraft);
        Document = document;
        _aircraft = aircraft;
        _bus = aircraft.Instance.Variables;
        StepSeconds = stepSeconds;
        // The scenario's seed is the flight's: the failure scheduler's random triggers draw from it too.
        aircraft.Failures.Seed = document.Seed;
        string where = string.IsNullOrEmpty(document.Name) ? "scenario" : $"scenario '{document.Name}'";
        try
        {
            var ids = document.Events.Select((e, i) => (e.Id, i)).Where(p => p.Id.Length > 0).ToDictionary(p => p.Id, p => p.i);
            var followed = document.Events.Where(e => e.After is not null).Select(e => e.After!.Event).ToHashSet(StringComparer.Ordinal);
            _events = document.Events.Select(e => CompileEvent(e, ids, followed)).ToArray();
            _ramps = _events.SelectMany(e => e.Actions).Where(a => a.Kind == ActionKind.Ramp).ToArray();
            _end = document.End?.When is { } end ? ScenarioCondition.Compile(end, _bus) : null;
            _recordedNames = document.Record is { } r ? r.Vars.SelectMany(v => Resolve(v)).Distinct().ToArray() : [];
            _recorded = _recordedNames.Select(_bus.Resolve).ToArray();
            double rate = document.Record?.RateHz ?? 0;
            _recordEvery = rate > 0 ? Math.Max(1, (int)Math.Round(1 / (rate * stepSeconds))) : 0;
        }
        catch (Exception ex) when (ex is PackageException or ArgumentException or KeyNotFoundException)
        {
            throw new PackageException($"{where}: {ex.Message}", ex);
        }
    }

    /// <summary>The scenario.</summary>
    public ScenarioDocument Document { get; }

    /// <summary>The fixed step, s.</summary>
    public double StepSeconds { get; }

    /// <summary>Scenario time, s (k·dt at the k-th step).</summary>
    public double Time => _step * StepSeconds;

    /// <summary>The end condition held: the runner does nothing more.</summary>
    public bool Finished { get; private set; }

    /// <summary>Names of the recorded columns after the time column (patterns expanded).</summary>
    public IReadOnlyList<string> RecordedVariables => _recordedNames;

    /// <summary>Number of recorded samples.</summary>
    public int SampleCount => _sampleCount;

    /// <summary>A recorded sample: column 0 is the scenario time, then <see cref="RecordedVariables"/> in order.</summary>
    public ReadOnlySpan<double> Sample(int index) => _samples.AsSpan(index * (_recorded.Length + 1), _recorded.Length + 1);

    /// <summary>How many times event <paramref name="id"/> has fired.</summary>
    public int Firings(string id) => Array.Find(_events, e => e.Id == id)?.Fired ?? throw new KeyNotFoundException($"No event '{id}'.");

    /// <summary>Writes the package's start state <paramref name="state"/> (<c>startStates</c>) to the bus.</summary>
    /// <param name="aircraft">The aircraft.</param>
    /// <param name="state">runway, approach, cruise…</param>
    public static void ApplyStartState(AircraftEntity aircraft, string state)
    {
        ArgumentNullException.ThrowIfNull(aircraft);
        if (!aircraft.Package.Manifest.StartStates.TryGetValue(state, out var values))
            throw new PackageException($"{aircraft.Package.Id}: no start state '{state}'.");
        foreach (var (name, value) in values)
            aircraft.Instance.Variables[name] = value;
    }

    /// <summary>One fixed step: events, ramps, the trace, the end condition (called by <see cref="AircraftEntity.Step"/>).</summary>
    /// <param name="dt">Step length, s (the runner's <see cref="StepSeconds"/>).</param>
    public void Step(double dt)
    {
        if (Finished)
            return;
        double time = Time;
        for (int i = 0; i < _events.Length; i++)
        {
            var e = _events[i];
            bool fire = false;
            if (e.When is { } when)
            {
                bool now = when.Evaluate(_bus, time);
                bool edge = now && !e.Previous;
                e.Previous = now;
                fire = edge && e.Fired < e.MaxTimes && (e.Fired == 0 || e.Rearm);
            }
            else if (e.After < 0 && e.Fired == 0 && double.IsNaN(e.DueAt))
            {
                fire = true; // a start event
            }
            if (!fire && !double.IsNaN(e.DueAt) && time >= e.DueAt - 1e-9)
            {
                fire = e.Fired < e.MaxTimes;
                e.DueAt = double.NaN;
            }
            if (fire)
                Fire(i, time);
        }
        foreach (var ramp in _ramps)
        {
            if (!ramp.Active)
                continue;
            ramp.Step++;
            _bus[ramp.Handles[0]] = ramp.Start + (ramp.To - ramp.Start) * (ramp.Step / (double)ramp.Steps);
            ramp.Active = ramp.Step < ramp.Steps;
        }
        if (_recordEvery > 0 && _step % _recordEvery == 0)
            Record(time);
        if (_end is not null && _end.Evaluate(_bus, time))
            Finished = true;
        _step++;
        _ = dt;
    }

    /// <summary>Checks <see cref="ScenarioDocument.Expect"/> on the current state; returns what failed (empty: all met).</summary>
    public IReadOnlyList<string> CheckExpectations()
    {
        var failed = new List<string>();
        foreach (var x in Document.Expect)
        {
            if (x.Within is not [var lo, var hi])
            {
                failed.Add($"{x.Var}: 'within' needs [min, max]");
                continue;
            }
            if (!_bus.TryResolve(x.Var, out var h))
            {
                failed.Add($"{x.Var}: unknown variable");
                continue;
            }
            double v = _bus[h];
            if (!(v >= lo && v <= hi))
                failed.Add(string.Create(CultureInfo.InvariantCulture, $"{x.Var} = {v:G6}, expected within [{lo}, {hi}]"));
        }
        return failed;
    }

    /// <summary>The trace as CSV (header: time and the recorded variables).</summary>
    public void WriteCsv(TextWriter writer)
    {
        ArgumentNullException.ThrowIfNull(writer);
        writer.Write("time_s");
        foreach (var name in _recordedNames)
            writer.Write("," + name);
        writer.WriteLine();
        for (int i = 0; i < _sampleCount; i++)
        {
            var row = Sample(i);
            for (int c = 0; c < row.Length; c++)
            {
                if (c > 0)
                    writer.Write(',');
                writer.Write(row[c].ToString("R", CultureInfo.InvariantCulture));
            }
            writer.WriteLine();
        }
    }

    private void Fire(int index, double time)
    {
        var e = _events[index];
        e.Fired++;
        foreach (var a in e.Actions)
        {
            switch (a.Kind)
            {
                case ActionKind.Set:
                    foreach (var h in a.Handles)
                        _bus[h] = a.Value;
                    break;
                case ActionKind.Repair:
                    foreach (var name in a.Names)
                        _aircraft.Failures.Repair(name);
                    break;
                case ActionKind.Instructor:
                    _aircraft.Instructor.Execute(a.Source!);
                    break;
                case ActionKind.Ramp:
                    a.Start = _bus[a.Handles[0]];
                    a.Step = 0;
                    a.Active = a.Steps > 0;
                    if (a.Steps == 0)
                        _bus[a.Handles[0]] = a.To;
                    break;
                case ActionKind.RandomFailure:
                {
                    ulong seed = Document.Seed;
                    int pick = (int)(CounterRng.Uniform(seed, (ulong)index, (ulong)e.Fired, 0) * a.Handles.Length);
                    pick = Math.Clamp(pick, 0, a.Handles.Length - 1);
                    double delay = a.WindowFrom + (a.WindowTo - a.WindowFrom) * CounterRng.Uniform(seed, (ulong)index, (ulong)e.Fired, 1);
                    var failures = _aircraft.Failures;
                    failures.Arm(a.Names[pick], a.Value, FailureTrigger.At(failures.Time + delay));
                    break;
                }
            }
        }
        // Periodic repeats and the events that follow this one.
        if (!double.IsNaN(e.Every) && e.Fired < e.MaxTimes)
            e.DueAt = time + e.Every;
        foreach (var next in _events)
        {
            if (next.After == index)
                next.DueAt = time + next.AfterSeconds;
        }
    }

    private void Record(double time)
    {
        int width = _recorded.Length + 1;
        if ((_sampleCount + 1) * width > _samples.Length)
            Array.Resize(ref _samples, _samples.Length * 2);
        int o = _sampleCount * width;
        _samples[o] = time;
        for (int c = 0; c < _recorded.Length; c++)
            _samples[o + 1 + c] = _bus[_recorded[c]];
        _sampleCount++;
    }

    private IEnumerable<string> Resolve(string pattern)
    {
        var names = VariablePattern.Expand(_bus, pattern);
        if (names.Count == 0)
            throw new PackageException($"'{pattern}' matches no variable.");
        return names;
    }

    private Event CompileEvent(ScenarioEvent e, Dictionary<string, int> ids, HashSet<string> followed)
    {
        var compiled = new Event { Id = e.Id };
        string name = e.Id.Length > 0 ? e.Id : "(unnamed)";
        if (e.When is not null && e.After is not null)
            throw new PackageException($"event {name}: use either 'when' or 'after'.");
        if (e.When is { } when)
            compiled.When = ScenarioCondition.Compile(when, _bus);
        if (e.After is { } after)
        {
            if (!ids.TryGetValue(after.Event, out int target))
                throw new PackageException($"event {name}: 'after' names unknown event '{after.Event}'.");
            compiled.After = target;
            compiled.AfterSeconds = after.Seconds;
            compiled.MaxTimes = int.MaxValue; // follows every firing of its event
        }
        if (e.Repeat is { } repeat)
        {
            if (repeat.Every is { } every)
            {
                if (!(every > 0))
                    throw new PackageException($"event {name}: repeat.every must be positive.");
                compiled.Every = every;
            }
            else if (e.When is null)
            {
                throw new PackageException($"event {name}: a repeat without 'every' re-arms on the condition, so it needs 'when'.");
            }
            compiled.Rearm = repeat.Every is null;
            compiled.MaxTimes = repeat.Times ?? int.MaxValue;
        }
        // An event without actions is a moment other events follow ('after': a JSBSim event's delay); alone it is a mistake.
        if (e.Do.Count == 0 && !followed.Contains(e.Id))
            throw new PackageException($"event {name}: no actions.");
        compiled.Actions = e.Do.Select(a => CompileAction(a, name)).ToArray();
        return compiled;
    }

    private Action CompileAction(ScenarioAction a, string eventName)
    {
        int shapes = (a.Set is null ? 0 : 1) + (a.Ramp is null ? 0 : 1) + (a.RandomFailure is null ? 0 : 1) + (a.Repair is null ? 0 : 1)
                     + (a.Arm is null ? 0 : 1) + (a.Disarm is null ? 0 : 1) + (a.ClearArmed == true ? 1 : 0) + (a.RepairAll == true ? 1 : 0)
                     + (a.Weather is null ? 0 : 1);
        if (shapes != 1)
            throw new PackageException($"event {eventName}: an action is exactly one of set, ramp, randomFailure, repair, arm, disarm, clearArmed, repairAll, weather.");
        if (a.Arm is { } arm)
        {
            if (!_bus.TryResolve(arm, out _) || !arm.StartsWith("failures.", StringComparison.Ordinal))
                throw new PackageException($"event {eventName}: arm names a failures.* variable ('{arm}').");
            if (a.Trigger is not { } t)
                throw new PackageException($"event {eventName}: arm {arm} needs a trigger.");
            if (t.When is { } when)
                ScenarioCondition.Compile(when, _bus); // checked here, compiled again when it fires
            return new Action { Kind = ActionKind.Instructor, Source = a, Names = [arm] };
        }
        if (a.Disarm is not null || a.ClearArmed == true || a.RepairAll == true)
            return new Action { Kind = ActionKind.Instructor, Source = a };
        if (a.Weather is { } weather)
        {
            if (weather == "gust")
            {
                if (!(a.SpeedKt >= 0) || !(a.DurationS > 0))
                    throw new PackageException($"event {eventName}: a gust needs speedKt ≥ 0 and durationS > 0.");
            }
            else if (weather == "metar")
            {
                if (string.IsNullOrWhiteSpace(a.Metar))
                    throw new PackageException($"event {eventName}: a metar action needs 'metar'.");
                WingSim.Environment.Weather.Metar.MetarParser.Parse(a.Metar); // a malformed report fails the load
            }
            else
            {
                throw new PackageException($"event {eventName}: weather is 'gust' or 'metar' (is '{weather}').");
            }
            return new Action { Kind = ActionKind.Instructor, Source = a };
        }
        if (a.Set is { } set)
        {
            var names = Resolve(set).ToArray();
            return new Action
            {
                Kind = ActionKind.Set, Names = names, Handles = names.Select(_bus.Resolve).ToArray(),
                Value = a.Value ?? throw new PackageException($"event {eventName}: set {set} needs a value."),
            };
        }
        if (a.Ramp is { } ramp)
        {
            if (ramp.Contains('*', StringComparison.Ordinal))
                throw new PackageException($"event {eventName}: ramp one variable, not a pattern.");
            double seconds = a.Seconds ?? throw new PackageException($"event {eventName}: ramp {ramp} needs seconds.");
            return new Action
            {
                Kind = ActionKind.Ramp, Names = [ramp], Handles = [_bus.Resolve(ramp)],
                To = a.To ?? throw new PackageException($"event {eventName}: ramp {ramp} needs 'to'."),
                Seconds = seconds, Steps = Math.Max(0, (int)Math.Round(seconds / StepSeconds)),
            };
        }
        if (a.Repair is { } repair)
        {
            var names = Resolve(repair).ToArray();
            return new Action { Kind = ActionKind.Repair, Names = names, Handles = names.Select(_bus.Resolve).ToArray() };
        }
        var random = a.RandomFailure!;
        var pool = random.Pool.SelectMany(p => Resolve(p)).Distinct().ToArray();
        if (pool.Any(n => !n.StartsWith("failures.", StringComparison.Ordinal)))
            throw new PackageException($"event {eventName}: randomFailure pools hold failures.* variables only.");
        if (random.Within is not [var from, var to] || to < from || from < 0)
            throw new PackageException($"event {eventName}: randomFailure.within is [from, to] seconds after the event.");
        return new Action
        {
            Kind = ActionKind.RandomFailure, Names = pool, Handles = pool.Select(_bus.Resolve).ToArray(),
            Value = random.Value, WindowFrom = from, WindowTo = to,
        };
    }
}
