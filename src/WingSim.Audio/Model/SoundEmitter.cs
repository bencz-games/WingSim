using WingSim.Audio.Document;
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
/// <c>delay-sec</c>, the <c>dt_play</c>/<c>dt_stop</c> timers, the volume and pitch products) and appends the result,
/// with the aircraft's pose, to a history of about 20 s. A listener then hears each exterior sound as it was at the
/// retarded time t − r/c (<see cref="SoundScene"/>): an engine run-up heard from a kilometre away arrives three seconds
/// late, with the Doppler shift of the aircraft's velocity at that moment. Interior sounds are heard as they are now.
/// Compilation allocates; <see cref="Update"/> does not.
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

    /// <summary>Compiles a package's sounds on its (frozen) bus.</summary>
    /// <param name="set">The merged sounds.</param>
    /// <param name="bus">The aircraft's bus, frozen.</param>
    /// <param name="bank">Where the sound files are decoded (registered here, preloaded unless cabin-only).</param>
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
        int columns = 0;
        for (int i = 0; i < Sounds.Length; i++)
        {
            Sounds[i].Column = columns++;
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

    /// <summary>The airframe wall.</summary>
    public Dsp.FuselageTransmission Fuselage => Set.Fuselage;

    // ---- compilation --------------------------------------------------------------------------------------------------

    private bool Compile(SoundDefinition def, List<CompiledTerm> terms, out CompiledSound s)
    {
        s = default;
        string path = Path.Combine(Set.Directory, def.File);
        if (!File.Exists(path))
        {
            _diagnostics.Add($"{def.Name}: file '{def.File}' not found");
            return false;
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
        if (def.When is null && def.Property is { } prop)
        {
            if (_bus.TryResolve(prop, out var h))
                s.PropertyVar = h.Index;
            else
                _diagnostics.Add($"{def.Name}: variable '{prop}' is not on the bus");
        }
        s.VolumeStart = terms.Count;
        foreach (var t in def.Volume)
            terms.Add(CompileTerm(t, pitch: false, def.Name));
        s.VolumeCount = terms.Count - s.VolumeStart;
        s.PitchStart = terms.Count;
        foreach (var t in def.Pitch)
            terms.Add(CompileTerm(t, pitch: true, def.Name));
        s.PitchCount = terms.Count - s.PitchStart;
        if (_expressions.Missing.Count != missingBefore || (def.Property is not null && def.When is null && s.PropertyVar < 0))
        {
            if (_expressions.Missing.Count != missingBefore)
                _diagnostics.Add($"{def.Name}: reads variables nobody registered ({string.Join(", ", _expressions.Missing.Skip(missingBefore))})");
            terms.RemoveRange(termStart, terms.Count - termStart);
            return false;
        }
        s.SampleSlot = _bank.Register(path);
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
            if (Set.DirectivityTables.TryGetValue(table, out var rows))
                s.Table = AddTable(rows);
            else
                _diagnostics.Add($"{def.Name}: directivity table '{table}' not defined (ignored)");
        }
        s.ReferenceDistance = Math.Max(0.01, def.ReferenceDistance);
        s.MaxDistance = def.MaxDistance > 0 ? def.MaxDistance : double.MaxValue;
        s.Delay = def.DelaySeconds;
        s.LevelGain = Math.Pow(10, def.GainDb / 20);
        s.LevelDb = def.LevelDb ?? double.NaN;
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
                _ => TermFunction.Linear,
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
                _ => TermKind.Constant,
            };
        }
        return c;
    }

    private readonly List<double[][]> _tables = [];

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
                continue;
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
                SampleSlot = _bank.Register(path),
                Positional = true,
                Position = new Vec3d(c[0], c[1], c[2]),
                ConeInner = 360,
                ConeOuter = 360,
                Table = -1,
                ReferenceDistance = 0.5,
                MaxDistance = 30,
                LevelGain = gain,
                LevelDb = double.NaN,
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
            UpdateSound(ref sounds[i], time, dt);
        Record(time, in pose);
    }

    private void UpdateSound(ref CompiledSound s, double time, double dt)
    {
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

        if (s.OnChange)
        {
            // A click per change: restart the one-shot, never cut it.
            if (condition)
            {
                s.Starts++;
                s.LastStart = time;
                s.Active = true;
                s.EmitPosition = 0;
                s.EmitPlaying = true;
            }
            AdvanceOnce(ref s, dt);
            s.Volume = (float)Volume(ref s);
            s.Pitch = (float)Pitch(ref s);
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
        s.Pitch = (float)Pitch(ref s);
        if (s.Mode == SoundMode.Once)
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
        s.EmitPosition += dt * Math.Max(0, s.Pitch) * sample.SampleRate;
        if (s.EmitPosition >= sample.Frames)
            s.EmitPlaying = false;
    }

    private double Volume(ref CompiledSound s)
    {
        double volume = 1, offsets = 0;
        bool expression = false;
        for (int i = s.VolumeStart; i < s.VolumeStart + s.VolumeCount; i++)
        {
            ref readonly var t = ref _terms[i];
            double v = 1;
            switch (t.Kind)
            {
                case TermKind.Expression:
                    double e = _expressions.Evaluate(t.Entry);
                    if (e >= 0)
                        volume *= e;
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
                    volume *= v;
            }
            else if (v >= 0)
            {
                offsets += t.Offset;
                volume *= v;
            }
        }
        return Math.Min(1.0, offsets + volume);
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
        _ => v,
    };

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
            _rowVolume[o + i] = s.Volume;
            _rowPitch[o + i] = s.Pitch;
            _rowStarts[o + i] = s.Starts;
            _rowStartTime[o + i] = s.LastStart;
            _rowActive[o + i] = s.Active;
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

    /// <summary>A sound's record at a located time.</summary>
    internal void SoundAt(int sound, int older, int newer, double f, double time,
        out float volume, out float pitch, out int starts, out double startTime, out bool active)
    {
        int a = older * _columns + sound, b = newer * _columns + sound;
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

    /// <summary>Forgets the history and the sound states (a new flight; time restarts).</summary>
    public void Reset()
    {
        _rows = 0;
        _head = -1;
        for (int i = 0; i < Sounds.Length; i++)
        {
            ref var s = ref Sounds[i];
            s.Active = s.EmitPlaying = s.Initialised = false;
            s.DtPlay = s.DtStop = s.Stopping = 0;
        }
    }

    /// <summary>The bus variables a sound definition reads (its condition, trigger and terms).</summary>
    /// <param name="def">The definition.</param>
    /// <returns>Variable names, without negation signs.</returns>
    public static IEnumerable<string> VariablesRead(SoundDefinition def)
    {
        ArgumentNullException.ThrowIfNull(def);
        var names = new SortedSet<string>(StringComparer.Ordinal);
        if (def.Property is { } p)
            names.Add(p);
        if (def.When is { } w)
            Collect(w, names);
        foreach (var t in def.Volume.Concat(def.Pitch))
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
    public bool Crosses, OnChange, Positional;
    public int Priority;
    public int Condition, PropertyVar;
    public int VolumeStart, VolumeCount, PitchStart, PitchCount;
    public int SampleSlot, Table, Column;
    public Vec3d Position, Axis;
    public double ConeInner, ConeOuter, ConeOuterGain;
    public double ReferenceDistance, MaxDistance, Delay, LevelGain, LevelDb;
    public double DecorrelationPhase;

    // Source side (FlightGear logic).
    public bool Active, EmitPlaying, Initialised;
    public double DtPlay, DtStop, Stopping, PreviousValue, EmitPosition;
    public int Starts;
    public double LastStart;
    public float Volume, Pitch;

    // Listener side (the scene).
    public int Voice;
    public int HeardStarts;
    public bool HeardOnceDone;

    // This frame's request for a voice.
    public Sample? WantSample;
    public bool WantNew;
    public byte WantBus;
    public double WantPhase, WantRate, WantScore;
    public float WantGainLeft, WantGainRight;
}
