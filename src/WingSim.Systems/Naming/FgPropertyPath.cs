using System.Text;

namespace WingSim.Systems.Naming;

/// <summary>A parsed FlightGear property path: absolute, every segment with its index (FlightGear's <c>a/b</c> is <c>a[0]/b[0]</c>).</summary>
/// <param name="Segments">Segments from the root.</param>
public sealed record FgPath(IReadOnlyList<FgSegment> Segments)
{
    /// <summary>Canonical text: <c>/a[0]/b[2]</c> (every index explicit), the key of maps and tables.</summary>
    public string Canonical { get; } = "/" + string.Join('/', Segments.Select(s => $"{s.Name}[{s.Index}]"));

    /// <inheritdoc/>
    public override string ToString() => Canonical;
}

/// <summary>A path segment: a name, its index and whether the source wrote the index.</summary>
/// <param name="Name">Node name.</param>
/// <param name="Index">Index (0 when not written).</param>
/// <param name="Explicit">The source wrote <c>[n]</c>.</param>
public readonly record struct FgSegment(string Name, int Index, bool Explicit);

/// <summary>
/// FlightGear/JSBSim property paths and the mechanical rule that names them on the WingSim bus (research 14 A2 §3.4):
/// leading slash removed, <c>/</c> → <c>.</c>, <c>-</c> → <c>_</c>, lower case, indexed nodes as 1-based numbers
/// (<c>engines/engine[0]/n2</c> → <c>engines.1.n2</c>, <c>systems/pitot[2]</c> → <c>systems.pitot.3</c>), JSBSim's
/// relative properties under <c>fdm.</c> (<c>propulsion/engine[1]/n2</c> → <c>fdm.propulsion.engine.2.n2</c>).
/// A node is numbered when any reference in the imported set writes an index on it (FlightGear's <c>pitot</c> and
/// <c>pitot[0]</c> are the same node, so they get the same name); a numbered node whose parent is its plural folds into
/// the parent. The rule is shared by every converter of FlightGear data (systems, cockpit, displays), so the same
/// property has the same bus name everywhere.
/// </summary>
public static class FgPropertyPath
{
    /// <summary>The bus name of JSBSim's <c>simulation/channel-dt</c> (the running channel's time step).</summary>
    public const string ChannelDtVariable = "fdm.simulation.channel_dt";

    /// <summary>The bus name of JSBSim's <c>simulation/sim-time-sec</c>.</summary>
    public const string SimTimeVariable = "fdm.simulation.sim_time_sec";

    /// <summary>The bus name of JSBSim's <c>simulation/dt</c>.</summary>
    public const string SimDtVariable = "fdm.simulation.dt";

    /// <summary>
    /// Parses a property path. JSBSim paths without a leading slash are relative to <c>/fdm/jsbsim</c>
    /// (<paramref name="jsbsimRelative"/>); FlightGear rule paths without one are relative to the root.
    /// </summary>
    /// <param name="path">The path as written (a leading <c>-</c> sign must be removed first).</param>
    /// <param name="jsbsimRelative">Resolve relative paths under <c>/fdm/jsbsim</c>.</param>
    /// <returns>The parsed path.</returns>
    public static FgPath Parse(string path, bool jsbsimRelative)
    {
        ArgumentNullException.ThrowIfNull(path);
        path = path.Trim();
        var segments = new List<FgSegment>();
        if (jsbsimRelative && !path.StartsWith('/'))
        {
            segments.Add(new FgSegment("fdm", 0, false));
            segments.Add(new FgSegment("jsbsim", 0, false));
        }
        foreach (string raw in path.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (raw == ".")
                continue;
            if (raw == "..")
            {
                if (segments.Count > 0)
                    segments.RemoveAt(segments.Count - 1);
                continue;
            }
            int open = raw.IndexOf('[', StringComparison.Ordinal);
            if (open > 0 && raw.EndsWith(']') &&
                int.TryParse(raw.AsSpan(open + 1, raw.Length - open - 2), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int index))
                segments.Add(new FgSegment(raw[..open], index, true));
            else
                segments.Add(new FgSegment(raw, 0, false));
        }
        if (segments.Count == 0)
            throw new ArgumentException($"Empty property path '{path}'.", nameof(path));
        return new FgPath(segments);
    }

    /// <summary>
    /// The bus name of a path. <paramref name="isArray"/> tells which nodes are numbered: it receives the canonical path
    /// of the node's parent and the node's name (see <see cref="FgPropertyNamer"/>).
    /// </summary>
    /// <param name="path">Parsed path.</param>
    /// <param name="isArray">Whether a node (parent canonical path, name) is numbered.</param>
    /// <returns>The bus name.</returns>
    public static string ToBusName(FgPath path, Func<string, string, bool> isArray)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(isArray);
        var parts = new List<string>();
        var parent = new StringBuilder();
        int start = 0;
        var segs = path.Segments;
        if (segs.Count >= 2 && segs[0].Name == "fdm" && segs[1].Name == "jsbsim" && segs[0].Index == 0 && segs[1].Index == 0)
        {
            parts.Add("fdm");
            parent.Append("/fdm[0]/jsbsim[0]");
            start = 2;
        }
        for (int i = start; i < segs.Count; i++)
        {
            var seg = segs[i];
            string name = Clean(seg.Name);
            bool numbered = seg.Index != 0 || isArray(parent.ToString(), seg.Name);
            if (numbered)
            {
                // engines/engine[0] → engines.1: a numbered node whose parent is its plural folds into the parent.
                if (!(parts.Count > 0 && parts[^1] == name + "s"))
                    parts.Add(name);
                parts.Add((seg.Index + 1).ToString(System.Globalization.CultureInfo.InvariantCulture));
            }
            else
            {
                parts.Add(name);
            }
            parent.Append('/').Append(seg.Name).Append('[').Append(seg.Index).Append(']');
        }
        return string.Join('.', parts);
    }

    /// <summary>Lower case; <c>-</c>, <c>.</c> and anything not a letter, digit or <c>_</c> become <c>_</c>.</summary>
    /// <param name="name">A node name.</param>
    /// <returns>The bus segment.</returns>
    public static string Clean(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        var sb = new StringBuilder(name.Length);
        foreach (char c in name)
            sb.Append(char.IsAsciiLetterOrDigit(c) ? char.ToLowerInvariant(c) : '_');
        return sb.ToString();
    }

    /// <summary>
    /// The unit label of a bus name from its suffix (FlightGear and JSBSim write the unit into the name:
    /// <c>green-psi</c>, <c>vc-kts</c>, <c>p-rad_sec</c>, <c>pos-norm</c>…); empty when the name carries none.
    /// </summary>
    /// <param name="busName">A bus name.</param>
    /// <returns>The unit label.</returns>
    public static string UnitOf(string busName)
    {
        ArgumentNullException.ThrowIfNull(busName);
        int dot = busName.LastIndexOf('.');
        string leaf = dot >= 0 ? busName[(dot + 1)..] : busName;
        string[] t = leaf.Split('_');
        if (t.Length < 2)
            return "";
        string last = t[^1], before = t[^2];
        if (t.Length >= 3 && (before + "_" + last) is var two && Compound.TryGetValue(two, out string? compound))
            return compound;
        return Suffixes.GetValueOrDefault(last, "");
    }

    private static readonly Dictionary<string, string> Compound = new(StringComparer.Ordinal)
    {
        ["rad_sec"] = "rad/s",
        ["deg_sec"] = "deg/s",
        ["ft_sec"] = "ft/s",
        ["ft_sec2"] = "ft/s²",
        ["rad_sec2"] = "rad/s²",
        ["deg_sec2"] = "deg/s²",
        ["slug_ft2"] = "slug·ft²",
        ["lbs_sec"] = "lb/s",
        ["kg_sec"] = "kg/s",
    };

    private static readonly Dictionary<string, string> Suffixes = new(StringComparer.Ordinal)
    {
        ["psi"] = "psi",
        ["psf"] = "psf",
        ["kts"] = "kt",
        ["kt"] = "kt",
        ["deg"] = "deg",
        ["degc"] = "°C",
        ["degf"] = "°F",
        ["rad"] = "rad",
        ["norm"] = "norm",
        ["ft"] = "ft",
        ["fps"] = "ft/s",
        ["fpm"] = "ft/min",
        ["lbs"] = "lb",
        ["lb"] = "lb",
        ["pps"] = "lb/s",
        ["pph"] = "lb/h",
        ["kg"] = "kg",
        ["kgs"] = "kg",
        ["in"] = "in",
        ["inhg"] = "inHg",
        ["hpa"] = "hPa",
        ["mbar"] = "hPa",
        ["pct"] = "%",
        ["percent"] = "%",
        ["rpm"] = "rpm",
        ["volt"] = "V",
        ["volts"] = "V",
        ["amp"] = "A",
        ["amps"] = "A",
        ["hz"] = "Hz",
        ["sec"] = "s",
        ["secs"] = "s",
        ["nm"] = "nm",
        ["c"] = "°C",
        ["m"] = "m",
        ["mps"] = "m/s",
        ["gal"] = "gal",
    };
}

/// <summary>
/// Names a set of FlightGear/JSBSim properties consistently: first every reference is observed (so a node used with an
/// index anywhere is numbered everywhere), then each gets its bus name. Collisions (two properties, one bus name, e.g.
/// <c>ECAM/x</c> and <c>ecam/x</c>) are reported by <see cref="Collisions"/>.
/// </summary>
public sealed class FgPropertyNamer
{
    private readonly HashSet<string> _arrays = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _names = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _owners = new(StringComparer.Ordinal);
    private readonly SortedSet<string> _collisions = new(StringComparer.Ordinal);

    /// <summary>Records a reference (before any naming).</summary>
    /// <param name="path">Parsed path.</param>
    public void Observe(FgPath path)
    {
        ArgumentNullException.ThrowIfNull(path);
        var parent = new StringBuilder();
        foreach (var seg in path.Segments)
        {
            if (seg.Explicit)
                _arrays.Add(parent + "|" + seg.Name);
            parent.Append('/').Append(seg.Name).Append('[').Append(seg.Index).Append(']');
        }
    }

    /// <summary>Whether a node (by its parent's canonical path and name) is numbered.</summary>
    /// <param name="parentCanonical">Canonical path of the parent.</param>
    /// <param name="name">Node name.</param>
    /// <returns>True when numbered.</returns>
    public bool IsArray(string parentCanonical, string name) => _arrays.Contains(parentCanonical + "|" + name);

    /// <summary>The bus name of a path (cached; records collisions).</summary>
    /// <param name="path">Parsed path.</param>
    /// <returns>Bus name.</returns>
    public string Name(FgPath path)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (_names.TryGetValue(path.Canonical, out string? name))
            return name;
        name = FgPropertyPath.ToBusName(path, IsArray);
        _names[path.Canonical] = name;
        if (_owners.TryGetValue(name, out string? other) && other != path.Canonical)
            _collisions.Add($"{name}: {other} and {path.Canonical}");
        else
            _owners[name] = path.Canonical;
        return name;
    }

    /// <summary>Bus names claimed by more than one property.</summary>
    public IReadOnlyCollection<string> Collisions => _collisions;
}
