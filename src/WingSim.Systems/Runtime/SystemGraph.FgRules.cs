using WingSim.Sdk.Variables;
using WingSim.Systems.Document;

namespace WingSim.Systems.Runtime;

/// <summary>
/// FlightGear's property rules (<c>flightgear/src/Autopilot</c>: <c>digitalfilter.cxx</c>, <c>flipflop.cxx</c>,
/// <c>logic.cxx</c>, <c>pidcontroller.cxx</c>, <c>pisimplecontroller.cxx</c>, <c>predictor.cxx</c>, with SimGear's
/// <c>inputvalue.cxx</c> and <c>condition.cxx</c>), re-implemented from their source (GPL; read, not copied): the enable
/// and first-update logic of <c>Component::update</c>, the value lists (first enabled entry, else the list's default),
/// the output clamp of <c>AnalogComponent</c> (period, then max, then min; a lone max also clamps at a min of 0, as
/// FlightGear does) and each filter's discrete law.
/// </summary>
public sealed partial class SystemGraph
{
    private const int FilterGain = 0, FilterExponential = 1, FilterDoubleExponential = 2, FilterMovingAverage = 3, FilterNoiseSpike = 4,
        FilterRateLimit = 5, FilterReciprocal = 6, FilterDerivative = 7, FilterHighPass = 8, FilterLeadLag = 9, FilterIntegrator = 10,
        FilterDampedOscillation = 11, FilterCoherentNoise = 12;

    private const int FlipRS = 0, FlipSR = 1, FlipJK = 2, FlipD = 3, FlipT = 4, FlipMonostable = 5;

    private const int InitInput = 0, InitOutput = 1, InitNone = 2;

    private FgValueSlot[] _values = [];

    /// <summary>DBL_MIN, SimGear's <c>SGLimitsd::min()</c> (the smallest normal double).</summary>
    private const double DoubleMin = 2.2250738585072014e-308;

    /// <summary>A compiled FlightGear value (<c>simgear::Value</c>).</summary>
    private struct FgValueSlot
    {
        public int Condition;   // entry, -1 = always enabled
        public int Var;         // -1 = none
        public int Expression;  // -1 = none
        public double Constant;
        public int Scale, Offset, Min, Max, PeriodMin, PeriodMax; // value slots, -1 = none
        public bool Abs;
    }

    /// <summary>A FlightGear value list: the first enabled entry, else the default.</summary>
    private readonly record struct FgList(int[] Items, double Default)
    {
        public static readonly FgList Empty0 = new([], 0.0);
    }

    private sealed class FgRuleData
    {
        public int EnableCondition = -1;
        public int EnableVar = -1;
        public double? EnableValue;
        public double Interval;
        public bool FeedbackIfDisabled;
        public int InitializeTo;
        public FgList Input = FgList.Empty0, Reference = FgList.Empty0, Min = FgList.Empty0, Max = FgList.Empty0;
        public int PeriodMin = -1, PeriodMax = -1;
        public FgList P1 = FgList.Empty0, P2 = FgList.Empty0, P3 = FgList.Empty0, P4 = FgList.Empty0;
        public double Alpha = 0.1, Beta = 1.0, Gamma, DesiredTs;
        public int StartupIts;
        public bool StartupCurrent, Absolute;
        public int[] Outputs = [];
        public int ClockCondition = -1, SetCondition = -1, ResetCondition = -1, JCondition = -1, KCondition = -1, DCondition = -1;
        public int LogicInput = -1;
        public readonly List<int> ConditionsInOrder = [];
        public int[] DigitalVars = [];
        public bool[] DigitalInverted = [];
        public bool Inverted;
        public double[] Buffer = [];
    }

    // FlightGear rule state: wasEnabled, elapsed, then the kind's own.
    private const int REnabled = 0, RElapsed = 1, RState = 2;

    private Block CompileRule(Builder b, BlockSpec spec, double dt)
    {
        var data = new FgRuleData
        {
            Interval = spec.Interval ?? 0,
            FeedbackIfDisabled = spec.FeedbackIfDisabled == true,
            InitializeTo = spec.InitializeTo switch { "output" => InitOutput, "none" => InitNone, _ => InitInput },
            Inverted = spec.Inverted == true,
        };
        if (spec.Enable is { } enable)
        {
            if (enable.Condition is { } c)
                data.EnableCondition = b.CompileFgCondition(c);
            else if (enable.Var is { } v)
                data.EnableVar = b.ResolveUnsigned(v);
            data.EnableValue = enable.Value;
        }
        data.Input = List(b, spec.Inputs, 0.0);
        data.Reference = List(b, spec.Reference, 0.0);
        data.Min = List(b, spec.Min, 0.0);
        data.Max = List(b, spec.Max, 0.0);
        if (spec.Period is { } period)
        {
            data.PeriodMin = Value(b, period.Min);
            data.PeriodMax = Value(b, period.Max);
        }
        data.Outputs = [.. (spec.Out ?? []).Select(b.ResolveUnsigned)];
        var p = spec.Params ?? [];
        var k = spec.Constants ?? [];
        FgList Param(string name, double fallback) => List(b, p.GetValueOrDefault(name), fallback);

        var block = new Block { ClipMin = -1, Failure = -1, Rng = -1, Dt = dt, Aux = b.Side.Rules.Count, A1 = -1, A2 = -1 };
        int state;
        switch (spec.Op)
        {
            case "fg_filter":
                block.Kind = BlockKind.FgFilter;
                block.Sub = spec.Type switch
                {
                    "gain" => FilterGain,
                    "exponential" => FilterExponential,
                    "double-exponential" => FilterDoubleExponential,
                    "moving-average" => FilterMovingAverage,
                    "noise-spike" => FilterNoiseSpike,
                    "rate-limit" => FilterRateLimit,
                    "reciprocal" => FilterReciprocal,
                    "derivative" => FilterDerivative,
                    "high-pass" => FilterHighPass,
                    "lead-lag" => FilterLeadLag,
                    "integrator" => FilterIntegrator,
                    "damped-oscillation" => FilterDampedOscillation,
                    "coherent-noise" => FilterCoherentNoise,
                    _ => throw new InvalidDataException($"{b.Context}: unknown filter type '{spec.Type}'."),
                };
                switch (block.Sub)
                {
                    case FilterGain or FilterReciprocal:
                        data.P1 = Param("gain", 1.0);
                        break;
                    case FilterExponential or FilterDoubleExponential or FilterDerivative or FilterHighPass:
                        data.P1 = Param("gain", 1.0);
                        data.P2 = Param("filter-time", 0.0);
                        break;
                    case FilterMovingAverage:
                    {
                        data.P1 = Param("samples", 0.0);
                        // The queue lives in a fixed buffer: as long as the longest constant length, or 1024 for a variable one.
                        int capacity = 1024;
                        if (p.GetValueOrDefault("samples") is [{ IsPlainConstant: true } only])
                            capacity = Math.Max(1, (int)only.Value);
                        data.Buffer = new double[capacity];
                        break;
                    }
                    case FilterNoiseSpike:
                        data.P1 = Param("max-rate-of-change", 0.0);
                        break;
                    case FilterRateLimit:
                        data.P1 = Param("max-rate-of-change", 0.0);
                        data.P2 = Param("min-rate-of-change", 0.0);
                        break;
                    case FilterIntegrator:
                        data.P1 = Param("gain", 1.0);
                        data.P2 = Param("u_min", 0.0);
                        data.P3 = Param("u_max", 0.0);
                        break;
                    case FilterDampedOscillation:
                        data.P1 = Param("gain", 1.0);
                        data.P2 = Param("a", 0.0);
                        data.P3 = Param("b", 0.0);
                        data.P4 = Param("c", 0.0);
                        break;
                    case FilterLeadLag:
                        data.P1 = Param("gain", 1.0);
                        data.P2 = Param("filter-time-a", 0.0);
                        data.P3 = Param("filter-time-b", 0.0);
                        break;
                    case FilterCoherentNoise:
                        data.P1 = Param("amplitude", 1.0);
                        data.Absolute = k.GetValueOrDefault("absolute") != 0;
                        data.Buffer = new double[(int)k.GetValueOrDefault("discrete-resolution", 1024) + 1];
                        block.Rng = b.AllocRng();
                        break;
                }
                state = 4;
                break;
            case "fg_flipflop":
                block.Kind = BlockKind.FgFlipFlop;
                block.Sub = spec.Type switch
                {
                    "RS" => FlipRS,
                    "SR" => FlipSR,
                    "JK" => FlipJK,
                    "D" => FlipD,
                    "T" => FlipT,
                    "monostable" => FlipMonostable,
                    _ => throw new InvalidDataException($"{b.Context}: unknown flip-flop type '{spec.Type}'."),
                };
                CompileDigital(b, spec, data);
                data.P1 = Param("time", 0.0);
                state = 2;
                break;
            case "fg_logic":
                block.Kind = BlockKind.FgLogic;
                CompileDigital(b, spec, data);
                data.LogicInput = data.ConditionsInOrder.Count > 0 ? data.ConditionsInOrder[0] : -1;
                state = 0;
                break;
            case "fg_pid":
                block.Kind = BlockKind.FgPid;
                data.P1 = Param("Kp", 0.0);
                data.P2 = Param("Ti", 0.0);
                data.P3 = Param("Td", 0.0);
                data.Alpha = k.GetValueOrDefault("alpha", 0.1);
                data.Beta = k.GetValueOrDefault("beta", 1.0);
                data.Gamma = k.GetValueOrDefault("gamma", 0.0);
                data.DesiredTs = k.GetValueOrDefault("Ts", 0.0);
                data.StartupIts = (int)k.GetValueOrDefault("startup-its", 0);
                data.StartupCurrent = k.GetValueOrDefault("startup-current", 0) != 0;
                state = 6;
                break;
            case "fg_pi_simple":
                block.Kind = BlockKind.FgPiSimple;
                data.P1 = Param("Kp", 0.0);
                data.P2 = Param("Ki", 0.0);
                state = 1;
                break;
            case "fg_predict":
                block.Kind = BlockKind.FgPredict;
                data.P1 = Param("seconds", 0.0);
                data.P2 = Param("filter-gain", 0.0);
                state = 2;
                break;
            default:
                throw new InvalidDataException($"{b.Context}: unsupported rule '{spec.Op}'.");
        }
        block.S = b.AllocState(RState + state);
        b.Side.Rules.Add(data);
        return block;
    }

    private static void CompileDigital(Builder b, BlockSpec spec, FgRuleData data)
    {
        foreach (var named in (spec.Conditions ?? []).OrderBy(c => c.Name, StringComparer.Ordinal))
        {
            int entry = b.CompileFgCondition(named.Condition);
            data.ConditionsInOrder.Add(entry);
            switch (named.Name)
            {
                case "S":
                    data.SetCondition = entry;
                    break;
                case "R":
                    data.ResetCondition = entry;
                    break;
                case "J":
                    data.JCondition = entry;
                    break;
                case "K":
                    data.KCondition = entry;
                    break;
                case "D":
                    data.DCondition = entry;
                    break;
                case "clock":
                    data.ClockCondition = entry;
                    break;
            }
        }
        var outputs = (spec.DigitalOutputs ?? []).OrderBy(o => o.Name, StringComparer.Ordinal).ToList();
        data.DigitalVars = [.. outputs.Select(o => b.ResolveUnsigned(o.Var))];
        data.DigitalInverted = [.. outputs.Select(o => o.Inverted == true)];
    }

    private FgList List(Builder b, List<FgValue>? values, double fallback) =>
        values is null || values.Count == 0 ? new FgList([], fallback) : new FgList([.. values.Select(v => Value(b, v))], fallback);

    private readonly List<FgValueSlot> _valueBuilder = [];

    private int Value(Builder b, FgValue v)
    {
        var slot = new FgValueSlot
        {
            Condition = v.Condition is { } c ? b.CompileFgCondition(c) : -1,
            Var = v.Expression is null && v.Var is { } var ? b.ResolveUnsigned(var) : -1,
            Expression = v.Expression is { } e ? b.CompileExpression(e) : -1,
            Constant = v.Value,
            Scale = v.Scale is { } s ? Value(b, s) : -1,
            Offset = v.Offset is { } o ? Value(b, o) : -1,
            Min = v.Min is { } mn ? Value(b, mn) : -1,
            Max = v.Max is { } mx ? Value(b, mx) : -1,
            PeriodMin = v.Period is { } p ? Value(b, p.Min) : -1,
            PeriodMax = v.Period is { } q ? Value(b, q.Max) : -1,
            Abs = v.Abs == true,
        };
        _valueBuilder.Add(slot);
        return _valueBuilder.Count - 1;
    }

    // ---- execution --------------------------------------------------------------------------------------------------

    /// <summary>simgear::Value::get_value.</summary>
    private double GetValue(VariableBus bus, int slot)
    {
        ref var v = ref _values[slot];
        double value = v.Expression >= 0 ? _program.Evaluate(v.Expression, _v) : v.Var >= 0 ? _v[v.Var] : v.Constant;
        if (v.Scale >= 0)
            value *= GetValue(bus, v.Scale);
        if (v.Offset >= 0)
            value += GetValue(bus, v.Offset);
        if (v.Min >= 0)
        {
            double m = GetValue(bus, v.Min);
            if (value < m)
                value = m;
        }
        if (v.Max >= 0)
        {
            double m = GetValue(bus, v.Max);
            if (value > m)
                value = m;
        }
        if (v.PeriodMin >= 0)
            value = NormalizePeriodic(GetValue(bus, v.PeriodMin), GetValue(bus, v.PeriodMax), value);
        return v.Abs ? Math.Abs(value) : value;
    }

    private int Active(VariableBus bus, in FgList list)
    {
        foreach (int item in list.Items)
        {
            int c = _values[item].Condition;
            if (c < 0 || _program.Evaluate(c, _v) != 0.0)
                return item;
        }
        return -1;
    }

    private double GetList(VariableBus bus, in FgList list)
    {
        int active = Active(bus, list);
        return active < 0 ? list.Default : GetValue(bus, active);
    }

    /// <summary>SGMiscd::normalizePeriodic.</summary>
    private static double NormalizePeriodic(double min, double max, double value)
    {
        double range = max - min;
        if (range < DoubleMin)
            return min;
        double normalized = value - range * Math.Floor((value - min) / range);
        if (normalized <= min)
            return min;
        if (max <= normalized)
            return min;
        return normalized;
    }

    /// <summary>AnalogComponent::clamp.</summary>
    private double ClampOutput(VariableBus bus, FgRuleData d, double value)
    {
        if (d.PeriodMin >= 0)
            value = NormalizePeriodic(GetValue(bus, d.PeriodMin), GetValue(bus, d.PeriodMax), value);
        if (d.Min.Items.Length + d.Max.Items.Length > 0)
        {
            double m = GetList(bus, d.Max);
            if (value > m)
                value = m;
            m = GetList(bus, d.Min);
            if (value < m)
                value = m;
        }
        return value;
    }

    private void SetAnalogOutput(VariableBus bus, FgRuleData d, double value)
    {
        value = ClampOutput(bus, d, value);
        foreach (int o in d.Outputs)
            Store(o, value);
    }

    private double GetAnalogOutput(VariableBus bus, FgRuleData d) =>
        d.Outputs.Length == 0 ? 0.0 : ClampOutput(bus, d, _v[d.Outputs[0]]);

    private void RunRules(VariableBus bus, ref ChannelRun ch, double dt)
    {
        for (int i = ch.FirstBlock; i < ch.FirstBlock + ch.BlockCount; i++)
        {
            ref var b = ref _blocks[i];
            var d = _rules[b.Aux];
            int s = b.S;
            // SGSubsystemGroup: the rule runs once its update interval has accumulated, with the accumulated time.
            _state[s + RElapsed] += dt;
            if (_state[s + RElapsed] < d.Interval)
                continue;
            double ruleDt = _state[s + RElapsed];
            _state[s + RElapsed] = 0;
            // A pure rule whose inputs and outputs are as it left them would write the same again (its enabled state,
            // REnabled, is the one it last computed from the same inputs).
            int m = b.Memo;
            if (m >= 0)
            {
                if (!_dirty[m] && _memoFixed[m])
                    continue;
                _dirty[m] = false;
            }
            RunRule(bus, ref b, d, s, ruleDt);
            if (m >= 0)
                Remember(m);
        }
    }

    /// <summary>One FlightGear component's update once its interval has elapsed (Component::update).</summary>
    private void RunRule(VariableBus bus, ref Block b, FgRuleData d, int s, double ruleDt)
    {
        // Component::update.
        bool enabled = IsEnabled(bus, d);
        bool firstTime = false;
        if (enabled)
        {
            firstTime = _state[s + REnabled] == 0;
            _state[s + REnabled] = 1;
        }
        else
        {
            _state[s + REnabled] = 0;
        }
        if (!enabled)
        {
            Disabled(bus, in b, d);
            return;
        }
        switch (b.Kind)
        {
            case BlockKind.FgFilter:
                RunFgFilter(bus, in b, d, firstTime, ruleDt);
                break;
            case BlockKind.FgFlipFlop:
                RunFlipFlop(bus, in b, d, ruleDt);
                break;
            case BlockKind.FgLogic:
                SetDigital(bus, d, d.LogicInput >= 0 && _program.Evaluate(d.LogicInput, _v) != 0.0);
                break;
            case BlockKind.FgPid:
                RunFgPid(bus, in b, d, firstTime, ruleDt);
                break;
            case BlockKind.FgPiSimple:
                RunPiSimple(bus, in b, d, firstTime, ruleDt);
                break;
            case BlockKind.FgPredict:
                RunPredict(bus, in b, d, firstTime, ruleDt);
                break;
        }
    }

    private bool IsEnabled(VariableBus bus, FgRuleData d)
    {
        if (d.EnableCondition >= 0)
            return _program.Evaluate(d.EnableCondition, _v) != 0.0;
        if (d.EnableVar >= 0)
        {
            double v = _v[d.EnableVar];
            // FlightGear compares the property's string with the value's; numerically equal here.
            return d.EnableValue is { } expected ? v == expected : v != 0.0;
        }
        return true;
    }

    /// <summary>AnalogComponent::disabled: feed the output back to the active input.</summary>
    private void Disabled(VariableBus bus, in Block b, FgRuleData d)
    {
        if (b.Kind is BlockKind.FgFlipFlop or BlockKind.FgLogic || !d.FeedbackIfDisabled || d.Outputs.Length == 0)
            return;
        int active = Active(bus, d.Input);
        if (active < 0)
            return;
        ref var v = ref _values[active];
        if (v.Var < 0)
            return;
        double scale = v.Scale >= 0 ? GetValue(bus, v.Scale) : 1.0;
        double offset = v.Offset >= 0 ? GetValue(bus, v.Offset) : 0.0;
        double output = _v[d.Outputs[0]];
        Store(v.Var, scale != 0 ? (output - offset) / scale : 0);
    }

    /// <summary>DigitalFilter::update with the implementations of digitalfilter.cxx.</summary>
    private void RunFgFilter(VariableBus bus, in Block b, FgRuleData d, bool firstTime, double dt)
    {
        int s = b.S + RState;
        double[] st = _state;
        if (firstTime && d.InitializeTo != InitNone)
            InitialiseFilter(bus, in b, d, d.InitializeTo == InitInput ? GetList(bus, d.Input) : GetAnalogOutput(bus, d));
        double input = GetList(bus, d.Input) - GetList(bus, d.Reference);
        double output;
        switch (b.Sub)
        {
            case FilterGain:
                output = GetList(bus, d.P1) * input;
                break;
            case FilterReciprocal:
                output = input >= -DoubleMin && input <= DoubleMin ? double.MaxValue : GetList(bus, d.P1) / input;
                break;
            case FilterDerivative:
                output = (input - st[s]) * GetList(bus, d.P2) * GetList(bus, d.P1) / dt;
                st[s] = input;
                break;
            case FilterExponential:
            case FilterDoubleExponential:
            {
                input = GetList(bus, d.P1) * input;
                double tf = GetList(bus, d.P2);
                double alpha = tf > 0.0 ? 1 / ((tf / dt) + 1) : 1.0;
                output = b.Sub == FilterDoubleExponential
                    ? alpha * alpha * input + 2 * (1 - alpha) * st[s] - (1 - alpha) * (1 - alpha) * st[s + 1]
                    : alpha * input + (1 - alpha) * st[s];
                st[s + 1] = st[s];
                st[s] = output;
                break;
            }
            case FilterMovingAverage:
                output = MovingAverage(bus, in b, d, input);
                break;
            case FilterNoiseSpike:
            {
                double delta = input - st[s];
                if (Math.Abs(delta) <= DoubleMin)
                {
                    output = input;
                    break;
                }
                double maxChange = GetList(bus, d.P1) * dt;
                if (d.PeriodMin >= 0)
                {
                    double min = GetValue(bus, d.PeriodMin), max = GetValue(bus, d.PeriodMax);
                    double v = NormalizePeriodic(min, max, delta);
                    double width2 = (max - min) / 2;
                    delta = v > width2 ? width2 - v : v;
                }
                output = Math.Abs(delta) <= maxChange ? input : st[s] + Math.CopySign(maxChange, delta);
                st[s] = output;
                break;
            }
            case FilterRateLimit:
            {
                double delta = input - st[s];
                if (Math.Abs(delta) <= DoubleMin)
                {
                    output = input;
                    break;
                }
                double maxChange = GetList(bus, d.P1) * dt;
                double minChange = GetList(bus, d.P2) * dt;
                output = input;
                if (delta >= maxChange)
                    output = st[s] + maxChange;
                if (delta <= minChange)
                    output = st[s] + minChange;
                st[s] = output;
                break;
            }
            case FilterIntegrator:
            {
                output = st[s + 1] + input * GetList(bus, d.P1) * dt;
                double uMin = GetList(bus, d.P2), uMax = GetList(bus, d.P3);
                if (output >= uMax)
                    output = uMax;
                if (output <= uMin)
                    output = uMin;
                st[s] = input;
                st[s + 1] = output;
                break;
            }
            case FilterDampedOscillation:
            {
                if (Math.Abs(input) > 1e-15)
                {
                    double dz = dt * input;
                    st[s] = st[s + 1] - dz;
                    st[s + 2] = st[s + 1] + dz;
                }
                else
                {
                    double a = GetList(bus, d.P2), bb = GetList(bus, d.P3), c = GetList(bus, d.P4);
                    st[s] = (st[s + 1] * (2.0 + dt * (a - bb * dt)) - st[s + 2] - c * dt * dt) / (1.0 + a * dt);
                    st[s + 2] = st[s + 1];
                    st[s + 1] = st[s];
                }
                output = st[s];
                break;
            }
            case FilterHighPass:
            {
                input = GetList(bus, d.P1) * input;
                double tf = GetList(bus, d.P2);
                double alpha = tf > 0.0 ? 1 / ((tf / dt) + 1) : 1.0;
                output = (1 - alpha) * (input - st[s] + st[s + 1]);
                st[s] = input;
                if (double.IsNaN(output))
                    output = 0.0;
                st[s + 1] = output;
                break;
            }
            case FilterLeadLag:
            {
                double g = GetList(bus, d.P1) * input;
                double tfa = 1.0 / GetList(bus, d.P2);
                double tfb = 1.0 / GetList(bus, d.P3);
                double cb = Math.Exp(-dt / tfb);
                output = st[s + 1] * cb + g * (1 - cb) + (tfa / tfb) * (g - st[s]) * cb;
                st[s] = g;
                st[s + 1] = output;
                break;
            }
            default:
            {
                // Coherent noise: the input indexes a table of random values, interpolated.
                double a = GetList(bus, d.P1);
                int n = d.Buffer.Length - 1;
                double t = input * n;
                int i = (int)(Math.Floor(t) % n);
                if (i < 0)
                    i += n;
                double w = t - Math.Floor(t);
                double v = d.Buffer[i] * (1.0 - w) + d.Buffer[i + 1] * w;
                output = d.Absolute ? Math.Abs(v) * a : v * a;
                break;
            }
        }
        SetAnalogOutput(bus, d, output);
    }

    private void InitialiseFilter(VariableBus bus, in Block b, FgRuleData d, double value)
    {
        int s = b.S + RState;
        double[] st = _state;
        switch (b.Sub)
        {
            case FilterDerivative:
                st[s] = value;
                break;
            case FilterExponential or FilterDoubleExponential:
                st[s] = st[s + 1] = value;
                break;
            case FilterMovingAverage or FilterNoiseSpike or FilterRateLimit:
                st[s] = value;
                break;
            case FilterIntegrator or FilterHighPass or FilterLeadLag:
                st[s] = st[s + 1] = value;
                break;
            case FilterDampedOscillation:
                st[s] = st[s + 1] = st[s + 2] = value;
                break;
            case FilterCoherentNoise:
                for (int i = 0; i < d.Buffer.Length; i++)
                    d.Buffer[i] = ExpressionProgram.NextUniform(ref _rng[b.Rng]);
                break;
        }
        _ = bus;
    }

    /// <summary>MovingAverageFilterImplementation::compute on a fixed ring (front = newest).</summary>
    private double MovingAverage(VariableBus bus, in Block b, FgRuleData d, double input)
    {
        int s = b.S + RState;
        double[] st = _state;
        double[] ring = d.Buffer;
        int samples = Math.Clamp((int)GetList(bus, d.P1), 1, ring.Length);
        int count = (int)st[s + 1];
        int head = (int)st[s + 2];   // index of the front (newest)
        if (count != samples)
        {
            bool shrunk = count > samples;
            // deque::resize: grow at the back with the previous output, or drop from the back.
            for (int i = count; i < samples; i++)
                ring[(head + i) % ring.Length] = st[s];
            count = samples;
            if (shrunk)
            {
                double sum = 0.0;
                for (int i = 0; i < samples; i++)
                    sum += ring[(head + i) % ring.Length];
                st[s] = sum / samples;
            }
        }
        double back = ring[(head + count - 1) % ring.Length];
        double output = st[s] + (input - back) / samples;
        st[s] = output;
        // pop_back, push_front.
        head = (head - 1 + ring.Length) % ring.Length;
        ring[head] = input;
        st[s + 1] = count;
        st[s + 2] = head;
        return output;
    }

    private bool GetDigital(VariableBus bus, FgRuleData d)
    {
        bool q = d.DigitalVars.Length > 0 && (_v[d.DigitalVars[0]] != 0.0) != d.DigitalInverted[0];
        return d.Inverted ? !q : q;
    }

    private void SetDigital(VariableBus bus, FgRuleData d, bool value)
    {
        if (d.Inverted)
            value = !value;
        for (int i = 0; i < d.DigitalVars.Length; i++)
            Store(d.DigitalVars[i], value != d.DigitalInverted[i] ? 1.0 : 0.0);
    }

    private bool Test(VariableBus bus, int condition) => condition >= 0 && _program.Evaluate(condition, _v) != 0.0;

    /// <summary>FlipFlop::update with the RS/SR/JK/D/T/monostable implementations.</summary>
    private void RunFlipFlop(VariableBus bus, in Block b, FgRuleData d, double dt)
    {
        int s = b.S + RState;
        double[] st = _state;
        bool q0 = GetDigital(bus, d);
        bool q = q0;
        bool changed;
        if (b.Sub is FlipRS or FlipSR)
        {
            changed = SetReset(bus, d, b.Sub == FlipRS, ref q);
        }
        else
        {
            // ClockedFlipFlopImplementation::getState (monostable is a JK, reset-dominant).
            bool c = Test(bus, d.ClockCondition);
            bool raisingEdge = c && st[s] == 0;
            st[s] = c ? 1 : 0;
            changed = SetReset(bus, d, true, ref q);
            if (!changed && raisingEdge)
            {
                switch (b.Sub)
                {
                    case FlipD:
                        q = Test(bus, d.DCondition);
                        changed = true;
                        break;
                    case FlipT:
                        q = !q;
                        changed = true;
                        break;
                    default:
                    {
                        bool j = Test(bus, d.JCondition), k = Test(bus, d.KCondition);
                        if (j || k)
                        {
                            // JKFlipFlopImplementation::onRaisingEdge: both toggle, J sets, K resets.
                            q = j && k ? !q : j;
                            changed = true;
                        }
                        break;
                    }
                }
            }
            if (b.Sub == FlipMonostable)
            {
                if (changed)
                {
                    st[s + 1] = q ? GetList(bus, d.P1) : 0;
                }
                else
                {
                    st[s + 1] -= dt;
                    if (st[s + 1] <= 0.0)
                    {
                        q = false;
                        changed = true;
                    }
                }
            }
        }
        if (changed && q0 != q)
            SetDigital(bus, d, q);
    }

    /// <summary>RSFlipFlopImplementation::getState.</summary>
    private bool SetReset(VariableBus bus, FgRuleData d, bool resetDominant, ref bool q)
    {
        bool set = Test(bus, d.SetCondition);
        bool reset = Test(bus, d.ResetCondition);
        if (!set && !reset)
            return false;
        if (resetDominant)
        {
            if (set)
                q = true;
            if (reset)
                q = false;
        }
        else
        {
            if (reset)
                q = false;
            if (set)
                q = true;
        }
        return true;
    }

    /// <summary>PIDController::update (the velocity form of the FlightGear PID).</summary>
    private void RunFgPid(VariableBus bus, in Block b, FgRuleData d, bool firstTime, double dt)
    {
        int s = b.S + RState;
        double[] st = _state;
        // State: ep_n_1, edf_n_1, edf_n_2, u_n_1, elapsedTime, iteration.
        st[s + 4] += dt;
        if (firstTime)
        {
            st[s + 5] = 0;
            st[s + 1] = 0;
        }
        else if (st[s + 4] <= d.DesiredTs)
        {
            return;
        }
        st[s + 5] += 1;
        double ts = st[s + 4];
        st[s + 4] = 0.0;
        double y = GetList(bus, d.Input);
        double r = GetList(bus, d.Reference);
        double uMin = GetList(bus, d.Min);
        double uMax = GetList(bus, d.Max);
        double td = GetList(bus, d.P3);
        double ti = GetList(bus, d.P2);
        double ep = d.Beta * r - y;
        double e = r - y;
        double ed = d.Gamma * r - y;
        double tf = d.Alpha * td;
        double edf = 0.0;
        if (td > 0.0)
            edf = st[s + 1] / (ts / tf + 1) + ed * (ts / tf) / (ts / tf + 1);
        if (firstTime)
        {
            if (d.StartupCurrent)
            {
                st[s] = ep;
                st[s + 2] = edf;
                st[s + 1] = edf;
            }
            else
            {
                st[s] = 0;
                st[s + 2] = 0;
            }
            st[s + 3] = GetAnalogOutput(bus, d);
        }
        double deltaU = 0.0;
        if (ti > 0.0)
            deltaU = GetList(bus, d.P1) * ((ep - st[s]) + ((ts / ti) * e) + ((td / ts) * (edf - 2 * st[s + 1] + st[s + 2])));
        double u;
        if (st[s + 5] > d.StartupIts)
        {
            u = st[s + 3] + deltaU;
            if (u > uMax)
                u = uMax;
            else if (u < uMin)
                u = uMin;
            SetAnalogOutput(bus, d, u);
        }
        else
        {
            u = GetAnalogOutput(bus, d);
        }
        st[s + 3] = u;
        st[s] = ep;
        st[s + 2] = st[s + 1];
        st[s + 1] = edf;
    }

    /// <summary>PISimpleController::update.</summary>
    private void RunPiSimple(VariableBus bus, in Block b, FgRuleData d, bool firstTime, double dt)
    {
        int s = b.S + RState;
        if (firstTime)
            _state[s] = 0.0;
        double error = GetList(bus, d.Reference) - GetList(bus, d.Input);
        double prop = ClampOutput(bus, d, error * GetList(bus, d.P1));
        _state[s] += error * GetList(bus, d.P2) * dt;
        double output = prop + _state[s];
        double clamped = ClampOutput(bus, d, output);
        if (output != clamped)
            _state[s] = clamped - prop;
        SetAnalogOutput(bus, d, clamped);
    }

    /// <summary>Predictor::update.</summary>
    private void RunPredict(VariableBus bus, in Block b, FgRuleData d, bool firstTime, double dt)
    {
        int s = b.S + RState;
        double[] st = _state;
        double value = GetList(bus, d.Input);
        if (firstTime)
            st[s] = value;
        double current = (value - st[s]) / dt;
        st[s + 1] = dt < 1.0 ? (1.0 - dt) * st[s + 1] + current * dt : current;
        double seconds = GetList(bus, d.P1), gain = GetList(bus, d.P2);
        double output = value + (1.0 - gain) * (st[s + 1] * seconds) + gain * (current * seconds);
        output = ClampOutput(bus, d, output);
        SetAnalogOutput(bus, d, output);
        st[s] = value;
    }
}
