using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using WingSim.Audio;
using WingSim.Audio.Codecs;
using WingSim.Audio.Document;
using WingSim.Systems.Document;
using WingSim.Systems.Naming;

namespace WingSim.FgImport;

/// <summary>Options of <c>fgimport sounds</c>.</summary>
public sealed class SoundImportOptions
{
    /// <summary>The systems import options (aircraft, FDM, -set.xml, map): the sounds are named with the systems' namer.</summary>
    public ImportOptions Systems { get; set; } = new();

    /// <summary>The package directory (<c>data/aircraft/&lt;id&gt;</c>).</summary>
    public string PackageDirectory { get; set; } = "";

    /// <summary>Output folder inside the package (JSON, FLAC, report, credits).</summary>
    public string OutputFolder { get; set; } = "sounds/fg";

    /// <summary>Distance from the FlightGear model origin to the WingSim datum along FlightGear's x (aft), m.</summary>
    public double DatumX { get; set; }

    /// <summary>Distance from the FlightGear model origin to the WingSim datum along FlightGear's z (up), m.</summary>
    public double DatumZ { get; set; }

    /// <summary>Spaces whose sounds are imported enabled (others are listed, disabled, files not copied).</summary>
    public HashSet<SoundSpace> Spaces { get; } = [SoundSpace.Exterior, SoundSpace.Cockpit];

    /// <summary>Package sound files (relative) whose references keep FlightGear files that the import disabled.</summary>
    public List<string> Overlays { get; } = [];

    /// <summary>
    /// The sounds' own property map (<c>import/fg-sound-map.json</c>, the property-map schema, inputs only): FlightGear
    /// core properties the sounds read (<c>/velocities/airspeed-kt</c>, <c>/gear/gear[n]/wow</c>…) → WingSim variables.
    /// </summary>
    public string? SoundMapFile { get; set; }
}

/// <summary>
/// <c>fgimport sounds</c> (research 14 E2 §4.2): a FlightGear aircraft's sound XML → <c>wingsim.sounds/1</c> files of
/// the package, its WAV files → FLAC, a report and the credits. The sound files are read as SimGear reads them
/// (<c>SGXmlSound::init</c>: the first <c>&lt;condition&gt;</c>, <c>&lt;property&gt;</c>, modes, volume and pitch
/// lists, position, orientation cone, distances, <c>delay-sec</c>, avionics type). Property names come from the systems
/// import's namer, so a sound reads the same bus variable as the systems graph. FlightGear's view logic is replaced by
/// WingSim's spaces: a condition or factor on <c>/sim/current-view/internal</c>, <c>/sim/sound/internal-custom</c> or
/// the wing views selects the space, and the view-gated sound rules (<c>Systems/*-sound.xml</c>) are inlined without
/// their gate. A property only Nasal or the FlightGear core wrote disables the sound (listed for rewiring); a property
/// nothing writes is folded to its <c>-set.xml</c> value.
/// </summary>
public static class SoundImporter
{
    private static readonly HashSet<string> InteriorViews = new(StringComparer.Ordinal) { "sim.current_view.internal", "sim.sound.internal_custom" };
    private static readonly HashSet<string> CabinViews = new(StringComparer.Ordinal) { "sim.sound.wingview_fwd", "sim.sound.wingview_aft", "sim.sound.wingview" };

    /// <summary>The result of an import.</summary>
    public sealed class Result
    {
        /// <summary>Output documents by file name.</summary>
        public SortedDictionary<string, SoundDocument> Documents { get; } = new(StringComparer.Ordinal);

        /// <summary>FlightGear WAV (relative to the aircraft) → package FLAC (relative to the package).</summary>
        public SortedDictionary<string, string> Files { get; } = new(StringComparer.Ordinal);

        /// <summary>Report lines.</summary>
        public List<string> Report { get; } = [];

        /// <summary>Errors.</summary>
        public List<string> Errors { get; } = [];

        /// <summary>Enabled sounds the package's own sound files switch off (their files are not copied).</summary>
        public int Superseded { get; set; }
    }

    /// <summary>Runs the import and writes the package files.</summary>
    /// <param name="options">Options.</param>
    /// <returns>The result.</returns>
    public static Result Run(SoundImportOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var systems = AircraftImporter.Import(options.Systems);
        string aircraft = Path.GetFullPath(options.Systems.AircraftDirectory);
        var ctx = systems.Context;
        var props = new PropertyListReader(include => ResolveAircraftPath(aircraft, include));
        props.Read(Path.Combine(aircraft, options.Systems.SetFile));
        var result = new Result();

        // Producers: the graph's outputs, the interface's inputs (computed from WingSim) and its pending inputs (Nasal).
        var produced = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (_, doc) in systems.Documents)
            foreach (var ch in doc.Channels)
                foreach (var b in ch.Blocks)
                    foreach (string o in AircraftImporter.WingSimOutputs(b))
                        produced.Add(o);
        foreach (var i in systems.Interface.Inputs)
            produced.Add(i.Var);
        foreach (var d in systems.Documents.SelectMany(d => d.Document.Properties))
            produced.Add(d.Name);
        var pendingWriters = systems.Pending.ToDictionary(p => p.Var, p => (p.Writer, p.Initial), StringComparer.Ordinal);
        var aliases = (options.SoundMapFile is { } mapFile ? PropertyMapDocument.Read(mapFile).Inputs : [])
            .ToDictionary(e => PropertyMapDocument.Canonical(e.Fg), StringComparer.Ordinal);

        // The view-gated sound rules, inlined without their gate.
        var inline = GatedRules(systems);

        // The sound files: the -set.xml's /sim/sound/path and what it includes.
        string? main = props.Strings.GetValueOrDefault("/sim[0]/sound[0]/path[0]");
        if (main is null || ResolveAircraftPath(aircraft, main) is not { } mainPath || !File.Exists(mainPath))
        {
            result.Errors.Add($"the -set.xml names no sound file in this aircraft ({main ?? "none"})");
            return result;
        }
        var files = new List<string>();
        void Collect(string path)
        {
            var root = XDocument.Load(path).Root;
            if ((string?)root?.Attribute("include") is { } inc && (ResolveAircraftPath(aircraft, inc) ?? Path.Combine(Path.GetDirectoryName(path)!, inc)) is { } incPath && File.Exists(incPath))
                Collect(incPath);
            files.Add(path);
        }
        Collect(mainPath);

        var scan = new WriterScan(aircraft);
        var rules = new FgRuleImporter(ctx, props);
        // Two passes like the systems import: observe the sound files' references, then name them (names already given
        // to the systems' properties stay as they are).
        for (int pass = 0; pass < 2; pass++)
        {
            ctx.Naming = pass == 1;
            foreach (string file in files)
            {
                string rel = Path.GetRelativePath(aircraft, file).Replace('\\', '/');
                ctx.File = rel;
                var doc = new SoundDocument
                {
                    Source = $"{options.Systems.SourceName}/{rel} @ {options.Systems.Revision}",
                    Licence = options.Systems.Licence,
                };
                var fx = XDocument.Load(file).Root?.Element("fx");
                if (fx is null)
                    continue;
                foreach (var el in fx.Elements())
                {
                    ctx.Where = (string?)el.Element("name") ?? el.Name.LocalName;
                    try
                    {
                        var def = ReadSound(el, rel, rules, ctx, options, inline, aircraft, out var notes);
                        if (pass == 0)
                            continue;
                        Classify(def, produced, pendingWriters, aliases, scan, props, ctx, notes);
                        if (!options.Spaces.Contains(def.Space) && def.Enabled)
                        {
                            def.Enabled = false;
                            notes.Add($"space {def.Space.ToString().ToLowerInvariant()} has no listener yet");
                        }
                        if (notes.Count > 0)
                            def.Note = string.Join("; ", notes);
                        doc.Sounds.Add(def);
                    }
                    catch (Exception ex) when (ex is UnsupportedException or InvalidDataException or FormatException)
                    {
                        if (pass == 1)
                            result.Report.Add($"- `{rel}` `{ctx.Where}`: not imported ({ex.Message})");
                    }
                }
                if (pass == 1)
                    result.Documents[Path.GetFileNameWithoutExtension(file) + ".json"] = doc;
            }
        }

        // Files: every enabled sound's that the package's own files do not switch off, and the FlightGear files those use.
        var keep = new HashSet<string>(StringComparer.Ordinal);
        var superseded = new List<System.Text.RegularExpressions.Regex>();
        var supersededNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var overlay in options.Overlays)
        {
            string path = Path.Combine(options.PackageDirectory, overlay);
            if (!File.Exists(path))
                continue;
            var doc = SoundJson.Read(path);
            foreach (var s in doc.Sounds)
                keep.Add(s.File);
            foreach (var f in doc.ControlClicks.Values)
                keep.Add(f);
            foreach (string name in doc.Disable)
                supersededNames.Add(name);
            foreach (var patch in doc.Patches)
            {
                if (patch.Enabled == false)
                    superseded.Add(new System.Text.RegularExpressions.Regex("^" + System.Text.RegularExpressions.Regex.Escape(patch.Match)
                        .Replace("\\*", ".*", StringComparison.Ordinal) + "$", System.Text.RegularExpressions.RegexOptions.CultureInvariant));
            }
        }
        bool Superseded(string name) => supersededNames.Contains(name) || superseded.Any(r => r.IsMatch(name));
        int supersededCount = 0;
        foreach (var doc in result.Documents.Values)
        {
            foreach (var s in doc.Sounds)
            {
                if (s.Enabled && Superseded(s.Name))
                {
                    supersededCount++;
                    s.Note = (s.Note is null ? "" : s.Note + "; ") + "switched off by the package's own sound file (file not copied)";
                }
            }
        }
        result.Superseded = supersededCount;
        string outDir = Path.Combine(options.PackageDirectory, options.OutputFolder);
        Directory.CreateDirectory(outDir);
        foreach (var doc in result.Documents.Values)
        {
            foreach (var s in doc.Sounds)
            {
                string fgRel = s.Source!.Split('#')[0];
                if ((!s.Enabled || Superseded(s.Name)) && !keep.Contains(s.File))
                    continue;
                string wav = Path.Combine(aircraft, fgRel);
                if (!File.Exists(wav))
                {
                    s.Enabled = false;
                    s.Note = (s.Note is null ? "" : s.Note + "; ") + $"file {fgRel} not in the aircraft";
                    continue;
                }
                result.Files[fgRel] = s.File;
            }
        }
        long wavBytes = 0, flacBytes = 0;
        foreach (var (fgRel, packageRel) in result.Files)
        {
            string target = Path.Combine(options.PackageDirectory, packageRel);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            var pcm = WavFile.Read(Path.Combine(aircraft, fgRel));
            if (pcm.Channels > 1)
                pcm = Downmix(pcm);
            byte[] flac = FlacEncoder.Encode(pcm);
            if (!File.Exists(target) || !File.ReadAllBytes(target).AsSpan().SequenceEqual(flac))
                File.WriteAllBytes(target, flac);
            wavBytes += new FileInfo(Path.Combine(aircraft, fgRel)).Length;
            flacBytes += flac.Length;
        }
        foreach (var (name, doc) in result.Documents)
            SoundJson.Write(Path.Combine(outDir, name), doc);
        File.WriteAllText(Path.Combine(outDir, "SOUNDS-IMPORT.md"), Report(result, options, wavBytes, flacBytes));
        File.WriteAllText(Path.Combine(outDir, "CREDITS.md"), Credits(result, options, aircraft));
        return result;
    }

    /// <summary>
    /// <c>fgimport convert</c>: recordings of a FlightGear aircraft whose sound XML a package does not import (its sounds
    /// are written by hand over WingSim's variables) become FLAC files of the package, with a credits file listing each
    /// source and its hash, the same as an import's.
    /// </summary>
    /// <param name="args">The command line (<c>convert &lt;aircraft&gt; --package &lt;dir&gt; [--out folder] [--name N]
    /// [--revision R] [--licence L] files…</c>).</param>
    /// <returns>Exit code: 0, 1 on a missing or unreadable file, 2 on bad arguments.</returns>
    public static int ConvertCommand(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);
        string aircraft = Path.GetFullPath(args[1]);
        string package = "", folder = "sounds/fg", name = Path.GetFileName(aircraft), revision = "", licence = "GPL-2.0-only";
        var files = new List<string>();
        for (int i = 2; i < args.Length; i++)
        {
            string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"{args[i]} needs a value");
            switch (args[i])
            {
                case "--package": package = Next(); break;
                case "--out": folder = Next(); break;
                case "--name": name = Next(); break;
                case "--revision": revision = Next(); break;
                case "--licence": licence = Next(); break;
                default:
                    if (args[i].StartsWith("--", StringComparison.Ordinal))
                    {
                        Console.Error.WriteLine($"unknown option {args[i]}");
                        return 2;
                    }
                    files.Add(args[i].Replace('\\', '/'));
                    break;
            }
        }
        if (package.Length == 0 || files.Count == 0)
        {
            Console.Error.WriteLine("usage: fgimport convert <aircraft dir> --package <dir> [--out sounds/fg] [--name N] [--revision R] [--licence L] <file.wav>…");
            return 2;
        }
        if (revision.Length == 0 && File.Exists(Path.Combine(aircraft, "revision.txt")))
            revision = File.ReadAllText(Path.Combine(aircraft, "revision.txt")).Trim();
        var result = new Result();
        foreach (string fgRel in files.Order(StringComparer.Ordinal))
        {
            string source = Path.Combine(aircraft, fgRel);
            if (!File.Exists(source))
            {
                Console.Error.WriteLine($"error: {fgRel} not in the aircraft");
                return 1;
            }
            string packageRel = $"{folder}/{StripSounds(fgRel)}".Replace(".wav", ".flac", StringComparison.OrdinalIgnoreCase);
            string target = Path.Combine(package, packageRel);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            var pcm = WavFile.Read(source);
            if (pcm.Channels > 1)
                pcm = Downmix(pcm);
            byte[] flac = FlacEncoder.Encode(pcm);
            if (!File.Exists(target) || !File.ReadAllBytes(target).AsSpan().SequenceEqual(flac))
                File.WriteAllBytes(target, flac);
            result.Files[fgRel] = packageRel;
            Console.WriteLine($"wrote {packageRel} ({pcm.Frames / (double)pcm.SampleRate:0.00} s, {flac.Length / 1024} KiB)");
        }
        var options = new SoundImportOptions
        {
            Systems = new ImportOptions { SourceName = name, Revision = revision.Length > 0 ? revision : "unversioned", Licence = licence },
            PackageDirectory = package,
            OutputFolder = folder,
        };
        Directory.CreateDirectory(Path.Combine(package, folder));
        File.WriteAllText(Path.Combine(package, folder, "CREDITS.md"), Credits(result, options, aircraft));
        return 0;
    }

    // ---- one sound ----------------------------------------------------------------------------------------------------

    private static SoundDefinition ReadSound(XElement el, string rel, FgRuleImporter rules, ImportContext ctx, SoundImportOptions options,
        Dictionary<string, (Expr Value, SoundSpace Space)> inline, string aircraft, out List<string> notes)
    {
        notes = [];
        string name = ((string?)el.Element("name") ?? "").Trim();
        string path = ((string?)el.Element("path") ?? "").Trim();
        string fgRel = AircraftRelative(aircraft, path) ?? path;
        var def = new SoundDefinition
        {
            Name = name,
            File = $"{options.OutputFolder}/{StripSounds(fgRel)}".Replace(".wav", ".flac", StringComparison.OrdinalIgnoreCase),
            Source = $"{fgRel}#{rel}/{el.Name.LocalName}",
            Category = CategoryOf(el.Name.LocalName, rel),
        };
        def.Priority = def.Category switch
        {
            SoundCategory.Warnings => 10,
            SoundCategory.Engines => 6,
            SoundCategory.Environment => 5,
            _ => 3,
        };
        def.Mode = ((string?)el.Element("mode"))?.Trim() switch
        {
            "looped" => SoundMode.Loop,
            "in-transit" => SoundMode.InTransit,
            _ => SoundMode.Once,
        };
        var gates = new Gates();
        if (el.Elements("condition").Skip(1).Any())
            notes.Add("a second <condition> (SimGear reads only the first)");
        if (el.Element("condition") is { } cond)
            def.When = StripViews(rules.ReadCondition(cond), gates);
        if (def.When is null && el.Element("property") is { } prop)
            def.Property = ctx.Var(prop.Value.Trim(), RefRole.Read);
        foreach (var v in el.Elements("volume").Take(5))
        {
            if (Term(v, rules, ctx, inline, gates, pitch: false) is { } t)
                def.Volume.Add(t);
        }
        foreach (var p in el.Elements("pitch").Take(5))
        {
            if (Term(p, rules, ctx, inline, gates, pitch: true) is { } t)
                def.Pitch.Add(t);
            if (p.Element("random") is not null)
                notes.Add("<random> pitch offset not imported");
        }
        def.DelaySeconds = Number(el.Element("delay-sec"), 0);
        def.ReferenceDistance = Number(el.Element("reference-dist"), 60);
        def.MaxDistance = Number(el.Element("max-dist"), 6000);
        // FlightGear: x aft, y left, z up from the model origin; WingSim body axes from the datum.
        var pos = el.Element("position");
        double px = Number(pos?.Element("x"), 0), py = Number(pos?.Element("y"), 0), pz = Number(pos?.Element("z"), 0);
        if (pos?.Elements().Any(e => e.Element("property") is not null) == true)
            notes.Add("position driven by properties: fixed at its offsets");
        def.Position = [Round(-(px + options.DatumX)), Round(-py), Round(-(pz + options.DatumZ))];
        if (el.Element("orientation") is { } o)
        {
            double ox = Number(o.Element("x"), 0), oy = Number(o.Element("y"), 0), oz = Number(o.Element("z"), 0);
            double inner = Number(o.Element("inner-angle"), 360), outer = Number(o.Element("outer-angle"), 360);
            if ((ox != 0 || oy != 0 || oz != 0) && (inner < 360 || outer < 360))
            {
                def.Axis = [-ox, -oy, -oz];
                def.Cone = new SoundCone { Inner = inner, Outer = outer, OuterGain = Number(o.Element("outer-gain"), 0) };
            }
        }
        if (((string?)el.Element("type"))?.Trim() == "avionics")
            gates.Interior = true;
        def.Space = gates.Cabin ? SoundSpace.Cabin : gates.Interior ? SoundSpace.Cockpit : SoundSpace.Exterior;
        // SimGear places a sound without <position> at the model origin; inside, that is "everywhere in the space": no position.
        if (pos is null && def.Space != SoundSpace.Exterior)
            def.Position = null;
        if (def.Space == SoundSpace.Exterior && gates.ExteriorOnly)
            def.Crosses = false;
        if (gates.Stripped.Count > 0)
            notes.Add("view logic → space: " + string.Join(", ", gates.Stripped.Order(StringComparer.Ordinal)));
        return def;
    }

    private static SoundTerm? Term(XElement v, FgRuleImporter rules, ImportContext ctx, Dictionary<string, (Expr Value, SoundSpace Space)> inline,
        Gates gates, bool pitch)
    {
        var t = new SoundTerm();
        if (v.Element("expression") is { } ex && ex.Elements().FirstOrDefault() is { } root)
            t.Expression = StripViews(rules.ReadExpression(root), gates);
        if (v.Element("property") is { } p)
        {
            string var = ctx.Var(p.Value.Trim(), RefRole.Read);
            if (InteriorViews.Contains(var.TrimStart('-')) || CabinViews.Contains(var.TrimStart('-')))
            {
                // A factor on the view flag: the space says it; drop the factor (FlightGear's internal-custom volume).
                gates.Mark(var.TrimStart('-'), negated: (v.Element("factor") is { } f && Number(f, 1) < 0));
                return null;
            }
            if (inline.TryGetValue(var, out var rule))
            {
                t.Input = rule.Value;
                gates.Mark(rule.Space);
                gates.Stripped.Add(var + " (inlined)");
            }
            else
            {
                t.Input = Expr.Variable(var);
            }
        }
        if ((string?)v.Element("internal") is { } internalName)
            t.Internal = internalName.Trim();
        if (t.Input is null && t.Expression is null && t.Internal is null && v.Element("factor") is null && v.Element("offset") is null)
            return null;
        if ((string?)v.Element("type") is { } type && type.Trim() is { Length: > 0 } ty && ty != "lin")
            t.Type = ty;
        if (v.Element("factor") is { } fac)
            t.Factor = Number(fac, 1);
        if (v.Element("offset") is { } off)
            t.Offset = Number(off, pitch ? 1 : 0);
        if (v.Element("min") is { } min)
            t.Min = Number(min, 0);
        if (v.Element("max") is { } max)
            t.Max = Number(max, 0);
        return t;
    }

    /// <summary>What a sound's view logic said.</summary>
    private sealed class Gates
    {
        public bool Interior, Cabin, ExteriorOnly;
        public SortedSet<string> Stripped { get; } = new(StringComparer.Ordinal);

        public void Mark(string var, bool negated)
        {
            Stripped.Add(var);
            if (CabinViews.Contains(var))
                Cabin |= !negated;
            else if (negated)
                ExteriorOnly = true;
            else
                Interior = true;
        }

        public void Mark(SoundSpace space)
        {
            switch (space)
            {
                case SoundSpace.Cockpit: Interior = true; break;
                case SoundSpace.Cabin: Cabin = true; break;
                default: ExteriorOnly = true; break;
            }
        }
    }

    /// <summary>Replaces the view flags of a condition by the value they have in the space they select.</summary>
    private static FgCondition? StripViews(FgCondition c, Gates gates, bool negated = false)
    {
        switch (c.Kind)
        {
            case "var" when c.Var is { } v && (InteriorViews.Contains(v) || CabinViews.Contains(v)):
                gates.Mark(v, negated);
                return null; // true in its space
            case "not":
                var inner = StripViews(c.Children[0], gates, !negated);
                return inner is null ? null : new FgCondition { Kind = "not", Children = [inner] };
            case "and":
            case "or":
            {
                var kids = new List<FgCondition>();
                foreach (var child in c.Children)
                {
                    var k = StripViews(child, gates, negated);
                    if (k is null)
                    {
                        if (c.Kind == "or")
                            return null; // true or …
                        continue;
                    }
                    kids.Add(k);
                }
                return kids.Count == 0 ? null : kids.Count == 1 ? kids[0] : new FgCondition { Kind = c.Kind, Children = kids };
            }
            default:
                return c;
        }
    }

    private static Expr StripViews(Expr e, Gates gates)
    {
        if (e.Var is { } v && (InteriorViews.Contains(v) || CabinViews.Contains(v)))
        {
            gates.Mark(v, negated: false);
            return Expr.Const(1);
        }
        for (int i = 0; i < e.Args.Count; i++)
            e.Args[i] = StripViews(e.Args[i], gates);
        if (e.Interp is { } interp)
            interp.Input = StripViews(interp.Input, gates);
        return e;
    }

    /// <summary>
    /// The sound rules' outputs whose value depends on the view: a gain filter whose first input is gated by a view
    /// flag (FlightGear computes an engine's cockpit and exterior volumes in separate rules, each gated by its view).
    /// </summary>
    private static Dictionary<string, (Expr Value, SoundSpace Space)> GatedRules(ImportResult systems)
    {
        var map = new Dictionary<string, (Expr, SoundSpace)>(StringComparer.Ordinal);
        foreach (var (file, doc) in systems.Documents)
        {
            if (doc.Kind != SystemDocument.FgRulesKind || !file.Contains("sound", StringComparison.OrdinalIgnoreCase))
                continue;
            foreach (var b in doc.Channels.SelectMany(c => c.Blocks))
            {
                if (b.Op != "fg_filter" || b.Type != "gain" || b.Out is not { Count: 1 } outs || b.Inputs is not { Count: > 0 } inputs)
                    continue;
                var gates = new Gates();
                Expr? value = null;
                foreach (var input in inputs)
                {
                    if (input.Condition is { } cond)
                    {
                        if (StripViews(cond, gates) is not null)
                            break; // a condition on something else: not inlined
                    }
                    value = ToExpr(input, gates);
                    break;
                }
                if (value is null || gates.Stripped.Count == 0)
                    continue;
                if (b.Params?.GetValueOrDefault("gain") is { Count: > 0 } gain && !(gain[0].IsPlainConstant && gain[0].Value == 1))
                    value = Expr.Operation("product", value, ToExpr(gain[0], gates));
                var space = gates.Cabin ? SoundSpace.Cabin : gates.Interior ? SoundSpace.Cockpit : SoundSpace.Exterior;
                map[outs[0]] = (value, space);
            }
        }
        return map;
    }

    /// <summary>SimGear's <c>Value</c> (variable or expression, scale, offset, clamps, abs) as one expression.</summary>
    private static Expr ToExpr(FgValue v, Gates gates)
    {
        Expr e = v.Expression is { } x ? StripViews(x, gates) : v.Var is { } var ? StripViews(Expr.Variable(var), gates) : Expr.Const(v.Value);
        if (v.Scale is { } s)
            e = Expr.Operation("product", e, ToExpr(s, gates));
        if (v.Offset is { } o)
            e = Expr.Operation("sum", e, ToExpr(o, gates));
        if (v.Min is { } min)
            e = Expr.Operation("max", e, ToExpr(min, gates));
        if (v.Max is { } max)
            e = Expr.Operation("min", e, ToExpr(max, gates));
        if (v.Abs == true)
            e = Expr.Operation("abs", e);
        return e;
    }

    // ---- producers ----------------------------------------------------------------------------------------------------

    /// <summary>
    /// Resolves every property a sound reads: produced by the systems graph or its interface (kept), mapped by the sound
    /// map (replaced by the WingSim variable), never written (folded to its -set.xml value), or written only by Nasal,
    /// the cockpit or the FlightGear core (the sound is disabled and the property listed).
    /// </summary>
    private static void Classify(SoundDefinition def, HashSet<string> produced, Dictionary<string, (string Writer, double Initial)> pending,
        Dictionary<string, PropertyMapEntry> aliases, WriterScan scan, PropertyListReader props, ImportContext ctx, List<string> notes)
    {
        var missing = new SortedSet<string>(StringComparer.Ordinal);
        var folded = new SortedDictionary<string, double>(StringComparer.Ordinal);
        var mapped = new SortedSet<string>(StringComparer.Ordinal);
        Expr? Resolve(string var)
        {
            string v = var.TrimStart('-');
            bool negate = var.StartsWith('-');
            var use = ctx.Uses.Values.FirstOrDefault(u => u.BusName == v);
            if (use is not null && aliases.TryGetValue(use.Path.Canonical, out var alias))
            {
                mapped.Add($"{v} ← {alias.WingSim}");
                Expr e = Expr.Variable(alias.WingSim);
                if (alias.Scale != 1)
                    e = Expr.Operation("product", e, Expr.Const(alias.Scale));
                if (alias.Offset != 0)
                    e = Expr.Operation("sum", e, Expr.Const(alias.Offset));
                return negate ? Expr.Operation("product", e, Expr.Const(-1)) : e;
            }
            if (produced.Contains(v) || use is null)
                return null;
            string writer;
            double initial;
            if (pending.TryGetValue(v, out var p))
            {
                (writer, initial) = p;
            }
            else
            {
                (writer, _) = scan.Classify(use.Path, props, CoreRoots);
                initial = props.Numbers.GetValueOrDefault(use.Path.Canonical);
            }
            if (writer is "none" or "fg-config" or "xml" or "constant")
            {
                folded[v] = initial;
                return Expr.Const(negate ? -initial : initial);
            }
            missing.Add($"{v} ({writer})");
            return null;
        }
        if (def.When is { } w)
            def.When = Fold(w, Resolve);
        if (def.Property is { } prop && Resolve(prop) is { } replacement)
        {
            if (replacement.Constant is { } constant)
            {
                def.Property = null;
                def.When = new FgCondition { Kind = constant != 0 && def.Mode != SoundMode.InTransit ? "true" : "false" };
            }
            else if (replacement.Var is { } plain)
            {
                def.Property = plain;
            }
            else
            {
                def.Property = null;
                def.When = new FgCondition { Kind = "ne", Operands = [replacement, Expr.Const(0)] };
                if (def.Mode == SoundMode.InTransit)
                    notes.Add("in-transit trigger through a scaled map entry: tested as non-zero");
            }
        }
        foreach (var t in def.Volume.Concat(def.Pitch))
        {
            if (t.Input is { } i)
                t.Input = Fold(i, Resolve);
            if (t.Expression is { } e)
                t.Expression = Fold(e, Resolve);
        }
        if (mapped.Count > 0)
            notes.Add("mapped: " + string.Join(", ", mapped));
        if (folded.Count > 0)
            notes.Add("never written, -set.xml value: " + string.Join(", ", folded.Select(kv => $"{kv.Key} = {kv.Value.ToString(CultureInfo.InvariantCulture)}")));
        if (missing.Count > 0)
        {
            def.Enabled = false;
            notes.Add("pending: " + string.Join(", ", missing));
        }
        if (def.When is { Kind: "false" })
        {
            def.Enabled = false;
            notes.Add("condition is constant false");
        }
    }

    private static readonly string[] CoreRoots =
    [
        "/sim[0]", "/environment[0]", "/position[0]", "/orientation[0]", "/velocities[0]", "/accelerations[0]", "/surface-positions[0]",
        "/consumables[0]", "/devices[0]", "/ai[0]", "/rotors[0]", "/fdm[0]", "/gear[0]", "/engines[0]", "/instrumentation[0]", "/input[0]",
    ];

    private static FgCondition Fold(FgCondition c, Func<string, Expr?> resolve)
    {
        if (c.Kind == "var" && c.Var is { } v && resolve(v) is { } r)
        {
            if (r.Constant is { } value)
                return new FgCondition { Kind = value != 0 ? "true" : "false" };
            if (r.Var is { } plain)
                return new FgCondition { Kind = "var", Var = plain };
            return new FgCondition { Kind = "ne", Operands = [r, Expr.Const(0)] };
        }
        for (int i = 0; i < c.Children.Count; i++)
            c.Children[i] = Fold(c.Children[i], resolve);
        for (int i = 0; i < c.Operands.Count; i++)
            c.Operands[i] = Fold(c.Operands[i], resolve);
        return c;
    }

    private static Expr Fold(Expr e, Func<string, Expr?> resolve)
    {
        if (e.Var is { } v && resolve(v) is { } r)
            return r;
        for (int i = 0; i < e.Args.Count; i++)
            e.Args[i] = Fold(e.Args[i], resolve);
        if (e.Interp is { } interp)
            interp.Input = Fold(interp.Input, resolve);
        return e;
    }

    // ---- helpers ------------------------------------------------------------------------------------------------------

    private static SoundCategory CategoryOf(string tag, string file)
    {
        string t = tag.ToLowerInvariant();
        if (t is "engine" or "apu" or "reverser" || file.Contains("cfm56", StringComparison.Ordinal) || file.Contains("v2500", StringComparison.Ordinal) || file.Contains("leap", StringComparison.Ordinal))
            return SoundCategory.Engines;
        if (t.Contains("gpws", StringComparison.Ordinal) || t is "callout" or "retard" or "apoff" or "crc" or "cricket" or "cchord" or "stall-voice" or "chime"
            or "priority-left" or "priority-right" or "dual-input" or "autolandwarning" or "elt" or "warning" or "warnings")
            return SoundCategory.Warnings;
        if (t is "wind" or "rain" or "rain-windshield" or "roll" or "wow" or "gear" or "gear-screech-looped" or "thunder1" or "thunder2" or "thunder3" or "thunder4" or "pushback" or "squeal" or "rumble")
            return SoundCategory.Environment;
        if (t.StartsWith("announcement", StringComparison.Ordinal) || t is "atc-msg" or "hfstatic" or "hftone" or "cvrtone")
            return SoundCategory.Atc;
        return SoundCategory.Cockpit;
    }

    private static double Number(XElement? e, double fallback) =>
        e is not null && double.TryParse(e.Value.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : fallback;

    private static double Round(double v) => Math.Round(v, 4) + 0.0;

    private static string? ResolveAircraftPath(string aircraft, string path)
    {
        if (!path.StartsWith("Aircraft/", StringComparison.Ordinal))
            return null;
        string rest = path["Aircraft/".Length..];
        int slash = rest.IndexOf('/', StringComparison.Ordinal);
        return slash > 0 ? Path.Combine(aircraft, rest[(slash + 1)..]) : null;
    }

    private static string? AircraftRelative(string aircraft, string path) =>
        ResolveAircraftPath(aircraft, path) is { } full ? Path.GetRelativePath(aircraft, full).Replace('\\', '/') : null;

    private static string StripSounds(string rel) => rel.StartsWith("Sounds/", StringComparison.Ordinal) ? rel["Sounds/".Length..] : rel;

    private static PcmData Downmix(PcmData pcm)
    {
        var mono = new short[pcm.Frames];
        for (int i = 0; i < mono.Length; i++)
        {
            int sum = 0;
            for (int c = 0; c < pcm.Channels; c++)
                sum += pcm.Samples[i * pcm.Channels + c];
            mono[i] = (short)Math.Round((double)sum / pcm.Channels);
        }
        return new PcmData(pcm.SampleRate, 1, mono);
    }

    private static string Report(Result result, SoundImportOptions options, long wavBytes, long flacBytes)
    {
        var sb = new StringBuilder();
        var inv = CultureInfo.InvariantCulture;
        sb.AppendLine("# Sound import report");
        sb.AppendLine();
        sb.AppendLine(inv, $"Generated by `tools/fgimport sounds` (research 14 E2 §4.2) from {options.Systems.SourceName} @ {options.Systems.Revision}; do not edit (re-run the importer).");
        sb.AppendLine("The package's own sound file overrides, rewires and adds sounds (`package.json` `sounds`).");
        sb.AppendLine();
        int total = result.Documents.Values.Sum(d => d.Sounds.Count);
        int enabled = result.Documents.Values.Sum(d => d.Sounds.Count(s => s.Enabled));
        sb.AppendLine(inv, $"- Sounds: {total}, enabled {enabled}, disabled {total - enabled}; {result.Superseded} of the enabled ones are switched off by the package's own sound file ({string.Join(", ", options.Overlays)}).");
        sb.AppendLine(inv, $"- Files: {result.Files.Count} WAV ({wavBytes / 1e6:0.0} MB) → FLAC ({flacBytes / 1e6:0.0} MB, {(wavBytes > 0 ? (double)flacBytes / wavBytes : 0):P0}).");
        sb.AppendLine(inv, $"- Positions: FlightGear (x aft, y left, z up) → body axes from the datum (x + {options.DatumX.ToString(inv)} m, z + {options.DatumZ.ToString(inv)} m).");
        sb.AppendLine();
        foreach (var (name, doc) in result.Documents)
        {
            sb.AppendLine(inv, $"## {name}");
            sb.AppendLine();
            sb.AppendLine("| Sound | Mode | Space | Category | Enabled | Notes |");
            sb.AppendLine("|---|---|---|---|---|---|");
            foreach (var s in doc.Sounds)
                sb.AppendLine(inv, $"| `{s.Name}` | {s.Mode} | {s.Space} | {s.Category} | {(s.Enabled ? "yes" : "**no**")} | {s.Note?.Replace("|", "\\|", StringComparison.Ordinal)} |");
            sb.AppendLine();
        }
        if (result.Report.Count > 0)
        {
            sb.AppendLine("## Not imported");
            sb.AppendLine();
            foreach (string line in result.Report)
                sb.AppendLine(line);
        }
        return sb.ToString();
    }

    private static string Credits(Result result, SoundImportOptions options, string aircraft)
    {
        var sb = new StringBuilder();
        var inv = CultureInfo.InvariantCulture;
        sb.AppendLine("# Credits: imported FlightGear sounds");
        sb.AppendLine();
        sb.AppendLine(inv, $"Sounds of the FlightGear {options.Systems.SourceName} (revision {options.Systems.Revision}), {options.Systems.Licence}: the");
        sb.AppendLine("aircraft's authors and the sound authors named in its `Docs/THANKS.md` and file headers. Converted from WAV to FLAC");
        sb.AppendLine("(lossless; stereo files mixed to mono for positioning) by `tools/fgimport` (`sounds` or `convert`); the SHA-256 of each source WAV:");
        sb.AppendLine();
        sb.AppendLine("| Package file | FlightGear file | SHA-256 (WAV) |");
        sb.AppendLine("|---|---|---|");
        foreach (var (fgRel, packageRel) in result.Files)
        {
            string hash = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(Path.Combine(aircraft, fgRel))));
            sb.AppendLine(inv, $"| `{packageRel}` | `{fgRel}` | `{hash[..16]}…` |");
        }
        return sb.ToString();
    }
}
