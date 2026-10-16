using WingSim.Sdk.Variables;
using WingSim.Systems.Document;

namespace WingSim.Systems.Runtime;

/// <summary>Options of a <see cref="SystemGraph"/>.</summary>
public sealed class SystemGraphOptions
{
    /// <summary>Rate of <see cref="SystemGraph.Step"/>, Hz (the simulation's fixed step: 240).</summary>
    public double StepHz { get; set; } = 240;

    /// <summary>Seed of the random sources (sensor noise, <c>random</c>/<c>urandom</c>): the same seed gives the same draws.</summary>
    public ulong Seed { get; set; } = 0x5EED_A320_0000_0001UL;

    /// <summary>Owner label prefix of the variables the graph registers.</summary>
    public string OwnerPrefix { get; set; } = "systems:";
}

/// <summary>Counts of a compiled graph (for reports and the performance log).</summary>
/// <param name="Documents">Systems files.</param>
/// <param name="Channels">Channels.</param>
/// <param name="Blocks">Blocks.</param>
/// <param name="CodeLength">Expression bytecode length, ints.</param>
/// <param name="Outputs">Variables the graph registered as its outputs.</param>
/// <param name="Pending">Pending inputs registered with their declared value.</param>
/// <param name="EventDriven">Deterministic blocks evaluated only when their inputs change or their state still moves.</param>
public readonly record struct SystemGraphStatistics(int Documents, int Channels, int Blocks, int CodeLength, int Outputs, int Pending, int EventDriven);

/// <summary>
/// The runtime of data-defined systems (research 14 A2 §3.2): executes the blocks of a package's <c>systems/*.json</c>
/// on the variable bus at the fixed step, with JSBSim's discretisation and FlightGear's rule semantics reproduced
/// operation by operation (validated against JSBSim traces in <c>A320ImportValidationTests</c>).
/// <para>
/// Life cycle, inside <c>AircraftInstance.Create</c>: <see cref="Register"/> (the outputs, before the scripts load, so
/// scripts can read them) → scripts load → <see cref="Bind"/> (resolves every input; registers the interface's pending
/// inputs nobody else produced; an input with no producer is an error listing all of them) → bus frozen →
/// <see cref="Initialize"/> → <see cref="Step"/> at every fixed step, before the scripts.
/// </para>
/// <para>
/// Rates: a JSBSim channel with <c>execrate</c> r in a file written for <see cref="SystemDocument.BaseRateHz"/> runs
/// every <c>round(StepHz / BaseRateHz) · r</c> steps with <c>dt = r / BaseRateHz</c>, phased like
/// <c>FGFCSChannel::Execute</c> (all channels run once in <see cref="Initialize"/>, the JSBSim initial-condition pass,
/// then on the r-th frame). FlightGear rules run every frame of their file's base rate (60 Hz by default; FlightGear
/// runs them per rendered frame) and honour <c>update-interval-secs</c> by accumulating time like
/// <c>SGSubsystemGroup</c>.
/// </para>
/// Allocation-free after <see cref="Bind"/>; the blocks are structs in one array, the expressions bytecode.
/// </summary>
public sealed partial class SystemGraph
{
    private readonly IReadOnlyList<SystemDocument> _documents;
    private readonly SystemInterfaceDocument _interface;
    private readonly SystemGraphOptions _options;
    private readonly Dictionary<string, double> _declaredInitial = new(StringComparer.Ordinal);
    private readonly List<(int Index, double Initial)> _owned = [];
    private VariableBus? _bus;
    private double[] _v = [];
    private bool _bound, _initialised;

    // Compiled program.
    private readonly ExpressionProgram _program = new();
    private Block[] _blocks = [];
    private ChannelRun[] _channels = [];
    private DocumentRun[] _docs = [];
    private int[] _outs = [];
    private int[] _inVar = [];
    private double[] _inSign = [];
    private int[] _pVar = [];
    private double[] _pSign = [];
    private double[] _pConst = [];
    private double[] _state = [];
    private double[] _stateInitial = [];
    private ulong[] _rng = [];
    private ulong[] _rngInitial = [];
    private SideData _side = new();
    private SwitchData[] _switches = [];
    private CompiledTable[] _tables = [];
    private FgRuleData[] _rules = [];
    private (int Target, int Source, double Scale, double Offset)[] _inputs = [];
    private (int Target, int Source, double Scale, double Offset)[] _exports = [];
    private int _channelDtVar = -1, _simTimeVar = -1, _simDtVar = -1;

    // Event-driven evaluation of the deterministic blocks (FECHA 2.4). A memoised block is evaluated when a variable it
    // reads changed since its last evaluation (dirty) or when that evaluation moved its state or its outputs (not yet at a
    // fixed point); otherwise running it would rewrite the same bits. A change is caught where it happens: every graph
    // write (Store) marks the readers of the variable it changes, and the variables the graph reads but never writes (the
    // physics, the scripts, the cockpit) are compared with their last bits once per step.
    private int[] _memoWriteFirst = [], _memoWriteCount = [], _memoWrites = [];
    private long[] _memoWriteBits = [], _memoStateBits = [];
    private int[] _memoStateFirst = [], _memoStateCount = [], _memoStateSlot = [];
    private bool[] _memoFixed = [], _dirty = [];
    private int[] _readersFirst = [], _readers = [];
    private int[] _watch = [];
    private long[] _watchBits = [];

    // Source node types of the graph's variables by bus index (interface "types"); empty: all doubles.
    private byte[] _types = [];
    private double _simTime;

    /// <summary>Creates a graph from documents (not yet registered on a bus).</summary>
    /// <param name="documents">Systems files in execution order.</param>
    /// <param name="interfaceDocument">The package's interface (null: none).</param>
    /// <param name="options">Options (null: defaults).</param>
    public SystemGraph(IReadOnlyList<SystemDocument> documents, SystemInterfaceDocument? interfaceDocument = null, SystemGraphOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(documents);
        _documents = documents;
        _interface = interfaceDocument ?? new SystemInterfaceDocument();
        _options = options ?? new SystemGraphOptions();
        foreach (var doc in documents)
        {
            if (!string.Equals(doc.Schema, SystemDocument.SchemaId, StringComparison.Ordinal))
                throw new InvalidDataException($"{doc.Name}: schema '{doc.Schema}', expected '{SystemDocument.SchemaId}'.");
        }
    }

    /// <summary>Loads documents and an optional interface from files.</summary>
    /// <param name="files">Systems files in execution order.</param>
    /// <param name="interfacePath">Interface file, or null.</param>
    /// <param name="options">Options.</param>
    /// <returns>The graph.</returns>
    public static SystemGraph Load(IEnumerable<string> files, string? interfacePath = null, SystemGraphOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(files);
        var docs = files.Select(SystemJson.ReadDocument).ToList();
        var iface = interfacePath is null ? null : SystemJson.ReadInterface(interfacePath);
        return new SystemGraph(docs, iface, options);
    }

    /// <summary>The documents.</summary>
    public IReadOnlyList<SystemDocument> Documents => _documents;

    /// <summary>The interface.</summary>
    public SystemInterfaceDocument Interface => _interface;

    /// <summary>Sizes of the compiled graph (after <see cref="Bind"/>).</summary>
    public SystemGraphStatistics Statistics { get; private set; }

    /// <summary>Simulated time since <see cref="Initialize"/>, s.</summary>
    public double Time => _simTime;

    /// <summary>
    /// Registers the graph's outputs, declared properties and interface input mirrors on the bus (before the scripts
    /// load). Initial values: the declared one (a <c>&lt;property value=…&gt;</c> or FlightGear's initial value), else 0.
    /// </summary>
    /// <param name="bus">The aircraft's bus (not frozen).</param>
    public void Register(VariableBus bus)
    {
        ArgumentNullException.ThrowIfNull(bus);
        if (_bus is not null)
            throw new InvalidOperationException("The graph is already registered.");
        _bus = bus;
        foreach (var doc in _documents)
            foreach (var p in doc.Properties)
                _declaredInitial[p.Name] = p.Initial;
        // One component, one signal: JSBSim's SetOutput writes the component's value to every output, so an output with
        // no declared value starts at the value declared for another output of the same component. Otherwise a reset
        // (a new flight) would leave them apart: the A320's battery is declared at 80 % (percent-calc) while its output
        // percent, which the battery voltage reads, went back to 0 %, and the voltage law diverges from 0 % to NaN as soon
        // as the battery supplies.
        foreach (var doc in _documents)
            foreach (var ch in doc.Channels)
                foreach (var b in ch.Blocks)
                {
                    string? declared = BlockOutputs(b).FirstOrDefault(_declaredInitial.ContainsKey);
                    if (declared is null)
                        continue;
                    double value = _declaredInitial[declared];
                    foreach (string o in BlockOutputs(b))
                        _declaredInitial.TryAdd(o, value);
                }
        // One producer per variable: a graph output (or an interface mirror) that lands on a variable another producer
        // registered first (a flight model component, the package, the cockpit) would overwrite it every step. The
        // FlightGear A320's ignition wrote its own engine state into /engines/engine[n]/state, whose mechanical bus name
        // is the turbofan's engines.N.state. The importer renames such properties (tools/fgimport, ImportContext); a
        // graph that still collides is refused with every collision listed.
        var collisions = new SortedSet<string>(StringComparer.Ordinal);
        void Check(string name, string owner)
        {
            if (bus.TryResolve(name, out var h) && bus.Variables[h.Index].Owner is { Length: > 0 } existing
                && !existing.StartsWith(_options.OwnerPrefix, StringComparison.Ordinal))
                collisions.Add($"{name} (written by {owner}, produced by {existing})");
        }
        foreach (var doc in _documents)
        {
            string owner = _options.OwnerPrefix + doc.Name;
            foreach (var p in doc.Properties)
                Check(p.Name, owner);
            foreach (var ch in doc.Channels)
                foreach (var b in ch.Blocks)
                    foreach (string o in BlockOutputs(b))
                        Check(o, owner);
        }
        foreach (var input in _interface.Inputs)
            Check(input.Var, _options.OwnerPrefix + "interface");
        if (collisions.Count > 0)
            throw new InvalidDataException("graph outputs collide with variables of other producers: " + string.Join("; ", collisions));

        foreach (var doc in _documents)
        {
            string owner = _options.OwnerPrefix + doc.Name;
            foreach (var p in doc.Properties)
                Own(bus, p.Name, owner);
            foreach (var ch in doc.Channels)
                foreach (var b in ch.Blocks)
                    foreach (string o in BlockOutputs(b))
                        Own(bus, o, owner);
        }
        foreach (var input in _interface.Inputs)
            Own(bus, input.Var, _options.OwnerPrefix + "interface", input.Unit);
    }

    private void Own(VariableBus bus, string name, string owner, string? unit = null)
    {
        bool existed = bus.TryResolve(name, out _);
        double initial = _declaredInitial.GetValueOrDefault(name);
        var h = bus.Register(name, unit ?? Naming.FgPropertyPath.UnitOf(name), initial, owner);
        if (!existed)
            _owned.Add((h.Index, initial));
    }

    /// <summary>
    /// Resolves every variable and compiles the graph (after the scripts loaded, before the bus freezes). Pending inputs
    /// of the interface that no producer registered are registered with their declared value. Any other input without
    /// a producer is an error that lists them all.
    /// </summary>
    public void Bind()
    {
        var bus = _bus ?? throw new InvalidOperationException("Register the graph on a bus first.");
        if (_bound)
            throw new InvalidOperationException("The graph is already bound.");
        int pending = 0;
        foreach (var p in _interface.Pending)
        {
            if (bus.TryResolve(p.Var, out _))
                continue;
            var h = bus.Register(p.Var, Naming.FgPropertyPath.UnitOf(p.Var), p.Initial, _options.OwnerPrefix + "pending:" + p.Writer);
            _owned.Add((h.Index, p.Initial));
            pending++;
        }
        Compile(bus);
        _bound = true;
        Statistics = new SystemGraphStatistics(_documents.Count, _channels.Length, _blocks.Length, _program.CodeLength, _owned.Count - pending, pending, _memoFixed.Length);
    }

    /// <summary>
    /// Puts every block at its initial state and runs the initial-condition pass (JSBSim's <c>RunIC</c>: every channel
    /// once, with <c>simulation/channel-dt</c> = 0). The graph's variables keep their current values; see <see cref="Reset"/>.
    /// </summary>
    public void Initialize()
    {
        var bus = RequireBound();
        // Blocks index the frozen storage directly (one array load per access).
        _v = bus.FrozenStorage;
        Array.Copy(_stateInitial, _state, _state.Length);
        Array.Copy(_rngInitial, _rng, _rng.Length);
        // Every memoised block runs in the initial-condition pass; its baseline is the state and outputs it starts from.
        Array.Fill(_dirty, true);
        for (int m = 0; m < _memoFixed.Length; m++)
            Baseline(m);
        for (int k = 0; k < _watch.Length; k++)
            _watchBits[k] = BitConverter.DoubleToInt64Bits(_v[_watch[k]]);
        foreach (var rule in _rules)
            Array.Clear(rule.Buffer);   // moving-average queues (a new flight; the coherent-noise table is redrawn on enable)
        _program.ResetRandom();
        _simTime = 0;
        for (int d = 0; d < _docs.Length; d++)
        {
            ref var doc = ref _docs[d];
            doc.StepCounter = 0;
            for (int c = doc.FirstChannel; c < doc.FirstChannel + doc.ChannelCount; c++)
                _channels[c].Counter = _channels[c].Execrate;
        }
        if (_simDtVar >= 0)
            Store(_simDtVar, 0);
        if (_simTimeVar >= 0)
            Store(_simTimeVar, 0);
        ApplyInputs(bus);
        // FGFDMExec::RunIC runs the models twice with the integration suspended (Initialize → Run, then Run).
        for (int pass = 0; pass < 2; pass++)
        {
            for (int d = 0; d < _docs.Length; d++)
            {
                if (_docs[d].IsRules)
                    continue;
                for (int c = _docs[d].FirstChannel; c < _docs[d].FirstChannel + _docs[d].ChannelCount; c++)
                {
                    ref var ch = ref _channels[c];
                    if (ch.Enable >= 0 && _v[ch.Enable] == 0)
                        continue;
                    if (_channelDtVar >= 0)
                        Store(_channelDtVar, 0);
                    RunChannel(bus, ref ch);
                }
            }
        }
        if (_channelDtVar >= 0)
            Store(_channelDtVar, 0);
        ApplyExports(bus);
        _initialised = true;
    }

    /// <summary>Puts the graph's variables back to their initial values, then <see cref="Initialize"/> (a new flight).</summary>
    public void Reset()
    {
        var bus = RequireBound();
        foreach (var (index, initial) in _owned)
            bus[new VarHandle(index)] = initial;
        Initialize();
    }

    /// <summary>One fixed step: interface inputs, the channels and rules whose period ends now, interface exports. Allocation-free.</summary>
    /// <param name="dt">The step, s (1 / <see cref="SystemGraphOptions.StepHz"/>).</param>
    public void Step(double dt)
    {
        var bus = RequireBound();
        if (!_initialised)
            Initialize();
        _simTime += dt;
        ApplyInputs(bus);
        // What the rest of the aircraft wrote since the last step.
        for (int k = 0; k < _watch.Length; k++)
        {
            long bits = BitConverter.DoubleToInt64Bits(_v[_watch[k]]);
            if (bits != _watchBits[k])
            {
                _watchBits[k] = bits;
                MarkReaders(_watch[k]);
            }
        }
        for (int d = 0; d < _docs.Length; d++)
        {
            ref var doc = ref _docs[d];
            if (++doc.StepCounter < doc.StepsPerBaseFrame)
                continue;
            doc.StepCounter = 0;
            if (_simDtVar >= 0)
                Store(_simDtVar, doc.BaseDt);
            if (_simTimeVar >= 0)
                Store(_simTimeVar, _simTime);
            for (int c = doc.FirstChannel; c < doc.FirstChannel + doc.ChannelCount; c++)
            {
                ref var ch = ref _channels[c];
                if (doc.IsRules)
                {
                    RunRules(bus, ref ch, doc.BaseDt);
                    continue;
                }
                if (ch.Enable >= 0 && _v[ch.Enable] == 0)
                    continue;
                // FGFCSChannel::Execute: the counter wraps at the rate, then counts this frame.
                if (ch.Counter >= ch.Execrate)
                    ch.Counter = 0;
                ++ch.Counter;
                if (ch.Counter < ch.Execrate)
                    continue;
                if (_channelDtVar >= 0)
                    Store(_channelDtVar, ch.Dt);
                RunChannel(bus, ref ch);
            }
            if (_channelDtVar >= 0)
                Store(_channelDtVar, doc.BaseDt);
        }
        ApplyExports(bus);
    }

    private VariableBus RequireBound() =>
        _bound && _bus is not null ? _bus : throw new InvalidOperationException("Bind the graph first.");

    private void ApplyInputs(VariableBus bus)
    {
        foreach (var (target, source, scale, offset) in _inputs)
            Store(target, _v[source] * scale + offset);
    }

    private const byte TypeDouble = 0, TypeInt = 1, TypeLong = 2, TypeBool = 3;

    /// <summary>
    /// A write into a graph variable, converted as <c>SGPropertyNode::setDoubleValue</c> converts it for the source node's
    /// type (interface <c>types</c>): an int or long node keeps <c>int(value)</c>/<c>long(value)</c> (toward zero), a bool
    /// node 0 or 1; a double is stored as is.
    /// </summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    private void Store(int variable, double value)
    {
        byte type = variable < _types.Length ? _types[variable] : TypeDouble;
        if (type != TypeDouble)
            value = Coerce(type, value);
        if (BitConverter.DoubleToInt64Bits(value) != BitConverter.DoubleToInt64Bits(_v[variable]))
        {
            _v[variable] = value;
            MarkReaders(variable);
        }
    }

    /// <summary>The memoised blocks that read <paramref name="variable"/> must run again.</summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    private void MarkReaders(int variable)
    {
        if ((uint)variable >= (uint)(_readersFirst.Length - 1))
            return;
        for (int k = _readersFirst[variable]; k < _readersFirst[variable + 1]; k++)
            _dirty[_readers[k]] = true;
    }

    /// <summary>The conversions of SimGear's <c>setDoubleValue</c> (C++ casts: toward zero; .NET's saturate where C++ is undefined).</summary>
    internal static double Coerce(byte type, double value) => type switch
    {
        TypeInt => (int)value,
        TypeLong => (long)value,
        TypeBool => value == 0.0 ? 0.0 : 1.0,
        _ => value,
    };

    private void ApplyExports(VariableBus bus)
    {
        foreach (var (target, source, scale, offset) in _exports)
            _v[target] = _v[source] * scale + offset;
    }

    private void RunChannel(VariableBus bus, ref ChannelRun ch)
    {
        for (int i = ch.FirstBlock; i < ch.FirstBlock + ch.BlockCount; i++)
        {
            ref var block = ref _blocks[i];
            int m = block.Memo;
            if (m < 0)
            {
                RunJsbsim(bus, ref block);
                continue;
            }
            if (!_dirty[m] && _memoFixed[m])
                continue;
            _dirty[m] = false;
            RunJsbsim(bus, ref block);
            Remember(m);
        }
    }

    /// <summary>
    /// After a memoised block's evaluation: whether it left its state and its outputs as it found them (a fixed point: a
    /// converged lag, an actuator at its command, a latch held, a switch whose inputs did not move). A block at a fixed
    /// point whose inputs do not change would rewrite the same bits, so it is skipped until a reader mark. Its state and
    /// outputs change only through its own evaluation (one producer per variable), so the bits recorded here are the ones
    /// its next evaluation starts from.
    /// </summary>
    private void Remember(int m)
    {
        bool fixedPoint = true;
        int first = _memoWriteFirst[m], end = first + _memoWriteCount[m];
        for (int k = first; k < end; k++)
        {
            long bits = BitConverter.DoubleToInt64Bits(_v[_memoWrites[k]]);
            if (bits != _memoWriteBits[k])
            {
                _memoWriteBits[k] = bits;
                fixedPoint = false;
            }
        }
        int sFirst = _memoStateFirst[m], sEnd = sFirst + _memoStateCount[m], slot = _memoStateSlot[m] - sFirst;
        for (int k = sFirst; k < sEnd; k++)
        {
            long bits = BitConverter.DoubleToInt64Bits(_state[slot + k]);
            if (bits != _memoStateBits[k])
            {
                _memoStateBits[k] = bits;
                fixedPoint = false;
            }
        }
        _memoFixed[m] = fixedPoint;
    }

    /// <summary>Records a memoised block's current state and outputs as the bits its first evaluation starts from.</summary>
    private void Baseline(int m)
    {
        int first = _memoWriteFirst[m], end = first + _memoWriteCount[m];
        for (int k = first; k < end; k++)
            _memoWriteBits[k] = BitConverter.DoubleToInt64Bits(_v[_memoWrites[k]]);
        int sFirst = _memoStateFirst[m], sEnd = sFirst + _memoStateCount[m], slot = _memoStateSlot[m] - sFirst;
        for (int k = sFirst; k < sEnd; k++)
            _memoStateBits[k] = BitConverter.DoubleToInt64Bits(_state[slot + k]);
        _memoFixed[m] = false;
    }

    /// <summary>Every variable a block writes (outputs, distributor targets, quantisation counts, digital outputs).</summary>
    internal static IEnumerable<string> BlockOutputs(BlockSpec b)
    {
        if (b.Out is { } outs)
            foreach (string o in outs)
                yield return o;
        if (b.Quantization?.Out is { } q)
            yield return q;
        if (b.DigitalOutputs is { } digital)
            foreach (var d in digital)
                yield return d.Var;
        if (b.Cases is { } cases)
            foreach (var c in cases)
                foreach (var a in c.Assign)
                    yield return a.Var;
    }

    // ---- compiled data ----------------------------------------------------------------------------------------------

    private struct DocumentRun
    {
        public bool IsRules;
        public int StepsPerBaseFrame;
        public int StepCounter;
        public double BaseDt;
        public int FirstChannel;
        public int ChannelCount;
    }

    private struct ChannelRun
    {
        public int FirstBlock;
        public int BlockCount;
        public int Execrate;
        public int Counter;
        public int Enable;
        public double Dt;
    }

    private enum BlockKind
    {
        Switch,
        Function,
        PureGain,
        ScheduledGain,
        AeroScale,
        Summer,
        Deadband,
        Lag,
        LeadLag,
        Washout,
        SecondOrder,
        Pid,
        Actuator,
        Sensor,
        Kinematic,
        Angle,
        Distributor,
        WaypointHeading,
        WaypointDistance,
        Accelerometer,
        Gyro,
        Magnetometer,
        LinearActuator,
        FgFilter,
        FgFlipFlop,
        FgLogic,
        FgPid,
        FgPiSimple,
        FgPredict,
    }

    /// <summary>One compiled block. Indices point into the graph's shared arrays; unused fields are -1 or 0.</summary>
    private struct Block
    {
        public BlockKind Kind;
        public int Sub;          // subtype (filter shape, integrator rule, flip-flop type…)
        public int Out;          // first output in _outs
        public int OutCount;
        public int In;           // first input in _inVar/_inSign
        public int InCount;
        public int P;            // first parameter slot
        public int S;            // first state slot
        public int Aux;          // index into the side data of the kind
        public int ClipMin;      // parameter slot of the lower clip (upper = +1), -1 = none
        public bool ClipCyclic;
        public int Delay;        // transport delay, frames (0 = none)
        public int DelayAt;      // state slot of the delay index (buffer follows)
        public int Failure;      // failure variable, -1 = none
        public int Rng;          // random state slot, -1 = none
        public int Flags;
        public int A1, A2;       // extra variables (PID trigger and pvdot; sensor bits and quantised output)
        public double A1Sign, A2Sign;
        public double Dt;        // the block's time step (channel dt)
        public int Memo;         // memo slot of a pure block, -1 = always evaluated
    }

    /// <summary>Per-kind data that does not fit the block struct (allocated at bind, read-only after).</summary>
    private sealed class SideData
    {
        public readonly List<SwitchData> Switches = [];
        public readonly List<double[]> Detents = [];
        public readonly List<double[]> Times = [];
        public readonly List<DistributorData> Distributors = [];
        public readonly List<double[]> Matrices = [];
        public readonly List<FgRuleData> Rules = [];
        public readonly List<Core.Mathematics.LookupTable2D> Tables2 = [];
        public readonly List<Core.Mathematics.LookupTableNd> TablesNd = [];
        public readonly List<CompiledTable> Tables = [];
    }

    private sealed class SwitchData
    {
        public int DefaultSlot = -1;
        public int[] Conditions = [];
        public int[] Values = [];
    }

    private sealed class DistributorData
    {
        public bool Exclusive;
        public int[] Tests = [];        // condition entry, -1 = always
        public int[][] Targets = [];
        public int[][] Values = [];     // parameter slots
    }
}
