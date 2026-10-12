using System.Globalization;
using System.Text.RegularExpressions;
using Xunit;

namespace WingSim.Tests;

/// <summary>
/// DesktopGL shaders reach the GPU as GLSL written by MojoShader, which prints every float literal with six
/// decimals: 5.802e-6 becomes 0.000006 (3 % off) and anything below 5e-7 becomes 0.0. That silently zeroed
/// the Earth-curvature term of the aerial perspective (2/R = 3.1e-7), which veiled every object below eye
/// level. These checks keep the shader sources free of literals that do not survive that rounding. They
/// cannot see constants the HLSL compiler folds out of an expression (2.0 * h / R), so code comments warn
/// about that too: such values must be uniforms.
/// </summary>
public sealed partial class ShaderLiteralTests
{
    /// <summary>Largest relative error a literal may take from six-decimal rounding.</summary>
    private const double MaxRelativeError = 0.005;

    /// <summary>
    /// Largest literal magnitude: a 1.0e30 bound in a NaN guard made the effect fail to compile at run time
    /// ("Shader Compilation Failed", no log) while the HLSL compiler accepted it; 1e10 is known to work.
    /// </summary>
    private const double MaxMagnitude = 1e10;

    [GeneratedRegex(@"//[^\n]*|/\*.*?\*/", RegexOptions.Singleline)]
    private static partial Regex Comments();

    // A number not glued to an identifier (TEXCOORD0, float4, s11) or to a preceding digit/point.
    [GeneratedRegex(@"(?<![\w.])(\d+\.\d*|\.\d+|\d+)([eE][-+]?\d+)?[fFhH]?(?![\w.])")]
    private static partial Regex Literals();

    public static string ShaderDirectory()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "WingSim.sln")))
                return Path.Combine(dir.FullName, "src", "WingSim.Game", "Content", "Shaders");
        }
        throw new DirectoryNotFoundException("WingSim.sln not found above " + AppContext.BaseDirectory);
    }

    /// <summary>The value MojoShader's GLSL carries for <paramref name="value"/> (six decimals).</summary>
    public static double GlslLiteral(double value) => Math.Round(value, 6, MidpointRounding.AwayFromZero);

    [Fact]
    public void LiteralsSurviveMojoShaderRounding()
    {
        var problems = new List<string>();
        foreach (var file in Directory.EnumerateFiles(ShaderDirectory()).Where(f => f.EndsWith(".fx", StringComparison.Ordinal) || f.EndsWith(".fxh", StringComparison.Ordinal)))
        {
            string text = File.ReadAllText(file);
            string code = Comments().Replace(text, m => new string('\n', m.Value.Count(c => c == '\n')));
            var lines = code.Split('\n');
            for (int line = 0; line < lines.Length; line++)
            {
                foreach (Match m in Literals().Matches(lines[line]))
                {
                    double value = double.Parse(m.Groups[1].Value + m.Groups[2].Value, CultureInfo.InvariantCulture);
                    if (value == 0)
                        continue;
                    if (value > MaxMagnitude)
                        problems.Add($"{Path.GetFileName(file)}:{line + 1}: {m.Value} is above {MaxMagnitude:0e0}, which the GLSL path does not survive");
                    double glsl = GlslLiteral(value);
                    double error = Math.Abs(glsl - value) / value;
                    if (error > MaxRelativeError)
                        problems.Add($"{Path.GetFileName(file)}:{line + 1}: {m.Value} reaches GLSL as {glsl.ToString("0.######", CultureInfo.InvariantCulture)} ({error:P0} off)");
                }
            }
        }
        Assert.True(problems.Count == 0, "Shader literals that MojoShader rounds away (use a uniform or rescale):\n" + string.Join('\n', problems));
    }

    [Theory]
    [InlineData(5.802e-6, 0.000006)]
    [InlineData(3.1446541e-7, 0.0)]
    [InlineData(1e-4, 0.0001)]
    [InlineData(0.2126, 0.2126)]
    public void GlslLiteralMatchesMojoShaderOutput(double hlsl, double glsl)
    {
        // Values seen in the compiled effects (Model.xnb before the fix: RayleighExtinction and 2/R).
        Assert.Equal(glsl, GlslLiteral(hlsl), 12);
    }
}
