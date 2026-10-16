using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using WingSim.Packages.Cockpit;
using WingSim.Packages.Failures;
using WingSim.Packages.Lighting;
using WingSim.Packages.Model;

namespace WingSim.Packages;

/// <summary>Raised for any malformed package; the message always names the offending file.</summary>
public sealed class PackageException : Exception
{
    public PackageException(string message) : base(message)
    {
    }

    public PackageException(string message, Exception inner) : base(message, inner)
    {
    }
}

/// <summary>
/// An aircraft package loaded from disk (data only — no code is executed here).
/// See <c>docs/AIRCRAFT_PACKAGES.md</c> for the format.
/// </summary>
public sealed class AircraftPackage
{
    private AircraftPackage(string directory, PackageManifest manifest, List<VariableDefinition> variables,
        AnimationDocument animations, ExteriorLightSet lights)
    {
        Directory = directory;
        Manifest = manifest;
        Variables = variables;
        Animations = animations;
        Lights = lights;
    }

    public string Directory { get; }
    public PackageManifest Manifest { get; }
    public IReadOnlyList<VariableDefinition> Variables { get; }
    public AnimationDocument Animations { get; }

    /// <summary>Exterior lights from <c>lights.json</c> (empty when the package has none).</summary>
    public ExteriorLightSet Lights { get; }

    /// <summary>Operational performance data (take-off), or null when the package has none.</summary>
    public Performance.PerformanceDocument? Performance { get; private set; }

    /// <summary>The failure catalogue (<c>failures.json</c>), empty when the package has none.</summary>
    public FailureCatalog Failures { get; private set; } = FailureCatalog.Empty;

    /// <summary>
    /// The 3D model's glTF parts with their variants resolved (research 14 E1 §3.1): one part (<c>model</c>) for a
    /// package whose <c>model</c> is a glb.
    /// </summary>
    public IReadOnlyList<ResolvedModelPart> ModelParts { get; private set; } = [];

    /// <summary>The model manifest (<c>model.json</c>), or null for a single-glb package.</summary>
    public ModelManifestDocument? ModelManifest { get; private set; }

    /// <summary>The clickable flight deck (<c>cockpit.json</c>), or null.</summary>
    public CockpitDocument? FlightDeck { get; private set; }

    public string Id => Manifest.Id;

    /// <summary>The model file named in the manifest (a glb, or the model manifest); loaders use <see cref="ModelParts"/>.</summary>
    public string ModelPath => Path.Combine(Directory, Manifest.Model);
    public IEnumerable<string> ScriptPaths => Manifest.Scripts.Select(s => Path.Combine(Directory, s));

    /// <summary>The package's sound files relative to <see cref="Directory"/>, in merge order (research 14 E2).</summary>
    public IReadOnlyList<string> SoundFiles => Manifest.Sounds;

    /// <summary>Full paths of the systems graph files (empty without a <c>systems</c> section).</summary>
    public IEnumerable<string> SystemsPaths => (Manifest.Systems?.Files ?? []).Select(s => Path.Combine(Directory, s));

    /// <summary>Full path of the systems interface, or null.</summary>
    public string? SystemsInterfacePath => Manifest.Systems?.Interface is { } i ? Path.Combine(Directory, i) : null;

    /// <summary>
    /// Ids of the packages installed under <paramref name="root"/> (e.g. <c>data/aircraft</c>): the folders that
    /// hold a <c>package.json</c>, in ordinal order so cycling through them is stable. Folders still being built
    /// (a model, no manifest yet) are skipped; nothing is parsed here.
    /// </summary>
    public static IReadOnlyList<string> FindInstalled(string root)
    {
        if (!System.IO.Directory.Exists(root))
            return [];
        var ids = new List<string>();
        foreach (var dir in System.IO.Directory.EnumerateDirectories(root))
        {
            if (File.Exists(Path.Combine(dir, "package.json")))
                ids.Add(Path.GetFileName(dir));
        }
        ids.Sort(StringComparer.Ordinal);
        return ids;
    }

    public static AircraftPackage Load(string directory)
    {
        directory = Path.GetFullPath(directory);
        var manifest = Read(Path.Combine(directory, "package.json"), PackageJsonContext.Default.PackageManifest);
        if (!string.Equals(manifest.Id, Path.GetFileName(directory), StringComparison.Ordinal))
            throw new PackageException($"package.json: id '{manifest.Id}' must match the folder name '{Path.GetFileName(directory)}'.");

        var variables = Read(Path.Combine(directory, manifest.Variables), PackageJsonContext.Default.ListVariableDefinition);
        var animations = Read(Path.Combine(directory, manifest.Animations), PackageJsonContext.Default.AnimationDocument);

        foreach (var file in manifest.Scripts.Append(manifest.Model)
                     .Concat(manifest.Sounds)
                     .Concat(manifest.Systems?.Files ?? [])
                     .Concat(manifest.Systems?.Interface is { } systemsInterface ? [systemsInterface] : []))
        {
            if (!File.Exists(Path.Combine(directory, file)))
                throw new PackageException($"package.json references missing file '{file}'.");
        }
        ValidateAnimations(animations, Path.Combine(directory, manifest.Animations));
        ValidateManifest(manifest, Path.Combine(directory, "package.json"));

        var lights = ExteriorLightSet.Empty;
        if (manifest.Lights is { } lightsFile)
        {
            string path = Path.Combine(directory, lightsFile);
            try
            {
                lights = ExteriorLightSet.Compile(Read(path, PackageJsonContext.Default.LightsDocument));
            }
            catch (ArgumentException ex)
            {
                throw new PackageException($"{path}: {ex.Message}", ex);
            }
        }
        var package = new AircraftPackage(directory, manifest, variables, animations, lights);
        if (manifest.Performance is { } performanceFile)
            package.Performance = Read(Path.Combine(directory, performanceFile), PackageJsonContext.Default.PerformanceDocument);
        if (manifest.Failures is { } failuresFile)
        {
            string path = Path.Combine(directory, failuresFile);
            try
            {
                package.Failures = FailureCatalog.Compile(Read(path, PackageJsonContext.Default.FailureCatalogDocument), manifest.Cockpit?.Engines ?? 0);
            }
            catch (ArgumentException ex)
            {
                throw new PackageException($"{path}: {ex.Message}", ex);
            }
        }
        package.LoadModelParts();
        if (manifest.FlightDeck is { } flightDeckFile)
        {
            string path = Path.Combine(directory, flightDeckFile);
            var doc = Read(path, PackageJsonContext.Default.CockpitDocument);
            ValidateFlightDeck(doc, path, package.ModelParts);
            package.FlightDeck = doc;
        }
        return package;
    }

    /// <summary>Resolves the model: a single glb, or the parts of <c>model.json</c> with the package's variant choices.</summary>
    private void LoadModelParts()
    {
        if (!Manifest.Model.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
        {
            ModelParts = [new ResolvedModelPart("model", ModelPath, new Dictionary<string, string>(), null, new AnimationDocument(), null, false, null)];
            return;
        }
        string manifestPath = ModelPath;
        var doc = Read(manifestPath, PackageJsonContext.Default.ModelManifestDocument);
        if (doc.Schema != ModelManifestDocument.SchemaId)
            throw new PackageException($"{manifestPath}: schema '{doc.Schema}', expected '{ModelManifestDocument.SchemaId}'.");
        if (doc.TextureCompression is not ("none" or "bc"))
            throw new PackageException($"{manifestPath}: textureCompression must be 'none' or 'bc' (is '{doc.TextureCompression}').");
        string dir = Path.GetDirectoryName(manifestPath)!;
        var chosen = Manifest.ModelVariants ?? [];
        foreach (string group in chosen.Keys)
        {
            if (!doc.Variants.ContainsKey(group))
                throw new PackageException($"package.json: modelVariants names the group '{group}', which {Path.GetFileName(manifestPath)} does not define.");
        }
        var parts = new List<ResolvedModelPart>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < doc.Parts.Count; i++)
        {
            var p = doc.Parts[i];
            if (string.IsNullOrWhiteSpace(p.Id) || !ids.Add(p.Id))
                throw new PackageException($"{manifestPath}: part #{i} needs a unique id (is '{p.Id}').");
            string? glb = p.Glb, animations = p.Animations, variant = null;
            if (p.Variant is { } group)
            {
                if (p.Glb is not null)
                    throw new PackageException($"{manifestPath}: part '{p.Id}' has both a glb and a variant.");
                if (!doc.Variants.TryGetValue(group, out var g))
                    throw new PackageException($"{manifestPath}: part '{p.Id}' uses the undefined variant group '{group}'.");
                string option = chosen.GetValueOrDefault(group, g.Default);
                if (!g.Options.TryGetValue(option, out var opt))
                    throw new PackageException($"{manifestPath}: variant group '{group}' has no option '{option}' (has {string.Join(", ", g.Options.Keys)}).");
                glb = opt.Glb;
                animations ??= opt.Animations;
                variant = $"{group}={option}";
            }
            if (glb is null)
                throw new PackageException($"{manifestPath}: part '{p.Id}' needs a glb or a variant.");
            string glbPath = Path.Combine(dir, glb);
            if (!File.Exists(glbPath))
                throw new PackageException($"{manifestPath}: part '{p.Id}' references missing file '{glb}'.");
            if (p.Visible is { } vis && (!(vis.CameraWithin > 0) || !(vis.CameraBeyond >= 0) || vis.CameraBeyond >= vis.CameraWithin))
                throw new PackageException($"{manifestPath}: part '{p.Id}': visible.cameraWithin must be positive and above cameraBeyond (m).");
            var anim = new AnimationDocument();
            string? animPath = null;
            if (animations is not null)
            {
                animPath = Path.Combine(dir, animations);
                anim = Read(animPath, PackageJsonContext.Default.AnimationDocument);
                ValidateAnimations(anim, animPath);
            }
            if (p.Attach is { } attach && attach.Count > 0 && parts.Count == 0)
                throw new PackageException($"{manifestPath}: part '{p.Id}' attaches to an earlier part, but it is the first.");
            parts.Add(new ResolvedModelPart(p.Id, glbPath, p.Attach ?? [], p.Visible?.CameraWithin, anim, animPath, p.Batch, variant,
                p.Visible is { CameraBeyond: > 0 } near ? near.CameraBeyond : null, p.Interior));
        }
        if (parts.Count == 0)
            throw new PackageException($"{manifestPath}: no parts.");
        foreach (var b in Animations.Bindings)
        {
            if (b.Part is { } part && !ids.Contains(part))
                throw new PackageException($"{Manifest.Animations}: a binding names the undefined model part '{part}'.");
        }
        ModelManifest = doc;
        ModelParts = parts;
    }

    private static readonly HashSet<string> ControlKinds = new(StringComparer.Ordinal)
        { "button", "toggle", "guarded", "rotary", "knob", "slider", "lever", "wheel", "action" };

    /// <summary>
    /// Checks <c>cockpit.json</c>: unique control ids, known kinds, a variable or an action on every control, a usable
    /// pick volume, unique positive light IDs, well-formed conditions, display sizes.
    /// </summary>
    public static void ValidateFlightDeck(CockpitDocument doc, string path, IReadOnlyList<ResolvedModelPart> parts)
    {
        ArgumentNullException.ThrowIfNull(doc);
        ArgumentNullException.ThrowIfNull(parts);
        if (doc.Schema != CockpitDocument.SchemaId)
            throw new PackageException($"{path}: schema '{doc.Schema}', expected '{CockpitDocument.SchemaId}'.");
        if (doc.Part.Length > 0 && !parts.Any(p => p.Id == doc.Part))
            throw new PackageException($"{path}: part '{doc.Part}' is not a part of the model.");
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var c in doc.Controls)
        {
            if (string.IsNullOrWhiteSpace(c.Id) || !ids.Add(c.Id))
                throw new PackageException($"{path}: control ids must be unique and non-empty (duplicate or empty '{c.Id}').");
            if (!ControlKinds.Contains(c.Kind))
                throw new PackageException($"{path}: control '{c.Id}': unknown kind '{c.Kind}'.");
            if (c.Var is null && c.Action is null)
                throw new PackageException($"{path}: control '{c.Id}' needs a var or an action.");
            var v = c.Pick;
            if (v.Center.Length != 3 || v.Half.Length != 3 || v.Axes.Length != 3 || v.Axes.Any(a => a.Length != 3)
                || v.Half.Any(h => !(h > 0 && h < 1)))
                throw new PackageException($"{path}: control '{c.Id}': pick volume needs a centre, three axes and half extents in (0, 1) m.");
        }
        var lights = new HashSet<int>();
        foreach (var a in doc.Annunciators)
        {
            if (a.LightId <= 0 || !lights.Add(a.LightId))
                throw new PackageException($"{path}: light IDs must be positive and unique (duplicate or invalid {a.LightId}).");
            if (a.Show is { } s)
                ValidateCondition(s, $"{path}: annunciator {a.LightId}");
            if (!(a.Cdm2 >= 0))
                throw new PackageException($"{path}: annunciator {a.LightId}: cdm2 must be non-negative.");
            if (a.Colour is { } colour && (colour.Length != 3 || colour.Any(c => !(c is >= 0 and <= 1)) || colour.Max() < 1 - 1e-6))
                throw new PackageException($"{path}: annunciator {a.LightId}: colour needs three channels in 0..1 with the brightest at 1.");
        }
        foreach (var d in doc.Displays)
        {
            if (string.IsNullOrWhiteSpace(d.Surface) || d.Size.Length != 2 || d.Size.Any(n => n is < 16 or > 4096))
                throw new PackageException($"{path}: display '{d.Name}' needs a surface node and a size of 16..4096 pixels.");
        }
        foreach (var (name, eye) in doc.EyePoints)
        {
            if (eye.Length != 3)
                throw new PackageException($"{path}: eye point '{name}' needs 3 components (body axes, m).");
        }
    }

    private static void ValidateCondition(CockpitCondition c, string where)
    {
        int forms = (c.All is null ? 0 : 1) + (c.Any is null ? 0 : 1) + (c.Not is null ? 0 : 1) + (c.Const is null ? 0 : 1) + (c.Var is null ? 0 : 1);
        if (forms != 1)
            throw new PackageException($"{where}: a condition has exactly one of all, any, not, const, var (has {forms}).");
        if (c.Var is not null && c.Op is not null)
        {
            if (c.Op is not ("eq" or "ne" or "lt" or "le" or "gt" or "ge"))
                throw new PackageException($"{where}: unknown comparison '{c.Op}'.");
            if ((c.Value is null) == (c.Other is null))
                throw new PackageException($"{where}: '{c.Var} {c.Op}' needs exactly one of value or other.");
        }
        foreach (var sub in (c.All ?? []).Concat(c.Any ?? []).Concat(c.Not is null ? [] : [c.Not]))
            ValidateCondition(sub, where);
    }

    /// <summary>
    /// Every bus variable <c>cockpit.json</c> reads or writes (controls, lamp conditions and brightness, display
    /// brightness), validated against the bus when the aircraft is built.
    /// </summary>
    public IEnumerable<string> FlightDeckVariables()
    {
        if (FlightDeck is not { } doc)
            yield break;
        foreach (var c in doc.Controls)
        {
            if (c.Var is not null)
                yield return c.Var;
        }
        foreach (var a in doc.Annunciators)
        {
            foreach (string v in a.Show?.Variables() ?? [])
                yield return v;
            if (a.Brightness is { } b)
                yield return b.Var;
        }
        foreach (var d in doc.Displays)
        {
            if (d.Brightness is { } b)
                yield return b.Var;
        }
    }

    private static T Read<T>(string path, JsonTypeInfo<T> type)
    {
        if (!File.Exists(path))
            throw new PackageException($"Missing package file '{path}'.");
        try
        {
            using var stream = File.OpenRead(path);
            return JsonSerializer.Deserialize(stream, type) ?? throw new PackageException($"{path}: empty document.");
        }
        catch (JsonException ex)
        {
            throw new PackageException($"{path}: {ex.Message}", ex);
        }
    }

    /// <summary>
    /// Checks the optional cockpit, camera, HUD and start sections, so a typo fails at load with the file
    /// named instead of showing up later as a broken HUD or a camera inside the fuselage.
    /// </summary>
    public static void ValidateManifest(PackageManifest manifest, string path)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        if (manifest.Cockpit is { } c)
        {
            if (c.Engines is { } n && n is < 1 or > 16)
                throw new PackageException($"{path}: cockpit.engines must be 1..16 (is {n}).");
            if (c.FlapDetents is { } d && (d.Count == 0 || d.Exists(string.IsNullOrWhiteSpace)))
                throw new PackageException($"{path}: cockpit.flapDetents needs at least one name, none empty.");
            if (c.TrimRange is { } r && (r.Length != 2 || !(r[0] < r[1])))
                throw new PackageException($"{path}: cockpit.trimRange must be [min, max] with min < max.");
            if (!(c.TrimRate > 0))
                throw new PackageException($"{path}: cockpit.trimRate must be positive.");
            if (c.ThrustLevers is { } t)
                ValidateThrustLevers(t, path);
            if (c.EngineControls is { } controls)
            {
                for (int i = 0; i < controls.Count; i++)
                {
                    var e = controls[i];
                    if (string.IsNullOrWhiteSpace(e.Var) || string.IsNullOrWhiteSpace(e.Label))
                        throw new PackageException($"{path}: cockpit.engineControls #{i} needs a var and a label.");
                    int minLabels = e.Kind switch
                    {
                        "toggle" => 2,
                        "selector" => 2,
                        "momentary" => 1,
                        _ => throw new PackageException($"{path}: cockpit.engineControls #{i}: kind must be toggle, selector or momentary (is '{e.Kind}')."),
                    };
                    if (e.Labels.Count < minLabels || (e.Kind == "toggle" && e.Labels.Count != 2))
                        throw new PackageException($"{path}: cockpit.engineControls #{i} ({e.Var}): a {e.Kind} needs {(e.Kind == "toggle" ? "exactly 2" : $"at least {minLabels}")} labels.");
                    if (e.PerEngine && !e.Var.Contains("{n}", StringComparison.Ordinal))
                        throw new PackageException($"{path}: cockpit.engineControls #{i} ({e.Var}): a per-engine control names its variable with {{n}}.");
                }
            }
        }
        if (manifest.Cameras is { } cam)
        {
            if (cam.CockpitEye is { Length: not 3 })
                throw new PackageException($"{path}: cameras.cockpitEye needs 3 components (body axes, m).");
            if (cam.ChaseDistance is <= 0 || cam.TailDistance is <= 0 || cam.OrbitDistance is <= 0)
                throw new PackageException($"{path}: cameras distances must be positive.");
        }
        if (manifest.Dimensions is { } dim && !(dim.Span > 0 && dim.Length > 0 && dim.Height > 0 && dim.Span < 200 && dim.Length < 200 && dim.Height < 50))
            throw new PackageException($"{path}: dimensions needs span, length and height in metres (positive, below 200/200/50 m).");
        if (manifest.Hud is { } hud)
        {
            for (int i = 0; i < hud.Count; i++)
            {
                var item = hud[i];
                if (string.IsNullOrWhiteSpace(item.Label) || string.IsNullOrWhiteSpace(item.Var))
                    throw new PackageException($"{path}: hud #{i} needs a label and a var.");
                try
                {
                    _ = 1.5.ToString(item.Format, System.Globalization.CultureInfo.InvariantCulture);
                }
                catch (FormatException ex)
                {
                    throw new PackageException($"{path}: hud #{i}: invalid number format '{item.Format}'.", ex);
                }
            }
        }
        if (manifest.StartConditions is { } s)
        {
            if (s.Approach is { } a && !(a.Kcas > 0 && a.DistanceNm > 0 && a.GlidePathDeg is > 0 and < 10))
                throw new PackageException($"{path}: startConditions.approach needs kcas > 0, distanceNm > 0 and a glide path of 0–10°.");
            if (s.Cruise is { } cr && (cr.Mach is <= 0 || cr.Kcas is <= 0 || !(cr.AltitudeFt > 0)))
                throw new PackageException($"{path}: startConditions.cruise needs a positive altitudeFt, mach and kcas.");
        }
    }

    private static void ValidateThrustLevers(ThrustLeverSection t, string path)
    {
        if (t.TlaRange is { Length: not 2 } || t.ReverseTlaRange is { Length: not 2 })
            throw new PackageException($"{path}: cockpit.thrustLevers tlaRange and reverseTlaRange are [at 0, at 1] in degrees.");
        if (t.DetentCapture is < 0 or > 0.1)
            throw new PackageException($"{path}: cockpit.thrustLevers.detentCapture must be 0..0.1 of the lever range.");
        if (t.Autothrottle is not ("driven" or "fixed"))
            throw new PackageException($"{path}: cockpit.thrustLevers.autothrottle must be 'driven' or 'fixed' (is '{t.Autothrottle}').");
        if (t.Detents is { } d)
        {
            for (int i = 0; i < d.Count; i++)
            {
                if (string.IsNullOrWhiteSpace(d[i].Name) || d[i].At is < 0 or > 1)
                    throw new PackageException($"{path}: cockpit.thrustLevers detent #{i} needs a name and a position 0..1.");
                if (i > 0 && !(d[i].At > d[i - 1].At + 2 * t.DetentCapture))
                    throw new PackageException($"{path}: cockpit.thrustLevers detents must increase and be more than two capture zones apart.");
            }
        }
    }

    /// <summary>
    /// Every bus variable the cockpit section names for the engine controls, expanded per engine (validated against the
    /// bus when the aircraft is built, like the animation variables).
    /// </summary>
    public IEnumerable<string> EngineControlVariables()
    {
        if (Manifest.Cockpit?.EngineControls is not { } controls)
            yield break;
        int engines = Manifest.Cockpit.Engines ?? 1;
        foreach (var c in controls)
        {
            if (!c.PerEngine)
            {
                yield return c.Var;
                continue;
            }
            for (int n = 1; n <= engines; n++)
                yield return FailureCatalog.Expand(c.Var, n);
        }
    }

    private static void ValidateAnimations(AnimationDocument doc, string path)
    {
        for (int i = 0; i < doc.Bindings.Count; i++)
        {
            var b = doc.Bindings[i];
            int behaviours = (b.Rotate is null ? 0 : 1) + (b.Spin is null ? 0 : 1) + (b.Translate is null ? 0 : 1)
                             + (b.Keyframes is null ? 0 : 1) + (b.Beam is null ? 0 : 1) + (b.Visible is null ? 0 : 1)
                             + (b.LookAt is null ? 0 : 1);
            if (behaviours != 1)
                throw new PackageException($"{path}: binding #{i} must have exactly one behaviour (has {behaviours}).");
            if (!b.TargetNodes.Any())
                throw new PackageException($"{path}: binding #{i} has no 'node'/'nodes'.");
            if (b.Translate is { Axis.Length: not 3 })
                throw new PackageException($"{path}: binding #{i}: translate.axis needs 3 components.");
            if (b.LookAt is { } look && (look.TargetPoint.Length != 3 || look.TrackAxis.Length != 3 || look.Elbow is { Length: not 3 }
                                          || string.IsNullOrWhiteSpace(look.Target)))
                throw new PackageException($"{path}: binding #{i}: lookAt needs a target node, a 3-component targetPoint and trackAxis (and elbow).");
            if (b.Visible is { } vis && (string.IsNullOrWhiteSpace(vis.Var) || (vis.Min is null && vis.Max is null)))
                throw new PackageException($"{path}: binding #{i}: visible needs a var and at least one of min, max.");
            if (b.Keyframes is { } k)
            {
                if (k.Keys.Count < 2)
                    throw new PackageException($"{path}: binding #{i}: keyframes need at least two keys.");
                for (int j = 1; j < k.Keys.Count; j++)
                {
                    if (k.Keys[j].At <= k.Keys[j - 1].At)
                        throw new PackageException($"{path}: binding #{i}: keyframe 'at' values must increase.");
                }
                if (k.Keys.Any(key => key.Translate.Length != 3))
                    throw new PackageException($"{path}: binding #{i}: keyframe translate needs 3 components.");
            }
        }
    }

    /// <summary>
    /// Every animation document of the aircraft with the part it is scoped to: <c>animations.json</c> (null: bindings
    /// name their part or search every part) and each model part's own file.
    /// </summary>
    public IEnumerable<(AnimationDocument Document, string? Part)> AnimationDocuments()
    {
        yield return (Animations, null);
        foreach (var p in ModelParts)
        {
            if (p.Animations.Bindings.Count > 0)
                yield return (p.Animations, p.Id);
        }
    }

    /// <summary>All variable names referenced by animation bindings (for validation against the bus).</summary>
    public IEnumerable<string> AnimationVariables() => AnimationDocuments().SelectMany(d => VariablesOf(d.Document));

    /// <summary>
    /// Variables read by the exterior model's animations: every binding except the flight deck's (whose controls are the
    /// pilot's inputs and whose instruments may show any system state). The simulation requires each of them to be
    /// produced by WingSim (physics, scripts, package and cockpit inputs, systems-graph exports), never an internal state
    /// of an imported systems graph, which may be fed only by pending inputs (research 14 E1 phase 2).
    /// </summary>
    public IEnumerable<string> ExteriorAnimationVariables()
    {
        string? deck = FlightDeck?.Part;
        return AnimationDocuments()
            .Where(d => d.Part is null || d.Part != deck)
            .SelectMany(d => VariablesOf(d.Document, b => deck is null || (b.Part ?? d.Part) != deck));
    }

    private static IEnumerable<string> VariablesOf(AnimationDocument document, Func<AnimationBinding, bool>? where = null)
    {
        foreach (var b in document.Bindings)
        {
            if (where is not null && !where(b))
                continue;
            if (b.Rotate is not null) yield return b.Rotate.Var;
            if (b.Spin is not null) yield return b.Spin.Var;
            if (b.Translate is not null) yield return b.Translate.Var;
            if (b.Keyframes is not null) yield return b.Keyframes.Var;
            if (b.Visible is not null) yield return b.Visible.Var;
            if (b.Beam is not null)
            {
                int n = b.TargetNodes.Count();
                for (int i = 1; i <= n; i++)
                {
                    yield return BeamBehaviour.VariableFor(b.Beam.Bend, i);
                    if (b.Beam.Twist is not null)
                        yield return BeamBehaviour.VariableFor(b.Beam.Twist, i);
                }
            }
        }
    }
}
