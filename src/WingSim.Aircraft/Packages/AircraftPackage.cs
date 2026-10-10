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

    public string Id => Manifest.Id;
    public string ModelPath => Path.Combine(Directory, Manifest.Model);
    public IEnumerable<string> ScriptPaths => Manifest.Scripts.Select(s => Path.Combine(Directory, s));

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
        return new AircraftPackage(directory, manifest, variables, animations, lights);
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
