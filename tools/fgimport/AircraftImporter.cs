using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using WingSim.Systems.Document;
using WingSim.Systems.Naming;

namespace WingSim.FgImport;

/// <summary>What to import and where to write it.</summary>
public sealed class ImportOptions
{
    /// <summary>The FlightGear aircraft folder (e.g. <c>assets/aircraft/FlightGear/A320-family</c>).</summary>
    public string AircraftDirectory { get; set; } = "";

    /// <summary>The JSBSim FDM file, relative to the aircraft (e.g. <c>FDE/A320-200-CFM.xml</c>).</summary>
    public string FdmFile { get; set; } = "";

    /// <summary>The aircraft's <c>-set.xml</c>, relative to the aircraft.</summary>
    public string SetFile { get; set; } = "";

    /// <summary>The package's property map (or null for none).</summary>
    public string? MapFile { get; set; }

    /// <summary>Folder for <c>systems/*.json</c>, <c>interface.json</c> and <c>IMPORT.md</c>.</summary>
    public string OutputDirectory { get; set; } = "";

    /// <summary>Folder for the JSBSim validation manifest (null: not written).</summary>
    public string? ValidationDirectory { get; set; }

    /// <summary>The aircraft's name in source lines (e.g. <c>A320-family</c>).</summary>
    public string SourceName { get; set; } = "";

    /// <summary>The source revision (e.g. the aircraft's <c>revision.txt</c>).</summary>
    public string Revision { get; set; } = "";

    /// <summary>Licence of the source.</summary>
    public string Licence { get; set; } = "GPL-2.0-only";

    /// <summary>Rate group of the FlightGear rules, Hz.</summary>
    public double RulesRateHz { get; set; } = 60;
}

/// <summary>The outcome of an import.</summary>
public sealed class ImportResult
{
    /// <summary>The documents, in execution order.</summary>
    public List<(string File, SystemDocument Document)> Documents { get; } = [];

    /// <summary>The interface.</summary>
    public SystemInterfaceDocument Interface { get; set; } = new();

    /// <summary>The context (uses, issues, counts).</summary>
    public ImportContext Context { get; set; } = new();

    /// <summary>Pending inputs with their writer analysis.</summary>
    public List<PendingInput> Pending { get; } = [];

    /// <summary>Graph writes into the JSBSim physics subtrees.</summary>
    public List<PropertyUse> PhysicsWrites { get; } = [];

    /// <summary>Graph writes onto properties the map computes from WingSim variables (an error).</summary>
    public List<PropertyUse> ConflictingWrites { get; } = [];

    /// <summary>The map's renames (properties named apart from the mechanical rule).</summary>
    public List<PropertyRename> Renames { get; } = [];

    /// <summary>Errors that make the import fail.</summary>
    public List<string> Errors { get; } = [];

    /// <summary>The report (IMPORT.md).</summary>
    public string Report { get; set; } = "";

    /// <summary>Source files in order (relative), with their kind.</summary>
    public List<(string File, string Kind)> Sources { get; } = [];

    /// <summary>Files scanned for writers of pending inputs.</summary>
    public int ScannedFiles { get; set; }
}

/// <summary>
/// Imports the systems of a FlightGear aircraft (research 14 A2 §3.5): the JSBSim <c>&lt;system&gt;</c> files its FDM
/// loads and the property-rule files its <c>-set.xml</c> lists, named on the bus by <see cref="FgPropertyPath"/>, joined
/// to WingSim through the package's property map, with the report of what was not translated and of every input that
/// only Nasal (or the FlightGear core) produced. Deterministic: the same sources give byte-identical output.
/// </summary>
public static class AircraftImporter
{
    /// <summary>Runs the import (does not write anything).</summary>
    /// <param name="options">Options.</param>
    /// <returns>The result.</returns>
    public static ImportResult Import(ImportOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        string aircraft = Path.GetFullPath(options.AircraftDirectory);
        string aircraftName = Path.GetFileName(aircraft.TrimEnd('/'));
        string? ResolveInclude(string include)
        {
            if (include.StartsWith("Aircraft/", StringComparison.Ordinal))
            {
                string rest = include["Aircraft/".Length..];
                int slash = rest.IndexOf('/', StringComparison.Ordinal);
                if (slash > 0)
                    return Path.Combine(aircraft, rest[(slash + 1)..]);
            }
            return null;
        }

        var props = new PropertyListReader(ResolveInclude);
        props.Read(Path.Combine(aircraft, options.SetFile));

        var map = options.MapFile is { } mapFile ? PropertyMapDocument.Read(mapFile) : new PropertyMapDocument();
        var result = new ImportResult();
        var ctx = new ImportContext();
        result.Context = ctx;
        foreach (var rename in map.Renames)
            ctx.Renames[PropertyMapDocument.Canonical(rename.Fg)] = rename.Var;
        result.Renames.AddRange(map.Renames);
        foreach (var e in map.Enumerations)
            ctx.Enumerations[PropertyMapDocument.Canonical(e.Fg)] = e;

        // The JSBSim systems, in the FDM file's order (FGFDMExec loads them in order into one FCS).
        var fdm = XDocument.Load(Path.Combine(aircraft, options.FdmFile)).Root ?? throw new InvalidDataException("Empty FDM file.");
        foreach (var system in fdm.Elements("system"))
        {
            string file = (string?)system.Attribute("file") ?? throw new InvalidDataException("<system> without a file.");
            string? path = new[] { Path.Combine(aircraft, file + ".xml"), Path.Combine(aircraft, "Systems", file + ".xml"), Path.Combine(aircraft, file) }
                .FirstOrDefault(File.Exists) ?? throw new FileNotFoundException($"System file '{file}' not found.");
            result.Sources.Add((Path.GetRelativePath(aircraft, path).Replace('\\', '/'), SystemDocument.JsbsimKind));
        }
        foreach (string kind in new[] { "flight_control", "autopilot" })
            foreach (var _ in fdm.Elements(kind))
                result.Errors.Add($"Inline <{kind}> in the FDM file is not supported by the importer.");

        // The property rules, in the order of their indices under /sim/systems.
        foreach (string group in new[] { "autopilot", "property-rule" })
        {
            var entries = props.Strings
                .Where(kv => Regex.IsMatch(kv.Key, $@"^/sim\[0\]/systems\[0\]/{Regex.Escape(group)}\[\d+\]/path\[0\]$"))
                .Select(kv => (Index: int.Parse(Regex.Match(kv.Key, $@"{Regex.Escape(group)}\[(\d+)\]").Groups[1].Value, CultureInfo.InvariantCulture), Path: kv.Value))
                .OrderBy(e => e.Index);
            foreach (var (_, rulePath) in entries)
            {
                string? path = ResolveInclude(rulePath);
                if (path is null || !File.Exists(path))
                {
                    result.Errors.Add($"Rule file '{rulePath}' not found.");
                    continue;
                }
                result.Sources.Add((Path.GetRelativePath(aircraft, path).Replace('\\', '/'), SystemDocument.FgRulesKind));
            }
        }

        // Two passes: observe every reference, then name.
        for (int pass = 0; pass < 2; pass++)
        {
            ctx.Naming = pass == 1;
            var jsb = new JsbsimImporter(ctx);
            var rules = new FgRuleImporter(ctx, props);
            foreach (var (file, kind) in result.Sources)
            {
                string full = Path.Combine(aircraft, file);
                string source = $"{options.SourceName}/{file} @ {options.Revision}";
                SystemDocument? doc = kind == SystemDocument.JsbsimKind
                    ? jsb.Import(full, file, source, options.Licence)
                    : rules.Import(full, file, source, options.Licence, options.RulesRateHz);
                if (pass == 1 && doc is not null)
                    result.Documents.Add((file, doc));
            }
            // The map's properties take part in the naming too (a node indexed only in the map).
            foreach (string fg in map.Inputs.Select(e => e.Fg).Concat(map.Outputs.Select(e => e.Fg)).Concat(map.Constants.Select(c => c.Fg)))
            {
                var path = FgPropertyPath.Parse(fg, false);
                if (!ctx.Naming)
                    ctx.Namer.Observe(path);
            }
        }

        Analyse(result, props, map, aircraft, options);
        result.Report = ImportReport.Write(result, options, aircraftName);
        return result;
    }

    private static readonly string[] CoreRoots =
    [
        "/sim[0]", "/environment[0]", "/position[0]", "/orientation[0]", "/velocities[0]", "/accelerations[0]", "/surface-positions[0]",
        "/consumables[0]", "/devices[0]", "/ai[0]", "/rotors[0]", "/autopilot[0]/route-manager[0]", "/fdm[0]", "/gear[0]", "/engines[0]",
        "/instrumentation[0]", "/input[0]", "/local-weather[0]", "/environment",
    ];

    private static void Analyse(ImportResult result, PropertyListReader props, PropertyMapDocument map, string aircraft, ImportOptions options)
    {
        var ctx = result.Context;
        var mapInputs = map.Inputs.ToDictionary(e => PropertyMapDocument.Canonical(e.Fg), StringComparer.Ordinal);
        // One property may feed several WingSim variables (the A320's single flap position drives both wings' flaps).
        var mapOutputs = map.Outputs.ToLookup(e => PropertyMapDocument.Canonical(e.Fg), StringComparer.Ordinal);
        var constants = map.Constants.ToDictionary(c => PropertyMapDocument.Canonical(c.Fg), StringComparer.Ordinal);
        var physics = map.PhysicsPrefixes.Select(p => FgPropertyPath.Parse(p, false).Canonical).ToList();

        // Initial values: FlightGear loads the -set.xml before JSBSim, and an existing node keeps its value.
        foreach (var (_, doc) in result.Documents)
        {
            // A rule's <input> with <property> and <value> writes the property at load, after the -set.xml.
            if (doc.Kind == SystemDocument.JsbsimKind)
            {
                foreach (var decl in doc.Properties)
                {
                    var use = ctx.Uses.Values.FirstOrDefault(u => u.BusName == decl.Name);
                    if (use is not null && props.Numbers.TryGetValue(use.Path.Canonical, out double setValue))
                        decl.Initial = setValue;
                }
            }
            var declared = doc.Properties.Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
            foreach (var ch in doc.Channels)
            {
                foreach (var b in ch.Blocks)
                {
                    foreach (string o in WingSimOutputs(b))
                    {
                        if (declared.Contains(o))
                            continue;
                        var use = ctx.Uses.Values.FirstOrDefault(u => u.BusName == o);
                        if (use is not null && props.Numbers.TryGetValue(use.Path.Canonical, out double v) && v != 0)
                        {
                            doc.Properties.Add(new PropertyDeclaration { Name = o, Initial = v, Source = "-set.xml " + Display(use.Path) });
                            declared.Add(o);
                        }
                    }
                }
            }
            doc.Properties.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
            // A property declared twice keeps the first value (FGPropertyReader does not override).
            doc.Properties = [.. doc.Properties.GroupBy(p => p.Name).Select(g => g.First())];
        }

        var iface = new SystemInterfaceDocument { Source = $"{options.SourceName} @ {options.Revision}, map {Path.GetFileName(options.MapFile ?? "(none)")}" };
        var scan = new WriterScan(aircraft);
        result.ScannedFiles = scan.FileCount;
        foreach (var use in ctx.Uses.Values)
        {
            string canonical = use.Path.Canonical;
            bool written = use.Writers.Count > 0;
            bool read = use.Readers.Count > 0;
            if (mapInputs.TryGetValue(canonical, out var input))
            {
                if (written)
                    result.ConflictingWrites.Add(use);
                if (read)
                    iface.Inputs.Add(new InterfaceBinding { Var = use.BusName, WingSim = input.WingSim, Scale = input.Scale, Offset = input.Offset, Unit = FgPropertyPath.UnitOf(use.BusName), Source = Display(use.Path) });
                continue;
            }
            if (written)
            {
                foreach (var output in mapOutputs[canonical])
                    iface.Exports.Add(new InterfaceBinding { Var = use.BusName, WingSim = output.WingSim, Scale = output.Scale, Offset = output.Offset, Unit = FgPropertyPath.UnitOf(use.BusName), Source = Display(use.Path) });
            }
            if (written && physics.Any(p => canonical.StartsWith(p, StringComparison.Ordinal)) && !mapOutputs.Contains(canonical))
                result.PhysicsWrites.Add(use);
            if (written || !read)
                continue;
            var pending = new PendingInput { Var = use.BusName, Source = Display(use.Path) };
            if (ctx.Enumerations.TryGetValue(canonical, out var enumerated))
            {
                (pending.Writer, pending.Files) = scan.Classify(use.Path, props, CoreRoots);
                pending.Initial = enumerated.Initial is { } s ? enumerated.Values[s] : 0;
                if (pending.Files is { Count: 0 })
                    pending.Files = null;
            }
            else if (constants.TryGetValue(canonical, out var constant))
            {
                pending.Writer = "constant";
                pending.Initial = constant.Value;
            }
            else
            {
                (pending.Writer, pending.Files) = scan.Classify(use.Path, props, CoreRoots);
                pending.Initial = props.Numbers.GetValueOrDefault(canonical);
                if (pending.Files is { Count: 0 })
                    pending.Files = null;
            }
            iface.Pending.Add(pending);
        }
        // Node types (FlightGear's -set.xml type="int"/"long"/"bool") of the variables the graph writes or mirrors: a write
        // there converts as SGPropertyNode::setDoubleValue does.
        var types = new List<VariableType>();
        foreach (var use in ctx.Uses.Values)
        {
            bool graphWrites = use.Writers.Count > 0 || mapInputs.ContainsKey(use.Path.Canonical) && use.Readers.Count > 0;
            if (graphWrites && props.Types.TryGetValue(use.Path.Canonical, out string? type))
                types.Add(new VariableType { Var = use.BusName, Type = type, Source = Display(use.Path) });
        }
        types.Sort((a, b) => string.CompareOrdinal(a.Var, b.Var));
        iface.Types = types.Count > 0 ? types : null;
        var enumerations = new List<Enumeration>();
        foreach (var (canonical, e) in ctx.Enumerations)
        {
            if (!ctx.Uses.TryGetValue(canonical, out var use))
                continue;
            var values = new Dictionary<string, double>(StringComparer.Ordinal);
            foreach (var kv in e.Values.OrderBy(kv => kv.Value))
                values[kv.Key] = kv.Value;
            enumerations.Add(new Enumeration { Var = use.BusName, Values = values, Source = Display(use.Path), Note = e.Note });
        }
        enumerations.Sort((a, b) => string.CompareOrdinal(a.Var, b.Var));
        iface.Enumerations = enumerations.Count > 0 ? enumerations : null;
        iface.Inputs.Sort((a, b) => string.CompareOrdinal(a.Var, b.Var));
        iface.Exports.Sort((a, b) => string.CompareOrdinal(a.Var, b.Var));
        iface.Pending.Sort((a, b) => string.CompareOrdinal(a.Var, b.Var));
        result.Interface = iface;
        result.Pending.AddRange(iface.Pending);
        foreach (var w in result.ConflictingWrites)
            result.Errors.Add($"{Display(w.Path)} is computed from WingSim by the map but written by {string.Join(", ", w.Writers)}.");
        // A graph write whose bus name is a WingSim variable the map knows (an input's or output's WingSim side) would
        // overwrite WingSim's own producer: the property needs a rename. (Variables the map does not mention, such as the
        // flight model's engines.N.state, are caught when the package loads: SystemGraph.Register.)
        var wingSimNames = map.Inputs.Select(e => e.WingSim).Concat(map.Outputs.Select(e => e.WingSim)).ToHashSet(StringComparer.Ordinal);
        var renamedTo = ctx.Renames.Values.ToHashSet(StringComparer.Ordinal);
        foreach (var use in ctx.Uses.Values)
        {
            if (use.Writers.Count > 0 && wingSimNames.Contains(use.BusName))
                result.Errors.Add($"{Display(use.Path)} is named {use.BusName}, a WingSim variable, and written by {string.Join(", ", use.Writers)}: rename it in the map.");
            if (renamedTo.Contains(use.BusName) && !ctx.Renames.ContainsKey(use.Path.Canonical))
                result.Errors.Add($"The rename to {use.BusName} collides with {Display(use.Path)}.");
        }
        foreach (string collision in ctx.Namer.Collisions)
            result.Errors.Add($"Bus name collision: {collision}.");
    }

    /// <summary>The variables a block writes.</summary>
    internal static IEnumerable<string> WingSimOutputs(BlockSpec b)
    {
        foreach (string o in b.Out ?? [])
            yield return o;
        if (b.Quantization?.Out is { } q)
            yield return q;
        foreach (var d in b.DigitalOutputs ?? [])
            yield return d.Var;
        foreach (var c in b.Cases ?? [])
            foreach (var a in c.Assign)
                yield return a.Var;
    }

    /// <summary>FlightGear's display form of a path: indices only where not 0.</summary>
    public static string Display(FgPath path) =>
        "/" + string.Join('/', path.Segments.Select(s => s.Index == 0 ? s.Name : $"{s.Name}[{s.Index}]"));

    /// <summary>Writes the output files (systems JSON, interface, report, validation manifest).</summary>
    /// <param name="result">The import.</param>
    /// <param name="options">Options.</param>
    /// <returns>The files written.</returns>
    public static List<string> Write(ImportResult result, ImportOptions options)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(options);
        var written = new List<string>();
        Directory.CreateDirectory(options.OutputDirectory);
        foreach (var (_, doc) in result.Documents)
        {
            string path = Path.Combine(options.OutputDirectory, doc.Name + ".json");
            File.WriteAllText(path, SystemJson.Write(doc));
            written.Add(path);
        }
        string iface = Path.Combine(options.OutputDirectory, "interface.json");
        File.WriteAllText(iface, SystemJson.Write(result.Interface));
        written.Add(iface);
        string report = Path.Combine(options.OutputDirectory, "IMPORT.md");
        File.WriteAllText(report, result.Report);
        written.Add(report);
        if (options.ValidationDirectory is { } validation)
        {
            Directory.CreateDirectory(validation);
            string manifest = Path.Combine(validation, "manifest.json");
            File.WriteAllText(manifest, ValidationManifest(result));
            written.Add(manifest);
        }
        return written;
    }

    /// <summary>
    /// The manifest of the JSBSim validation (tools/fgimport/validate): the JSBSim files in order, every property the
    /// JSBSim graph reads but does not write (forced from the input trace), every property it writes (compared), with
    /// their JSBSim spellings and bus names, and the initial values FlightGear's <c>-set.xml</c> gives them.
    /// </summary>
    private static string ValidationManifest(ImportResult result)
    {
        var ctx = result.Context;
        var jsbFiles = result.Documents.Where(d => d.Document.Kind == SystemDocument.JsbsimKind).ToList();
        var initial = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var (_, doc) in jsbFiles)
            foreach (var p in doc.Properties)
                initial.TryAdd(p.Name, p.Initial);
        foreach (var p in result.Pending)
            initial.TryAdd(p.Var, p.Initial);

        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            w.WriteStartObject();
            w.WriteString("schema", "wingsim.jsbsim-validation/1");
            w.WriteStartArray("systems");
            foreach (var (file, doc) in jsbFiles)
            {
                w.WriteStartObject();
                w.WriteString("file", file);
                w.WriteString("json", doc.Name + ".json");
                w.WriteEndObject();
            }
            w.WriteEndArray();
            WriteProps(w, "inputs", ctx.Uses.Values.Where(u => u.JsbsimReaders.Count > 0 && u.JsbsimWriters.Count == 0), initial);
            WriteProps(w, "outputs", ctx.Uses.Values.Where(u => u.JsbsimWriters.Count > 0), initial);
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(stream.ToArray()).Replace("\r\n", "\n", StringComparison.Ordinal) + "\n";
    }

    private static void WriteProps(Utf8JsonWriter w, string name, IEnumerable<PropertyUse> uses, Dictionary<string, double> initial)
    {
        bool inputs = name == "inputs";
        w.WriteStartArray(name);
        foreach (var u in uses.OrderBy(u => u.BusName, StringComparer.Ordinal))
        {
            bool relative = u.Path.Segments.Count > 2 && u.Path.Segments[0].Name == "fdm" && u.Path.Segments[1].Name == "jsbsim";
            SystemJson.WriteRawLine(w, c =>
            {
                c.WriteStartObject();
                c.WriteString("var", u.BusName);
                c.WriteBoolean("jsbsimRelative", relative);
                c.WriteString("property", relative ? Display(u.Path)["/fdm/jsbsim/".Length..] : Display(u.Path));
                // Inputs among JSBSim's own properties are renamed in the harness's copy of the XML: every spelling.
                if (inputs && relative)
                {
                    c.WriteStartArray("spellings");
                    foreach (string s in u.Spellings.Where(s => s.StartsWith("j:", StringComparison.Ordinal)))
                        c.WriteStringValue(s[2..]);
                    c.WriteEndArray();
                }
                c.WriteNumber("initial", initial.GetValueOrDefault(u.BusName));
                c.WriteEndObject();
            });
        }
        w.WriteEndArray();
    }
}

/// <summary>
/// Finds who writes a property in FlightGear by searching the aircraft's Nasal (<c>*.nas</c>, Nasal embedded in XML) and
/// cockpit/GUI XML for the path, and by the FlightGear core's subtrees. Text search: a path built at run time
/// (<c>"/systems/elec/bus/" ~ name</c>) is not found and the property is reported as <c>none</c>.
/// </summary>
internal sealed class WriterScan
{
    private readonly List<(string Relative, string Text, bool Nasal)> _files = [];
    private readonly List<string> _instrumentRoots = [];

    public WriterScan(string aircraft)
    {
        foreach (string file in Directory.EnumerateFiles(aircraft, "*.*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            string ext = Path.GetExtension(file).ToLowerInvariant();
            string rel = Path.GetRelativePath(aircraft, file).Replace('\\', '/');
            if (ext == ".nas")
                _files.Add((rel, File.ReadAllText(file), true));
            else if (ext == ".xml" && !rel.StartsWith("Systems/", StringComparison.Ordinal) && !rel.StartsWith("FDE/", StringComparison.Ordinal))
                _files.Add((rel, File.ReadAllText(file), false));
        }
        // FlightGear's C++ instruments write under the nodes their configuration names (instrumentation.xml, pitot-static.xml).
        foreach (string config in Directory.EnumerateFiles(Path.Combine(aircraft, "Systems"), "*.xml").Order(StringComparer.Ordinal))
        {
            var root = XDocument.Load(config).Root;
            if (root is null || root.Name.LocalName != "PropertyList")
                continue;
            foreach (var el in root.Elements())
            {
                if (el.Element("name") is not { } name || el.Element("number") is not { } number)
                    continue;
                string kind = el.Name.LocalName;
                string parent = kind is "pitot" or "static" or "vacuum" ? "systems" : "instrumentation";
                if (int.TryParse(number.Value.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int n))
                    _instrumentRoots.Add($"/{parent}[0]/{name.Value.Trim()}[{n}]/");
            }
        }
    }

    public int FileCount => _files.Count;

    public (string Writer, List<string> Files) Classify(FgPath path, PropertyListReader props, string[] coreRoots)
    {
        string display = AircraftImporter.Display(path);
        string withIndices = "/" + string.Join('/', path.Segments.Select(s => s.Explicit || s.Index != 0 ? $"{s.Name}[{s.Index}]" : s.Name));
        var keys = new HashSet<string>(StringComparer.Ordinal) { display, withIndices, display.TrimStart('/'), withIndices.TrimStart('/') };
        var nasalWrites = new List<string>();
        var nasalMentions = new List<string>();
        var xml = new List<string>();
        foreach (var (rel, text, isNasal) in _files)
        {
            int evidence = 0;
            foreach (string key in keys)
                evidence = Math.Max(evidence, Evidence(text, key));
            if (evidence == 0)
                continue;
            if (isNasal || IsNasalXml(rel) && text.Contains("<script", StringComparison.Ordinal))
                (evidence >= 2 ? nasalWrites : nasalMentions).Add(rel);
            else
                xml.Add(rel);
        }
        string canonical = path.Canonical + "/";
        if (_instrumentRoots.Any(r => canonical.StartsWith(r, StringComparison.Ordinal)))
            return ("fg-instrument", xml);
        if (nasalWrites.Count > 0)
            return ("nasal", nasalWrites);   // the files that write it (setprop, node handles), not those that only read it
        if (xml.Any(f => f.StartsWith("Models/", StringComparison.Ordinal) || f.StartsWith("gui/", StringComparison.Ordinal)))
            return ("cockpit", xml);
        if (coreRoots.Any(r => canonical.StartsWith(r.EndsWith(']') ? r : r + "[", StringComparison.Ordinal)))
            return ("fg-core", [.. nasalMentions, .. xml]);
        if (nasalMentions.Count > 0)
            return ("nasal-read", [.. nasalMentions, .. xml]);
        if (props.Numbers.ContainsKey(path.Canonical))
            return ("fg-config", xml);
        return (xml.Count > 0 ? "xml" : "none", xml);
    }

    private static bool IsNasalXml(string rel) => rel.EndsWith("-set.xml", StringComparison.Ordinal) || rel.EndsWith("main.xml", StringComparison.Ordinal);

    /// <summary>0: absent; 1: mentioned; 2: in a node handle (<c>getNode</c>, <c>initNode</c>, an alias); 3: in a <c>setprop</c>.</summary>
    private static int Evidence(string text, string key)
    {
        int best = 0;
        int at = 0;
        while ((at = text.IndexOf(key, at, StringComparison.Ordinal)) >= 0)
        {
            int end = at + key.Length;
            bool startOk = at == 0 || !(char.IsAsciiLetterOrDigit(text[at - 1]) || text[at - 1] is '_' or '-' or '/');
            bool endOk = end >= text.Length || !(char.IsAsciiLetterOrDigit(text[end]) || text[end] is '_' or '-' or '/' or '[');
            if (startOk && endOk)
            {
                int lineStart = text.LastIndexOf('\n', Math.Max(0, at - 1)) + 1;
                string before = text[lineStart..at];
                int level = before.Contains("setprop(", StringComparison.Ordinal) ? 3
                    : before.Contains("initNode(", StringComparison.Ordinal) || before.Contains("getNode(", StringComparison.Ordinal) ||
                      before.Contains("Node.new(", StringComparison.Ordinal) || before.Contains("alias", StringComparison.Ordinal) ? 2
                    : 1;
                best = Math.Max(best, level);
                if (best == 3)
                    return best;
            }
            at = end;
        }
        return best;
    }
}
