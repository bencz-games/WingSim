using System.Text.RegularExpressions;
using Xunit;

namespace WingSim.Tests;

/// <summary>
/// A value that is constant over a triangle (a kind, flag, index or class packed into a vertex attribute) and is not
/// declared <c>nointerpolation</c> reaches the pixel shader through perspective-correct interpolation and comes out a
/// few ulps off on scattered pixels (the SM3 shaders, which had no <c>nointerpolation</c>, met this first). Compared exactly, it fails there: Pavement.fx tested <c>kind == KindBlastPad</c>
/// on the raw interpolant and masked the blast-pad chevrons off in a maze of holes that moved with every TAA jitter
/// offset (470–940 ppm of flickering pixel-frames on the start view; 53 once rounded). This scanner flags discrete
/// uses of interpolants (members of the <c>*VSOut</c> structs, read directly or through a local initialised from
/// one) that are not rounded first with <c>floor(x + 0.5)</c>: <c>==</c>, <c>!=</c>, <c>fmod</c>, <c>(int)</c> and
/// array indexing. Threshold tests half a step from the codes (<c>x &lt; 0.5</c>) are robust and allowed. It cannot
/// tell a byte decoded with a bare <c>floor(x * 255)</c> from a pixel coordinate (<c>floor(uv * size)</c>), nor follow
/// a value into another function's parameter: those were audited by hand (City.fx rounds its building bytes before
/// EvaluateFacade hashes the seed).
/// </summary>
public sealed partial class ShaderInterpolantTests
{
    [GeneratedRegex(@"//[^\n]*|/\*.*?\*/", RegexOptions.Singleline)]
    private static partial Regex Comments();

    [GeneratedRegex(@"struct\s+\w*VSOut\s*\{(?<body>[^}]*)\}")]
    private static partial Regex VsOutStructs();

    [GeneratedRegex(@"\b(?<name>\w+)\s*:\s*(TEXCOORD|COLOR)\d*\s*;")]
    private static partial Regex InterpolantMembers();

    [GeneratedRegex(@"^\s*(?:static\s+)?(?:const\s+)?(?:float|int|half|bool)\d?\s+(?<decls>[^;]*);")]
    private static partial Regex Declaration();

    /// <summary>Discrete uses of an interpolant across all shader sources: file:line: text.</summary>
    public static List<string> Scan(IEnumerable<(string Name, string Text)> files)
    {
        var sources = files.Select(f => (f.Name, Code: Comments().Replace(f.Text, m => new string('\n', m.Value.Count(c => c == '\n'))))).ToList();
        var members = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (_, code) in sources)
        {
            foreach (Match s in VsOutStructs().Matches(code))
            {
                foreach (Match m in InterpolantMembers().Matches(s.Groups["body"].Value))
                {
                    // A nointerpolation member is the same on every pixel of the triangle: exact comparisons are safe.
                    int lineStart = s.Groups["body"].Value.LastIndexOf('\n', m.Index) + 1;
                    if (!s.Groups["body"].Value[lineStart..m.Index].Contains("nointerpolation", StringComparison.Ordinal))
                        members.Add(m.Groups["name"].Value);
                }
            }
        }
        var problems = new List<string>();
        if (members.Count == 0)
            return problems;
        string read = @"\b\w+\.(?:" + string.Join('|', members.Select(Regex.Escape)) + @")(?:\.[xyzwrgba]{1,4})?\b";
        var directRead = new Regex(@"^\s*" + read + @"(?:\s*\*\s*\w+)?\s*$");
        foreach (var (name, code) in sources)
        {
            var tainted = new HashSet<string>(StringComparer.Ordinal);
            int depth = 0;
            var lines = code.Split('\n');
            for (int line = 0; line < lines.Length; line++)
            {
                string text = lines[line];
                if (Declaration().Match(text) is { Success: true } decl)
                {
                    foreach (string part in SplitTopLevel(decl.Groups["decls"].Value))
                    {
                        int eq = part.IndexOf('=', StringComparison.Ordinal);
                        if (eq < 0)
                            continue;
                        string variable = part[..eq].Trim();
                        string init = part[(eq + 1)..];
                        if (directRead.IsMatch(init))
                            tainted.Add(variable);
                        else
                            tainted.Remove(variable);
                    }
                }
                string operand = tainted.Count == 0 ? read : "(?:" + read + "|" + string.Join('|', tainted.Select(t => @"\b" + Regex.Escape(t) + @"\b(?!\s*\.)")) + ")";
                string[] patterns =
                [
                    operand + @"\s*[=!]=(?!=)",
                    @"(?<![=!<>])[=!]=\s*" + operand,
                    @"\bfmod\s*\(\s*" + operand,
                    @"\(\s*int\s*\)\s*\(?\s*" + operand,
                    @"\[\s*" + operand,
                ];
                foreach (string pattern in patterns)
                {
                    if (Regex.IsMatch(text, pattern))
                    {
                        problems.Add($"{name}:{line + 1}: {text.Trim()}");
                        break;
                    }
                }
                foreach (char c in text)
                {
                    if (c == '{')
                        depth++;
                    else if (c == '}' && --depth == 0)
                        tainted.Clear();   // end of a function: its locals go out of scope
                }
            }
        }
        return problems;
    }

    private static IEnumerable<string> SplitTopLevel(string declarations)
    {
        int depth = 0, start = 0;
        for (int i = 0; i < declarations.Length; i++)
        {
            char c = declarations[i];
            if (c is '(' or '[')
                depth++;
            else if (c is ')' or ']')
                depth--;
            else if (c == ',' && depth == 0)
            {
                yield return declarations[start..i];
                start = i + 1;
            }
        }
        yield return declarations[start..];
    }

    [Fact]
    public void InterpolatedIdsAreRoundedBeforeDiscreteUse()
    {
        var files = ShaderSources.Files().Select(f => (Path.GetFileName(f), File.ReadAllText(f)));
        var problems = Scan(files);
        Assert.True(problems.Count == 0,
            "Interpolants used as discrete values without rounding (floor(x + 0.5) first, or declare them nointerpolation):\n" + string.Join('\n', problems));
    }

    private const string Struct = """
        struct PieceVSOut
        {
            float4 Position : POSITION0;
            float4 Info     : TEXCOORD1;   // kind, length, half width, flags
        };
        """;

    [Theory]
    [InlineData("    float kind = i.Info.x, L = i.Info.y;\n    float paint = kind == 2.0 ? 1.0 : 0.0;")]   // the chevron bug
    [InlineData("    float paint = i.Info.x == 2.0 ? 1.0 : 0.0;")]
    [InlineData("    float paint = 2.0 != i.Info.x ? 1.0 : 0.0;")]
    [InlineData("    float start = fmod(i.Info.w, 2.0);")]
    [InlineData("    float4 c = Palette[(int)i.Info.x];")]
    public void FlagsUnroundedDiscreteUse(string body)
    {
        var problems = Scan([("t.fx", Struct + "\nfloat4 PS(PieceVSOut i) : COLOR0\n{\n" + body + "\n    return 0;\n}\n")]);
        Assert.Single(problems);
    }

    [Theory]
    [InlineData("    float kind = floor(i.Info.x + 0.5);\n    float paint = kind == 2.0 ? 1.0 : 0.0;")]
    [InlineData("    float paint = i.Info.x < 2.5 ? 1.0 : 0.0;")]
    [InlineData("    float flags = floor(i.Info.w + 0.5);\n    float start = fmod(flags, 2.0);")]
    [InlineData("    float width = i.Info.z * 2.0;\n    bool same = all(width == width);")]   // continuous value derived by arithmetic: not an id
    public void AcceptsRoundedOrThresholdUse(string body)
    {
        var problems = Scan([("t.fx", Struct + "\nfloat4 PS(PieceVSOut i) : COLOR0\n{\n" + body + "\n    return 0;\n}\n")]);
        Assert.Empty(problems);
    }
}
