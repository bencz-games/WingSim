using System.Text.RegularExpressions;
using WingSim.Audio.Dsp;

namespace WingSim.Audio.Document;

/// <summary>
/// A package's sounds after merging its files in order (package.json <c>sounds</c>): a later sound replaces an earlier
/// one of the same name, <c>disable</c> removes names, <c>patches</c> change matching sounds. The imported FlightGear
/// files stay as the importer wrote them (re-runnable); the package's own file adds the physics-driven sounds and
/// rewires the FlightGear ones whose inputs WingSim produces differently.
/// </summary>
public sealed class SoundSet
{
    /// <summary>Default level of digital full scale, dB SPL: a full-scale sine of a calibrated sound plays at this level.</summary>
    public const double DefaultFullScaleSplDb = 110;

    /// <summary>The package directory (sound files are relative to it).</summary>
    public string Directory { get; init; } = "";

    /// <summary>Sounds in file order, the merged result.</summary>
    public List<SoundDefinition> Sounds { get; } = [];

    /// <summary>Directivity tables of all files.</summary>
    public Dictionary<string, double[][]> DirectivityTables { get; } = new(StringComparer.Ordinal);

    /// <summary>Control kind → click sound (relative path).</summary>
    public Dictionary<string, string> ControlClicks { get; } = new(StringComparer.Ordinal);

    /// <summary>Level of the control clicks, dB.</summary>
    public double ControlClickGainDb { get; set; }

    /// <summary>The wall heard through from inside (default: a typical airliner sidewall [est]).</summary>
    public FuselageTransmission Fuselage { get; set; } = new(12, 1e-4);

    /// <summary>Openings of the wall (doors, windows) whose variables add leakage.</summary>
    public List<OpeningSpec> Openings { get; } = [];

    /// <summary>The interior volumes a listener can be in.</summary>
    public List<ListenerVolume> Spaces { get; } = [];

    /// <summary>Signal generators of all files, by name.</summary>
    public Dictionary<string, GeneratorSpec> Generators { get; } = new(StringComparer.Ordinal);

    /// <summary>Level of digital full scale, dB SPL (the calibration of <see cref="SoundDefinition.LevelDb"/>).</summary>
    public double FullScaleSplDb { get; set; } = DefaultFullScaleSplDb;

    /// <summary>
    /// The interior space at a point of the airframe (body axes from the datum, m): the first volume that contains it,
    /// else <see cref="SoundSpace.Exterior"/>. Allocation-free.
    /// </summary>
    /// <param name="spaces">The volumes.</param>
    /// <param name="x">Forward, m.</param>
    /// <param name="y">Right, m.</param>
    /// <param name="z">Down, m.</param>
    /// <returns>The space.</returns>
    public static SoundSpace SpaceAt(ReadOnlySpan<ListenerVolume> spaces, double x, double y, double z)
    {
        foreach (var v in spaces)
        {
            if (x >= v.Min[0] && x <= v.Max[0] && y >= v.Min[1] && y <= v.Max[1] && z >= v.Min[2] && z <= v.Max[2])
                return v.Space;
        }
        return SoundSpace.Exterior;
    }

    /// <summary>Loads and merges the files of a package.</summary>
    /// <param name="packageDirectory">The package directory.</param>
    /// <param name="files">Sound files relative to it, in order.</param>
    /// <returns>The set.</returns>
    public static SoundSet Load(string packageDirectory, IEnumerable<string> files)
    {
        ArgumentNullException.ThrowIfNull(files);
        var set = new SoundSet { Directory = packageDirectory };
        foreach (string file in files)
            set.Merge(SoundJson.Read(Path.Combine(packageDirectory, file)));
        return set;
    }

    /// <summary>Merges one document over the set.</summary>
    /// <param name="document">The document.</param>
    public void Merge(SoundDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (document.Fuselage is { } f)
        {
            Fuselage = new FuselageTransmission(f.SurfaceMassKgM2, f.ApertureFraction, f.LiningMassKgM2, f.CavityDepthM);
            Openings.Clear();
            Openings.AddRange(f.Openings);
        }
        if (document.Spaces.Count > 0)
        {
            Spaces.Clear();
            Spaces.AddRange(document.Spaces);
        }
        foreach (var (name, generator) in document.Generators)
            Generators[name] = generator;
        foreach (var (name, table) in document.DirectivityTables)
            DirectivityTables[name] = table;
        foreach (var (kind, file) in document.ControlClicks)
            ControlClicks[kind] = file;
        if (document.ControlClicks.Count > 0)
            ControlClickGainDb = document.ControlClickGainDb;
        foreach (string name in document.Disable)
            Sounds.RemoveAll(s => s.Name == name);
        foreach (var patch in document.Patches)
        {
            var regex = new Regex("^" + Regex.Escape(patch.Match).Replace("\\*", ".*", StringComparison.Ordinal) + "$", RegexOptions.CultureInvariant);
            foreach (var s in Sounds)
            {
                if (!regex.IsMatch(s.Name))
                    continue;
                if (patch.Directivity is { } d) s.Directivity = d;
                if (patch.Axis is { } a) s.Axis = a;
                if (patch.GainDb is { } g) s.GainDb += g;
                if (patch.Category is { } c) s.Category = c;
                if (patch.Crosses is { } x) s.Crosses = x;
                if (patch.Enabled is { } e) s.Enabled = e;
                if (patch.Note is { } n) s.Note = n;
                if (patch.LevelDb is { } l) s.LevelDb = l;
                if (patch.ReferenceDistance is { } r) s.ReferenceDistance = r;
            }
        }
        foreach (var sound in document.Sounds)
        {
            if (string.IsNullOrWhiteSpace(sound.Name))
                throw new InvalidDataException("a sound without a name.");
            int existing = Sounds.FindIndex(s => s.Name == sound.Name);
            if (existing >= 0)
                Sounds[existing] = sound;
            else
                Sounds.Add(sound);
        }
    }
}
