namespace WingSim.Core.IO;

/// <summary>
/// Locates the simulator's <c>data/</c> directory. Everything the simulator reads as content lives there: the
/// curated, versioned files (aircraft and airport packages, weather presets, landmark models) and the generated
/// scenery (terrain, imagery, surface layers, city buildings, the airport database and the OpenStreetMap
/// extracts), which is git-ignored because of its size and is rebuilt by <c>tools/worldgen</c>.
/// <para>
/// A development checkout is found by walking up from the executable to the directory holding <c>WingSim.sln</c>,
/// so the game, the tools and the tests all read the one <c>data/</c> of the checkout (an edit to a package JSON
/// takes effect without a rebuild, and gigabytes of scenery are never copied into <c>bin/</c>). An installed
/// build has <c>data/</c> next to the executable. <c>WINGSIM_DATA_ROOT</c> overrides both.
/// </para>
/// </summary>
public static class DataPaths
{
    /// <summary>Environment variable naming the data directory explicitly.</summary>
    public const string RootVariable = "WINGSIM_DATA_ROOT";

    /// <summary>Marker of a development checkout's root.</summary>
    public const string SolutionFileName = "WingSim.sln";

    private static readonly Lazy<string> s_root = new(() => Locate(AppContext.BaseDirectory));
    private static readonly Lazy<string> s_scenery = new(() => SceneryFor(Root));

    /// <summary>The <c>data/</c> directory of this checkout or installation.</summary>
    public static string Root => s_root.Value;

    /// <summary>
    /// Generated scenery: <c>data/world</c>. Inside a git worktree (parallel workstreams) it is the main checkout's
    /// <c>data/world</c>, so every worktree shares one copy of the scenery instead of an empty one.
    /// </summary>
    public static string Scenery => s_scenery.Value;

    /// <summary>
    /// Run-time caches (UI atlases, thumbnails, cloud noise, weather reports): <c>data/cache</c>, git-ignored, safe to
    /// delete. Kept with the rest of the simulator's data rather than in a per-user directory.
    /// </summary>
    public static string Cache => Path.Combine(Root, "cache");

    /// <summary>The data directory for an executable in <paramref name="baseDirectory"/> (see the class remarks).</summary>
    public static string Locate(string baseDirectory)
    {
        ArgumentNullException.ThrowIfNull(baseDirectory);
        var overridden = System.Environment.GetEnvironmentVariable(RootVariable);
        if (!string.IsNullOrWhiteSpace(overridden))
            return Path.GetFullPath(overridden);
        for (var dir = new DirectoryInfo(Path.GetFullPath(baseDirectory)); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, SolutionFileName)) && Directory.Exists(Path.Combine(dir.FullName, "data")))
                return Path.Combine(dir.FullName, "data");
        }
        return Path.Combine(Path.GetFullPath(baseDirectory), "data");
    }

    /// <summary>
    /// The scenery directory for the data directory <paramref name="dataRoot"/>: its <c>world</c> folder, or the
    /// main checkout's when <paramref name="dataRoot"/> belongs to a git worktree (a <c>.git</c> file pointing at
    /// <c>&lt;main&gt;/.git/worktrees/&lt;name&gt;</c>).
    /// </summary>
    public static string SceneryFor(string dataRoot)
    {
        ArgumentNullException.ThrowIfNull(dataRoot);
        var checkout = Directory.GetParent(Path.GetFullPath(dataRoot));
        var gitFile = checkout is null ? null : Path.Combine(checkout.FullName, ".git");
        if (gitFile is not null && File.Exists(gitFile))
        {
            var line = File.ReadLines(gitFile).FirstOrDefault() ?? "";
            const string prefix = "gitdir:";
            if (line.StartsWith(prefix, StringComparison.Ordinal))
            {
                // <main>/.git/worktrees/<name> → <main>
                var gitDir = new DirectoryInfo(Path.GetFullPath(line[prefix.Length..].Trim(), checkout!.FullName));
                var main = gitDir.Parent?.Parent?.Parent;
                if (main is not null && File.Exists(Path.Combine(main.FullName, SolutionFileName)))
                    return Path.Combine(main.FullName, "data", "world");
            }
        }
        return Path.Combine(Path.GetFullPath(dataRoot), "world");
    }
}
