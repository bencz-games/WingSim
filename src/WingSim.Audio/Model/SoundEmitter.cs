using WingSim.Audio.Document;
using WingSim.Audio.Dsp;
using WingSim.Audio.Mixing;
using WingSim.Core.Mathematics;
using WingSim.Packages.Cockpit;
using WingSim.Sdk.Variables;
using WingSim.Systems.Document;
using WingSim.Systems.Runtime;

namespace WingSim.Audio.Model;

/// <summary>
/// The sounds of one aircraft, evaluated where they are made (research 14 E2 §2, §3.1). Every frame
/// <see cref="Update"/> runs FlightGear's sound logic on the bus (SimGear <c>SGXmlSound::update</c>: trigger, modes,
/// <c>delay-sec</c>, the <c>dt_play</c>/<c>dt_stop</c> timers, the volume and pitch products), WingSim's additions
/// (repeated events at a rate, a stop variable, levels in decibels, synthesised signals) and the airframe wall with its
/// openings, and appends the result, with the aircraft's pose, to a history of about 20 s. A listener then hears each
/// exterior sound as it was at the retarded time t − r/c (<see cref="SoundScene"/>): an engine run-up heard from a
/// kilometre away arrives three seconds late, with the Doppler shift of the aircraft's velocity at that moment. Interior
/// sounds are heard as they are now. Compilation allocates; <see cref="Update"/> does not.
/// </summary>
public sealed class SoundEmitter
{
    /// <summary>History rows (at most one per 10 ms: ≥ 20 s, more than the 6 km default range takes).</summary>
    internal const int HistoryRows = 2048;

    private const double RowSpacing = 0.010;
    private const double TransitHold = 0.1;

    private readonly VariableBus _bus;
    private readonly SystemGraph.ExpressionSet _expressions;
    private readonly SampleBank _bank;
    private readonly List<string> _diagnostics = [];
    private readonly List<SoundDefinition> _definitions = [];
    private readonly CompiledTerm[] _terms;
    internal readonly CompiledSound[] Sounds;
    private readonly List<double[][]> _tables = [];
    private readonly Dictionary<string, int> _generatorSlots = new(StringComparer.Ordinal);
    private readonly int[] _openingVars;
    private readonly double[] _openingFractions;
    private readonly ListenerVolume[] _spaces;

    // History: SoA rows in a ring; the head row always holds the latest frame.
    private readonly double[] _rowTime = new double[HistoryRows];
    private readonly Vec3d[] _rowPosition = new Vec3d[HistoryRows];
    private readonly Quatd[] _rowAttitude = new Quatd[HistoryRows];
    private readonly Vec3d[] _rowVelocity = new Vec3d[HistoryRows];
    private readonly float[] _rowVolume, _rowPitch;
    private readonly int[] _rowStarts;
    private readonly double[] _rowStartTime;
    private readonly bool[] _rowActive;
    private readonly int _columns;
    private int _head = -1, _rows;

    // True until the first update after construction or a reset: a one-shot whose trigger already holds then belongs to
    // the state the flight started in (placed on the ground: the gear already down, no touchdown), not to an event.
    private bool _settling = true;

    /// <summary>Compiles a package's sounds on its (frozen) bus.</summary>
    /// <param name="set">The merged sounds.</param>
    /// <param name="bus">The aircraft's bus, frozen.</param>
    /// <param name="bank">Where the sound files are decoded (registered here, preloaded unless cabin-only) and the generated signals kept.</param>
    /// <param name="cockpit">The flight deck, for the control clicks (null = none).</param>
    public SoundEmitter(SoundSet set, VariableBus bus, SampleBank bank, CockpitDocument? cockpit = null)
    {
        ArgumentNullException.ThrowIfNull(set);
        ArgumentNullException.ThrowIfNull(bus);
        ArgumentNullException.ThrowIfNull(bank);
        _bus = bus;
        _bank = bank;
        Set = set;
        _expressions = new SystemGraph.ExpressionSet(bus);
        var terms = new List<CompiledTerm>();
        var sounds = new List<CompiledSound>();
        foreach (var def in set.Sounds)
        {
            if (!def.Enabled)
                continue;
            if (Compile(def, terms, out var compiled))
            {
                _definitions.Add(def);
                sounds.Add(compiled);
            }
        }
        if (cockpit is not null && set.ControlClicks.Count > 0)
            AddControlClicks(set, cockpit, sounds);
        _expressions.Seal();
        _terms = [.. terms];
        Sounds = [.. sounds];
        for (int i = 0; i < Sounds.Length; i++)
            Sounds[i].LastActiveTime = double.NegativeInfinity;

        var openingVars = new List<int>();
        var openingFractions = new List<double>();
        foreach (var opening in set.Openings)
        {
            if (bus.TryResolve(opening.Var, out var h))
            {
                openingVars.Add(h.Index);
                openingFractions.Add(Math.Clamp(opening.Fraction, 0, 1));
            }
            else
            {
                _diagnostics.Add($"opening '{opening.Var}': variable not on the bus (ignored)");
            }
        }
        _openingVars = [.. openingVars];
        _openingFractions = [.. openingFractions];
        _spaces = [.. set.Spaces];
        CurrentWall = set.Fuselage;

        int columns = 0;
        for (int i = 0; i < Sounds.Length; i++)
        {
            // Only exterior sounds are heard at a retarded time: the interior ones (the clicks of hundreds of controls) keep no history.
            Sounds[i].Column = Sounds[i].Space == SoundSpace.Exterior ? columns++ : -1;
            Sounds[i].Voice = -1;
            Sounds[i].DecorrelationPhase = (Hash(_definitions[i].Name) & 0xFFFF) / 65536.0;
            if (Sounds[i].Space != SoundSpace.Cabin)
                bank.Preload(Sounds[i].SampleSlot);
        }
        _columns = columns;
        _rowVolume = new float[HistoryRows * columns];
        _rowPitch = new float[HistoryRows * columns];
        _rowStarts = new int[HistoryRows * columns];
        _rowStartTime = new double[HistoryRows * columns];
        _rowActive = new bool[HistoryRows * columns];
    }

    /// <summary>The merged set the emitter was compiled from.</summary>
    public SoundSet Set { get; }

    /// <summary>Definitions of the compiled sounds, in <see cref="Sounds"/> order.</summary>
    public IReadOnlyList<SoundDefinition> Definitions => _definitions;

    /// <summary>Sounds left out at compilation and why (a variable nobody registered, a missing file).</summary>
    public IReadOnlyList<string> Diagnostics => _diagnostics;

    /// <summary>Number of compiled sounds.</summary>
    public int Count => Sounds.Length;

    /// <summary>The sample bank.</summary>
    internal SampleBank Bank => _bank;

    /// <summary>The airframe wall at the last <see cref="Update"/>: the closed wall plus the leakage of the open openings.</summary>
    public FuselageTransmission CurrentWall { get; private set; }

    /// <summary>
    /// The interior space at a point of the airframe (body axes from the datum, m): the first declared volume that
    /// contains it, else <see cref="SoundSpace.Exterior"/>.
    /// </summary>
    /// <param name="datumPoint">The point.</param>
    /// <returns>The space.</returns>
    public SoundSpace SpaceAt(Vec3d datumPoint) => SoundSet.SpaceAt(_spaces, datumPoint.X, datumPoint.Y, datumPoint.Z);

    // ---- compilation --------------------------------------------------------------------------------------------------

    private bool Compile(SoundDefinition def, List<CompiledTerm> terms, out CompiledSound s)
    {
        s = default;
        int slot;
        double pitchCorrection = 1;
        if (def.Generator is { } generator)
        {
            if (!Set.Generators.TryGetValue(generator, out var spec))
            {
                _diagnostics.Add($"{def.Name}: generator '{generator}' not defined");
                return false;
            }
            if (!_generatorSlots.TryGetValue(generator, out slot))
            {
                slot = _bank.Add($"generator:{Set.Directory}:{generator}", () =>
                {
                    var generated = SignalGenerator.Generate(spec);
                    return new Sample(generator, generated.Pcm, generated.PitchCorrection);
                });
                _generatorSlots[generator] = slot;
            }
            pitchCorrection = _bank.Get(slot)!.PitchCorrection;
        }
        else
        {
            string path = Path.Combine(Set.Directory, def.File);
            if (!File.Exists(path))
            {
                _diagnostics.Add($"{def.Name}: file '{def.File}' not found");
                return false;
            }
            slot = _bank.Register(path);
        }
        int missingBefore = _expressions.Missing.Count;
        int termStart = terms.Count;
        s.Mode = def.Mode;
        s.Space = def.Space;
        s.Category = def.Category;
        s.Crosses = def.Crosses ?? true;
        s.Priority = def.Priority;
        s.OnChange = def.OnChange;
        s.Condition = def.When is { } w ? _expressions.Add(w, def.Name) : -1;
        s.PropertyVar = -1;
        s.StopVar = -1;
        bool unresolved = false;
        if (def.When is null && def.Property is { } prop)
        {
            if (_bus.TryResolve(prop, out var h))
                s.PropertyVar = h.Index;
            else
            {
                _diagnostics.Add($"{def.Name}: variable '{prop}' is not on the bus");
                unresolved = true;
            }
        }
        if (def.StopProperty is { } stop)
        {
            if (_bus.TryResolve(stop, out var h))
                s.StopVar = h.Index;
            else
            {
                _diagnostics.Add($"{def.Name}: stop variable '{stop}' is not on the bus");
                unresolved = true;
            }
        }
        s.VolumeStart = terms.Count;
        foreach (var t in def.Volume)
            terms.Add(CompileTerm(t, pitch: false, def.Name));
        s.VolumeCount = terms.Count - s.VolumeStart;
        s.PitchStart = terms.Count;
        foreach (var t in def.Pitch)
            terms.Add(CompileTerm(t, pitch: true, def.Name));
        s.PitchCount = terms.Count - s.PitchStart;
        s.RateStart = terms.Count;
        foreach (var t in def.Rate)
            terms.Add(CompileTerm(t, pitch: false, def.Name));
        s.RateCount = terms.Count - s.RateStart;
        if (def.Mode == SoundMode.Repeat && s.RateCount == 0)
        {
            _diagnostics.Add($"{def.Name}: mode repeat without rate terms");
            unresolved = true;
        }
        if (_expressions.Missing.Count != missingBefore || unresolved)
        {
            if (_expressions.Missing.Count != missingBefore)
                _diagnostics.Add($"{def.Name}: reads variables nobody registered ({string.Join(", ", _expressions.Missing.Skip(missingBefore))})");
            terms.RemoveRange(termStart, terms.Count - termStart);
            return false;
        }
        s.SampleSlot = slot;
        s.PitchCorrection = pitchCorrection;
        s.Positional = def.Position is { Length: 3 };
        if (s.Positional)
            s.Position = new Vec3d(def.Position![0], def.Position[1], def.Position[2]);
        if (def.Axis is { Length: 3 } a && (a[0] != 0 || a[1] != 0 || a[2] != 0))
            s.Axis = new Vec3d(a[0], a[1], a[2]).Normalized();
        var cone = def.Cone ?? new SoundCone();
        s.ConeInner = cone.Inner;
        s.ConeOuter = cone.Outer;
        s.ConeOuterGain = cone.OuterGain;
        s.Table = -1;
        if (def.Directivity is { } table)
        {
            if (Set.DirectivityTables.TryGetValue(table, out var rows) && rows.Length > 0)
                s.Table = AddTable(rows);
            else
                _diagnostics.Add($"{def.Name}: directivity table '{table}' not defined (ignored)");
        }
        s.ReferenceDistance = Math.Max(0.01, def.ReferenceDistance);
        s.MaxDistance = def.MaxDistance > 0 ? def.MaxDistance : double.MaxValue;
        s.Delay = def.DelaySeconds;
        s.LevelGain = Math.Pow(10, def.GainDb / 20);
        s.LevelDb = def.LevelDb ?? double.NaN;
        s.Poisson = def.Poisson;
        s.Rng = (def.Seed != 0 ? def.Seed : Hash(def.Name) | 1UL) * 0x9E37_79B9_7F4A_7C15UL;
        s.NextEvent = 1;
        return true;
    }

    private CompiledTerm CompileTerm(SoundTerm t, bool pitch, string context)
    {
        var c = new CompiledTerm
        {
            Entry = -1,
            Factor = Math.Abs(t.Factor ?? 1.0),
            Subtract = (t.Factor ?? 1.0) < 0,
            Offset = t.Offset ?? (pitch ? 1.0 : 0.0),
            Min = Math.Max(0, t.Min ?? 0.0),
            Max = t.Max ?? 0.0,
            Function = t.Type switch
            {
                null or "" or "lin" => TermFunction.Linear,
                "log" => TermFunction.Log10,
                "ln" => TermFunction.Ln,
                "sqrt" => TermFunction.Sqrt,
                "inv" => TermFunction.Inverse,
                "abs" => TermFunction.Abs,
                "db" => TermFunction.Decibel,
                _ => throw new InvalidDataException($"{context}: unknown term type '{t.Type}'."),
            },
        };
        if (t.Expression is { } e)
        {
            c.Kind = TermKind.Expression;
            c.Entry = _expressions.Add(e, context);
        }
        else if (t.Input is { } i)
        {
            c.Kind = TermKind.Input;
            c.Entry = _expressions.Add(i, context);
        }
        else
        {
            c.Kind = t.Internal switch
            {
                "dt_play" => TermKind.DtPlay,
                "dt_stop" => TermKind.DtStop,
                null => TermKind.Constant,
                _ => throw new InvalidDataException($"{context}: unknown internal '{t.Internal}'."),
            };
        }
        return c;
    }

    private int AddTable(double[][] rows)
    {
        _tables.Add(rows);
        return _tables.Count - 1;
    }

    /// <summary>Level of directivity table <paramref name="table"/> at <paramref name="angleDeg"/> from the axis, dB.</summary>
    internal double TableDb(int table, double angleDeg)
    {
        var rows = _tables[table];
        if (angleDeg <= rows[0][0])
            return rows[0][1];
        for (int i = 1; i < rows.Length; i++)
        {
            if (angleDeg <= rows[i][0])
            {
                double t = (angleDeg - rows[i - 1][0]) / (rows[i][0] - rows[i - 1][0]);
                return rows[i - 1][1] + t * (rows[i][1] - rows[i - 1][1]);
            }
        }
        return rows[^1][1];
    }

    private void AddControlClicks(SoundSet set, CockpitDocument cockpit, List<CompiledSound> sounds)
    {
        var gain = Math.Pow(10, set.ControlClickGainDb / 20);
        foreach (var control in cockpit.Controls)
        {
            if (control.Var is null || !_bus.TryResolve(control.Var, out var handle))
                continue;
            string key = control.Sound ?? control.Kind;
            if (!set.ControlClicks.TryGetValue(key, out var file))
                continue;
            string path = Path.Combine(set.Directory, file);
            if (!File.Exists(path))
            {
                _diagnostics.Add($"click.{control.Id}: file '{file}' not found");
                continue;
            }
            var c = control.Pick.Center;
            var s = new CompiledSound
            {
                Mode = SoundMode.Once,
                Space = SoundSpace.Cockpit,
                Category = SoundCategory.Cockpit,
                Crosses = false,
                Priority = 3,
                OnChange = true,
                Condition = -1,
                PropertyVar = handle.Index,
                StopVar = -1,
                SampleSlot = _bank.Register(path),
                PitchCorrection = 1,
                Positional = true,
                Position = new Vec3d(c[0], c[1], c[2]),
                ConeInner = 360,
                ConeOuter = 360,
                Table = -1,
                ReferenceDistance = 0.5,
                MaxDistance = 30,
                LevelGain = gain,
                LevelDb = double.NaN,
                NextEvent = 1,
            };
            sounds.Add(s);
            _definitions.Add(new SoundDefinition
            {
                Name = "click." + control.Id,
                File = file,
                Mode = SoundMode.Once,
                Space = SoundSpace.Cockpit,
                Category = SoundCategory.Cockpit,
                Property = control.Var,
                OnChange = true,
                Position = c,
                Note = "cockpit control click (sounds.json controlClicks)",
            });
        }
    }

    private static uint Hash(string s)
    {
        uint h = 2166136261;
        foreach (char ch in s)
            h = (h ^ ch) * 16777619;
        return h;
    }

    // ---- per frame ----------------------------------------------------------------------------------------------------

    /// <summary>
    /// Runs the sound logic on the bus's current values and records the frame (main thread, once per frame).
    /// </summary>
    /// <param name="time">Simulation time of the bus values, s.</param>
    /// <param name="dt">Time since the previous update, s (0 while paused).</param>
    /// <param name="pose">The aircraft's pose at <paramref name="time"/>.</param>
    public void Update(double time, double dt, in EmitterPose pose)
    {
        var sounds = Sounds;
        for (int i = 0; i < sounds.Length; i++)
        {
            UpdateSound(ref sounds[i], time, dt);
            if (sounds[i].Active)
                sounds[i].LastActiveTime = time;
        }
        _settling = false;
        double leak = Set.Fuselage.ApertureFraction;
        for (int i = 0; i < _openingVars.Length; i++)
            leak += Math.Clamp(_bus[new VarHandle(_openingVars[i])], 0, 1) * _openingFractions[i];
        CurrentWall = Set.Fuselage with { ApertureFraction = Math.Min(1, leak) };
        Record(time, in pose);
    }

    private void UpdateSound(ref CompiledSound s, double time, double dt)
    {
        if (s.StopVar >= 0)
        {
            double stop = _bus[new VarHandle(s.StopVar)];
            bool stopNow = s.StopInitialised && stop != s.PreviousStop;
            s.PreviousStop = stop;
            s.StopInitialised = true;
            if (stopNow)
            {
                s.Active = false;
                s.EmitPlaying = false;
                s.StopLatched = true; // stays stopped until its trigger falls (or, for a click, changes again)
            }
        }

        bool condition;
        if (s.Condition >= 0)
        {
            condition = _expressions.Evaluate(s.Condition) != 0;
        }
        else if (s.PropertyVar >= 0)
        {
            double v = _bus[new VarHandle(s.PropertyVar)];
            if (s.Mode == SoundMode.InTransit || s.OnChange)
            {
                condition = s.Initialised && v != s.PreviousValue;
                s.PreviousValue = v;
                s.Initialised = true;
            }
            else
            {
                condition = v != 0;
            }
        }
        else
        {
            condition = false;
        }

        if (_settling && s.Mode == SoundMode.Once && !s.OnChange)
        {
            // Armed, not fired: it plays when its trigger falls and rises again.
            s.Active = condition;
            s.EmitPlaying = false;
            return;
        }

        if (s.OnChange)
        {
            // A click per change: restart the one-shot, never cut it.
            if (condition)
            {
                s.StopLatched = false;
                s.Starts++;
                s.LastStart = time;
                s.Active = true;
                s.EmitPosition = 0;
                s.EmitPlaying = true;
            }
            AdvanceOnce(ref s, dt);
            s.Volume = (float)Volume(ref s);
            s.Pitch = (float)SafePitch(ref s);
            return;
        }

        if (s.StopLatched)
        {
            if (condition)
                return; // stopped by its stop variable: silent until the trigger falls
            s.StopLatched = false;
        }

        if (s.Mode == SoundMode.Repeat)
        {
            UpdateRepeat(ref s, condition, time, dt);
            return;
        }

        if (!condition)
        {
            if (s.Mode != SoundMode.InTransit || s.Stopping > TransitHold)
            {
                s.Active = false;
                s.EmitPlaying = false;
                s.DtStop += dt;
                s.DtPlay = 0;
            }
            else
            {
                s.Stopping += dt;
            }
            return;
        }

        if (s.Active && s.Mode == SoundMode.Once)
        {
            if (!s.EmitPlaying)
            {
                s.DtStop += dt;
                s.DtPlay = 0;
            }
            else
            {
                s.DtPlay += dt;
            }
        }
        else
        {
            s.DtPlay += dt;
            s.Stopping = 0;
        }
        if (s.DtPlay < s.Delay)
            return;
        if (!s.Active)
        {
            s.Starts++;
            s.LastStart = time;
            s.Active = true;
            s.EmitPlaying = true;
            s.EmitPosition = 0;
            s.DtStop = 0;
        }
        s.Volume = (float)Volume(ref s);
        s.Pitch = (float)SafePitch(ref s);
        if (s.Mode == SoundMode.Once)
            AdvanceOnce(ref s, dt);
    }

    /// <summary>
    /// Mode <c>repeat</c>: integrates the event rate; each crossing of the next threshold (1, or an exponential deviate
    /// for a Poisson process) is an event, timed back to where in the frame it fell.
    /// </summary>
    private void UpdateRepeat(ref CompiledSound s, bool condition, double time, double dt)
    {
        if (!condition)
        {
            s.Active = false;
            s.EmitPlaying = false;
            s.DtPlay = 0;
            s.DtStop += dt;
            return;
        }
        s.DtPlay += dt;
        s.DtStop = 0;
        s.Volume = (float)Volume(ref s);
        s.Pitch = (float)SafePitch(ref s);
        double rate = Product(s.RateStart, s.RateCount, ref s);
        if (!double.IsFinite(rate))
            rate = 0;
        if (rate > 0 && dt > 0 && s.DtPlay >= s.Delay)
        {
            s.EventPhase += rate * dt;
            double lastLate = double.NaN;
            while (s.EventPhase >= s.NextEvent)
            {
                // Every event is counted; one voice plays the last of a frame (faster events than the frame rate merge,
                // the dense case is a loop's job).
                lastLate = (s.EventPhase - s.NextEvent) / rate; // the event fell this long before `time`
                s.EventPhase -= s.NextEvent;
                s.NextEvent = s.Poisson ? -Math.Log(Math.Max(Uniform(ref s.Rng), 1e-12)) : 1;
                s.Events++;
            }
            if (!double.IsNaN(lastLate))
            {
                s.Starts++;
                s.LastStart = time - Math.Min(lastLate, dt);
                s.Active = true;
                s.EmitPlaying = true;
                s.EmitPosition = 0;
            }
        }
        AdvanceOnce(ref s, dt);
    }

    /// <summary>Where a one-shot is in its sample at the source (for FlightGear's "still playing" tests).</summary>
    private void AdvanceOnce(ref CompiledSound s, double dt)
    {
        if (!s.EmitPlaying)
            return;
        var sample = _bank.Get(s.SampleSlot);
        if (sample is null)
            return;
        s.EmitPosition += dt * Math.Max(0, s.Pitch) * s.PitchCorrection * sample.SampleRate;
        if (s.EmitPosition >= sample.Frames)
            s.EmitPlaying = false;
    }

    /// <summary>The rate terms: the volume semantics without the clip at 1.</summary>
    private double Product(int start, int count, ref CompiledSound s)
    {
        double product = 1, offsets = 0;
        bool expression = false;
        for (int i = start; i < start + count; i++)
        {
            ref readonly var t = ref _terms[i];
            double v = 1;
            switch (t.Kind)
            {
                case TermKind.Expression:
                    double e = _expressions.Evaluate(t.Entry);
                    if (e >= 0)
                        product *= e;
                    expression = true;
                    continue;
                case TermKind.Input:
                    if (expression)
                        continue;
                    v = _expressions.Evaluate(t.Entry);
                    break;
                case TermKind.DtPlay:
                    v = s.DtPlay;
                    break;
                case TermKind.DtStop:
                    v = s.DtStop;
                    break;
            }
            v = Apply(t.Function, v) * t.Factor;
            if (t.Max != 0 && v > t.Max)
                v = t.Max;
            else if (v < t.Min)
                v = t.Min;
            if (t.Subtract)
            {
                v += t.Offset;
                if (v >= 0)
                    product *= v;
            }
            else if (v >= 0)
            {
                offsets += t.Offset;
                product *= v;
            }
        }
        return offsets + product;
    }

    /// <summary>
    /// FlightGear clips a volume at 1; a calibrated sound (<see cref="SoundDefinition.LevelDb"/>) is not clipped: its
    /// terms are a level law relative to the calibrated level (a jet climbing out above its reference velocity is louder).
    /// </summary>
    private double Volume(ref CompiledSound s)
    {
        double v = Product(s.VolumeStart, s.VolumeCount, ref s);
        if (!double.IsFinite(v) || v < 0)
            return 0; // a law outside its domain (log of zero thrust) is silence, never NaN in the mix
        return double.IsNaN(s.LevelDb) ? Math.Min(1.0, v) : v;
    }

    /// <summary>The pitch, 0 when a law leaves its domain (no NaN reaches the mixer).</summary>
    private double SafePitch(ref CompiledSound s)
    {
        double p = Pitch(ref s);
        return double.IsFinite(p) && p > 0 ? p : 0;
    }

    private double Pitch(ref CompiledSound s)
    {
        double pitch = 1, offsets = 0;
        bool expression = false;
        for (int i = s.PitchStart; i < s.PitchStart + s.PitchCount; i++)
        {
            ref readonly var t = ref _terms[i];
            double p = 1;
            switch (t.Kind)
            {
                case TermKind.Expression:
                    pitch *= _expressions.Evaluate(t.Entry);
                    expression = true;
                    continue;
                case TermKind.Input:
                    if (expression)
                        continue;
                    p = _expressions.Evaluate(t.Entry);
                    break;
                case TermKind.DtPlay:
                    p = s.DtPlay;
                    break;
                case TermKind.DtStop:
                    p = s.DtStop;
                    break;
            }
            p = Apply(t.Function, p) * t.Factor;
            if (t.Max != 0 && p > t.Max)
                p = t.Max;
            else if (p < t.Min)
                p = t.Min;
            if (t.Subtract)
            {
                pitch = t.Offset - p;
            }
            else
            {
                offsets += t.Offset;
                pitch *= p;
            }
        }
        return offsets + pitch;
    }

    private static double Apply(TermFunction f, double v) => f switch
    {
        TermFunction.Log10 => Math.Log10(Math.Abs(v) + 1e-9),
        TermFunction.Ln => Math.Log(Math.Abs(v) + 1e-9),
        TermFunction.Sqrt => Math.Sqrt(Math.Abs(v)),
        TermFunction.Inverse => v == 0 ? 1e99 : 1 / v,
        TermFunction.Abs => Math.Abs(v),
        TermFunction.Decibel => double.IsNaN(v) ? 0 : Math.Pow(10, Math.Clamp(v, -400, 400) / 20),
        _ => v,
    };

    /// <summary>SplitMix64 → [0, 1).</summary>
    private static double Uniform(ref ulong state)
    {
        ulong z = state += 0x9E37_79B9_7F4A_7C15UL;
        z = (z ^ (z >> 30)) * 0xBF58_476D_1CE4_E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D0_49BB_1331_11EBUL;
        z ^= z >> 31;
        return (z >> 11) * (1.0 / (1UL << 53));
    }

    // ---- history ------------------------------------------------------------------------------------------------------

    private void Record(double time, in EmitterPose pose)
    {
        bool append = _head < 0 || time - _rowTime[_head] >= RowSpacing || _rows < 2;
        if (_head >= 0 && time < _rowTime[_head])
        {
            // Time went back (a reset or replay): the history no longer describes this flight.
            _rows = 0;
            _head = -1;
            append = true;
        }
        if (append)
        {
            _head = (_head + 1) % HistoryRows;
            _rows = Math.Min(_rows + 1, HistoryRows);
        }
        int r = _head;
        _rowTime[r] = time;
        _rowPosition[r] = pose.DatumPosition;
        _rowAttitude[r] = pose.BodyToEcef;
        _rowVelocity[r] = pose.Velocity;
        int o = r * _columns;
        var sounds = Sounds;
        for (int i = 0; i < sounds.Length; i++)
        {
            ref readonly var s = ref sounds[i];
            if (s.Column < 0)
                continue;
            int c = o + s.Column;
            _rowVolume[c] = s.Volume;
            _rowPitch[c] = s.Pitch;
            _rowStarts[c] = s.Starts;
            _rowStartTime[c] = s.LastStart;
            _rowActive[c] = s.Active;
        }
    }

    /// <summary>Time of the newest record, s (NaN before the first update).</summary>
    public double LatestTime => _head >= 0 ? _rowTime[_head] : double.NaN;

    /// <summary>
    /// Finds the records around <paramref name="time"/>: the older row, the newer one and the fraction between them
    /// (times outside the history clamp to its ends).
    /// </summary>
    internal (int Older, int Newer, double Fraction) Locate(double time)
    {
        if (_rows == 0)
            return (0, 0, 0);
        int newest = _head;
        int oldest = (_head - _rows + 1 + HistoryRows) % HistoryRows;
        if (time >= _rowTime[newest])
            return (newest, newest, 0);
        if (time <= _rowTime[oldest])
            return (oldest, oldest, 0);
        int lo = 0, hi = _rows - 1; // ages: 0 = newest
        while (hi - lo > 1)
        {
            int mid = (lo + hi) >> 1;
            if (_rowTime[(_head - mid + HistoryRows) % HistoryRows] > time)
                lo = mid;
            else
                hi = mid;
        }
        int newer = (_head - lo + HistoryRows) % HistoryRows;
        int older = (_head - hi + HistoryRows) % HistoryRows;
        double span = _rowTime[newer] - _rowTime[older];
        return (older, newer, span > 0 ? (time - _rowTime[older]) / span : 0);
    }

    /// <summary>The aircraft's pose at a located time.</summary>
    internal EmitterPose PoseAt(int older, int newer, double f) => new()
    {
        DatumPosition = Vec3d.Lerp(_rowPosition[older], _rowPosition[newer], f),
        BodyToEcef = Nlerp(_rowAttitude[older], _rowAttitude[newer], f),
        Velocity = Vec3d.Lerp(_rowVelocity[older], _rowVelocity[newer], f),
    };

    /// <summary>An exterior sound's record at a located time.</summary>
    internal void SoundAt(int sound, int older, int newer, double f, double time,
        out float volume, out float pitch, out int starts, out double startTime, out bool active)
    {
        int column = Sounds[sound].Column;
        int a = older * _columns + column, b = newer * _columns + column;
        volume = (float)(_rowVolume[a] + (_rowVolume[b] - _rowVolume[a]) * f);
        pitch = (float)(_rowPitch[a] + (_rowPitch[b] - _rowPitch[a]) * f);
        bool newerCounts = _rowStarts[b] == _rowStarts[a] || _rowStartTime[b] <= time;
        starts = newerCounts ? _rowStarts[b] : _rowStarts[a];
        startTime = newerCounts ? _rowStartTime[b] : _rowStartTime[a];
        active = f >= 0.5 || older == newer ? _rowActive[b] : _rowActive[a];
    }

    private static Quatd Nlerp(Quatd a, Quatd b, double t)
    {
        double dot = a.W * b.W + a.X * b.X + a.Y * b.Y + a.Z * b.Z;
        double s = dot < 0 ? -1 : 1;
        var q = new Quatd(a.W + (s * b.W - a.W) * t, a.X + (s * b.X - a.X) * t, a.Y + (s * b.Y - a.Y) * t, a.Z + (s * b.Z - a.Z) * t);
        return q.Normalized();
    }

    /// <summary>
    /// Forgets the history and the sound states (a new flight; time restarts). The next update arms the one-shots whose
    /// trigger already holds instead of playing them.
    /// </summary>
    public void Reset()
    {
        _rows = 0;
        _head = -1;
        _settling = true;
        for (int i = 0; i < Sounds.Length; i++)
        {
            ref var s = ref Sounds[i];
            s.Active = s.EmitPlaying = s.Initialised = s.StopInitialised = s.StopLatched = false;
            s.DtPlay = s.DtStop = s.Stopping = s.EventPhase = 0;
            s.NextEvent = 1;
            s.LastActiveTime = double.NegativeInfinity;
        }
    }

    /// <summary>The bus variables a sound definition reads (its condition, trigger, stop variable and terms).</summary>
    /// <param name="def">The definition.</param>
    /// <returns>Variable names, without negation signs.</returns>
    public static IEnumerable<string> VariablesRead(SoundDefinition def)
    {
        ArgumentNullException.ThrowIfNull(def);
        var names = new SortedSet<string>(StringComparer.Ordinal);
        if (def.Property is { } p)
            names.Add(p);
        if (def.StopProperty is { } stop)
            names.Add(stop);
        if (def.When is { } w)
            Collect(w, names);
        foreach (var t in def.Volume.Concat(def.Pitch).Concat(def.Rate))
        {
            if (t.Input is { } i)
                Collect(i, names);
            if (t.Expression is { } e)
                Collect(e, names);
        }
        return names;
    }

    private static void Collect(FgCondition c, SortedSet<string> names)
    {
        if (c.Var is { } v)
            names.Add(v.TrimStart('-'));
        foreach (var child in c.Children)
            Collect(child, names);
        foreach (var o in c.Operands)
            Collect(o, names);
    }

    private static void Collect(Expr e, SortedSet<string> names)
    {
        if (e.Var is { } v)
            names.Add(v.TrimStart('-'));
        foreach (var a in e.Args)
            Collect(a, names);
        if (e.Interp is { } interp)
            Collect(interp.Input, names);
        if (e.Table?.Axes is { } axes)
        {
            foreach (string a in axes)
                names.Add(a.TrimStart('-'));
        }
    }
}

internal enum TermKind : byte
{
    Constant,
    Input,
    Expression,
    DtPlay,
    DtStop,
}

internal enum TermFunction : byte
{
    Linear,
    Log10,
    Ln,
    Sqrt,
    Inverse,
    Abs,
    Decibel,
}

internal struct CompiledTerm
{
    public TermKind Kind;
    public TermFunction Function;
    public bool Subtract;
    public int Entry;
    public double Factor, Offset, Min, Max;
}

/// <summary>A compiled sound with its source-side and listener-side state.</summary>
internal struct CompiledSound
{
    // Definition.
    public SoundMode Mode;
    public SoundSpace Space;
    public SoundCategory Category;
    public bool Crosses, OnChange, Positional, Poisson;
    public int Priority;
    public int Condition, PropertyVar, StopVar;
    public int VolumeStart, VolumeCount, PitchStart, PitchCount, RateStart, RateCount;
    public int SampleSlot, Table, Column;
    public Vec3d Position, Axis;
    public double ConeInner, ConeOuter, ConeOuterGain;
    public double ReferenceDistance, MaxDistance, Delay, LevelGain, LevelDb, PitchCorrection;
    public double DecorrelationPhase;

    /// <summary>One sample per event: <c>once</c> and <c>repeat</c> (the others loop).</summary>
    public readonly bool OneShot => Mode is SoundMode.Once or SoundMode.Repeat;

    // Source side (FlightGear logic).
    public bool Active, EmitPlaying, Initialised, StopInitialised, StopLatched;
    public double DtPlay, DtStop, Stopping, PreviousValue, PreviousStop, EmitPosition;
    public double EventPhase, NextEvent;
    public ulong Rng;
    public int Starts;
    public long Events;
    public double LastStart;

    /// <summary>The last update time the sound was active (−∞: never): the scene skips what cannot be heard any more.</summary>
    public double LastActiveTime;
    public float Volume, Pitch;

    // Listener side (the scene).
    public int Voice;
    public int HeardStarts;
    public bool HeardOnceDone;
    public double LastRate, LastRateTime;

    // This frame's request for a voice.
    public Sample? WantSample;
    public bool WantNew;
    public byte WantBus;
    public double WantPhase, WantRate, WantRateSlope, WantScore;
    public float WantGainLeft, WantGainRight;
}
