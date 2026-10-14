using System.Runtime.CompilerServices;
using WingSim.Sdk.Variables;
using WingSim.Systems.Document;

namespace WingSim.Systems.Runtime;

/// <summary>
/// The JSBSim FCS components (<c>references/jsbsim/src/models/flight_control</c>), re-implemented statement by statement
/// so the same inputs give the same bits: the operation order, the first-run behaviour (a filter's first output is its
/// previous input, 0 after a reset; an actuator's lag and rate limit pass the first frame through), the Tustin
/// coefficients and the clip/delay order are JSBSim's. Comments cite the source file of each.
/// </summary>
public sealed partial class SystemGraph
{
    private const int FlagRateUp = 1, FlagRateDown = 2, FlagLag = 4, FlagDynamic = 8, FlagStandard = 16, FlagZeroCentered = 32,
        FlagNoScale = 64, FlagNoiseAbsolute = 128, FlagNoiseGaussian = 256, FlagHasInput = 512, FlagOutputDegrees = 1024,
        FlagOutputMeters = 2048;

    // Filter state: Input, PreviousInput1, PreviousInput2, PreviousOutput1, PreviousOutput2, Initialize, ca, cb, cc, cd, ce.
    private const int FIn = 0, FPi1 = 1, FPi2 = 2, FPo1 = 3, FPo2 = 4, FInit = 5, FCa = 6, FCb = 7, FCc = 8, FCd = 9, FCe = 10, FilterState = 11;

    // Actuator state.
    private const int APrevOut = 0, APrevHyst = 1, APrevRate = 2, APrevLagIn = 3, APrevLagOut = 4, AInit = 5, ALagVal = 6, ACa = 7,
        ACb = 8, ASaturated = 9, ActuatorState = 10;

    // Sensor state.
    private const int SPrevIn = 0, SPrevOut = 1, SDrift = 2, SCa = 3, SCb = 4, SOutput = 5, SensorState = 6;

    // PID state.
    private const int PIntegral = 0, PInputPrev = 1, PInputPrev2 = 2, PidState = 3;

    // Linear actuator state.
    private const int LMem = 0, LSpin = 1, LDir = 2, LLast = 3, LLagIn = 4, LLagOut = 5, LCa = 6, LCb = 7, LinearState = 8;

    private Block CompileJsbsim(Builder b, BlockSpec spec, double dt)
    {
        var (outFirst, outCount) = b.AddOutputs(spec);
        var block = new Block
        {
            Out = outFirst,
            OutCount = outCount,
            ClipMin = -1,
            Failure = -1,
            Rng = -1,
            Dt = dt,
            Aux = -1,
        };
        if (spec.Clip is { } clip)
        {
            block.ClipMin = b.Param(clip.Min);
            b.Param(clip.Max);
            block.ClipCyclic = clip.Cyclic == true;
        }
        if (spec.Failure is { } failure)
            block.Failure = b.ResolveUnsigned(failure);
        (block.In, block.InCount) = b.AddInputs(spec.In);

        switch (spec.Op)
        {
            case "switch":
            {
                block.Kind = BlockKind.Switch;
                var data = new SwitchData { DefaultSlot = spec.Default is { } d ? b.Param(d) : -1 };
                var tests = spec.Tests ?? [];
                data.Conditions = [.. tests.Select(t => b.CompileJsbCondition(t.Condition))];
                data.Values = [.. tests.Select(t => b.Param(t.Value))];
                block.Aux = b.Side.Switches.Count;
                b.Side.Switches.Add(data);
                AddDelay(b, ref block, spec.Delay);
                // FGSwitch: a constant default fills the delay line (all but its last slot).
                if (block.Delay > 0 && spec.Default is { IsVariable: false } c)
                    for (int i = 0; i < block.Delay - 1; i++)
                        b.State[block.DelayAt + 1 + i] = c.Constant;
                break;
            }
            case "fcs_function":
                block.Kind = BlockKind.Function;
                block.Aux = b.CompileExpression(spec.Function ?? throw new InvalidDataException($"{b.Context}: fcs_function without a function."));
                if (block.InCount > 0)
                    block.Flags |= FlagHasInput;
                break;
            case "pure_gain":
                block.Kind = BlockKind.PureGain;
                RequireInputs(b, block, 1);
                block.P = b.Param(spec.Gain, 1.0);
                break;
            case "scheduled_gain":
                block.Kind = BlockKind.ScheduledGain;
                RequireInputs(b, block, 1);
                block.P = b.Param(spec.Gain, 1.0);
                block.Aux = b.Side.Tables.Count;
                b.Side.Tables.Add(b.CompileTable(spec.Table ?? throw new InvalidDataException($"{b.Context}: scheduled_gain without a table.")));
                break;
            case "aerosurface_scale":
            {
                block.Kind = BlockKind.AeroScale;
                RequireInputs(b, block, 1);
                block.P = b.Param(spec.Gain, 1.0);
                var domain = spec.Domain ?? [-1.0, 1.0];
                var range = spec.Range ?? throw new InvalidDataException($"{b.Context}: aerosurface_scale without a range.");
                b.ConstParam(domain[0]);
                b.ConstParam(domain[1]);
                b.ConstParam(range[0]);
                b.ConstParam(range[1]);
                if (spec.ZeroCentered != false)
                    block.Flags |= FlagZeroCentered;
                break;
            }
            case "summer":
                block.Kind = BlockKind.Summer;
                block.P = b.ConstParam(spec.Bias ?? 0);
                break;
            case "deadband":
                block.Kind = BlockKind.Deadband;
                RequireInputs(b, block, 1);
                block.P = b.Param(spec.Width, 0.0);
                b.Param(spec.Gain, 1.0);
                break;
            case "lag_filter":
            case "lead_lag_filter":
            case "washout_filter":
            case "second_order_filter":
            {
                block.Kind = spec.Op switch
                {
                    "lag_filter" => BlockKind.Lag,
                    "lead_lag_filter" => BlockKind.LeadLag,
                    "washout_filter" => BlockKind.Washout,
                    _ => BlockKind.SecondOrder,
                };
                RequireInputs(b, block, 1);
                block.P = b.Param(spec.C1);
                b.Param(spec.C2);
                b.Param(spec.C3);
                b.Param(spec.C4);
                b.Param(spec.C5);
                b.Param(spec.C6);
                if (new[] { spec.C1, spec.C2, spec.C3, spec.C4, spec.C5, spec.C6 }.Any(p => p is { IsVariable: true }))
                    block.Flags |= FlagDynamic;
                block.S = b.AllocState(FilterState);
                b.State[block.S + FInit] = 1;
                if ((block.Flags & FlagDynamic) == 0)
                {
                    Span<double> k = stackalloc double[5];
                    FilterCoefficients(block.Kind, dt, Const(spec.C1), Const(spec.C2), Const(spec.C3), Const(spec.C4), Const(spec.C5), Const(spec.C6), k);
                    for (int i = 0; i < 5; i++)
                        b.State[block.S + FCa + i] = k[i];
                }
                break;
            }
            case "pid":
            case "integrator":
            {
                block.Kind = BlockKind.Pid;
                RequireInputs(b, block, 1);
                bool integrator = spec.Op == "integrator";
                block.P = b.Param(integrator ? null : spec.Kp, 0.0);
                b.Param(integrator ? spec.C1 : spec.Ki, 0.0);
                b.Param(integrator ? null : spec.Kd, 0.0);
                bool hasKi = integrator ? spec.C1 is not null : spec.Ki is not null;
                block.Sub = !hasKi ? 0 : (spec.Integrator ?? (integrator ? "trap" : "ab2")) switch
                {
                    "rect" => 1,
                    "trap" => 2,
                    "ab3" => 4,
                    _ => 3,
                };
                if (spec.Standard == true)
                    block.Flags |= FlagStandard;
                block.A1 = spec.Trigger is { } trig ? b.ResolveUnsigned(trig) : -1;
                block.A1Sign = spec.Trigger is { } t2 && t2.StartsWith('-') ? -1 : 1;
                block.A2 = spec.Pvdot is { } pv ? b.ResolveUnsigned(pv) : -1;
                block.A2Sign = spec.Pvdot is { } p2 && p2.StartsWith('-') ? -1 : 1;
                block.S = b.AllocState(PidState);
                break;
            }
            case "actuator":
            {
                block.Kind = BlockKind.Actuator;
                RequireInputs(b, block, 1);
                block.P = b.Param(spec.RateUp);
                b.Param(spec.RateDown);
                b.Param(spec.Lag);
                b.ConstParam(spec.Deadband ?? 0);
                b.ConstParam(spec.Hysteresis ?? 0);
                b.ConstParam(spec.Bias ?? 0);
                if (spec.RateUp is not null)
                    block.Flags |= FlagRateUp;
                if (spec.RateDown is not null)
                    block.Flags |= FlagRateDown;
                if (spec.Lag is not null)
                    block.Flags |= FlagLag;
                block.S = b.AllocState(ActuatorState);
                AddDelay(b, ref block, spec.Delay);
                break;
            }
            case "sensor":
            case "gyro":
            case "accelerometer":
            case "magnetometer":
                CompileSensor(b, ref block, spec, dt);
                break;
            case "kinematic":
            {
                block.Kind = BlockKind.Kinematic;
                RequireInputs(b, block, 1);
                var detents = spec.Detents ?? [];
                var times = spec.Times ?? [];
                if (detents.Count < 2 || times.Count != detents.Count)
                    throw new InvalidDataException($"{b.Context}: a kinematic needs at least two settings, each with a time.");
                block.Aux = b.Side.Detents.Count;
                b.Side.Detents.Add([.. detents]);
                b.Side.Times.Add([.. times]);
                if (spec.NoScale == true)
                    block.Flags |= FlagNoScale;
                break;
            }
            case "angle":
            {
                block.Kind = BlockKind.Angle;
                var source = Operand(b, spec, "source");
                var target = Operand(b, spec, "target");
                (block.In, block.InCount) = b.AddInputs([source.Var, target.Var]);
                block.P = b.ConstParam(UnitFactor(source.Unit));
                b.ConstParam(UnitFactor(target.Unit));
                if (spec.Unit == "DEG")
                    block.Flags |= FlagOutputDegrees;
                break;
            }
            case "distributor":
            {
                block.Kind = BlockKind.Distributor;
                var cases = spec.Cases ?? [];
                var data = new DistributorData
                {
                    Exclusive = spec.Exclusive == true,
                    Tests = [.. cases.Select(c => c.Test is { } t ? b.CompileJsbCondition(t) : -1)],
                    Targets = [.. cases.Select(c => c.Assign.Select(a => b.ResolveUnsigned(a.Var)).ToArray())],
                    Values = [.. cases.Select(c => c.Assign.Select(a => b.Param(a.Value)).ToArray())],
                };
                block.Aux = b.Side.Distributors.Count;
                b.Side.Distributors.Add(data);
                break;
            }
            case "waypoint_heading":
            case "waypoint_distance":
            {
                bool heading = spec.Op == "waypoint_heading";
                block.Kind = heading ? BlockKind.WaypointHeading : BlockKind.WaypointDistance;
                var ops = WaypointRoles.Select(r => Operand(b, spec, r)).ToArray();
                (block.In, block.InCount) = b.AddInputs(ops.Select(o => o.Var));
                block.P = b.ConstParam(UnitFactor(ops[0].Unit));
                for (int i = 1; i < 4; i++)
                    b.ConstParam(UnitFactor(ops[i].Unit));
                if (heading && spec.Unit == "DEG")
                    block.Flags |= FlagOutputDegrees;
                if (!heading && spec.Unit == "M")
                    block.Flags |= FlagOutputMeters;
                break;
            }
            case "linear_actuator":
            {
                block.Kind = BlockKind.LinearActuator;
                RequireInputs(b, block, 1);
                var s = spec.Settings ?? [];
                block.P = b.Param(s.TryGetValue("set", out var set) ? set : new Param(1.0));
                b.Param(s.TryGetValue("reset", out var reset) ? reset : new Param(0.0));
                b.Param(s.TryGetValue("versus", out var versus) ? versus : new Param(0.0));
                b.Param(s.TryGetValue("bias", out var bias) ? bias : new Param(0.0));
                double module = s.TryGetValue("module", out var m) ? m.Constant : 1.0;
                double hysteresis = s.TryGetValue("hysteresis", out var hy) ? hy.Constant : 0.1;
                double rate = s.TryGetValue("rate", out var r) ? r.Constant : 0.3;
                double lag = s.TryGetValue("lag", out var l) ? l.Constant : 0.0;
                // FGLinearActuator's sanitising of the settings.
                if (module < 0)
                    module = 1.0;
                if (hysteresis < 0)
                    hysteresis = 0.0;
                if (s.ContainsKey("rate") && (rate <= 0 || rate > 1.0))
                    rate = 0.5;
                if (lag < 0)
                    lag = 0;
                b.ConstParam(module);
                b.ConstParam(hysteresis);
                b.ConstParam(rate);
                b.Param(spec.Gain, 1.0);
                b.ConstParam(lag);
                block.S = b.AllocState(LinearState);
                if (lag > 0.0)
                {
                    double denom = 2.00 + dt * lag;
                    b.State[block.S + LCa] = dt * lag / denom;
                    b.State[block.S + LCb] = (2.00 - dt * lag) / denom;
                }
                break;
            }
            default:
                throw new InvalidDataException($"{b.Context}: unsupported JSBSim component '{spec.Op}'.");
        }
        return block;
    }

    private static readonly string[] WaypointRoles = ["target_latitude", "target_longitude", "source_latitude", "source_longitude"];

    private static double Const(Param? p) => p?.Constant ?? 0.0;

    private static void RequireInputs(Builder b, Block block, int n)
    {
        if (block.InCount < n)
            throw new InvalidDataException($"{b.Context}: needs {n} input(s), has {block.InCount}.");
    }

    private static UnitVariable Operand(Builder b, BlockSpec spec, string role) =>
        spec.Operands?.FirstOrDefault(o => o.Role == role) ?? throw new InvalidDataException($"{b.Context}: missing operand '{role}'.");

    /// <summary>JSBSim's degree factor (0.017453293, as typed in FGAngles/FGWaypoint) or 1 for radians.</summary>
    private static double UnitFactor(string? unit) => unit == "DEG" ? 0.017453293 : 1.0;

    private static void AddDelay(Builder b, ref Block block, int? frames)
    {
        if (frames is not > 0)
            return;
        block.Delay = frames.Value;
        block.DelayAt = b.AllocState(1 + frames.Value);
    }

    private static void CompileSensor(Builder b, ref Block block, BlockSpec spec, double dt)
    {
        block.Kind = spec.Op switch
        {
            "gyro" => BlockKind.Gyro,
            "accelerometer" => BlockKind.Accelerometer,
            "magnetometer" => BlockKind.Magnetometer,
            _ => BlockKind.Sensor,
        };
        int needed = block.Kind switch
        {
            BlockKind.Gyro => 3,
            BlockKind.Accelerometer => 12,
            BlockKind.Magnetometer => 6,
            _ => 1,
        };
        RequireInputs(b, block, needed);
        double lag = Const(spec.Lag);
        var q = spec.Quantization;
        int bits = q?.Bits ?? 0;
        double span = q is null ? 0 : q.Max - q.Min;
        block.P = b.ConstParam(lag);
        b.ConstParam(spec.Noise?.Variance ?? 0);
        b.ConstParam(spec.DriftRate ?? 0);
        b.ConstParam(Const(spec.Gain));
        b.ConstParam(spec.Bias ?? 0);
        b.ConstParam(q?.Min ?? 0);
        b.ConstParam(q?.Max ?? 0);
        b.ConstParam(q is null ? 0 : span / (1 << bits));
        if (spec.Noise is { } noise)
        {
            if (noise.Absolute == true)
                block.Flags |= FlagNoiseAbsolute;
            if (noise.Gaussian == true)
                block.Flags |= FlagNoiseGaussian;
            block.Rng = b.AllocRng();
        }
        block.A1 = bits;
        block.A2 = q?.Out is { } qo ? b.ResolveUnsigned(qo) : -1;
        block.S = b.AllocState(SensorState);
        if (lag != 0.0)
        {
            double denom = 2.00 + dt * lag;
            b.State[block.S + SCa] = dt * lag / denom;
            b.State[block.S + SCb] = (2.00 - dt * lag) / denom;
        }
        AddDelay(b, ref block, spec.Delay);
        if (block.Kind != BlockKind.Sensor)
        {
            block.Sub = Math.Clamp(spec.Axis ?? 1, 1, 3);
            var o = spec.Orientation ?? [0, 0, 0];
            block.Aux = b.Side.Matrices.Count;
            b.Side.Matrices.Add(SensorMatrix(o[0], o[1], o[2]));
            if (block.Kind != BlockKind.Gyro)
            {
                var loc = spec.Location ?? [0, 0, 0];
                b.ConstParam(loc[0]);
                b.ConstParam(loc[1]);
                b.ConstParam(loc[2]);
            }
        }
    }

    /// <summary>FGSensorOrientation::CalculateTransformMatrix (roll, pitch, yaw in rad), row-major.</summary>
    private static double[] SensorMatrix(double roll, double pitch, double yaw)
    {
        double cp = Math.Cos(pitch), sp = Math.Sin(pitch), cr = Math.Cos(roll), sr = Math.Sin(roll), cy = Math.Cos(yaw), sy = Math.Sin(yaw);
        return
        [
            cp * cy, cp * sy, -sp,
            sr * sp * cy - cr * sy, sr * sp * sy + cr * cy, sr * cp,
            cr * sp * cy + sr * sy, cr * sp * sy - sr * cy, cr * cp,
        ];
    }

    /// <summary>FGFilter::CalculateDynamicFilters: ca, cb, cc, cd, ce.</summary>
    private static void FilterCoefficients(BlockKind kind, double dt, double c1, double c2, double c3, double c4, double c5, double c6, Span<double> k)
    {
        double denom;
        switch (kind)
        {
            case BlockKind.Lag:
                denom = 2.0 + dt * c1;
                k[0] = dt * c1 / denom;
                k[1] = (2.0 - dt * c1) / denom;
                break;
            case BlockKind.LeadLag:
                denom = 2.0 * c3 + dt * c4;
                k[0] = (2.0 * c1 + dt * c2) / denom;
                k[1] = (dt * c2 - 2.0 * c1) / denom;
                k[2] = (2.0 * c3 - dt * c4) / denom;
                break;
            case BlockKind.SecondOrder:
                denom = 4.0 * c4 + 2.0 * c5 * dt + c6 * dt * dt;
                k[0] = (4.0 * c1 + 2.0 * c2 * dt + c3 * dt * dt) / denom;
                k[1] = (2.0 * c3 * dt * dt - 8.0 * c1) / denom;
                k[2] = (4.0 * c1 - 2.0 * c2 * dt + c3 * dt * dt) / denom;
                k[3] = (2.0 * c6 * dt * dt - 8.0 * c4) / denom;
                k[4] = (4.0 * c4 - 2.0 * c5 * dt + c6 * dt * dt) / denom;
                break;
            case BlockKind.Washout:
                denom = 2.0 + dt * c1;
                k[0] = 2.0 / denom;
                k[1] = (2.0 - dt * c1) / denom;
                break;
        }
    }

    // ---- execution --------------------------------------------------------------------------------------------------

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private double P(VariableBus bus, int slot)
    {
        int v = _pVar[slot];
        return v < 0 ? _pConst[slot] : bus[new VarHandle(v)] * _pSign[slot];
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private double In(VariableBus bus, in Block b, int i) => bus[new VarHandle(_inVar[b.In + i])] * _inSign[b.In + i];

    private void SetOutput(VariableBus bus, in Block b, double value)
    {
        for (int i = b.Out; i < b.Out + b.OutCount; i++)
            bus[new VarHandle(_outs[i])] = value;
    }

    /// <summary>FGFCSComponent::Clip.</summary>
    private double Clip(VariableBus bus, in Block b, double output)
    {
        if (b.ClipMin < 0)
            return output;
        double vmin = P(bus, b.ClipMin);
        double vmax = P(bus, b.ClipMin + 1);
        double range = vmax - vmin;
        if (range < 0.0)
            return output;
        if (b.ClipCyclic && range != 0.0)
        {
            double value = output - vmin;
            output = value % range + vmin;
            if (output < vmin)
                output += range;
            return output;
        }
        return Constrain(vmin, output, vmax);
    }

    /// <summary>FGJSBBase::EqualToRoundoff: |a − b| ≤ 2·DBL_EPSILON·max(|a|, |b|).</summary>
    private static bool EqualToRoundoff(double a, double b) => Math.Abs(a - b) <= 2.0 * 2.220446049250313e-16 * Math.Max(Math.Abs(a), Math.Abs(b));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static double Constrain(double min, double value, double max) => value < min ? min : value > max ? max : value;

    /// <summary>FGFCSComponent::Delay: a ring of <c>delay</c> frames.</summary>
    private double Delay(in Block b, double output)
    {
        int at = b.DelayAt;
        int index = (int)_state[at];
        _state[at + 1 + index] = output;
        index = index == b.Delay - 1 ? 0 : index + 1;
        _state[at] = index;
        return _state[at + 1 + index];
    }

    private void RunJsbsim(VariableBus bus, ref Block b)
    {
        switch (b.Kind)
        {
            case BlockKind.Switch:
                RunSwitch(bus, in b);
                break;
            case BlockKind.Function:
            {
                double output = _program.Evaluate(b.Aux, bus);
                if ((b.Flags & FlagHasInput) != 0)
                    output *= In(bus, b, 0);
                SetOutput(bus, b, Clip(bus, b, output));
                break;
            }
            case BlockKind.PureGain:
                SetOutput(bus, b, Clip(bus, b, P(bus, b.P) * In(bus, b, 0)));
                break;
            case BlockKind.ScheduledGain:
            {
                double input = In(bus, b, 0);
                double scheduled = _side.Tables[b.Aux].Evaluate(bus, _tableKeys);
                SetOutput(bus, b, Clip(bus, b, P(bus, b.P) * scheduled * input));
                break;
            }
            case BlockKind.AeroScale:
                RunAeroScale(bus, in b);
                break;
            case BlockKind.Summer:
            {
                double output = 0.0;
                for (int i = 0; i < b.InCount; i++)
                    output += In(bus, b, i);
                output += _pConst[b.P];
                SetOutput(bus, b, Clip(bus, b, output));
                break;
            }
            case BlockKind.Deadband:
            {
                double input = In(bus, b, 0);
                double half = 0.5 * P(bus, b.P);
                double gain = P(bus, b.P + 1);
                double output = input < -half ? (input + half) * gain : input > half ? (input - half) * gain : 0.0;
                SetOutput(bus, b, Clip(bus, b, output));
                break;
            }
            case BlockKind.Lag:
            case BlockKind.LeadLag:
            case BlockKind.Washout:
            case BlockKind.SecondOrder:
                RunFilter(bus, in b);
                break;
            case BlockKind.Pid:
                RunPid(bus, in b);
                break;
            case BlockKind.Actuator:
                RunActuator(bus, in b);
                break;
            case BlockKind.Sensor:
                RunSensor(bus, in b, In(bus, b, 0));
                break;
            case BlockKind.Gyro:
            case BlockKind.Accelerometer:
            case BlockKind.Magnetometer:
                RunSensor(bus, in b, OrientedInput(bus, in b));
                break;
            case BlockKind.Kinematic:
                RunKinematic(bus, in b);
                break;
            case BlockKind.Angle:
                RunAngle(bus, in b);
                break;
            case BlockKind.Distributor:
                RunDistributor(bus, in b);
                break;
            case BlockKind.WaypointHeading:
            case BlockKind.WaypointDistance:
                RunWaypoint(bus, in b);
                break;
            case BlockKind.LinearActuator:
                RunLinearActuator(bus, in b);
                break;
            default:
                throw new InvalidOperationException($"Block kind {b.Kind} in a JSBSim channel.");
        }
    }

    private readonly double[] _tableKeys = new double[8];

    /// <summary>FGSwitch::Run.</summary>
    private void RunSwitch(VariableBus bus, in Block b)
    {
        var data = _side.Switches[b.Aux];
        double defaultOutput = data.DefaultSlot >= 0 ? P(bus, data.DefaultSlot) : 0.0;
        double output = defaultOutput;
        var conditions = data.Conditions;
        for (int i = 0; i < conditions.Length; i++)
        {
            if (_program.Evaluate(conditions[i], bus) != 0.0)
            {
                output = P(bus, data.Values[i]);
                break;
            }
        }
        if (b.Delay != 0)
            output = Delay(b, output);
        SetOutput(bus, b, Clip(bus, b, output));
    }

    /// <summary>FGGain::Run, aerosurface scale branch.</summary>
    private void RunAeroScale(VariableBus bus, in Block b)
    {
        double input = In(bus, b, 0);
        double inMin = _pConst[b.P + 1], inMax = _pConst[b.P + 2], outMin = _pConst[b.P + 3], outMax = _pConst[b.P + 4];
        double output;
        if ((b.Flags & FlagZeroCentered) != 0)
        {
            if (input == 0.0)
                output = 0.0;
            else if (input > 0)
                output = input / inMax * outMax;
            else
                output = input / inMin * outMin;
        }
        else
        {
            output = outMin + (input - inMin) / (inMax - inMin) * (outMax - outMin);
        }
        output *= P(bus, b.P);
        SetOutput(bus, b, Clip(bus, b, output));
    }

    /// <summary>FGFilter::Run.</summary>
    private void RunFilter(VariableBus bus, in Block b)
    {
        int s = b.S;
        double[] st = _state;
        double output;
        if (st[s + FInit] != 0)
        {
            // The first run copies the previous input (0 on a fresh or reset filter) into the whole state.
            output = st[s + FIn];
            st[s + FPo2] = st[s + FPi2] = st[s + FPo1] = st[s + FPi1] = output;
            st[s + FInit] = 0;
        }
        else
        {
            double input = In(bus, b, 0);
            st[s + FIn] = input;
            if ((b.Flags & FlagDynamic) != 0)
            {
                Span<double> k = stackalloc double[5];
                FilterCoefficients(b.Kind, b.Dt, P(bus, b.P), P(bus, b.P + 1), P(bus, b.P + 2), P(bus, b.P + 3), P(bus, b.P + 4), P(bus, b.P + 5), k);
                for (int i = 0; i < 5; i++)
                    st[s + FCa + i] = k[i];
            }
            double ca = st[s + FCa], cb = st[s + FCb], cc = st[s + FCc], cd = st[s + FCd], ce = st[s + FCe];
            output = b.Kind switch
            {
                BlockKind.Lag => (input + st[s + FPi1]) * ca + st[s + FPo1] * cb,
                BlockKind.LeadLag => input * ca + st[s + FPi1] * cb + st[s + FPo1] * cc,
                BlockKind.SecondOrder => input * ca + st[s + FPi1] * cb + st[s + FPi2] * cc - st[s + FPo1] * cd - st[s + FPo2] * ce,
                _ => input * ca - st[s + FPi1] * ca + st[s + FPo1] * cb,
            };
        }
        st[s + FPo2] = st[s + FPo1];
        st[s + FPo1] = output;
        st[s + FPi2] = st[s + FPi1];
        st[s + FPi1] = st[s + FIn];
        SetOutput(bus, b, Clip(bus, b, output));
    }

    /// <summary>FGPID::Run.</summary>
    private void RunPid(VariableBus bus, in Block b)
    {
        int s = b.S;
        double[] st = _state;
        double input = In(bus, b, 0);
        double dval = b.A2 >= 0 ? bus[new VarHandle(b.A2)] * b.A2Sign : (input - st[s + PInputPrev]) / b.Dt;
        double test = b.A1 >= 0 ? bus[new VarHandle(b.A1)] * b.A1Sign : 0.0;
        double delta = 0.0;
        if (Math.Abs(test) < 0.000001)
        {
            delta = b.Sub switch
            {
                1 => input,
                2 => 0.5 * (input + st[s + PInputPrev]),
                3 => 1.5 * input - 0.5 * st[s + PInputPrev],
                4 => (23.0 * input - 16.0 * st[s + PInputPrev] + 5.0 * st[s + PInputPrev2]) / 12.0,
                _ => 0.0,
            };
        }
        if (test < 0.0)
            st[s + PIntegral] = 0.0;
        st[s + PIntegral] += P(bus, b.P + 1) * b.Dt * delta;
        double integral = st[s + PIntegral];
        double output = (b.Flags & FlagStandard) != 0
            ? P(bus, b.P) * (input + integral + P(bus, b.P + 2) * dval)
            : P(bus, b.P) * input + integral + P(bus, b.P + 2) * dval;
        st[s + PInputPrev2] = test < 0.0 ? 0.0 : st[s + PInputPrev];
        st[s + PInputPrev] = input;
        SetOutput(bus, b, Clip(bus, b, output));
    }

    /// <summary>FGActuator::Run (lag → rate limit → deadband → hysteresis → bias → delay, then clip).</summary>
    private void RunActuator(VariableBus bus, in Block b)
    {
        int s = b.S;
        double[] st = _state;
        double input = In(bus, b, 0);
        int failure = b.Failure >= 0 ? (int)Math.Round(bus[new VarHandle(b.Failure)]) : 0;
        if (failure == 1)
            input = 0;
        if (failure == 2)
            input = input < 0.0 ? (b.ClipMin >= 0 ? P(bus, b.ClipMin) : 0.0) : (b.ClipMin >= 0 ? P(bus, b.ClipMin + 1) : 0.0);
        double output = input;
        bool initialized = st[s + AInit] != 0;
        if (failure == 3)
        {
            output = st[s + APrevOut];
        }
        else
        {
            if ((b.Flags & FlagLag) != 0)
            {
                double lagInput = output;
                if (initialized)
                {
                    double lag = P(bus, b.P + 2);
                    if (st[s + ALagVal] != lag)
                    {
                        st[s + ALagVal] = lag;
                        double denom = 2.00 + b.Dt * lag;
                        st[s + ACa] = b.Dt * lag / denom;
                        st[s + ACb] = (2.00 - b.Dt * lag) / denom;
                    }
                    output = st[s + ACa] * (lagInput + st[s + APrevLagIn]) + st[s + APrevLagOut] * st[s + ACb];
                }
                st[s + APrevLagIn] = lagInput;
                st[s + APrevLagOut] = output;
            }
            if ((b.Flags & (FlagRateUp | FlagRateDown)) != 0)
            {
                double rateInput = output;
                if (initialized)
                {
                    double delta = rateInput - st[s + APrevRate];
                    if ((b.Flags & FlagRateUp) != 0)
                    {
                        double rate = P(bus, b.P);
                        if (delta > b.Dt * rate)
                            output = st[s + APrevRate] + rate * b.Dt;
                    }
                    if ((b.Flags & FlagRateDown) != 0)
                    {
                        double rate = -P(bus, b.P + 1);
                        if (delta < b.Dt * rate)
                            output = st[s + APrevRate] + rate * b.Dt;
                    }
                }
                st[s + APrevRate] = output;
            }
            double deadband = _pConst[b.P + 3];
            if (deadband != 0.0)
            {
                double x = output;
                output = x < -deadband / 2.0 ? x + deadband / 2.0 : x > deadband / 2.0 ? x - deadband / 2.0 : 0.0;
            }
            double hysteresis = _pConst[b.P + 4];
            if (hysteresis != 0.0)
            {
                double x = output;
                if (initialized)
                {
                    double prev = st[s + APrevHyst];
                    if (x > prev)
                        output = Math.Max(prev, x - 0.5 * hysteresis);
                    else if (x < prev)
                        output = Math.Min(prev, x + 0.5 * hysteresis);
                }
                st[s + APrevHyst] = output;
            }
            double bias = _pConst[b.P + 5];
            if (bias != 0.0)
                output += bias;
            if (b.Delay != 0)
                output = Delay(b, output);
        }
        st[s + APrevOut] = output;
        st[s + AInit] = 1;
        output = Clip(bus, b, output);
        if (b.ClipMin >= 0)
        {
            double clipMax = P(bus, b.ClipMin + 1);
            bool saturated = output >= clipMax && clipMax != 0;
            if (!saturated)
            {
                double clipMin = P(bus, b.ClipMin);
                saturated = output <= clipMin && clipMin != 0;
            }
            st[s + ASaturated] = saturated ? 1 : 0;
        }
        SetOutput(bus, b, output);
    }

    /// <summary>FGSensor::ProcessSensorSignal (lag → noise → drift → gain → bias → delay → fail → quantise → clip).</summary>
    private void RunSensor(VariableBus bus, in Block b, double input)
    {
        int s = b.S;
        double[] st = _state;
        int failure = b.Failure >= 0 ? (int)Math.Round(bus[new VarHandle(b.Failure)]) : 0;
        if (failure != 1)
        {
            double output = input;
            if (_pConst[b.P] != 0.0)
            {
                output = st[s + SCa] * (output + st[s + SPrevIn]) + st[s + SPrevOut] * st[s + SCb];
                st[s + SPrevOut] = output;
                st[s + SPrevIn] = input;
            }
            double noise = _pConst[b.P + 1];
            if (noise != 0.0)
            {
                ref ulong rng = ref _rng[b.Rng];
                double random = (b.Flags & FlagNoiseGaussian) != 0 ? ExpressionProgram.NextGaussian(ref rng) : ExpressionProgram.NextUniform(ref rng);
                if ((b.Flags & FlagNoiseAbsolute) != 0)
                    output += noise * random;
                else
                    output *= 1.0 + noise * random;
            }
            double driftRate = _pConst[b.P + 2];
            if (driftRate != 0.0)
            {
                st[s + SDrift] += driftRate * b.Dt;
                output += st[s + SDrift];
            }
            double gain = _pConst[b.P + 3];
            if (gain != 0.0)
                output *= gain;
            double bias = _pConst[b.P + 4];
            if (bias != 0.0)
                output += bias;
            if (b.Delay != 0)
                output = Delay(b, output);
            if (failure == 8)
                output = double.NegativeInfinity;
            if (failure == 5)
                output = double.PositiveInfinity;
            if (b.A1 != 0)
            {
                double min = _pConst[b.P + 5], max = _pConst[b.P + 6], granularity = _pConst[b.P + 7];
                if (output < min)
                    output = min;
                if (output > max)
                    output = max;
                double portion = output - min;
                int quantized = (int)(portion / granularity);
                output = quantized * granularity + min;
                if (b.A2 >= 0)
                    bus[new VarHandle(b.A2)] = quantized;
            }
            st[s + SOutput] = Clip(bus, b, output);
        }
        SetOutput(bus, b, st[s + SOutput]);
    }

    /// <summary>The measured component of an accelerometer, gyro or magnetometer (FGAccelerometer/FGGyro/FGMagnetometer::Run).</summary>
    private double OrientedInput(VariableBus bus, in Block b)
    {
        double x, y, z;
        if (b.Kind == BlockKind.Gyro)
        {
            (x, y, z) = (In(bus, b, 0), In(bus, b, 1), In(bus, b, 2));
        }
        else if (b.Kind == BlockKind.Accelerometer)
        {
            // Inputs: body acceleration (3, ft/s²), angular acceleration (3, rad/s²), rates (3, rad/s), CG (3, in).
            const double InchToFoot = 1.0 / 12.0;
            double rx = -(_pConst[b.P + 8] - In(bus, b, 9)) * InchToFoot;
            double ry = (_pConst[b.P + 9] - In(bus, b, 10)) * InchToFoot;
            double rz = -(_pConst[b.P + 10] - In(bus, b, 11)) * InchToFoot;
            double pd = In(bus, b, 3), qd = In(bus, b, 4), rd = In(bus, b, 5);
            double p = In(bus, b, 6), q = In(bus, b, 7), r = In(bus, b, 8);
            // ω̇ × r + ω × (ω × r).
            double wx = q * rz - r * ry, wy = r * rx - p * rz, wz = p * ry - q * rx;
            x = In(bus, b, 0) + (qd * rz - rd * ry) + (q * wz - r * wy);
            y = In(bus, b, 1) + (rd * rx - pd * rz) + (r * wx - p * wz);
            z = In(bus, b, 2) + (pd * ry - qd * rx) + (p * wy - q * wx);
        }
        else
        {
            // Inputs: field north, east, down (nT), roll, pitch, heading (rad): local → body, then the sensor frame.
            double n = In(bus, b, 0), e = In(bus, b, 1), d = In(bus, b, 2);
            double phi = In(bus, b, 3), theta = In(bus, b, 4), psi = In(bus, b, 5);
            double cphi = Math.Cos(phi), sphi = Math.Sin(phi), cth = Math.Cos(theta), sth = Math.Sin(theta), cpsi = Math.Cos(psi), spsi = Math.Sin(psi);
            x = cth * cpsi * n + cth * spsi * e - sth * d;
            y = (sphi * sth * cpsi - cphi * spsi) * n + (sphi * sth * spsi + cphi * cpsi) * e + sphi * cth * d;
            z = (cphi * sth * cpsi + sphi * spsi) * n + (cphi * sth * spsi - sphi * cpsi) * e + cphi * cth * d;
        }
        var m = _side.Matrices[b.Aux];
        int row = (b.Sub - 1) * 3;
        return m[row] * x + m[row + 1] * y + m[row + 2] * z;
    }

    /// <summary>FGKinemat::Run.</summary>
    private void RunKinematic(VariableBus bus, in Block b)
    {
        double[] detents = _side.Detents[b.Aux];
        double[] times = _side.Times[b.Aux];
        int n = detents.Length;
        double dt0 = b.Dt;
        double input = In(bus, b, 0);
        if ((b.Flags & FlagNoScale) == 0)
            input *= detents[n - 1];
        double output = b.OutCount > 0 ? bus[new VarHandle(_outs[b.Out])] : 0.0;
        input = Constrain(detents[0], input, detents[n - 1]);
        while (dt0 > 0.0 && !EqualToRoundoff(input, output))
        {
            int ind = 1;
            while (ind < n - 1 && (input < output ? detents[ind] < output : detents[ind] <= output))
                ind++;
            if (times[ind] <= 0.0)
            {
                output = input;
                break;
            }
            double rate = (detents[ind] - detents[ind - 1]) / times[ind];
            double thisInput = Constrain(detents[ind - 1], input, detents[ind]);
            double thisDt = Math.Abs((thisInput - output) / rate);
            if (dt0 < thisDt)
            {
                thisDt = dt0;
                if (output < input)
                    output += thisDt * rate;
                else
                    output -= thisDt * rate;
            }
            else
            {
                output = thisInput;
            }
            dt0 -= thisDt;
        }
        SetOutput(bus, b, Clip(bus, b, output));
    }

    /// <summary>FGAngles::Run.</summary>
    private void RunAngle(VariableBus bus, in Block b)
    {
        double source = In(bus, b, 0) * _pConst[b.P];
        double target = In(bus, b, 1) * _pConst[b.P + 1];
        double x1 = Math.Cos(source), y1 = Math.Sin(source), x2 = Math.Cos(target), y2 = Math.Sin(target);
        double dot = Math.Max(-1.0, Math.Min(x1 * x2 + y1 * y2, 1.0));
        double angle = Math.Acos(dot);
        double unit = (b.Flags & FlagOutputDegrees) != 0 ? 180.0 / Math.PI : 1.0;
        double output = x1 * y2 >= x2 * y1 ? angle * unit : -angle * unit;
        SetOutput(bus, b, Clip(bus, b, output));
    }

    /// <summary>FGDistributor::Run.</summary>
    private void RunDistributor(VariableBus bus, in Block b)
    {
        var data = _side.Distributors[b.Aux];
        bool completed = false;
        for (int c = 0; c < data.Tests.Length; c++)
        {
            int test = data.Tests[c];
            if (test >= 0)
            {
                if (_program.Evaluate(test, bus) != 0.0 && !(data.Exclusive && completed))
                {
                    Assign(bus, data, c);
                    completed = true;
                }
            }
            else
            {
                Assign(bus, data, c);
            }
        }
    }

    private void Assign(VariableBus bus, DistributorData data, int c)
    {
        int[] targets = data.Targets[c];
        int[] values = data.Values[c];
        for (int i = 0; i < targets.Length; i++)
            bus[new VarHandle(targets[i])] = P(bus, values[i]);
    }

    /// <summary>FGWaypoint::Run on the WGS-84 ellipsoid (Vincenty's inverse; JSBSim uses GeographicLib, agreeing to well under a millimetre).</summary>
    private void RunWaypoint(VariableBus bus, in Block b)
    {
        double tLat = In(bus, b, 0) * _pConst[b.P], tLon = In(bus, b, 1) * _pConst[b.P + 1];
        double sLat = In(bus, b, 2) * _pConst[b.P + 2], sLon = In(bus, b, 3) * _pConst[b.P + 3];
        var (distanceM, azimuth) = Geodesy.Inverse(sLat, sLon, tLat, tLon);
        double output;
        if (b.Kind == BlockKind.WaypointHeading)
            output = (b.Flags & FlagOutputDegrees) != 0 ? azimuth * (180.0 / Math.PI) : azimuth;
        else
            output = (b.Flags & FlagOutputMeters) != 0 ? distanceM : distanceM / 0.3048;
        SetOutput(bus, b, Clip(bus, b, output));
    }

    /// <summary>FGLinearActuator::Run.</summary>
    private void RunLinearActuator(VariableBus bus, in Block b)
    {
        int s = b.S;
        double[] st = _state;
        bool set = P(bus, b.P) >= 0.5;
        bool reset = P(bus, b.P + 1) >= 0.5;
        double module = _pConst[b.P + 4], hysteresis = _pConst[b.P + 5], rate = _pConst[b.P + 6], lag = _pConst[b.P + 8];
        double gain = P(bus, b.P + 7);
        double output;
        if (reset)
        {
            st[s + LMem] = 0.0;
            st[s + LSpin] = 0;
            st[s + LDir] = 0;
            st[s + LLast] = 0.0;
            output = 0.0;
        }
        else
        {
            if (set)
            {
                double input = In(bus, b, 0) - st[s + LLast];
                double inputDelta = input - st[s + LMem];
                if (Math.Abs(inputDelta) >= hysteresis)
                {
                    // FGLinearActuator keeps versus in an int: a property is truncated, then reduced to -1, 0 or 1.
                    int versus = _pVar[b.P + 2] >= 0 ? (int)P(bus, b.P + 2) : (int)_pConst[b.P + 2];
                    if (_pVar[b.P + 2] >= 0)
                        versus = versus >= 1 ? 1 : versus <= -1 ? -1 : 0;
                    int direction = (int)st[s + LDir];
                    if (Math.Abs(inputDelta) <= module * rate)
                    {
                        if (inputDelta > 0.0)
                            direction = 1;
                        else if (inputDelta < 0.0)
                            direction = -1;
                    }
                    st[s + LDir] = direction;
                    if (versus == 0 || versus == direction)
                    {
                        st[s + LMem] = input;
                        if (Math.Abs(inputDelta) >= module * rate)
                        {
                            if (inputDelta < 0)
                                st[s + LSpin]++;
                            else
                                st[s + LSpin]--;
                        }
                    }
                    else if (versus != 0 && direction != 0 && versus != direction)
                    {
                        st[s + LLast] += inputDelta;
                    }
                }
            }
            double bias = P(bus, b.P + 3);
            output = gain * (bias + st[s + LMem] + module * st[s + LSpin]);
        }
        if (lag > 0.0)
        {
            double lagInput = output;
            output = st[s + LCa] * (lagInput + st[s + LLagIn]) + st[s + LLagOut] * st[s + LCb];
            st[s + LLagIn] = lagInput;
            st[s + LLagOut] = output;
        }
        SetOutput(bus, b, output);
    }
}
