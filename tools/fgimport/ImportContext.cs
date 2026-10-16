using WingSim.Systems.Naming;

namespace WingSim.FgImport;

/// <summary>Whether a property reference reads or writes.</summary>
public enum RefRole
{
    /// <summary>Read by a block.</summary>
    Read,

    /// <summary>Written by a block.</summary>
    Write,

    /// <summary>Declared with an initial value.</summary>
    Declare,
}

/// <summary>A construct the importer did not translate (or translated with a documented approximation).</summary>
/// <param name="File">Source file.</param>
/// <param name="Where">Component or rule.</param>
/// <param name="Construct">Short name of the construct (for counting).</param>
/// <param name="Message">What happened.</param>
public sealed record ImportIssue(string File, string Where, string Construct, string Message);

/// <summary>Everything known about one property across the imported files.</summary>
public sealed class PropertyUse(FgPath path)
{
    /// <summary>Parsed path.</summary>
    public FgPath Path { get; } = path;

    /// <summary>Bus name.</summary>
    public string BusName { get; set; } = "";

    /// <summary>Files whose blocks read it.</summary>
    public SortedSet<string> Readers { get; } = new(StringComparer.Ordinal);

    /// <summary>Files whose blocks write it.</summary>
    public SortedSet<string> Writers { get; } = new(StringComparer.Ordinal);

    /// <summary>Files that declare it (<c>&lt;property&gt;</c>).</summary>
    public SortedSet<string> Declarers { get; } = new(StringComparer.Ordinal);

    /// <summary>The spellings the sources use (for the validation harness, which renames JSBSim's own properties).</summary>
    public SortedSet<string> Spellings { get; } = new(StringComparer.Ordinal);

    /// <summary>Referenced from a JSBSim file (as opposed to only FlightGear rules).</summary>
    public bool InJsbsim { get; set; }

    /// <summary>Files of JSBSim kind that read it.</summary>
    public SortedSet<string> JsbsimReaders { get; } = new(StringComparer.Ordinal);

    /// <summary>Files of JSBSim kind that write it.</summary>
    public SortedSet<string> JsbsimWriters { get; } = new(StringComparer.Ordinal);
}

/// <summary>
/// Shared state of an import: the property namer, the uses of every property and the issues. The importers run twice
/// over the sources: the first pass only observes references (so a node indexed anywhere is numbered everywhere), the
/// second names them and records uses and issues.
/// </summary>
public sealed class ImportContext
{
    /// <summary>The namer.</summary>
    public FgPropertyNamer Namer { get; } = new();

    /// <summary>True in the naming pass.</summary>
    public bool Naming { get; set; }

    /// <summary>The file being imported (relative to the aircraft).</summary>
    public string File { get; set; } = "";

    /// <summary>True while importing a JSBSim file.</summary>
    public bool Jsbsim { get; set; }

    /// <summary>The component or rule being imported.</summary>
    public string Where { get; set; } = "";

    /// <summary>Uses by canonical path.</summary>
    public SortedDictionary<string, PropertyUse> Uses { get; } = new(StringComparer.Ordinal);

    /// <summary>Issues of the naming pass.</summary>
    public List<ImportIssue> Issues { get; } = [];

    /// <summary>Counts of imported components by kind (JSBSim element or FlightGear rule), naming pass.</summary>
    public SortedDictionary<string, int> Components { get; } = new(StringComparer.Ordinal);

    /// <summary>Bus names given by the property map's renames, by canonical path (<see cref="PropertyMapDocument.Renames"/>).</summary>
    public Dictionary<string, string> Renames { get; } = new(StringComparer.Ordinal);

    /// <summary>String properties encoded as numbers, by canonical path (<see cref="PropertyMapDocument.Enumerations"/>).</summary>
    public Dictionary<string, PropertyEnumeration> Enumerations { get; } = new(StringComparer.Ordinal);

    /// <summary>Counts of constructs inside components (<c>&lt;test&gt;</c>, tables, function operations…).</summary>
    public SortedDictionary<string, int> Constructs { get; } = new(StringComparer.Ordinal);

    /// <summary>
    /// The bus variable of a property reference (a leading <c>-</c> is kept as the sign). JSBSim references without a
    /// leading slash are relative to <c>/fdm/jsbsim</c>.
    /// </summary>
    /// <param name="raw">The reference as written.</param>
    /// <param name="role">Read, write or declaration.</param>
    /// <returns>The bus name, signed.</returns>
    public string Var(string raw, RefRole role)
    {
        raw = raw.Trim();
        bool negate = raw.StartsWith('-');
        string text = negate ? raw[1..].Trim() : raw;
        var path = FgPropertyPath.Parse(text, Jsbsim);
        if (!Naming)
        {
            Namer.Observe(path);
            return (negate ? "-" : "") + "x";
        }
        if (!Uses.TryGetValue(path.Canonical, out var use))
        {
            use = new PropertyUse(path) { BusName = Renames.TryGetValue(path.Canonical, out string? renamed) ? renamed : Namer.Name(path) };
            Uses[path.Canonical] = use;
        }
        use.Spellings.Add((Jsbsim ? "j:" : "f:") + text);
        var set = role switch { RefRole.Read => use.Readers, RefRole.Write => use.Writers, _ => use.Declarers };
        set.Add(File);
        if (Jsbsim)
        {
            use.InJsbsim = true;
            if (role == RefRole.Read)
                use.JsbsimReaders.Add(File);
            else if (role == RefRole.Write)
                use.JsbsimWriters.Add(File);
        }
        return (negate ? "-" : "") + use.BusName;
    }

    /// <summary>Records an issue (naming pass only).</summary>
    /// <param name="construct">Construct name.</param>
    /// <param name="message">Message.</param>
    public void Issue(string construct, string message)
    {
        if (Naming)
            Issues.Add(new ImportIssue(File, Where, construct, message));
    }

    /// <summary>Counts a component (naming pass only).</summary>
    /// <param name="kind">Kind.</param>
    public void CountComponent(string kind)
    {
        if (Naming)
            Components[kind] = Components.GetValueOrDefault(kind) + 1;
    }

    /// <summary>Counts a construct (naming pass only).</summary>
    /// <param name="construct">Construct.</param>
    public void CountConstruct(string construct)
    {
        if (Naming)
            Constructs[construct] = Constructs.GetValueOrDefault(construct) + 1;
    }
}
