using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace WingSim.Tests;

/// <summary>
/// "No hard-coded aircraft" (CLAUDE.md; research 14 P1 decision 11) as a test: the simulator's code knows no aircraft. No
/// package id and no aircraft type or manufacturer name appears in the code or the string literals of <c>src/**</c>
/// (C#, the shader library, the build and content files); anything aircraft-specific lives in a package under
/// <c>data/aircraft</c> or in the user's settings. Comments are not code and are not checked: they may cite the aircraft a
/// model was validated against.
/// </summary>
public sealed partial class AircraftNeutralityTests
{
    /// <summary>
    /// Code that cannot lose an aircraft name yet, as "file (relative to the repository root, '/' separators)|token" →
    /// why. Each entry must still match something: a fixed file fails the test until its entry is removed.
    /// </summary>
    private static readonly Dictionary<string, string> Allowed = new(StringComparer.Ordinal)
    {
        ["src/WingSim.Audio/Dsp/ThirdOctave.cs|737"] = "IEC 61672-1 A-weighting pole frequency f3 = 737.9 Hz: a number, not an aircraft",
    };

    /// <summary>Package ids that left the repository (git tag aircraft-archive-2026-10-15): still never in code.</summary>
    private static readonly string[] ArchivedIds = ["e2d", "e3a", "kc135r", "p3c", "ga-trainer"];

    /// <summary>
    /// Type and manufacturer names, case-insensitive, as whole tokens (not inside a longer identifier or number):
    /// Airbus A3xx, Boeing 7x7 with or without the B, military designations of the archived types, manufacturers.
    /// </summary>
    [GeneratedRegex(@"(?<![A-Za-z0-9_.])(a3[0-9]{2}|b?7[0-8]7|kc-?135r?|e-?3a|e-?2d|p-?3c|c-?130|max-?8|airbus|boeing|embraer|bombardier|cessna|piper|lockheed|grumman)(?![0-9])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TypeName();

    private static readonly string[] CodeExtensions = [".cs", ".fx", ".fxh", ".hlsli"];
    private static readonly string[] BuildExtensions = [".csproj", ".props", ".targets", ".mgcb"];

    private static string RepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "WingSim.sln")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("WingSim.sln not found above the test binaries.");
    }

    /// <summary>The installed packages' ids, from their manifests (the code must not name any of them).</summary>
    private static IEnumerable<string> InstalledIds(string root)
    {
        var options = new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
        foreach (string manifest in Directory.EnumerateFiles(Path.Combine(root, "data", "aircraft"), "package.json", SearchOption.AllDirectories))
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(manifest), options);
            yield return doc.RootElement.GetProperty("id").GetString()!;
        }
    }

    private static IEnumerable<string> CheckedFiles(string root)
    {
        foreach (string file in Directory.EnumerateFiles(Path.Combine(root, "src"), "*", SearchOption.AllDirectories))
        {
            string rel = Path.GetRelativePath(root, file).Replace('\\', '/');
            if (rel.Contains("/bin/", StringComparison.Ordinal) || rel.Contains("/obj/", StringComparison.Ordinal))
                continue;
            string ext = Path.GetExtension(file);
            if (CodeExtensions.Contains(ext, StringComparer.OrdinalIgnoreCase) || BuildExtensions.Contains(ext, StringComparer.OrdinalIgnoreCase))
                yield return file;
        }
        foreach (string file in Directory.EnumerateFiles(root, "*", SearchOption.TopDirectoryOnly))
        {
            if (BuildExtensions.Contains(Path.GetExtension(file), StringComparer.OrdinalIgnoreCase))
                yield return file;
        }
    }

    [Fact]
    public void NoAircraftNamesInEngineCode()
    {
        string root = RepositoryRoot();
        var ids = InstalledIds(root).Concat(ArchivedIds).Distinct(StringComparer.Ordinal).ToArray();
        Assert.NotEmpty(ids);
        var idPattern = new Regex(@"(?<![A-Za-z0-9_.-])(" + string.Join("|", ids.Select(Regex.Escape)) + @")(?![A-Za-z0-9_-])",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        var found = new List<string>();
        var used = new HashSet<string>(StringComparer.Ordinal);
        int files = 0;
        foreach (string file in CheckedFiles(root))
        {
            files++;
            string rel = Path.GetRelativePath(root, file).Replace('\\', '/');
            string text = File.ReadAllText(file);
            string code = CodeExtensions.Contains(Path.GetExtension(file), StringComparer.OrdinalIgnoreCase) ? StripCComments(text) : StripXmlComments(text);
            string[] lines = code.Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                foreach (var pattern in new[] { idPattern, TypeName() })
                {
                    foreach (Match m in pattern.Matches(lines[i]))
                    {
                        string key = $"{rel}|{m.Value}";
                        if (Allowed.ContainsKey(key))
                        {
                            used.Add(key);
                            continue;
                        }
                        found.Add($"{rel}:{i + 1}: '{m.Value}' in: {lines[i].Trim()}");
                    }
                }
            }
        }
        Assert.True(files > 100, $"only {files} source files found under {root}/src");
        Assert.True(found.Count == 0,
            "Aircraft names in the simulator's code (move them into a package or a setting, see CLAUDE.md \"No hard-coded aircraft\"):\n"
            + string.Join("\n", found.Distinct()));
        var stale = Allowed.Keys.Where(k => !used.Contains(k)).ToList();
        Assert.True(stale.Count == 0, "Allow-list entries that match nothing any more (remove them): " + string.Join(", ", stale));
    }

    /// <summary>The test's own scanner: comments go, string literals stay (an id in a string is the typical hard-coding).</summary>
    [Fact]
    public void ScannerKeepsStringsAndDropsComments()
    {
        string code = "var a = \"b737-max8\"; // the 737\n/* A320 */ int x = 0x737; float y = 0.737f; // \"a320\"\nvar s = \"http://x\";";
        string stripped = StripCComments(code);
        Assert.Contains("\"b737-max8\"", stripped, StringComparison.Ordinal);
        Assert.DoesNotContain("the 737", stripped, StringComparison.Ordinal);
        Assert.DoesNotContain("A320", stripped, StringComparison.Ordinal);
        Assert.Contains("\"http://x\"", stripped, StringComparison.Ordinal);
        var hits = TypeName().Matches(stripped).Select(m => m.Value).ToArray();
        Assert.Equal(["b737", "max8"], hits);
    }

    /// <summary>
    /// C-family comments (<c>//</c>, <c>/* */</c>, <c>///</c>) replaced by spaces, keeping the line structure; string and
    /// character literals (regular, verbatim, raw) are kept, so a <c>//</c> inside a string is not a comment.
    /// </summary>
    private static string StripCComments(string text)
    {
        var sb = new StringBuilder(text.Length);
        int i = 0;
        while (i < text.Length)
        {
            char c = text[i];
            if (c == '/' && i + 1 < text.Length && text[i + 1] == '/')
            {
                while (i < text.Length && text[i] != '\n')
                    i++;
            }
            else if (c == '/' && i + 1 < text.Length && text[i + 1] == '*')
            {
                int end = text.IndexOf("*/", i + 2, StringComparison.Ordinal);
                end = end < 0 ? text.Length : end + 2;
                for (int k = i; k < end; k++)
                    sb.Append(text[k] == '\n' ? '\n' : ' ');
                i = end;
            }
            else if (c == '"' && i + 2 < text.Length && text[i + 1] == '"' && text[i + 2] == '"')
            {
                int end = text.IndexOf("\"\"\"", i + 3, StringComparison.Ordinal);
                end = end < 0 ? text.Length : end + 3;
                sb.Append(text, i, end - i);
                i = end;
            }
            else if (c == '"' || c == '\'')
            {
                bool verbatim = i > 0 && text[i - 1] == '@';
                int k = i + 1;
                while (k < text.Length && text[k] != c && (verbatim || text[k] != '\n'))
                {
                    if (!verbatim && text[k] == '\\')
                        k++;
                    else if (verbatim && text[k] == c && k + 1 < text.Length && text[k + 1] == c)
                        k++;
                    k++;
                }
                k = Math.Min(k + 1, text.Length);
                sb.Append(text, i, k - i);
                i = k;
            }
            else
            {
                sb.Append(c);
                i++;
            }
        }
        return sb.ToString();
    }

    private static string StripXmlComments(string text) =>
        Regex.Replace(text, "<!--.*?-->", m => new string(m.Value.Select(ch => ch == '\n' ? '\n' : ' ').ToArray()), RegexOptions.Singleline);
}
