using WingSim.Core.IO;
using Xunit;

namespace WingSim.Tests;

/// <summary>The data directory is the checkout's data/, and a git worktree shares the main checkout's scenery.</summary>
public sealed class DataPathsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "wingsim-datapaths-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }

    private string Checkout(string name)
    {
        var dir = Path.Combine(_root, name);
        Directory.CreateDirectory(Path.Combine(dir, "data", "world"));
        File.WriteAllText(Path.Combine(dir, DataPaths.SolutionFileName), "");
        return dir;
    }

    [Fact]
    public void FindsTheCheckoutDataFromBin()
    {
        var checkout = Checkout("main");
        var bin = Path.Combine(checkout, "src", "WingSim.Game", "bin", "Release", "net10.0");
        Directory.CreateDirectory(bin);
        Assert.Equal(Path.Combine(checkout, "data"), DataPaths.Locate(bin));
        Assert.Equal(Path.Combine(checkout, "data", "world"), DataPaths.SceneryFor(Path.Combine(checkout, "data")));
    }

    [Fact]
    public void AnInstallationReadsDataNextToTheExecutable()
    {
        var install = Path.Combine(_root, "install");
        Directory.CreateDirectory(install);
        Assert.Equal(Path.Combine(install, "data"), DataPaths.Locate(install));
    }

    [Fact]
    public void AWorktreeSharesTheMainCheckoutScenery()
    {
        var main = Checkout("main");
        var worktree = Path.Combine(main, ".claude", "worktrees", "agent-x");
        Directory.CreateDirectory(Path.Combine(worktree, "data", "world"));
        File.WriteAllText(Path.Combine(worktree, DataPaths.SolutionFileName), "");
        var gitDir = Path.Combine(main, ".git", "worktrees", "agent-x");
        Directory.CreateDirectory(gitDir);
        File.WriteAllText(Path.Combine(worktree, ".git"), "gitdir: " + gitDir + "\n");

        var data = DataPaths.Locate(Path.Combine(worktree, "bin"));
        Assert.Equal(Path.Combine(worktree, "data"), data); // curated content: the worktree's own
        Assert.Equal(Path.Combine(main, "data", "world"), DataPaths.SceneryFor(data)); // scenery: shared
    }
}
