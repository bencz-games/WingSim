using System.Text.RegularExpressions;
using Xunit;

namespace WingSim.Tests;

/// <summary>
/// The shader compiler trims uniforms no technique reads, and <c>Effect.Parameters[name]</c> then returns
/// null: removing the last use of a uniform from a shader must not crash the C# side that sets it. Every
/// parameter is therefore held as <c>EffectParameter?</c> and set with <c>?.SetValue</c>.
/// </summary>
public sealed partial class EffectParameterSafetyTests
{
    // A non-nullable EffectParameter field, local or array, or a lookup dereferenced without ?.
    [GeneratedRegex(@"\bEffectParameter(\[\])?\s+_?\w+\s*[;,=]|\bEffectParameter\[\]|Parameters\[[^\]]+\]\.|\b\w+\[""[A-Za-z0-9_]+""\]\.(SetValue|GetValue)")]
    private static partial Regex Unsafe();

    [Fact]
    public void EffectParametersAreNullSafe()
    {
        string src = Path.Combine(Path.GetDirectoryName(ShaderLiteralTests.ShaderDirectory())!, "..", "..");
        var problems = new List<string>();
        foreach (var file in Directory.EnumerateFiles(Path.GetFullPath(src), "*.cs", SearchOption.AllDirectories))
        {
            if (file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                || file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
                continue;
            var lines = File.ReadAllLines(file);
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i].TrimStart();
                if (line.StartsWith("//", StringComparison.Ordinal))
                    continue;
                if (Unsafe().IsMatch(line))
                    problems.Add($"{Path.GetFileName(file)}:{i + 1}: {line}");
            }
        }
        Assert.True(problems.Count == 0, "Effect parameters must be EffectParameter? and set with ?.:\n" + string.Join('\n', problems));
    }
}
