using System.Text.RegularExpressions;

namespace WingSim.Tests;

/// <summary>
/// The documentation rule of CLAUDE.md as a test, for the part a machine can check. A project, a folder of a project, a
/// tool, a specification, a shader or a package script that nobody documented fails here. Whether a text is right still
/// needs a reader. The owner's complaint of 2026-10-15 was that agents left the docs behind; this catches the structural
/// half of that, in the same suite every merge runs.
/// </summary>
public sealed class DocumentationTests
{
    private static string RepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "WingSim.sln")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("WingSim.sln not found above the test binaries.");
    }

    private static readonly string[] BuildFolders = ["bin", "obj", "Properties"];

    private static string Read(params string[] parts) => File.ReadAllText(Path.Combine([RepositoryRoot(), .. parts]));

    /// <summary>A name mentioned as a path segment or a code span: `Weather/Field`, Graphics/Clouds, (Celestial).</summary>
    private static bool Mentions(string text, string name) =>
        Regex.IsMatch(text, $@"(^|[`/ (\[]){Regex.Escape(name)}([/`) .,:;\]]|$)", RegexOptions.Multiline);

    private static IEnumerable<string> SourceProjects() =>
        Directory.EnumerateDirectories(Path.Combine(RepositoryRoot(), "src"))
            .Where(d => Directory.EnumerateFiles(d, "*.csproj").Any())
            .Select(Path.GetFileName)
            .OfType<string>();

    [Fact]
    public void EveryProjectHasAReadmeAndIsInTheCodeMap()
    {
        string codeMap = Read("docs", "CODEMAP.md");
        var missing = new List<string>();
        foreach (string project in SourceProjects())
        {
            if (!File.Exists(Path.Combine(RepositoryRoot(), "src", project, "README.md")))
                missing.Add($"src/{project}/README.md is missing");
            if (!codeMap.Contains($"`src/{project}`", StringComparison.Ordinal))
                missing.Add($"src/{project} is not in docs/CODEMAP.md");
        }
        Assert.True(missing.Count == 0, string.Join('\n', missing));
    }

    [Fact]
    public void EveryFolderOfAProjectIsDocumented()
    {
        string codeMap = Read("docs", "CODEMAP.md");
        var missing = new List<string>();
        foreach (string project in SourceProjects())
        {
            string readme = File.Exists(Path.Combine(RepositoryRoot(), "src", project, "README.md")) ? Read("src", project, "README.md") : "";
            foreach (string folder in Directory.EnumerateDirectories(Path.Combine(RepositoryRoot(), "src", project)).Select(Path.GetFileName).OfType<string>())
            {
                if (Array.IndexOf(BuildFolders, folder) < 0 && !Mentions(codeMap, folder) && !Mentions(readme, folder))
                    missing.Add($"src/{project}/{folder}: in neither docs/CODEMAP.md nor the project README");
            }
        }
        Assert.True(missing.Count == 0, string.Join('\n', missing));
    }

    [Fact]
    public void EveryToolIsInTheCodeMap()
    {
        string codeMap = Read("docs", "CODEMAP.md");
        var missing = Directory.EnumerateDirectories(Path.Combine(RepositoryRoot(), "tools"))
            .Select(Path.GetFileName).OfType<string>()
            .Where(tool => !codeMap.Contains($"`tools/{tool}", StringComparison.Ordinal))
            .Select(tool => $"tools/{tool} is not in docs/CODEMAP.md")
            .ToList();
        Assert.True(missing.Count == 0, string.Join('\n', missing));
    }

    [Fact]
    public void EverySpecificationIsIndexedWithAState()
    {
        string specs = Path.Combine(RepositoryRoot(), "docs", "research", "14-specs");
        string index = Read("docs", "research", "14-specs", "README.md");
        var missing = new List<string>();
        foreach (string file in Directory.EnumerateFiles(specs, "*.md").Select(Path.GetFileName).OfType<string>())
        {
            if (file == "README.md")
                continue;
            var row = index.Split('\n').FirstOrDefault(l => l.StartsWith($"| [{file}]({file})", StringComparison.Ordinal));
            if (row is null)
            {
                missing.Add($"{file} has no row in the index (14-specs/README.md)");
                continue;
            }
            // | [file](file) | front | state | content |
            string[] cells = row.Split('|');
            if (cells.Length < 5 || string.IsNullOrWhiteSpace(cells[3]))
                missing.Add($"{file}: the index row has no state");
        }
        Assert.True(missing.Count == 0, string.Join('\n', missing));
    }

    [Fact]
    public void EveryShaderIsDocumented()
    {
        string shaders = Path.Combine(RepositoryRoot(), "src", "WingSim.Shaders");
        string text = Read("src", "WingSim.Shaders", "README.md") + Read("docs", "CODEMAP.md");
        var missing = Directory.EnumerateFiles(shaders, "*.*", SearchOption.AllDirectories)
            .Where(f => f.EndsWith(".fx", StringComparison.Ordinal) || f.EndsWith(".hlsli", StringComparison.Ordinal))
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                        && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Select(Path.GetFileName).OfType<string>()
            .Where(name => !text.Contains(name, StringComparison.Ordinal) && !Mentions(text, Path.GetFileNameWithoutExtension(name)))
            .Select(name => $"{name}: in neither src/WingSim.Shaders/README.md nor docs/CODEMAP.md")
            .ToList();
        Assert.True(missing.Count == 0, string.Join('\n', missing));
    }

    [Fact]
    public void EveryAircraftPackageHasAReadmeThatListsItsScripts()
    {
        string codeMap = Read("docs", "CODEMAP.md");
        var missing = new List<string>();
        foreach (string package in Directory.EnumerateDirectories(Path.Combine(RepositoryRoot(), "data", "aircraft")))
        {
            if (!File.Exists(Path.Combine(package, "package.json")))
                continue;
            string id = Path.GetFileName(package);
            string readmePath = Path.Combine(package, "README.md");
            if (!File.Exists(readmePath))
            {
                missing.Add($"data/aircraft/{id}/README.md is missing");
                continue;
            }
            string readme = File.ReadAllText(readmePath);
            string scripts = Path.Combine(package, "scripts");
            if (!Directory.Exists(scripts))
                continue;
            foreach (string script in Directory.EnumerateFiles(scripts, "*.cs", SearchOption.AllDirectories))
            {
                string name = Path.GetFileNameWithoutExtension(script);
                if (!readme.Contains(name, StringComparison.Ordinal) && !codeMap.Contains(name, StringComparison.Ordinal))
                    missing.Add($"data/aircraft/{id}: {Path.GetRelativePath(package, script)} is not in its README");
            }
        }
        Assert.True(missing.Count == 0, string.Join('\n', missing));
    }
}
