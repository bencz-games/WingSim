using WingSim.Sdk.Variables;

namespace WingSim.Simulation.Scenarios;

/// <summary>
/// Variable name patterns of scenarios and the failure pools: <c>*</c> matches any run of characters (dots included),
/// so <c>engines.*.n1_pct</c> is every engine's N1 and <c>failures.engine.*</c> every engine failure. Patterns are
/// resolved once, at load, to lists of handles: nothing is looked up by name in the step.
/// </summary>
public static class VariablePattern
{
    /// <summary>The bus variables matching <paramref name="pattern"/>, in registration order (a plain name: that one, if it exists).</summary>
    /// <param name="bus">The aircraft's bus.</param>
    /// <param name="pattern">Name or pattern.</param>
    /// <returns>The matching names.</returns>
    public static IReadOnlyList<string> Expand(VariableBus bus, string pattern)
    {
        ArgumentNullException.ThrowIfNull(bus);
        ArgumentNullException.ThrowIfNull(pattern);
        if (!pattern.Contains('*', StringComparison.Ordinal))
            return bus.TryResolve(pattern, out _) ? [pattern] : [];
        var list = new List<string>();
        foreach (var v in bus.Variables)
        {
            if (Matches(pattern, v.Name))
                list.Add(v.Name);
        }
        return list;
    }

    /// <summary>Whether <paramref name="name"/> matches <paramref name="pattern"/> (<c>*</c> = any run of characters).</summary>
    /// <param name="pattern">Pattern.</param>
    /// <param name="name">Variable name.</param>
    /// <returns>True on a match.</returns>
    public static bool Matches(string pattern, string name)
    {
        ArgumentNullException.ThrowIfNull(pattern);
        ArgumentNullException.ThrowIfNull(name);
        return Match(pattern.AsSpan(), name.AsSpan());
    }

    private static bool Match(ReadOnlySpan<char> p, ReadOnlySpan<char> s)
    {
        while (p.Length > 0)
        {
            if (p[0] == '*')
            {
                var rest = p[1..];
                for (int i = 0; i <= s.Length; i++)
                {
                    if (Match(rest, s[i..]))
                        return true;
                }
                return false;
            }
            if (s.Length == 0 || p[0] != s[0])
                return false;
            p = p[1..];
            s = s[1..];
        }
        return s.Length == 0;
    }
}
