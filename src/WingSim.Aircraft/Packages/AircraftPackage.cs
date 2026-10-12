using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using WingSim.Aircraft.Lighting;

namespace WingSim.Aircraft.Packages;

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

    public string Id => Manifest.Id;
    public string ModelPath => Path.Combine(Directory, Manifest.Model);
    public IEnumerable<string> ScriptPaths => Manifest.Scripts.Select(s => Path.Combine(Directory, s));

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

        foreach (var file in manifest.Scripts.Append(manifest.Model))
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
        return package;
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

    private static void ValidateAnimations(AnimationDocument doc, string path)
    {
        for (int i = 0; i < doc.Bindings.Count; i++)
        {
            var b = doc.Bindings[i];
            int behaviours = (b.Rotate is null ? 0 : 1) + (b.Spin is null ? 0 : 1) + (b.Translate is null ? 0 : 1)
                             + (b.Keyframes is null ? 0 : 1) + (b.Beam is null ? 0 : 1);
            if (behaviours != 1)
                throw new PackageException($"{path}: binding #{i} must have exactly one behaviour (has {behaviours}).");
            if (!b.TargetNodes.Any())
                throw new PackageException($"{path}: binding #{i} has no 'node'/'nodes'.");
            if (b.Translate is { Axis.Length: not 3 })
                throw new PackageException($"{path}: binding #{i}: translate.axis needs 3 components.");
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

    /// <summary>All variable names referenced by animation bindings (for validation against the bus).</summary>
    public IEnumerable<string> AnimationVariables()
    {
        foreach (var b in Animations.Bindings)
        {
            if (b.Rotate is not null) yield return b.Rotate.Var;
            if (b.Spin is not null) yield return b.Spin.Var;
            if (b.Translate is not null) yield return b.Translate.Var;
            if (b.Keyframes is not null) yield return b.Keyframes.Var;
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
