using System.Globalization;
using System.Xml.Linq;
using WingSim.Systems.Document;

namespace WingSim.FgImport;

/// <summary>
/// FlightGear property-rule files (<c>&lt;autopilot&gt;</c>, <c>&lt;property-rule&gt;</c> PropertyLists) →
/// <see cref="SystemDocument"/> of kind <c>fg-rules</c>. Each element is routed as FlightGear's <c>configure</c> chain
/// routes it (the filter implementation first, then <c>DigitalFilter</c>, <c>AnalogComponent</c>, <c>Component</c>), so
/// an element FlightGear ignores (a <c>&lt;gain&gt;</c> on a noise-spike filter) is ignored here and reported.
/// Instrument and recorder configurations in the same folder are not rules and are reported as such.
/// </summary>
public sealed class FgRuleImporter(ImportContext ctx, PropertyListReader? initialValues)
{
    private static readonly HashSet<string> Rules = new(StringComparer.Ordinal)
    {
        "filter", "flipflop", "logic", "pid-controller", "pi-simple-controller", "predict-simple", "state-machine",
    };

    /// <summary>Elements each filter implementation reads (digitalfilter.cxx configure methods).</summary>
    private static readonly Dictionary<string, string[]> FilterParams = new(StringComparer.Ordinal)
    {
        ["gain"] = ["gain"],
        ["reciprocal"] = ["gain"],
        ["derivative"] = ["gain", "filter-time"],
        ["exponential"] = ["gain", "filter-time"],
        ["double-exponential"] = ["gain", "filter-time"],
        ["high-pass"] = ["gain", "filter-time"],
        ["moving-average"] = ["samples"],
        ["noise-spike"] = ["max-rate-of-change"],
        ["rate-limit"] = ["max-rate-of-change", "min-rate-of-change"],
        ["integrator"] = ["gain", "u_min", "u_max"],
        ["damped-oscillation"] = ["gain", "a", "b", "c"],
        ["lead-lag"] = ["gain", "filter-time-a", "filter-time-b"],
        ["coherent-noise"] = ["amplitude"],
    };

    private static readonly HashSet<string> ComponentElements = new(StringComparer.Ordinal) { "name", "update-interval-secs", "debug", "enable" };

    /// <summary>Imports one PropertyList file of rules.</summary>
    /// <param name="file">The file.</param>
    /// <param name="relativeName">Its name relative to the aircraft.</param>
    /// <param name="source">Source line.</param>
    /// <param name="licence">Licence.</param>
    /// <param name="rateHz">Rate group of the rules.</param>
    /// <returns>The document (null when the file holds no rules).</returns>
    public SystemDocument? Import(string file, string relativeName, string source, string licence, double rateHz)
    {
        var root = XDocument.Load(file).Root ?? throw new InvalidDataException($"{file}: empty.");
        ctx.File = relativeName;
        ctx.Jsbsim = false;
        var doc = new SystemDocument
        {
            Name = Path.GetFileNameWithoutExtension(file),
            Source = source,
            Licence = licence,
            Kind = SystemDocument.FgRulesKind,
            BaseRateHz = rateHz,
        };
        var channel = new ChannelSpec { Name = doc.Name };
        int index = 0;
        foreach (var el in root.Elements())
        {
            string kind = el.Name.LocalName;
            ctx.Where = (string?)el.Element("name") is { } n ? n.Trim() : $"{kind}[{index}]";
            index++;
            if (kind is "property" or "property-root" or "params")
            {
                if (kind == "property")
                    ctx.Issue("interface-property", "interface <property> of the rule file not imported");
                continue;
            }
            if (!Rules.Contains(kind))
            {
                ctx.Issue("not-a-rule/" + kind, $"<{kind}> is not a property rule (instrument, recorder or sound configuration)");
                continue;
            }
            try
            {
                var block = Rule(el, doc);
                channel.Blocks.Add(block);
                ctx.CountComponent("fg:" + kind + (block.Type is { } t && kind == "filter" ? ":" + t : ""));
            }
            catch (UnsupportedException ex)
            {
                ctx.Issue(ex.Construct, ex.Message + " — rule not imported");
            }
        }
        if (channel.Blocks.Count == 0)
            return null;
        doc.Channels.Add(channel);
        return doc;
    }

    private BlockSpec Rule(XElement el, SystemDocument doc)
    {
        string kind = el.Name.LocalName;
        var b = new BlockSpec { Name = ctx.Where };
        if (kind == "state-machine")
            throw new UnsupportedException("state-machine", "state machine");
        // pid-controller, pi-simple-controller and predict-simple read their <config> children as their own.
        var children = el.Elements().SelectMany(c => c.Name.LocalName == "config" && kind is "pid-controller" or "pi-simple-controller" or "predict-simple" ? c.Elements() : [c]).ToList();
        switch (kind)
        {
            case "filter":
            {
                b.Op = "fg_filter";
                string type = (el.Element("type")?.Value ?? "").Trim();
                if (!FilterParams.TryGetValue(type, out var accepted))
                    throw new UnsupportedException("filter/" + type, $"filter type '{type}'");
                b.Type = type;
                foreach (var c in children)
                {
                    string name = c.Name.LocalName;
                    if (name == "type")
                        continue;
                    if (accepted.Contains(name))
                    {
                        (b.Params ??= new(StringComparer.Ordinal)).GetOrAdd(name).Add(Value(c, 1.0));
                        continue;
                    }
                    if (type == "coherent-noise" && name is "discrete-resolution" or "absolute")
                    {
                        (b.Constants ??= new(StringComparer.Ordinal))[name] = Scalar(c);
                        continue;
                    }
                    if (name == "initialize-to")
                    {
                        b.InitializeTo = c.Value.Trim();
                        continue;
                    }
                    if (!Analog(c, b, doc))
                        Common(c, b);
                }
                break;
            }
            case "pid-controller":
            case "pi-simple-controller":
            case "predict-simple":
            {
                b.Op = kind switch { "pid-controller" => "fg_pid", "pi-simple-controller" => "fg_pi_simple", _ => "fg_predict" };
                string[] lists = kind switch
                {
                    "pid-controller" => ["Kp", "Ti", "Td"],
                    "pi-simple-controller" => ["Kp", "Ki"],
                    _ => ["seconds", "filter-gain"],
                };
                foreach (var c in children)
                {
                    string name = c.Name.LocalName;
                    if (lists.Contains(name))
                    {
                        (b.Params ??= new(StringComparer.Ordinal)).GetOrAdd(name).Add(Value(c, 0.0));
                        continue;
                    }
                    if (kind == "pid-controller" && name is "Ts" or "beta" or "alpha" or "gamma" or "startup-its" or "startup-current")
                    {
                        (b.Constants ??= new(StringComparer.Ordinal))[name] = Scalar(c);
                        continue;
                    }
                    if (name == "type")
                    {
                        ctx.Issue("pid/type", "<type> on a controller is not read by FlightGear");
                        continue;
                    }
                    if (!Analog(c, b, doc))
                        Common(c, b);
                }
                break;
            }
            case "flipflop":
            case "logic":
            {
                b.Op = kind == "flipflop" ? "fg_flipflop" : "fg_logic";
                int inputs = 0, outputs = 0;
                foreach (var c in children)
                {
                    string name = c.Name.LocalName;
                    switch (name)
                    {
                        case "input":
                        {
                            string inputName = (string?)c.Element("name") is { } n ? n.Trim() : $"Input{inputs}";
                            inputs++;
                            (b.Conditions ??= []).Add(new NamedCondition { Name = inputName, Condition = ConditionOf(c) });
                            break;
                        }
                        case "output":
                        {
                            string outputName = (string?)c.Element("name") is { } n ? n.Trim() : $"Output{outputs}";
                            outputs++;
                            string? path = c.Element("property")?.Value.Trim() ?? (c.HasElements ? null : c.Value.Trim());
                            if (path is null)
                            {
                                ctx.Issue("output", "digital output without a property");
                                break;
                            }
                            (b.DigitalOutputs ??= []).Add(new DigitalOutput
                            {
                                Name = outputName,
                                Var = ctx.Var(path, RefRole.Write),
                                Inverted = c.Element("inverted") is { } inv && Bool(inv) ? true : null,
                            });
                            break;
                        }
                        case "inverted":
                            b.Inverted = Bool(c) ? true : null;
                            break;
                        case "type" when kind == "flipflop":
                            b.Type = c.Value.Trim();
                            break;
                        case "S" or "set" or "R" or "reset" or "J" or "K" or "D" or "clock" when kind == "flipflop":
                        {
                            string key = name switch { "set" => "S", "reset" => "R", _ => name };
                            var list = b.Conditions ??= [];
                            list.RemoveAll(x => x.Name == key);
                            list.Add(new NamedCondition { Name = key, Condition = ConditionOf(c) });
                            break;
                        }
                        case "time" when kind == "flipflop":
                            (b.Params ??= new(StringComparer.Ordinal)).GetOrAdd("time").Add(Value(c, 0.0));
                            break;
                        default:
                            Common(c, b);
                            break;
                    }
                }
                if (kind == "flipflop" && b.Type is not ("RS" or "SR" or "JK" or "D" or "T" or "monostable"))
                    throw new UnsupportedException("flipflop/" + b.Type, $"flip-flop type '{b.Type}'");
                b.Conditions?.Sort((x, y) => string.CompareOrdinal(x.Name, y.Name));
                b.DigitalOutputs?.Sort((x, y) => string.CompareOrdinal(x.Name, y.Name));
                break;
            }
        }
        return b;
    }

    /// <summary>AnalogComponent::configure: inputs, outputs, reference, limits, period, feedback.</summary>
    private bool Analog(XElement c, BlockSpec b, SystemDocument doc)
    {
        switch (c.Name.LocalName)
        {
            case "feedback-if-disabled":
                b.FeedbackIfDisabled = Bool(c) ? true : null;
                return true;
            case "output":
            {
                var props = c.Elements().Where(x => x.Name.LocalName is "property" or "prop").Select(x => x.Value.Trim()).ToList();
                if (props.Count == 0)
                    props.Add(c.Value.Trim());
                foreach (string p in props)
                    (b.Out ??= []).Add(ctx.Var(p, RefRole.Write));
                return true;
            }
            case "input":
                (b.Inputs ??= []).Add(Value(c, 0.0, doc));
                ctx.CountConstruct("fg:input");
                return true;
            case "reference":
                (b.Reference ??= []).Add(Value(c, 0.0, doc));
                return true;
            case "min" or "u_min":
                (b.Min ??= []).Add(Value(c, 0.0, doc));
                return true;
            case "max" or "u_max":
                (b.Max ??= []).Add(Value(c, 0.0, doc));
                return true;
            case "period":
                b.Period = Period(c);
                return true;
        }
        return false;
    }

    /// <summary>Component::configure: name, update interval, debug, enable; anything else is unknown to FlightGear.</summary>
    private void Common(XElement c, BlockSpec b)
    {
        string name = c.Name.LocalName;
        switch (name)
        {
            case "name" or "debug" or "params":
                return;
            case "update-interval-secs":
                b.Interval = Scalar(c);
                ctx.CountConstruct("fg:update-interval-secs");
                return;
            case "enable":
            {
                var enable = new FgEnable();
                if (c.Element("condition") is { } cond)
                {
                    enable.Condition = ConditionOf(cond);
                }
                else
                {
                    if ((c.Element("property") ?? c.Element("prop")) is { } p)
                        enable.Var = ctx.Var(p.Value.Trim(), RefRole.Read);
                    if (c.Element("value") is { } v)
                    {
                        if (Param.TryParseNumber(v.Value, out double d))
                            enable.Value = d;
                        else
                            ctx.Issue("enable/value", $"enable compares with the string '{v.Value.Trim()}'");
                    }
                    if (c.Element("honor-passive") is not null)
                        ctx.Issue("honor-passive", "passive mode is not modelled");
                }
                b.Enable = enable;
                ctx.CountConstruct("fg:enable");
                return;
            }
        }
        ctx.Issue("unknown/" + name, $"<{name}> is not read by FlightGear for this rule (ignored)");
    }

    private FgPeriod Period(XElement c) => new()
    {
        Min = c.Element("min") is { } min ? Value(min, 0.0) : new FgValue(),
        Max = c.Element("max") is { } max ? Value(max, 0.0) : new FgValue(),
    };

    /// <summary>simgear::Value::parse.</summary>
    private FgValue Value(XElement cfg, double fallback, SystemDocument? doc = null)
    {
        var v = new FgValue { Value = fallback };
        if (cfg.Element("condition") is { } cond)
            v.Condition = ConditionOf(cond);
        if (cfg.Element("scale") is { } scale)
            v.Scale = Value(scale, 1.0);
        if (cfg.Element("offset") is { } offset)
            v.Offset = Value(offset, 0.0);
        if (cfg.Element("max") is { } max)
            v.Max = Value(max, 0.0);
        if (cfg.Element("min") is { } min)
            v.Min = Value(min, 0.0);
        if (cfg.Element("abs") is { } abs)
            v.Abs = Bool(abs) ? true : null;
        if (cfg.Element("period") is { } period)
            v.Period = Period(period);
        var valueNode = cfg.Element("value");
        if (valueNode is not null)
            v.Value = Scalar(valueNode);
        if (cfg.Element("expression") is { } expression)
        {
            var first = expression.Elements().FirstOrDefault() ?? throw new UnsupportedException("expression", "empty expression");
            v.Expression = Expression(first);
            ctx.CountConstruct("fg:expression");
            return v;
        }
        if (cfg.Element("property-path") is not null)
            throw new UnsupportedException("property-path", "indirect <property-path> value");
        if ((cfg.Element("property") ?? cfg.Element("prop")) is { } prop)
        {
            v.Var = ctx.Var(prop.Value.Trim(), RefRole.Read);
            if (valueNode is not null)
            {
                // initPropertyFromInitialValue: FlightGear writes the property at load.
                double s = v.Scale is { IsPlainConstant: true } sc ? sc.Value : 1.0;
                double o = v.Offset is { IsPlainConstant: true } oc ? oc.Value : 0.0;
                if (doc is not null)
                    doc.Properties.Add(new PropertyDeclaration { Name = ctx.Var(prop.Value.Trim(), RefRole.Declare), Initial = s != 0 ? (v.Value - o) / s : 0, Source = prop.Value.Trim() });
                v.Value = 0;
            }
            return v;
        }
        if (valueNode is null && !cfg.HasElements)
        {
            string text = cfg.Value.Trim();
            if (text.Length > 0)
            {
                if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double d))
                    v.Value = d;
                else
                    v.Var = ctx.Var(text, RefRole.Read);
            }
        }
        return v;
    }

    /// <summary>A FlightGear <c>&lt;condition&gt;</c> element (the sound importer reads sound files with the same grammar).</summary>
    /// <param name="node">The condition element.</param>
    /// <returns>The condition.</returns>
    internal FgCondition ReadCondition(XElement node) => ConditionOf(node);

    /// <summary>A FlightGear expression (the first child of an <c>&lt;expression&gt;</c> element).</summary>
    /// <param name="e">The expression's root element.</param>
    /// <returns>The expression.</returns>
    internal Expr ReadExpression(XElement e) => Expression(e);

    /// <summary>sgReadCondition: the element's children joined by AND.</summary>
    private FgCondition ConditionOf(XElement node)
    {
        ctx.CountConstruct("fg:condition");
        var and = new FgCondition { Kind = "and" };
        foreach (var child in node.Elements())
            if (Condition(child) is { } c)
                and.Children.Add(c);
        if (!node.HasElements && node.Value.Trim().Length > 0)
            ctx.Issue("condition/text", "condition with text and no children (always true in FlightGear)");
        return and.Children.Count == 1 ? and.Children[0] : and;
    }

    private FgCondition? Condition(XElement e)
    {
        string name = e.Name.LocalName;
        switch (name)
        {
            case "property":
                return new FgCondition { Kind = "var", Var = ctx.Var(e.Value.Trim(), RefRole.Read) };
            case "not":
                foreach (var child in e.Elements())
                    if (Condition(child) is { } c)
                        return new FgCondition { Kind = "not", Children = [c] };
                return null;
            case "and":
            case "or":
            {
                var group = new FgCondition { Kind = name };
                foreach (var child in e.Elements())
                    if (Condition(child) is { } c)
                        group.Children.Add(c);
                return group;
            }
            case "true":
                return new FgCondition { Kind = "true" };
            case "false":
                return new FgCondition { Kind = "false" };
            case "less-than" or "less-than-equals" or "greater-than" or "greater-than-equals" or "equals" or "not-equals":
                return Comparison(e, name switch
                {
                    "less-than" => "lt",
                    "less-than-equals" => "le",
                    "greater-than" => "gt",
                    "greater-than-equals" => "ge",
                    "equals" => "eq",
                    _ => "ne",
                });
            default:
                // readCondition returns nothing for an unknown name (a <name> in a logic input, a comment-like tag).
                if (name != "name")
                    ctx.Issue("condition/" + name, $"<{name}> is not a condition (ignored, as in FlightGear)");
                return null;
        }
    }

    private FgCondition Comparison(XElement e, string kind)
    {
        var kids = e.Elements().ToList();
        if (kids.Count is < 2 or > 3)
            throw new UnsupportedException("comparison", "comparison without two or three children");
        var cmp = new FgCondition { Kind = kind };
        string? leftType = null;
        PropertyEnumeration? leftEnum = null;
        for (int i = 0; i < kids.Count; i++)
        {
            var k = kids[i];
            string n = k.Name.LocalName;
            if (i == 2)
                n = n.Replace("precision-", "", StringComparison.Ordinal);
            Expr operand;
            switch (n)
            {
                case "property":
                {
                    string path = k.Value.Trim();
                    operand = Expr.Variable(ctx.Var(path, RefRole.Read));
                    if (i == 0)
                    {
                        leftType = DeclaredType(path);
                        ctx.Enumerations.TryGetValue(WingSim.Systems.Naming.FgPropertyPath.Parse(path, false).Canonical, out leftEnum);
                    }
                    break;
                }
                case "value":
                {
                    string text = k.Value.Trim();
                    if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double d))
                    {
                        // A string: the code of the left property's enumeration (equality only, as strings compare).
                        if (leftEnum is null)
                            throw new UnsupportedException("comparison/string", $"comparison with the string '{text}'");
                        if (kind is not ("eq" or "ne"))
                            throw new UnsupportedException("comparison/string-order", $"ordering comparison with the string '{text}'");
                        if (!leftEnum.Values.TryGetValue(text, out d))
                            throw new InvalidDataException($"{ctx.File} {ctx.Where}: '{text}' is not in the enumeration of {leftEnum.Fg}.");
                        ctx.CountConstruct("fg:enum-comparison");
                        operand = Expr.Const(d);
                        break;
                    }
                    if (i == 0)
                        ctx.Issue("comparison/value-left", "comparison with a <value> on the left: FlightGear compares strings, numbers here");
                    operand = Expr.Const(d);
                    break;
                }
                case "expression":
                    operand = Expression(k.Elements().FirstOrDefault() ?? throw new UnsupportedException("expression", "empty expression"));
                    break;
                default:
                    throw new UnsupportedException("comparison/" + n, $"comparison operand <{n}>");
            }
            cmp.Operands.Add(operand);
        }
        // doComparison follows the type of the left property: an int compares truncated values, a bool their truth.
        if (leftType is "int" or "long")
        {
            ctx.CountConstruct("fg:int-comparison");
            cmp.Operands[0] = Expr.Operation("integer", cmp.Operands[0]);
            cmp.Operands[1] = Expr.Operation("integer", cmp.Operands[1]);
        }
        else if (leftType == "bool")
        {
            ctx.CountConstruct("fg:bool-comparison");
            cmp.Operands[0] = Expr.Operation("nq", cmp.Operands[0], Expr.Const(0));
            cmp.Operands[1] = Expr.Operation("nq", cmp.Operands[1], Expr.Const(0));
            if (cmp.Operands.Count == 3)
                cmp.Operands.RemoveAt(2);
        }
        return cmp;
    }

    private string? DeclaredType(string path)
    {
        if (initialValues is null)
            return null;
        var parsed = WingSim.Systems.Naming.FgPropertyPath.Parse(path, false);
        return initialValues.Types.GetValueOrDefault(parsed.Canonical);
    }

    /// <summary>SGReadDoubleExpression.</summary>
    private Expr Expression(XElement e)
    {
        string name = e.Name.LocalName;
        ctx.CountConstruct("fg-expr:" + name);
        var kids = e.Elements().ToList();
        switch (name)
        {
            case "value":
                return Expr.Const(Scalar(e));
            case "property":
                return Expr.Variable(ctx.Var(e.Value.Trim(), RefRole.Read));
            case "table":
            {
                var spec = new InterpSpec();
                Expr? input = null;
                foreach (var k in kids)
                {
                    switch (k.Name.LocalName)
                    {
                        case "entry":
                            spec.X.Add(k.Element("ind") is { } ind ? Scalar(ind) : 0.0);
                            spec.Y.Add(k.Element("dep") is { } dep ? Scalar(dep) : 0.0);
                            break;
                        case "mode":
                            spec.Nearest = k.Value.Trim() == "nearest" ? true : null;
                            break;
                        default:
                            input = Expression(k);
                            break;
                    }
                }
                spec.Input = input ?? throw new UnsupportedException("fg-expr:table", "table without an input");
                if (spec.X.Count == 0)
                    throw new UnsupportedException("fg-expr:table", "table without entries");
                return new Expr { Interp = spec };
            }
            case "clip":
            {
                double lo = e.Element("clipMin") is { } mn ? Scalar(mn) : double.MinValue;
                double hi = e.Element("clipMax") is { } mx ? Scalar(mx) : double.MaxValue;
                var input = kids.FirstOrDefault(k => k.Name.LocalName is not ("clipMin" or "clipMax")) ?? throw new UnsupportedException("fg-expr:clip", "clip without an input");
                return Expr.Operation("clip", Expression(input), Expr.Const(lo), Expr.Const(hi));
            }
        }
        string? op = name switch
        {
            "abs" or "fabs" => "abs",
            "sqr" => "sqr",
            "div" => "fg_div",
            "mod" => "fg_mod",
            "sum" => "sum",
            "difference" or "dif" => "difference",
            "prod" or "product" => "product",
            "min" => "min",
            "max" => "max",
            "acos" or "asin" or "atan" or "ceil" or "cos" or "cosh" or "exp" or "floor" or "sin" or "sinh" or "tan" or "tanh" => name,
            "log" => "fg_log",
            "log10" => "fg_log10",
            "sqrt" => "fg_sqrt",
            "deg2rad" => "toradians",
            "rad2deg" => "todegrees",
            "atan2" => "atan2",
            "pow" => "pow",
            _ => null,
        };
        if (op is null)
            throw new UnsupportedException("fg-expr:" + name, $"expression <{name}>");
        int arity = op switch
        {
            "sum" or "difference" or "product" or "min" or "max" => -1,
            "fg_div" or "fg_mod" or "atan2" or "pow" => 2,
            _ => 1,
        };
        if (arity > 0 && kids.Count != arity)
            throw new UnsupportedException("fg-expr:" + name, $"<{name}> with {kids.Count} operands");
        if (arity < 0 && kids.Count < 1)
            throw new UnsupportedException("fg-expr:" + name, $"<{name}> without operands");
        return Expr.Operation(op, kids.Select(Expression));
    }

    private static double Scalar(XElement e)
    {
        string text = e.Value.Trim();
        if (text is "true")
            return 1;
        if (text is "false")
            return 0;
        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) ? d : 0.0;
    }

    private static bool Bool(XElement e) => Scalar(e) != 0;
}

internal static class DictionaryExtensions
{
    public static List<FgValue> GetOrAdd(this Dictionary<string, List<FgValue>> d, string key)
    {
        if (!d.TryGetValue(key, out var list))
            d[key] = list = [];
        return list;
    }
}
