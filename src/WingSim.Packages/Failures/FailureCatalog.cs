using System.Globalization;

namespace WingSim.Packages.Failures;

/// <summary>
/// <c>failures.json</c>: the package's failure catalogue for the instructor station (IOS), the scenarios and the tests.
/// A failure is a bus variable <c>failures.&lt;system&gt;.&lt;item&gt;.&lt;mode&gt;</c> registered by the component or
/// script that implements it (0 = serviceable); the catalogue only says how to present it: group (ATA chapter), label,
/// the values worth offering, what the crew sees and whether it can be repaired in flight. Research 14 A1 §3.1.
/// </summary>
public sealed class FailureCatalogDocument
{
    /// <summary>Format identifier, <c>wingsim.failures/1</c>.</summary>
    public string Schema { get; set; } = "wingsim.failures/1";

    /// <summary>Groups in display order.</summary>
    public List<FailureGroupDefinition> Groups { get; set; } = [];
}

/// <summary>A group of failures, normally one ATA iSpec 2200 chapter (26 fire protection, 72 engine…).</summary>
public sealed class FailureGroupDefinition
{
    /// <summary>ATA chapter, as text ("26", "72").</summary>
    public string Ata { get; set; } = "";

    /// <summary>Group name shown in the IOS tree.</summary>
    public string Label { get; set; } = "";

    /// <summary>The failures of the group.</summary>
    public List<FailureDefinition> Failures { get; set; } = [];
}

/// <summary>One failure of the catalogue (one entry per engine when <see cref="PerEngine"/>).</summary>
public sealed class FailureDefinition
{
    /// <summary>Bus variable; <c>{n}</c> is the engine number when <see cref="PerEngine"/>.</summary>
    public string Var { get; set; } = "";

    /// <summary>Label shown in the IOS; <c>{n}</c> is the engine number.</summary>
    public string Label { get; set; } = "";

    /// <summary>Expand once per engine (<c>cockpit.engines</c>).</summary>
    public bool PerEngine { get; set; }

    /// <summary><c>bool</c> (0/1), <c>enum</c> (the listed values) or <c>ratio</c> (severity 0..1).</summary>
    public string Kind { get; set; } = "bool";

    /// <summary>Values the IOS offers (enum modes, ratio presets). Empty for a bool: 1 = failed.</summary>
    public List<FailureValueDefinition> Values { get; set; } = [];

    /// <summary>What the crew sees and hears (cockpit effects), for the IOS and the scenario author.</summary>
    public string Cockpit { get; set; } = "";

    /// <summary>The crew can recover it in flight (a breaker reset, a relight): the IOS offers Repair while flying.</summary>
    public bool Repairable { get; set; }
}

/// <summary>A value of a failure variable and its name.</summary>
public sealed class FailureValueDefinition
{
    /// <summary>Value written to the variable.</summary>
    public double Value { get; set; }

    /// <summary>Name of the mode or severity.</summary>
    public string Label { get; set; } = "";
}

/// <summary>Kind of a failure variable.</summary>
public enum FailureKind
{
    /// <summary>0 serviceable, 1 failed.</summary>
    Bool,

    /// <summary>One of several modes, each a value.</summary>
    Enum,

    /// <summary>Continuous severity 0..1 (fraction lost).</summary>
    Ratio,
}

/// <summary>A failure of the catalogue resolved for one aircraft (per-engine entries expanded).</summary>
/// <param name="Group">Group label.</param>
/// <param name="Ata">ATA chapter.</param>
/// <param name="Var">Bus variable.</param>
/// <param name="Label">Display name.</param>
/// <param name="Kind">Variable kind.</param>
/// <param name="Values">Values offered (never empty: a bool offers 1).</param>
/// <param name="Cockpit">Cockpit effects.</param>
/// <param name="Repairable">Recoverable in flight.</param>
public sealed record FailureItem(string Group, string Ata, string Var, string Label, FailureKind Kind,
    IReadOnlyList<FailureValueDefinition> Values, string Cockpit, bool Repairable);

/// <summary>The compiled catalogue of a package (empty when the package has no <c>failures.json</c>).</summary>
public sealed class FailureCatalog
{
    private static readonly FailureValueDefinition[] BoolValues = [new() { Value = 1, Label = "Failed" }];

    private FailureCatalog(IReadOnlyList<FailureItem> items) => Items = items;

    /// <summary>A catalogue without failures.</summary>
    public static FailureCatalog Empty { get; } = new([]);

    /// <summary>Every failure, in catalogue order.</summary>
    public IReadOnlyList<FailureItem> Items { get; }

    /// <summary>The bus variables named by the catalogue (for the load-time check against the bus).</summary>
    public IEnumerable<string> Variables => Items.Select(i => i.Var);

    /// <summary>The entry for a variable, or null.</summary>
    public FailureItem? Find(string variable) => Items.FirstOrDefault(i => i.Var == variable);

    /// <summary>Validates and expands a document; <paramref name="engines"/> expands the per-engine entries.</summary>
    /// <exception cref="ArgumentException">The document is malformed (the message names the entry).</exception>
    public static FailureCatalog Compile(FailureCatalogDocument document, int engines)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (document.Schema != "wingsim.failures/1")
            throw new ArgumentException($"unknown schema '{document.Schema}' (expected wingsim.failures/1).");
        var items = new List<FailureItem>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var g in document.Groups)
        {
            if (string.IsNullOrWhiteSpace(g.Label))
                throw new ArgumentException("every group needs a label.");
            foreach (var f in g.Failures)
            {
                var kind = f.Kind switch
                {
                    "bool" => FailureKind.Bool,
                    "enum" => FailureKind.Enum,
                    "ratio" => FailureKind.Ratio,
                    _ => throw new ArgumentException($"{f.Var}: kind must be bool, enum or ratio (is '{f.Kind}')."),
                };
                if (!f.Var.StartsWith("failures.", StringComparison.Ordinal))
                    throw new ArgumentException($"{f.Var}: failure variables live under 'failures.'.");
                if (string.IsNullOrWhiteSpace(f.Label))
                    throw new ArgumentException($"{f.Var}: needs a label.");
                if (kind == FailureKind.Enum && f.Values.Count == 0)
                    throw new ArgumentException($"{f.Var}: an enum failure lists its values.");
                if (kind == FailureKind.Ratio && f.Values.Exists(v => v.Value is < 0 or > 1))
                    throw new ArgumentException($"{f.Var}: ratio values are 0..1.");
                if (f.Values.Exists(v => v.Value == 0))
                    throw new ArgumentException($"{f.Var}: 0 is the serviceable value, not a failure mode.");
                IReadOnlyList<FailureValueDefinition> values = f.Values.Count > 0 ? f.Values.ToArray() : BoolValues;
                if (f.PerEngine && engines < 1)
                    throw new ArgumentException($"{f.Var}: per-engine failures need cockpit.engines.");
                int count = f.PerEngine ? engines : 1;
                for (int n = 1; n <= count; n++)
                {
                    string var = f.PerEngine ? Expand(f.Var, n) : f.Var;
                    if (!seen.Add(var))
                        throw new ArgumentException($"{var} is listed twice.");
                    items.Add(new FailureItem(g.Label, g.Ata, var, f.PerEngine ? Expand(f.Label, n) : f.Label, kind, values,
                        f.PerEngine ? Expand(f.Cockpit, n) : f.Cockpit, f.Repairable));
                }
            }
        }
        return new FailureCatalog(items);
    }

    /// <summary>Replaces <c>{n}</c> by the 1-based engine number.</summary>
    public static string Expand(string template, int engine)
    {
        ArgumentNullException.ThrowIfNull(template);
        return template.Replace("{n}", engine.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }
}
