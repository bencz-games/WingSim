using System.Xml.Linq;

namespace WingSim.Tests;

/// <summary>
/// The layering rules of CLAUDE.md as a test: the project references in every <c>src/*/*.csproj</c> must stay inside
/// the allowed graph (docs/CODEMAP.md "Projects"), and nothing below the engine may reference MonoGame. Adding a
/// project or an edge means updating this table, CODEMAP and the project READMEs together.
/// </summary>
public sealed class ArchitectureTests
{
    /// <summary>Allowed project references of each project (transitive references need not be listed).</summary>
    private static readonly Dictionary<string, string[]> Allowed = new(StringComparer.Ordinal)
    {
        ["WingSim.Core"] = [],
        ["WingSim.Physics"] = ["WingSim.Core"],
        ["WingSim.Environment"] = ["WingSim.Core"],
        ["WingSim.World"] = ["WingSim.Core", "WingSim.Physics"],
        ["WingSim.Sdk"] = ["WingSim.Core"],
        ["WingSim.Scripting"] = ["WingSim.Core", "WingSim.Sdk"],
        ["WingSim.Packages"] = ["WingSim.Core", "WingSim.Environment"],
        ["WingSim.FlightDynamics"] = ["WingSim.Core", "WingSim.Physics", "WingSim.Environment", "WingSim.Sdk", "WingSim.Packages"],
        ["WingSim.Simulation"] =
        [
            "WingSim.Core", "WingSim.Physics", "WingSim.Environment", "WingSim.World", "WingSim.FlightDynamics", "WingSim.Packages",
            "WingSim.Sdk", "WingSim.Scripting",
        ],
        // The renderer reads the package format (models, lights, cameras, HUD), never the flight model directly.
        ["WingSim.Engine"] =
        [
            "WingSim.Core", "WingSim.Physics", "WingSim.Environment", "WingSim.World", "WingSim.Packages",
            "WingSim.Simulation", "WingSim.Sdk",
        ],
        ["WingSim.Game"] = ["WingSim.Engine"],
        // The Vulkan build (research 12): the same layers, compiled against MonoGame's Native platform. Removed with the
        // DesktopGL projects when Vulkan reaches parity.
        ["WingSim.Engine.Vulkan"] =
        [
            "WingSim.Core", "WingSim.Physics", "WingSim.Environment", "WingSim.World", "WingSim.Packages",
            "WingSim.Simulation", "WingSim.Sdk",
        ],
        ["WingSim.Game.Vulkan"] = ["WingSim.Engine.Vulkan"],
    };

    /// <summary>Projects allowed to reference MonoGame (rendering, input, windowing).</summary>
    private static readonly string[] MonoGameProjects = ["WingSim.Engine", "WingSim.Game", "WingSim.Engine.Vulkan", "WingSim.Game.Vulkan"];

    private static string RepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "WingSim.sln")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("WingSim.sln not found above the test binaries.");
    }

    private static IEnumerable<(string Project, XDocument Document)> SourceProjects()
    {
        string src = Path.Combine(RepositoryRoot(), "src");
        foreach (string file in Directory.EnumerateFiles(src, "*.csproj", SearchOption.AllDirectories))
            yield return (Path.GetFileNameWithoutExtension(file), XDocument.Load(file));
    }

    private static IEnumerable<string> Includes(XDocument document, string item) =>
        document.Descendants(item).Select(e => (string?)e.Attribute("Include")).OfType<string>();

    [Fact]
    public void EveryProjectIsInTheLayerTable()
    {
        var projects = SourceProjects().Select(p => p.Project).ToList();
        Assert.NotEmpty(projects);
        foreach (string project in projects)
            Assert.True(Allowed.ContainsKey(project), $"{project} is not in the layer table (ArchitectureTests, CODEMAP).");
    }

    [Fact]
    public void ProjectReferencesFollowTheLayers()
    {
        foreach (var (project, document) in SourceProjects())
        {
            foreach (string include in Includes(document, "ProjectReference"))
            {
                string target = Path.GetFileNameWithoutExtension(include.Replace('\\', '/'));
                Assert.True(Allowed[project].Contains(target, StringComparer.Ordinal),
                    $"{project} must not reference {target} (allowed: {string.Join(", ", Allowed[project])}).");
            }
        }
    }

    [Fact]
    public void NothingBelowTheEngineReferencesMonoGame()
    {
        foreach (var (project, document) in SourceProjects())
        {
            if (MonoGameProjects.Contains(project, StringComparer.Ordinal))
                continue;
            foreach (string package in Includes(document, "PackageReference"))
                Assert.False(package.StartsWith("MonoGame", StringComparison.Ordinal), $"{project} references {package}.");
        }
    }
}
