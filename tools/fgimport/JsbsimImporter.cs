using System.Globalization;
using System.Xml.Linq;
using WingSim.Systems.Document;

namespace WingSim.FgImport;

/// <summary>
/// JSBSim <c>&lt;system&gt;</c>, <c>&lt;flight_control&gt;</c> and <c>&lt;autopilot&gt;</c> files → <see cref="SystemDocument"/>,
/// component by component as <c>FGFCS::Load</c> and the component constructors read them
/// (<c>references/jsbsim/src/models/FGFCS.cpp</c>, <c>flight_control/*.cpp</c>, <c>math/FGFunction.cpp</c>,
/// <c>math/FGTable.cpp</c>, <c>math/FGCondition.cpp</c>), including what JSBSim silently ignores (a test with a
/// lower-case <c>logic</c>, a misspelt <c>&lt;default&gt;</c>, a quantisation name with a slash), which is reported.
/// </summary>
public sealed class JsbsimImporter(ImportContext ctx)
{
    private static readonly HashSet<string> Components = new(StringComparer.Ordinal)
    {
        "lag_filter", "lead_lag_filter", "washout_filter", "second_order_filter", "pure_gain", "scheduled_gain", "aerosurface_scale",
        "summer", "deadband", "switch", "kinematic", "fcs_function", "pid", "integrator", "actuator", "sensor", "accelerometer",
        "magnetometer", "gyro", "waypoint_heading", "waypoint_distance", "angle", "distributor", "linear_actuator",
    };

    /// <summary>Imports one file.</summary>
    /// <param name="file">The XML file.</param>
    /// <param name="relativeName">Its name relative to the aircraft (for reports).</param>
    /// <param name="source">The source line of the document (file and revision).</param>
    /// <param name="licence">Licence of the source.</param>
    /// <returns>The document.</returns>
    public SystemDocument Import(string file, string relativeName, string source, string licence)
    {
        var root = XDocument.Load(file, LoadOptions.SetLineInfo).Root ?? throw new InvalidDataException($"{file}: empty.");
        ctx.File = relativeName;
        ctx.Jsbsim = true;
        var doc = new SystemDocument
        {
            Name = Path.GetFileNameWithoutExtension(file),
            Source = source,
            Licence = licence,
            Kind = SystemDocument.JsbsimKind,
            BaseRateHz = 120,
        };
        foreach (var prop in root.Elements("property"))
        {
            ctx.Where = "property";
            string path = DataLine(prop);
            double value = (string?)prop.Attribute("value") is { } v && Param.TryParseNumber(v, out double d) ? d : 0.0;
            doc.Properties.Add(new PropertyDeclaration { Name = ctx.Var(path, RefRole.Declare), Initial = value, Source = path });
        }
        foreach (var unknown in root.Elements().Where(e => e.Name.LocalName is not ("property" or "channel" or "fileheader" or "description")))
        {
            ctx.Where = unknown.Name.LocalName;
            ctx.Issue("system/" + unknown.Name.LocalName, $"top-level <{unknown.Name.LocalName}> not imported");
        }
        foreach (var channel in root.Elements("channel"))
        {
            var ch = new ChannelSpec { Name = (string?)channel.Attribute("name") ?? "" };
            if ((string?)channel.Attribute("execrate") is { } rate)
                ch.Execrate = Math.Max(1, (int)double.Parse(rate, CultureInfo.InvariantCulture));
            if ((string?)channel.Attribute("execute") is { } execute)
            {
                ctx.Where = ch.Name;
                ch.Enable = ctx.Var(execute, RefRole.Read);
            }
            foreach (var el in channel.Elements())
            {
                string kind = el.Name.LocalName;
                ctx.Where = $"{ch.Name}/{(string?)el.Attribute("name") ?? kind}";
                if (!Components.Contains(kind))
                {
                    if (kind is not ("description" or "documentation"))
                        ctx.Issue("unknown-component", $"<{kind}> is not an FCS component (JSBSim skips it too)");
                    continue;
                }
                try
                {
                    var block = Component(el);
                    if (block is not null)
                    {
                        ch.Blocks.Add(block);
                        ctx.CountComponent(kind);
                    }
                }
                catch (UnsupportedException ex)
                {
                    ctx.Issue(ex.Construct, ex.Message + " — component not imported");
                }
            }
            doc.Channels.Add(ch);
        }
        return doc;
    }

    private BlockSpec? Component(XElement el)
    {
        string kind = el.Name.LocalName;
        var b = new BlockSpec { Op = kind, Name = (string?)el.Attribute("name") ?? "" };
        foreach (var unsupported in new[] { "init" })
            if (el.Element(unsupported) is not null)
                throw new UnsupportedException(kind + "/" + unsupported, $"<{unsupported}> in a component");

        // FGFCSComponent: <input>s, <output>s (first, before the component's own property), <clipto>, <delay>.
        var inputs = el.Elements("input").Select(i => ctx.Var(DataLine(i), RefRole.Read)).ToList();
        var outputs = el.Elements("output").Select(o => ctx.Var(DataLine(o), RefRole.Write)).ToList();
        outputs.Add(ctx.Var(OwnProperty(b.Name), RefRole.Write));
        b.Out = outputs;
        if (inputs.Count > 0)
            b.In = inputs;
        if (el.Element("clipto") is { } clip)
        {
            if (clip.Element("min") is { } min && clip.Element("max") is { } max)
            {
                b.Clip = new ClipSpec { Min = ParamOf(DataLine(min)), Max = ParamOf(DataLine(max)), Cyclic = (string?)clip.Attribute("type") == "cyclic" ? true : null };
                ctx.CountConstruct("clipto");
            }
            else
            {
                ctx.Issue("clipto", "<clipto> without <min> and <max> is ignored (as in JSBSim)");
            }
        }
        if (el.Element("delay") is { } delay)
            b.Delay = DelayFrames(delay);

        switch (kind)
        {
            case "switch":
                Switch(el, b);
                break;
            case "fcs_function":
                b.Function = Function(el.Element("function") ?? throw new UnsupportedException("fcs_function", "fcs_function without <function>"));
                if (b.In is { Count: > 1 })
                    b.In = [b.In[0]];
                break;
            case "pure_gain":
            case "scheduled_gain":
            case "aerosurface_scale":
                if (el.Element("gain") is { } gain)
                    b.Gain = ParamOf(DataLine(gain));
                if (kind == "scheduled_gain")
                    b.Table = Table(el.Element("table") ?? throw new UnsupportedException("scheduled_gain", "scheduled_gain without a table"));
                if (kind == "aerosurface_scale")
                {
                    if (el.Element("domain") is { } domain && domain.Element("min") is { } dmin && domain.Element("max") is { } dmax)
                        b.Domain = [Number(dmin), Number(dmax)];
                    var range = el.Element("range") ?? throw new UnsupportedException("aerosurface_scale", "aerosurface_scale without a range");
                    b.Range = [Number(range.Element("min") ?? throw new UnsupportedException("aerosurface_scale", "range without min")),
                        Number(range.Element("max") ?? throw new UnsupportedException("aerosurface_scale", "range without max"))];
                    if (el.Element("zero_centered") is { } zc && DataLine(zc) is "0" or "false")
                        b.ZeroCentered = false;
                }
                break;
            case "summer":
                if (el.Element("bias") is { } bias)
                    b.Bias = Number(bias);
                break;
            case "deadband":
                if (el.Element("width") is { } width)
                    b.Width = ParamOf(DataLine(width));
                if (el.Element("gain") is { } dgain)
                    b.Gain = new Param(Number(dgain));
                break;
            case "lag_filter":
            case "lead_lag_filter":
            case "washout_filter":
            case "second_order_filter":
                b.C1 = Coefficient(el, "c1");
                b.C2 = Coefficient(el, "c2");
                b.C3 = Coefficient(el, "c3");
                b.C4 = Coefficient(el, "c4");
                b.C5 = Coefficient(el, "c5");
                b.C6 = Coefficient(el, "c6");
                break;
            case "pid":
                if ((string?)el.Attribute("type") == "standard")
                    b.Standard = true;
                b.Kp = Coefficient(el, "kp");
                b.Ki = Coefficient(el, "ki");
                b.Kd = Coefficient(el, "kd");
                if (el.Element("ki") is { } ki)
                    b.Integrator = (string?)ki.Attribute("type") is "rect" or "trap" or "ab3" or "ab2" ? (string)ki.Attribute("type")! : "ab2";
                PidExtras(el, b);
                break;
            case "integrator":
                // FGFCS::Load: <integrator> is a <pid> with ki = c1 and trapezoidal integration unless c1 says otherwise.
                b.Op = "pid";
                var c1 = el.Element("c1") ?? throw new UnsupportedException("integrator", "integrator without <c1>");
                b.Ki = ParamOf(DataLine(c1));
                b.Integrator = (string?)c1.Attribute("type") is "rect" or "trap" or "ab2" or "ab3" ? (string)c1.Attribute("type")! : "trap";
                PidExtras(el, b);
                break;
            case "actuator":
                Actuator(el, b);
                break;
            case "sensor":
            case "accelerometer":
            case "gyro":
            case "magnetometer":
                Sensor(el, b);
                break;
            case "kinematic":
            {
                var traverse = el.Element("traverse") ?? throw new UnsupportedException("kinematic", "kinematic without <traverse>");
                var settings = traverse.Elements("setting").ToList();
                b.Detents = [.. settings.Select(s => Number(s.Element("position") ?? throw new UnsupportedException("kinematic", "setting without position")))];
                b.Times = [.. settings.Select(s => Number(s.Element("time") ?? throw new UnsupportedException("kinematic", "setting without time")))];
                if (el.Element("noscale") is not null)
                    b.NoScale = true;
                if (b.Detents.Count <= 1)
                    throw new UnsupportedException("kinematic", "kinematic with fewer than two settings");
                break;
            }
            case "angle":
                b.Operands = [AngleOperand(el, "source_angle", "source"), AngleOperand(el, "target_angle", "target")];
                b.Unit = (string?)el.Attribute("unit");
                b.In = null;
                break;
            case "waypoint_heading":
            case "waypoint_distance":
                b.Operands = [.. WaypointRoles.Select(r => AngleOperand(el, r, r))];
                b.Unit = (string?)el.Attribute("unit");
                b.In = null;
                break;
            case "distributor":
                Distributor(el, b);
                break;
            case "linear_actuator":
                LinearActuator(el, b);
                break;
        }
        return b;
    }

    /// <summary>FGFCSComponent::bind: a name without a slash is <c>fcs/&lt;name&gt;</c> in lower case, spaces as dashes.</summary>
    private static string OwnProperty(string name)
    {
        if (name.Contains('/', StringComparison.Ordinal))
            return name;
        var chars = name.Select(c => char.IsUpper(c) ? char.ToLowerInvariant(c) : char.IsWhiteSpace(c) ? '-' : c).ToArray();
        return "fcs/" + new string(chars);
    }

    private int? DelayFrames(XElement delay)
    {
        string text = DataLine(delay);
        double value;
        if (!Param.TryParseNumber(text, out value))
        {
            ctx.Issue("delay", $"delay given by the property '{text}' is evaluated at load in JSBSim; taken as 0");
            ctx.Var(text, RefRole.Read);
            value = 0;
        }
        ctx.CountConstruct("delay");
        string type = (string?)delay.Attribute("type") ?? "";
        // JSBSim: frames as given, or time / channel dt (dt · execrate); another type is an error there: no delay.
        double channelDt = (1.0 / 120.0) * ((double?)delay.Parent?.Parent?.Attribute("execrate") ?? 1.0);
        return type switch
        {
            "frames" => (int)value,
            "" or "time" => (int)(value / channelDt),
            _ => 0,
        };
    }

    private void Switch(XElement el, BlockSpec b)
    {
        if (el.Element("default") is { } def)
        {
            if ((string?)def.Attribute("value") is { Length: > 0 } dv)
            {
                b.Default = ParamOf(dv);
                ctx.CountConstruct("default");
            }
            else
            {
                ctx.Issue("switch/default", "<default> without a value is ignored (as in JSBSim)");
            }
        }
        foreach (var odd in el.Elements().Where(e => e.Name.LocalName is not ("default" or "test" or "output" or "input" or "clipto" or "delay" or "description")))
            ctx.Issue("switch/" + odd.Name.LocalName, $"<{odd.Name.LocalName}> in a switch is ignored by JSBSim (default 0)");
        var tests = new List<SwitchTest>();
        foreach (var test in el.Elements("test"))
        {
            try
            {
                var cond = Condition(test);
                string? value = (string?)test.Attribute("value");
                if (string.IsNullOrEmpty(value))
                    throw new UnsupportedException("switch/test", "test without a value");
                tests.Add(new SwitchTest { Value = ParamOf(value), Condition = cond });
                ctx.CountConstruct("test");
            }
            catch (UnsupportedException ex)
            {
                // FGSwitch logs and skips a malformed test.
                ctx.Issue(ex.Construct, ex.Message + " — the test is ignored, as JSBSim does");
            }
        }
        b.Tests = tests;
    }

    /// <summary>FGCondition from a <c>&lt;test&gt;</c>-like element (data lines and nested elements of the same name).</summary>
    private JsbCondition Condition(XElement el)
    {
        string logic = (string?)el.Attribute("logic") ?? "";
        if (logic.Length > 0 && logic is not ("AND" or "OR"))
            throw new UnsupportedException("logic", $"unrecognised logic '{logic}'");
        var cond = new JsbCondition { Or = logic == "OR" };
        foreach (string line in DataLines(el))
        {
            string[] parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length != 3)
                throw new UnsupportedException("condition", $"condition '{line}' has {parts.Length} elements");
            if (!ComparisonOps.Contains(parts[1]))
                throw new UnsupportedException("condition", $"unknown comparison '{parts[1]}'");
            string left = ctx.Var(parts[0], RefRole.Read);
            string right = Param.TryParseNumber(parts[2], out _) ? parts[2] : ctx.Var(parts[2], RefRole.Read);
            cond.Children.Add(new JsbCondition { Text = $"{left} {parts[1]} {right}" });
        }
        foreach (var child in el.Elements())
        {
            if (child.Name != el.Name)
                throw new UnsupportedException("condition", $"unrecognised tag <{child.Name.LocalName}> in a condition");
            cond.Children.Add(Condition(child));
        }
        if (cond.Children.Count == 0)
            throw new UnsupportedException("condition", "empty condition");
        return cond.Children.Count == 1 && cond.Children[0].Text is not null && !cond.Or ? cond.Children[0] : cond;
    }

    private static readonly string[] WaypointRoles = ["target_latitude", "target_longitude", "source_latitude", "source_longitude"];
    private static readonly string[] GyroInputs = ["velocities/p-rad_sec", "velocities/q-rad_sec", "velocities/r-rad_sec"];

    private static readonly string[] AccelerometerInputs =
    [
        "accelerations/udot-ft_sec2", "accelerations/vdot-ft_sec2", "accelerations/wdot-ft_sec2",
        "accelerations/pdot-rad_sec2", "accelerations/qdot-rad_sec2", "accelerations/rdot-rad_sec2",
        "velocities/p-rad_sec", "velocities/q-rad_sec", "velocities/r-rad_sec",
        "inertia/cg-x-in", "inertia/cg-y-in", "inertia/cg-z-in",
    ];

    private static readonly string[] MagnetometerInputs =
    [
        "magnetometer/field-north-nt", "magnetometer/field-east-nt", "magnetometer/field-down-nt",
        "attitude/phi-rad", "attitude/theta-rad", "attitude/psi-rad",
    ];

    private static readonly HashSet<string> ComparisonOps = new(StringComparer.Ordinal)
    {
        "!=", "<", "<=", "==", ">", ">=", "EQ", "GE", "GT", "LE", "LT", "NE", "eq", "ge", "gt", "le", "lt", "ne",
    };

    private Param? Coefficient(XElement el, string name) => el.Element(name) is { } c ? ParamOf(DataLine(c)) : null;

    private void PidExtras(XElement el, BlockSpec b)
    {
        if (el.Element("trigger") is { } trigger)
            b.Trigger = ctx.Var(DataLine(trigger), RefRole.Read);
        if (el.Element("pvdot") is { } pvdot)
            b.Pvdot = ctx.Var(DataLine(pvdot), RefRole.Read);
    }

    private void Actuator(XElement el, BlockSpec b)
    {
        if (el.Element("deadband_width") is { } dw)
            b.Deadband = Number(dw);
        if (el.Element("hysteresis_width") is { } hw)
            b.Hysteresis = Number(hw);
        foreach (var rate in el.Elements("rate_limit"))
        {
            var p = ParamOf(DataLine(rate));
            string sense = (string?)rate.Attribute("sense") ?? "";
            if (rate.Attribute("sense") is null)
            {
                b.RateUp = p;
                b.RateDown = p;
            }
            else if (sense.StartsWith("incr", StringComparison.Ordinal))
            {
                b.RateUp = p;
            }
            else if (sense.StartsWith("decr", StringComparison.Ordinal))
            {
                b.RateDown = p;
            }
            ctx.CountConstruct("rate_limit");
        }
        if (el.Element("bias") is { } bias)
            b.Bias = Number(bias);
        if (el.Element("lag") is { } lag)
        {
            b.Lag = ParamOf(DataLine(lag));
            ctx.CountConstruct("lag");
        }
    }

    private void Sensor(XElement el, BlockSpec b)
    {
        if (el.Element("quantization") is { } q)
        {
            var spec = new QuantizationSpec
            {
                Bits = q.Element("bits") is { } bits ? (int)Number(bits) : 0,
                Min = q.Element("min") is { } min ? Number(min) : 0,
                Max = q.Element("max") is { } max ? Number(max) : 0,
            };
            string name = (string?)q.Attribute("name") ?? "";
            if (name.Length > 0)
            {
                if (name.Contains('/', StringComparison.Ordinal))
                    ctx.Issue("quantization/name", $"quantisation name '{name}' contains a slash: JSBSim does not tie it, so nothing writes it");
                else
                    spec.Out = ctx.Var("fcs/" + name.ToLowerInvariant().Replace(' ', '-'), RefRole.Write);
            }
            b.Quantization = spec;
            ctx.CountConstruct("quantization");
        }
        if (el.Element("bias") is { } bias)
            b.Bias = Number(bias);
        if (el.Element("gain") is { } gain)
            b.Gain = new Param(Number(gain));
        if (el.Element("drift_rate") is { } drift)
            b.DriftRate = Number(drift);
        if (el.Element("lag") is { } lag)
            b.Lag = new Param(Number(lag));
        if (el.Element("noise") is { } noise)
        {
            b.Noise = new NoiseSpec
            {
                Variance = Number(noise),
                Absolute = (string?)noise.Attribute("variation") == "ABSOLUTE" ? true : null,
                Gaussian = (string?)noise.Attribute("distribution") == "GAUSSIAN" ? true : null,
            };
        }
        string kind = el.Name.LocalName;
        if (kind == "sensor")
            return;
        b.Axis = el.Element("axis") is { } axis ? DataLine(axis).ToUpperInvariant() switch { "Y" => 2, "Z" => 3, _ => 1 } : 1;
        if (el.Element("orientation") is { } o)
            b.Orientation = [Angle(o, "roll"), Angle(o, "pitch"), Angle(o, "yaw")];
        if (el.Element("location") is { } loc)
            b.Location = [Length(loc, "x"), Length(loc, "y"), Length(loc, "z")];
        // The vector inputs JSBSim takes from its models, as properties of the property map.
        b.In = kind switch
        {
            "gyro" => [.. GyroInputs.Select(p => ctx.Var(p, RefRole.Read))],
            "accelerometer" => [.. AccelerometerInputs.Select(p => ctx.Var(p, RefRole.Read))],
            _ => [.. MagnetometerInputs.Select(p => ctx.Var(p, RefRole.Read))],
        };
        ctx.Issue(kind, $"{kind}: the vector input comes from the property map (JSBSim reads its models directly)");
    }

    private static double Angle(XElement triplet, string axis)
    {
        double v = triplet.Element(axis) is { } e ? Number(e) : 0;
        return (string?)triplet.Attribute("unit") == "DEG" ? v * Math.PI / 180 : v;
    }

    private static double Length(XElement triplet, string axis)
    {
        double v = triplet.Element(axis) is { } e ? Number(e) : 0;
        return ((string?)triplet.Attribute("unit"))?.ToUpperInvariant() switch
        {
            "FT" => v * 12,
            "M" => v / 0.0254,
            _ => v,
        };
    }

    private UnitVariable AngleOperand(XElement el, string element, string role)
    {
        var e = el.Element(element) ?? throw new UnsupportedException(el.Name.LocalName, $"missing <{element}>");
        return new UnitVariable { Role = role, Var = ctx.Var(DataLine(e), RefRole.Read), Unit = (string?)e.Attribute("unit") };
    }

    private void Distributor(XElement el, BlockSpec b)
    {
        string type = (string?)el.Attribute("type") ?? "";
        if (type is not ("inclusive" or "exclusive"))
            throw new UnsupportedException("distributor", "distributor type must be inclusive or exclusive");
        b.Exclusive = type == "exclusive" ? true : null;
        b.Cases = [];
        foreach (var c in el.Elements("case"))
        {
            var spec = new DistributorCase { Test = c.Element("test") is { } t ? Condition(t) : null };
            foreach (var p in c.Elements("property"))
            {
                string value = (string?)p.Attribute("value") ?? "0";
                spec.Assign.Add(new Assignment { Var = ctx.Var(DataLine(p), RefRole.Write), Value = ParamOf(value) });
            }
            b.Cases.Add(spec);
        }
    }

    private void LinearActuator(XElement el, BlockSpec b)
    {
        var settings = new Dictionary<string, Param>(StringComparer.Ordinal);
        foreach (string name in new[] { "set", "reset", "versus", "bias" })
            if (el.Element(name) is { } e)
                settings[name] = ParamOf(DataLine(e));
        foreach (string name in new[] { "module", "hysteresis", "lag", "rate" })
            if (el.Element(name) is { } e)
                settings[name] = new Param(Number(e));
        if (el.Element("gain") is { } gain)
            b.Gain = new Param(Number(gain));
        b.Settings = settings;
    }

    // ---- functions and tables ---------------------------------------------------------------------------------------

    /// <summary>FGFunction: a <c>&lt;function&gt;</c> holds exactly one operation.</summary>
    public Expr Function(XElement fn)
    {
        if ((string?)fn.Attribute("name") is { Length: > 0 } fname)
            ctx.Issue("function/name", $"named function '{fname}' (a property in JSBSim) is not published");
        var ops = fn.Elements().ToList();
        if (ops.Count != 1)
            throw new UnsupportedException("function", $"<function> must hold one operation, holds {ops.Count}");
        return Operation(ops[0]);
    }

    private Expr Operation(XElement e)
    {
        string op = e.Name.LocalName;
        ctx.CountConstruct("fn:" + op);
        if ((string?)e.Attribute("name") is { Length: > 0 } named && op is not ("table" or "t"))
            ctx.Issue("function/name", $"named operation '{named}' (a property in JSBSim) is not published");
        switch (op)
        {
            case "property":
            case "p":
            {
                string text = DataLine(e);
                if (text.Contains('#', StringComparison.Ordinal))
                    throw new UnsupportedException("property/#", $"'#' in '{text}' (templated per engine)");
                if (e.Attribute("apply") is not null)
                    throw new UnsupportedException("property/apply", "template function applied to a property");
                return Expr.Variable(ctx.Var(text, RefRole.Read));
            }
            case "value":
            case "v":
                return Expr.Const(Number(e));
            case "pi":
                return Expr.Const(Math.PI);
            case "table":
            case "t":
                if ((string?)e.Attribute("type") == "internal")
                    throw new UnsupportedException("table/internal", "internal table nested in a function");
                return new Expr { Table = Table(e) };
            case "random":
            case "urandom":
            {
                ctx.Issue(op, $"<{op}> uses WingSim's deterministic generator, not JSBSim's");
                bool gaussian = op == "random";
                double a = Attr(e, gaussian ? "mean" : "lower", gaussian ? 0.0 : -1.0);
                double bb = Attr(e, gaussian ? "stddev" : "upper", 1.0);
                ulong seed = (string?)e.Attribute("seed") is { } s && ulong.TryParse(s, CultureInfo.InvariantCulture, out ulong sv) ? sv : 0;
                return new Expr { Random = new RandomSpec { Gaussian = gaussian, A = a, B = bb, Seed = seed } };
            }
        }
        string mapped = op switch
        {
            "nq" => "nq",
            _ => op,
        };
        if (!WingSim.Systems.Runtime.SystemGraph.SupportedOperations.Contains(mapped) || op.StartsWith("fg_", StringComparison.Ordinal) ||
            op is "clip" or "sqr" or "sinh" or "cosh" or "tanh")
            throw new UnsupportedException("fn:" + op, $"function operation <{op}>");
        var args = e.Elements().Select(Operation).ToList();
        return Expr.Operation(mapped, args);
    }

    private static double Attr(XElement e, string name, double fallback) =>
        (string?)e.Attribute(name) is { } s && Param.TryParseNumber(s, out double v) ? v : fallback;

    /// <summary>FGTable: 1D, 2D or nested by breakpoints, with the lookup variables.</summary>
    public TableSpec Table(XElement t)
    {
        ctx.CountConstruct("table");
        if ((string?)t.Attribute("name") is { Length: > 0 } tname)
            ctx.Issue("table/name", $"named table '{tname}' (a property in JSBSim) is not published");
        var axes = new SortedDictionary<int, string>();
        foreach (var iv in t.Elements("independentVar"))
        {
            string lookup = (string?)iv.Attribute("lookup") ?? "";
            int axis = lookup switch
            {
                "" or "row" or "axis1" => 0,
                "column" or "axis2" => 1,
                "table" or "axis3" => 2,
                _ when lookup.StartsWith("axis", StringComparison.Ordinal) && int.TryParse(lookup[4..], CultureInfo.InvariantCulture, out int n) && n >= 1 => n - 1,
                _ => throw new UnsupportedException("table", $"lookup axis '{lookup}'"),
            };
            if (DataLine(iv).Contains('#', StringComparison.Ordinal))
                throw new UnsupportedException("property/#", "'#' in a table lookup");
            axes[axis] = ctx.Var(DataLine(iv), RefRole.Read);
        }
        for (int i = 0; i < axes.Count; i++)
            if (!axes.ContainsKey(i))
                throw new UnsupportedException("table", $"missing lookup axis {i + 1}");
        var data = t.Elements("tableData").ToList();
        TableSpec spec;
        if (data.Count == 1 && data[0].Attribute("breakPoint") is null)
        {
            spec = Leaf(data[0]);
        }
        else if (data.Count >= 1)
        {
            spec = Nested(t);
            ctx.CountConstruct("table/breakPoint");
        }
        else
        {
            throw new UnsupportedException("table", "table without <tableData>");
        }
        spec.Axes = [.. axes.Values];
        int dims = Dimensions(spec);
        if (dims != spec.Axes.Count)
            throw new UnsupportedException("table", $"{dims}D table with {spec.Axes.Count} lookup variables");
        ctx.CountConstruct(dims switch { 1 => "table/1D", 2 => "table/2D", _ => "table/3D+" });
        return spec;
    }

    private static int Dimensions(TableSpec t) => t.Tables is { Count: > 0 } subs ? Dimensions(subs[0]) + 1 : t.Columns is null ? 1 : 2;

    private static TableSpec Nested(XElement parent)
    {
        var spec = new TableSpec { Breakpoints = [], Tables = [] };
        foreach (var child in parent.Elements("tableData"))
        {
            string bp = (string?)child.Attribute("breakPoint") ?? throw new UnsupportedException("table", "missing breakPoint on <tableData>");
            spec.Breakpoints.Add(double.Parse(bp, CultureInfo.InvariantCulture));
            spec.Tables.Add(child.Elements("tableData").Any() ? Nested(child) : Leaf(child));
        }
        return spec;
    }

    /// <summary>A leaf <c>&lt;tableData&gt;</c>: 1D (two numbers per line) or 2D (column keys, then key + values per line).</summary>
    private static TableSpec Leaf(XElement data)
    {
        var lines = DataLines(data).Select(l => l.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .Select(x => double.Parse(x, NumberStyles.Float, CultureInfo.InvariantCulture)).ToArray()).ToList();
        if (lines.Count == 0)
            throw new UnsupportedException("table", "empty <tableData>");
        bool twoD = lines.Count > 1 && lines[1].Length == lines[0].Length + 1;
        if (!twoD)
        {
            if (lines.Any(l => l.Length != 2))
                throw new UnsupportedException("table", "a 1D table needs two numbers per line");
            return new TableSpec { Rows = [.. lines.Select(l => l[0])], Values = [.. lines.Select(l => l[1])] };
        }
        var cols = lines[0].ToList();
        var spec = new TableSpec { Columns = cols, Rows = [], Values = [] };
        foreach (var row in lines.Skip(1))
        {
            if (row.Length != cols.Count + 1)
                throw new UnsupportedException("table", "ragged 2D table");
            spec.Rows.Add(row[0]);
            spec.Values.AddRange(row.Skip(1));
        }
        return spec;
    }

    // ---- helpers ----------------------------------------------------------------------------------------------------

    private Param ParamOf(string text)
    {
        text = text.Trim();
        return Param.TryParseNumber(text, out double v) ? new Param(v) : new Param(ctx.Var(text, RefRole.Read));
    }

    private static double Number(XElement e)
    {
        string text = DataLine(e);
        return Param.TryParseNumber(text, out double v) ? v : throw new UnsupportedException("number", $"<{e.Name.LocalName}> '{text}' is not a number");
    }

    /// <summary>JSBSim's data lines: the element's own text, line by line, trimmed, empty lines dropped.</summary>
    public static IEnumerable<string> DataLines(XElement e) =>
        e.Nodes().OfType<XText>().SelectMany(t => t.Value.Split('\n')).Select(l => l.Trim()).Where(l => l.Length > 0);

    /// <summary>The first data line.</summary>
    public static string DataLine(XElement e) => DataLines(e).FirstOrDefault() ?? "";
}

/// <summary>A construct the importer does not translate; the component (or test) is skipped and reported.</summary>
public sealed class UnsupportedException(string construct, string message) : Exception(message)
{
    /// <summary>Construct name for the report.</summary>
    public string Construct { get; } = construct;
}
