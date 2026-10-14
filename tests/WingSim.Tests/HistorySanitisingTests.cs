using System.Text.RegularExpressions;
using Xunit;

namespace WingSim.Tests;

/// <summary>
/// A temporal history feeds itself: one NaN or Inf written to it stays for good and spreads through the
/// filtered lookups (a capture came out black with vertical coloured streaks once). Every pixel shader that
/// writes a history must hand its output through <c>Finite()</c> (Core/Common.hlsli). These checks read the shader
/// sources, so a new history pass or a refactor that drops the guard fails here rather than on someone's GPU.
/// </summary>
public sealed partial class HistorySanitisingTests
{
    [GeneratedRegex(@"//[^\n]*")]
    private static partial Regex LineComments();

    private static string Body(string file, string function)
    {
        string source = LineComments().Replace(File.ReadAllText(Path.Combine(ShaderSources.Passes(), file)), "");
        int start = source.IndexOf(" " + function + "(", StringComparison.Ordinal);
        Assert.True(start >= 0, $"{function} not found in {file}");
        int open = source.IndexOf('{', start);
        int depth = 0;
        for (int i = open; i < source.Length; i++)
        {
            if (source[i] == '{') depth++;
            else if (source[i] == '}' && --depth == 0)
                return source[open..(i + 1)];
        }
        throw new InvalidOperationException($"Unbalanced braces in {function}.");
    }

    [Theory]
    [InlineData("PostTemporal.fx", "PS_Resolve")]
    [InlineData("Clouds.fx", "PS_Temporal")]
    [InlineData("Clouds.fx", "PS_NearTemporal")]
    public void HistoryWritesAreSanitised(string file, string function)
    {
        string body = Body(file, function);
        Assert.Contains("Finite(", body, StringComparison.Ordinal);
        // Every return of the pass goes through the guard (PS_Resolve returns a struct filled from it).
        foreach (Match m in ReturnStatement().Matches(body))
            Assert.True(m.Value.Contains("Finite(", StringComparison.Ordinal) || m.Value.Contains("return o;", StringComparison.Ordinal),
                $"{function}: '{m.Value.Trim()}' bypasses Finite()");
    }

    [Fact]
    public void FiniteSelectsInsteadOfMultiplying()
    {
        // NaN · 0 = NaN: the guard must select, and the clamp must follow the select.
        string body = Body(Path.Combine("..", "Core", "Common.hlsli"), "Finite");
        Assert.Contains("select(ok, c, (float4)0.0)", body, StringComparison.Ordinal);
        Assert.Contains("clamp(select(", body, StringComparison.Ordinal);
    }

    [GeneratedRegex(@"return[^;]*;")]
    private static partial Regex ReturnStatement();
}
