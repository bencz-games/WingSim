using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace WingSim.FgImport;

/// <summary>What to convert: a JSBSim script, the JSBSim root it runs from and the WingSim package it is for.</summary>
public sealed class ScriptOptions
{
    /// <summary>The JSBSim script (<c>&lt;runscript&gt;</c>).</summary>
    public string ScriptFile { get; set; } = "";

    /// <summary>
    /// The JSBSim root (<c>aircraft/&lt;name&gt;/&lt;name&gt;.xml</c> and the initialisation files): the gear units the
    /// script's <c>gear/unit[i]</c> name and the initial condition. Null: the script's folder's parent.
    /// </summary>
    public string? JsbsimRoot { get; set; }

    /// <summary>The WingSim package the scenario is for (its <c>package.json</c> id and its gear legs).</summary>
    public string PackageDirectory { get; set; } = "";

    /// <summary>The start state when the initial condition is in the air (<c>approach</c>, <c>cruise</c>); null: listed as not converted.</summary>
    public string? AirStart { get; set; }
}

/// <summary>A converted script: the scenario JSON and what had no WingSim equivalent.</summary>
/// <param name="Json">The <c>wingsim.scenario/1</c> document, with a comment header naming the source and the omissions.</param>
/// <param name="NotConverted">Every element left out, with why.</param>
public sealed record ScriptConversion(string Json, IReadOnlyList<string> NotConverted);

/// <summary>
/// Converts a JSBSim script (<c>FGScript</c>: <c>&lt;use&gt;</c>, <c>&lt;run&gt;</c>, <c>&lt;event&gt;</c> with
/// <c>&lt;condition&gt;</c>, <c>&lt;delay&gt;</c>, <c>persistent</c>, <c>&lt;set&gt;</c> with FG_STEP / FG_RAMP) into a
/// WingSim scenario (research 14 A1 §4.2, FECHA 3.3), so JSBSim's test cases can be flown by WingSim. Only what has an
/// equivalent is converted; the rest is listed (<see cref="ScriptConversion.NotConverted"/> and the file's header).
/// <para>
/// Semantics kept from <c>FGScript::RunScript</c>: an event fires when its condition becomes true (rising edge, once, or
/// again after it went false when <c>persistent</c>), a <c>delay</c> postpones its actions (WingSim: <c>after</c> the
/// event with the same condition, or an action-less trigger event), FG_RAMP goes linearly to the value over <c>tc</c>.
/// WingSim's ramp adds its first increment in the firing step and starts from the value when the actions run, where
/// JSBSim's starts one step later from the value at the trigger: one 240 Hz step apart, and the same unless something
/// else writes the variable during a delay.
/// </para>
/// <para>
/// Property mapping (JSBSim's own names, the same for every aircraft; WingSim's host-standard variables): the pilot's
/// controls (<c>fcs/*-cmd-norm</c>: elevator and rudder change sign, JSBSim's being nose down and nose left), the
/// throttles and brakes, an engine's start lever (<c>propulsion/cutoff_cmd</c> on <c>propulsion/active_engine</c>), air
/// data, attitude, N1/N2, and <c>gear/unit[i]/WOW</c> through the JSBSim aircraft's <c>&lt;contact&gt;</c> list matched by
/// position to the package's <c>gear.strut</c> legs (nose, left and right main).
/// </para>
/// </summary>
public static class ScriptConverter
{
    private const double KnotsToMps = 1852.0 / 3600.0;
    private const double FeetToMetres = 0.3048;
    private const double StepSeconds = 1.0 / 240;

    private readonly record struct Mapping(string Variable, double Scale, double Offset);

    // JSBSim property (index placeholder {i} for engine/throttle arrays) → WingSim variable (index {n} = i + 1).
    private static readonly Dictionary<string, Mapping> Properties = new(StringComparer.Ordinal)
    {
        ["fcs/aileron-cmd-norm"] = new("controls.roll", 1, 0),
        ["fcs/elevator-cmd-norm"] = new("controls.pitch", -1, 0),
        ["fcs/rudder-cmd-norm"] = new("controls.yaw", -1, 0),
        ["fcs/throttle-cmd-norm[{i}]"] = new("controls.throttle.{n}", 1, 0),
        ["fcs/left-brake-cmd-norm"] = new("controls.brakes.left", 1, 0),
        ["fcs/right-brake-cmd-norm"] = new("controls.brakes.right", 1, 0),
        ["velocities/vc-kts"] = new("airdata.ias_kt", 1, 0),
        ["velocities/ve-kts"] = new("airdata.eas_kt", 1, 0),
        ["velocities/vtrue-kts"] = new("airdata.tas_mps", KnotsToMps, 0),
        ["velocities/vt-fps"] = new("airdata.tas_mps", FeetToMetres, 0),
        ["velocities/mach"] = new("airdata.mach", 1, 0),
        ["velocities/h-dot-fps"] = new("airdata.vs_fpm", 60, 0),
        ["position/h-sl-ft"] = new("airdata.altitude_msl_m", FeetToMetres, 0),
        ["position/h-sl-meters"] = new("airdata.altitude_msl_m", 1, 0),
        ["position/h-agl-ft"] = new("airdata.height_agl_m", FeetToMetres, 0),
        ["aero/alpha-deg"] = new("airdata.alpha_deg", 1, 0),
        ["aero/beta-deg"] = new("airdata.beta_deg", 1, 0),
        ["attitude/theta-deg"] = new("attitude.pitch_deg", 1, 0),
        ["attitude/phi-deg"] = new("attitude.roll_deg", 1, 0),
        ["attitude/psi-deg"] = new("attitude.heading_deg", 1, 0),
        ["propulsion/engine[{i}]/n1"] = new("engines.{n}.n1_pct", 1, 0),
        ["propulsion/engine[{i}]/n2"] = new("engines.{n}.n2_pct", 1, 0),
    };

    private static readonly Regex Indexed = new(@"\[(\d+)\]", RegexOptions.CultureInvariant);

    /// <summary>Converts <see cref="ScriptOptions.ScriptFile"/>.</summary>
    /// <param name="options">What to convert.</param>
    /// <returns>The scenario JSON and the list of what was left out.</returns>
    public static ScriptConversion Convert(ScriptOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var notConverted = new List<string>();
        var script = XDocument.Load(options.ScriptFile).Root ?? throw new InvalidDataException($"{options.ScriptFile}: empty document.");
        if (script.Name.LocalName != "runscript")
            throw new InvalidDataException($"{options.ScriptFile}: not a JSBSim script (<runscript>).");
        string root = options.JsbsimRoot ?? Path.GetDirectoryName(Path.GetDirectoryName(Path.GetFullPath(options.ScriptFile)))!;
        var package = ReadPackage(options.PackageDirectory);

        var use = script.Element("use") ?? throw new InvalidDataException($"{options.ScriptFile}: no <use>.");
        string jsbAircraft = Attr(use, "aircraft") ?? throw new InvalidDataException($"{options.ScriptFile}: <use> names no aircraft.");
        var run = script.Element("run") ?? throw new InvalidDataException($"{options.ScriptFile}: no <run>.");
        double start = Number(Attr(run, "start") ?? "0");
        double end = Number(Attr(run, "end") ?? throw new InvalidDataException($"{options.ScriptFile}: <run> has no end."));
        if (Attr(run, "dt") is { } dtText && Math.Abs(Number(dtText) - StepSeconds) > 1e-9)
            notConverted.Add(string.Create(CultureInfo.InvariantCulture,
                $"<run dt=\"{dtText}\">: WingSim's physics runs at its fixed 240 Hz"));

        var gear = GearUnits(Path.Combine(root, "aircraft", jsbAircraft, jsbAircraft + ".xml"), package.Legs, notConverted);
        var context = new Context(gear, start, notConverted);
        foreach (var p in run.Elements("property"))
            notConverted.Add($"<property> {p.Value.Trim()}: a script-local property has no WingSim variable");

        var scenario = new JsonObject
        {
            ["schema"] = "wingsim.scenario/1",
            ["name"] = Attr(script, "name") ?? Path.GetFileNameWithoutExtension(options.ScriptFile),
        };
        if (script.Element("description")?.Value.Trim() is { Length: > 0 } description)
            scenario["description"] = description;
        scenario["aircraft"] = package.Id;

        // The initial condition: the start state; JSBSim has no parking brake (FlightGear's parking brake is its wheel
        // brakes), so a ground start releases the one WingSim's runway start state sets.
        var events = new JsonArray();
        string? initialize = Attr(use, "initialize");
        var ic = initialize is null ? null : FindInitialCondition(root, jsbAircraft, initialize, options.ScriptFile);
        string? startState = StartState(ic, initialize, options.AirStart, notConverted);
        if (startState is not null)
            scenario["start"] = new JsonObject { ["state"] = startState };
        if (startState == "runway")
        {
            events.Add(new JsonObject
            {
                ["id"] = "jsbsim-initial-condition",
                ["do"] = new JsonArray(new JsonObject { ["set"] = "controls.parking_brake", ["value"] = 0 }),
            });
        }

        var ids = new HashSet<string>(StringComparer.Ordinal) { "jsbsim-initial-condition" };
        var undelayed = new List<(string Condition, bool Persistent, string Id)>();
        foreach (var e in run.Elements("event"))
            ConvertEvent(e, context, events, ids, undelayed);
        scenario["seed"] = 0;
        scenario["events"] = events;

        if (Record(script, context) is { } record)
            scenario["record"] = record;
        scenario["end"] = new JsonObject { ["when"] = new JsonObject { ["time"] = end - start } };

        var text = new StringBuilder();
        text.Append(CultureInfo.InvariantCulture, $"// Converted from the JSBSim script {Path.GetFileName(options.ScriptFile)} (aircraft \"{jsbAircraft}\") by\n");
        text.Append("// `fgimport script` (research 14 A1 §4.2, FECHA 3.3).\n");
        if (notConverted.Count == 0)
            text.Append("// Everything was converted.\n");
        else
        {
            text.Append("// Not converted:\n");
            foreach (string item in notConverted)
                text.Append("//   - ").Append(item.Replace('\n', ' ')).Append('\n');
        }
        text.Append(scenario.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        text.Append('\n');
        return new ScriptConversion(text.ToString(), notConverted);
    }

    private sealed class Context(Dictionary<int, string> gear, double start, List<string> notConverted)
    {
        public Dictionary<int, string> Gear { get; } = gear;
        public double Start { get; } = start;
        public List<string> NotConverted { get; } = notConverted;
    }

    private static void ConvertEvent(XElement e, Context context, JsonArray events, HashSet<string> ids,
        List<(string Condition, bool Persistent, string Id)> undelayed)
    {
        string name = Attr(e, "name") ?? $"event {events.Count + 1}";
        string where = $"event \"{name}\"";
        if (Attr(e, "continuous") == "true")
        {
            context.NotConverted.Add($"{where}: continuous (re-applied while true) has no scenario equivalent; the event is left out");
            return;
        }
        bool persistent = Attr(e, "persistent") == "true";
        var conditionElement = e.Element("condition");
        if (conditionElement is null)
        {
            context.NotConverted.Add($"{where}: no condition (JSBSim refuses it); left out");
            return;
        }
        var condition = Condition(conditionElement, context, where, out bool conditionOk);
        if (!conditionOk || condition is null)
        {
            context.NotConverted.Add($"{where}: its condition cannot be expressed; the event is left out");
            return;
        }
        string conditionKey = condition.ToJsonString();
        double delay = e.Element("delay") is { } d ? Number(d.Value) : 0;

        var actions = new JsonArray();
        int activeEngine = -1;
        foreach (var set in e.Elements("set"))
        {
            if (Action(set, context, where, ref activeEngine) is { } action)
                actions.Add(action);
        }
        if (actions.Count == 0)
        {
            context.NotConverted.Add($"{where}: no action left; the event is left out");
            return;
        }

        string id = UniqueId(name, ids);
        var converted = new JsonObject { ["id"] = id };
        if (delay > 0)
        {
            // JSBSim delays the actions after the condition fires: WingSim's 'after' an event that fires with it.
            string? partner = null;
            foreach (var u in undelayed)
            {
                if (u.Condition == conditionKey && u.Persistent == persistent)
                {
                    partner = u.Id;
                    break;
                }
            }
            if (partner is null)
            {
                partner = UniqueId(name + " trigger", ids);
                var trigger = new JsonObject { ["id"] = partner, ["when"] = condition.DeepClone() };
                if (persistent)
                    trigger["repeat"] = new JsonObject();
                trigger["do"] = new JsonArray();
                events.Add(trigger);
                undelayed.Add((conditionKey, persistent, partner));
            }
            converted["after"] = new JsonObject { ["event"] = partner, ["seconds"] = delay };
        }
        else
        {
            converted["when"] = condition;
            if (persistent)
                converted["repeat"] = new JsonObject();
            undelayed.Add((conditionKey, persistent, id));
        }
        converted["do"] = actions;
        events.Add(converted);
    }

    private static JsonObject? Action(XElement set, Context context, string where, ref int activeEngine)
    {
        string property = (Attr(set, "name") ?? "").Trim();
        string what = $"{where}: <set name=\"{property}\">";
        if (set.Element("function") is not null)
        {
            context.NotConverted.Add($"{what}: a <function> value is not converted");
            return null;
        }
        string? valueText = Attr(set, "value");
        if (valueText is null)
        {
            context.NotConverted.Add($"{what}: no value");
            return null;
        }
        double value = Number(valueText);
        string type = (Attr(set, "type") ?? "").ToLowerInvariant();
        if (type.Contains("delta", StringComparison.Ordinal))
        {
            context.NotConverted.Add($"{what}: FG_DELTA (relative to the value at the trigger) has no scenario equivalent");
            return null;
        }
        string action = (Attr(set, "action") ?? "").ToLowerInvariant();
        bool ramp = action.Contains("ramp", StringComparison.Ordinal);
        if (action.Contains("exp", StringComparison.Ordinal))
        {
            context.NotConverted.Add($"{what}: FG_EXP (first-order approach) has no scenario equivalent");
            return null;
        }
        double tc = Attr(set, "tc") is { } tcText ? Number(tcText) : 1;

        // An engine's start lever: JSBSim's cutoff command acts on the active engine (−1: all).
        if (property == "propulsion/active_engine")
        {
            activeEngine = (int)value;
            return null;
        }
        if (property == "propulsion/cutoff_cmd")
        {
            string target = activeEngine < 0 ? "controls.engine.*.fuel_control" : $"controls.engine.{activeEngine + 1}.fuel_control";
            if (ramp)
            {
                context.NotConverted.Add($"{what}: a ramped start lever is not converted");
                return null;
            }
            return new JsonObject { ["set"] = target, ["value"] = 1 - value };
        }

        if (!TryMap(property, context, out var mapping))
        {
            context.NotConverted.Add($"{what}: no WingSim equivalent (aircraft-specific or not mapped)");
            return null;
        }
        double mapped = mapping.Scale * value + mapping.Offset;
        if (ramp)
            return new JsonObject { ["ramp"] = mapping.Variable, ["to"] = mapped, ["seconds"] = tc };
        return new JsonObject { ["set"] = mapping.Variable, ["value"] = mapped };
    }

    /// <summary>A JSBSim condition (lines "property op value", nested conditions, logic AND/OR) as a scenario condition.</summary>
    private static JsonObject? Condition(XElement element, Context context, string where, out bool ok)
    {
        ok = true;
        var parts = new List<JsonObject>();
        string logic = Attr(element, "logic") ?? "AND";
        if (logic is not ("AND" or "OR"))
        {
            context.NotConverted.Add($"{where}: unknown condition logic '{logic}'");
            ok = false;
            return null;
        }
        foreach (var line in element.Nodes().OfType<XText>().SelectMany(t => t.Value.Split('\n')))
        {
            string test = line.Trim();
            if (test.Length == 0)
                continue;
            var c = Test(test, context, where);
            if (c is null)
            {
                ok = false;
                return null;
            }
            parts.Add(c);
        }
        foreach (var child in element.Elements("condition"))
        {
            var c = Condition(child, context, where, out bool childOk);
            if (!childOk || c is null)
            {
                ok = false;
                return null;
            }
            parts.Add(c);
        }
        if (parts.Count == 0)
        {
            ok = false;
            return null;
        }
        if (parts.Count == 1)
            return parts[0];
        var list = new JsonArray();
        foreach (var p in parts)
            list.Add(p);
        return new JsonObject { [logic == "AND" ? "all" : "any"] = list };
    }

    private static JsonObject? Test(string test, Context context, string where)
    {
        string[] words = test.Split((char[])[' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
        if (words.Length != 3)
        {
            context.NotConverted.Add($"{where}: test \"{test}\" is not 'property op value'");
            return null;
        }
        string op = words[1] switch
        {
            "<" or "lt" or "LT" => "lt",
            "<=" or "le" or "LE" => "le",
            ">" or "gt" or "GT" => "gt",
            ">=" or "ge" or "GE" => "ge",
            "==" or "eq" or "EQ" => "eq",
            "!=" or "ne" or "NE" => "ne",
            _ => "",
        };
        if (op.Length == 0)
        {
            context.NotConverted.Add($"{where}: test \"{test}\": unknown comparison '{words[1]}'");
            return null;
        }
        if (!double.TryParse(words[2], NumberStyles.Float, CultureInfo.InvariantCulture, out double value))
        {
            context.NotConverted.Add($"{where}: test \"{test}\" compares with a property, not a number");
            return null;
        }
        string property = words[0];
        double sign = 1;
        if (property.StartsWith('-'))
        {
            sign = -1;
            property = property[1..];
        }
        if (property == "simulation/sim-time-sec")
        {
            // Scenario time runs from the script's start; WingSim's time condition is "at or after".
            double t = sign * value - context.Start;
            if (sign > 0 && op == "ge")
                return new JsonObject { ["time"] = t };
            if (sign > 0 && op == "gt")
                return new JsonObject { ["time"] = t + StepSeconds / 2 }; // the first 240 Hz step strictly after t
            context.NotConverted.Add($"{where}: test \"{test}\": only 'time at or after' is a scenario condition");
            return null;
        }
        if (!TryMap(property, context, out var mapping))
        {
            context.NotConverted.Add($"{where}: test \"{test}\": {property} has no WingSim equivalent");
            return null;
        }
        // jsb = sign·p and wingsim = scale·p + offset: the bound moves with the map, a negative factor flips the comparison.
        double factor = mapping.Scale * sign;
        double bound = factor * value + mapping.Offset;
        if (factor < 0)
            op = op switch { "lt" => "gt", "le" => "ge", "gt" => "lt", "ge" => "le", _ => op };
        return new JsonObject { ["var"] = mapping.Variable, [op] = bound };
    }

    private static bool TryMap(string property, Context context, out Mapping mapping)
    {
        mapping = default;
        var wow = Regex.Match(property, @"^gear/unit\[(\d+)\]/WOW$", RegexOptions.CultureInvariant);
        if (wow.Success)
        {
            int unit = int.Parse(wow.Groups[1].Value, CultureInfo.InvariantCulture);
            if (!context.Gear.TryGetValue(unit, out var leg))
                return false;
            mapping = new Mapping(leg + ".wow", 1, 0);
            return true;
        }
        if (Properties.TryGetValue(property, out mapping))
            return !mapping.Variable.Contains('{', StringComparison.Ordinal);
        // Indexed arrays: fcs/throttle-cmd-norm[i], propulsion/engine[i]/n1 (no index = [0], as JSBSim's property tree reads it).
        var m = Indexed.Match(property);
        string key = m.Success ? Indexed.Replace(property, "[{i}]", 1) : property + "[{i}]";
        int index = m.Success ? int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) : 0;
        if (!Properties.TryGetValue(key, out var template))
            return false;
        mapping = template with { Variable = template.Variable.Replace("{n}", (index + 1).ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal) };
        return true;
    }

    /// <summary>JSBSim's <c>&lt;output&gt;</c> (its rate and the mapped properties) as the scenario's trace.</summary>
    private static JsonObject? Record(XElement script, Context context)
    {
        var output = script.Element("output");
        if (output is null)
            return null;
        var vars = new JsonArray();
        foreach (var p in output.Elements("property"))
        {
            string property = p.Value.Trim();
            if (TryMap(property, context, out var mapping) && mapping.Scale == 1 && mapping.Offset == 0)
                vars.Add(mapping.Variable);
            else
                context.NotConverted.Add($"<output> property {property}: not recorded (no WingSim variable in the same unit)");
        }
        foreach (var flag in output.Elements().Where(x => x.Name.LocalName != "property"))
            context.NotConverted.Add($"<output> <{flag.Name.LocalName}>: JSBSim's output groups are not converted; list the variables");
        if (vars.Count == 0)
            return null;
        double rate = Attr(output, "rate") is { } r ? Number(r) : 20;
        return new JsonObject { ["rateHz"] = rate, ["vars"] = vars };
    }

    private static XElement? FindInitialCondition(string root, string aircraft, string initialize, string scriptFile)
    {
        foreach (string candidate in new[]
                 {
                     Path.Combine(root, "aircraft", aircraft, initialize + ".xml"),
                     Path.Combine(root, "aircraft", aircraft, initialize),
                     Path.Combine(Path.GetDirectoryName(Path.GetFullPath(scriptFile))!, initialize + ".xml"),
                 })
        {
            if (File.Exists(candidate))
                return XDocument.Load(candidate).Root;
        }
        return null;
    }

    /// <summary>The package start state the JSBSim initial condition corresponds to: on the ground at rest → runway.</summary>
    private static string? StartState(XElement? ic, string? initialize, string? airStart, List<string> notConverted)
    {
        if (ic is null)
        {
            notConverted.Add($"initial condition '{initialize}': not found; the scenario starts from the setup's start");
            return null;
        }
        if ((Attr(ic, "version") ?? "1").StartsWith('2'))
        {
            notConverted.Add($"initial condition '{initialize}': JSBSim's version 2 format is not read");
            return airStart;
        }
        // Version 1 (FGInitialCondition::Load_v1): <altitude> and <altitudeAGL> are above the ground, <altitudeMSL> is not.
        double speed = 0;
        foreach (string name in new[] { "ubody", "vbody", "wbody", "vc", "vt", "ve", "vground", "mach", "vnorth", "veast", "vdown" })
        {
            if (ic.Element(name) is { } v)
                speed = Math.Max(speed, Math.Abs(Number(v.Value)));
        }
        double agl = ic.Element("altitude") is { } h ? Length(h) : ic.Element("altitudeAGL") is { } a ? Length(a) : double.PositiveInfinity;
        if (speed < 1e-6 && agl < 10)
        {
            // <running> n starts engine n (−1: all); none: every engine off.
            var running = ic.Elements("running").Select(r => (int)Number(r.Value)).ToList();
            if (running.Count == 0)
                notConverted.Add("initial condition: JSBSim's engines start off, WingSim's runway start state has them running");
            else if (!running.Contains(-1))
                notConverted.Add($"initial condition: JSBSim runs only engine(s) {string.Join(", ", running)}, WingSim's runway start state runs them all");
            return "runway";
        }
        if (airStart is not null)
        {
            notConverted.Add($"initial condition in the air: the package's '{airStart}' start state (not JSBSim's position, speed and attitude)");
            return airStart;
        }
        notConverted.Add("initial condition in the air: no WingSim start state chosen (--air-start approach|cruise)");
        return null;
    }

    private static double Length(XElement e) => (Attr(e, "unit") ?? "FT").ToUpperInvariant() switch
    {
        "IN" => Number(e.Value) / 12,
        "M" => Number(e.Value) / FeetToMetres,
        _ => Number(e.Value),
    };

    /// <summary>
    /// JSBSim's contact units (every <c>&lt;contact&gt;</c> in order, as <c>gear/unit[i]</c> counts them) matched to the
    /// package's gear legs by position: the foremost is the nose, the others by side.
    /// </summary>
    private static Dictionary<int, string> GearUnits(string aircraftFile, List<(string Variables, double X, double Y)> legs, List<string> notConverted)
    {
        var units = new Dictionary<int, string>();
        if (!File.Exists(aircraftFile))
        {
            notConverted.Add($"{aircraftFile}: not found; gear/unit[i] is not converted");
            return units;
        }
        var contacts = XDocument.Load(aircraftFile).Root?.Element("ground_reactions")?.Elements("contact").ToList() ?? [];
        var bogeys = new List<(int Unit, double X, double Y)>();
        for (int i = 0; i < contacts.Count; i++)
        {
            if (Attr(contacts[i], "type") != "BOGEY" || contacts[i].Element("location") is not { } loc)
                continue;
            // JSBSim's structural frame: x aft, y right.
            bogeys.Add((i, Number(loc.Element("x")!.Value), Number(loc.Element("y")!.Value)));
        }
        if (bogeys.Count == 0 || legs.Count == 0)
            return units;
        var jsbNose = bogeys.MinBy(b => b.X);
        var wsNose = legs.MaxBy(l => l.X); // WingSim's body frame: x forward
        units[jsbNose.Unit] = wsNose.Variables;
        foreach (var b in bogeys.Where(b => b.Unit != jsbNose.Unit))
        {
            var match = legs.Where(l => l.Variables != wsNose.Variables && Math.Sign(l.Y) == Math.Sign(b.Y)).ToList();
            if (match.Count == 1)
                units[b.Unit] = match[0].Variables;
            else
                notConverted.Add($"gear/unit[{b.Unit}] ({Attr(contacts[b.Unit], "name")}): no single package leg on its side");
        }
        return units;
    }

    private static (string Id, List<(string Variables, double X, double Y)> Legs) ReadPackage(string directory)
    {
        var options = new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
        using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, "package.json")), options);
        string id = manifest.RootElement.GetProperty("id").GetString() ?? throw new InvalidDataException($"{directory}: package.json has no id.");
        string flightModel = manifest.RootElement.TryGetProperty("flightModel", out var fm) && fm.GetString() is { } f ? f : "flight_model.json";
        var legs = new List<(string, double, double)>();
        string path = Path.Combine(directory, flightModel);
        if (File.Exists(path))
        {
            using var model = JsonDocument.Parse(File.ReadAllText(path), options);
            CollectStruts(model.RootElement, legs);
        }
        return (id, legs);
    }

    private static void CollectStruts(JsonElement e, List<(string, double, double)> legs)
    {
        switch (e.ValueKind)
        {
            case JsonValueKind.Object:
                if (e.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.String && type.GetString() == "gear.strut"
                    && e.TryGetProperty("variables", out var vars) && e.TryGetProperty("contact", out var contact) && contact.GetArrayLength() >= 2)
                {
                    legs.Add((vars.GetString()!, contact[0].GetDouble(), contact[1].GetDouble()));
                }
                foreach (var p in e.EnumerateObject())
                    CollectStruts(p.Value, legs);
                break;
            case JsonValueKind.Array:
                foreach (var item in e.EnumerateArray())
                    CollectStruts(item, legs);
                break;
        }
    }

    private static string UniqueId(string name, HashSet<string> ids)
    {
        string slug = Regex.Replace(name.ToLowerInvariant(), "[^a-z0-9]+", "-", RegexOptions.CultureInvariant).Trim('-');
        if (slug.Length == 0)
            slug = "event";
        string id = slug;
        for (int n = 2; !ids.Add(id); n++)
            id = $"{slug}-{n}";
        return id;
    }

    private static string? Attr(XElement e, string name) => e.Attribute(name)?.Value;

    private static double Number(string text) => double.Parse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture);
}
