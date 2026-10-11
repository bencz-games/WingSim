namespace WingSim.World.Terrain;

/// <summary>Where terrain data lives and how much of it the runtime keeps in memory.</summary>
public sealed class TerrainSettings
{
    /// <summary>
    /// Root of the local terrain data: <c>tiles/</c> (built tiles, see <see cref="TileId.RelativePath"/>) and
    /// <c>sources/</c> (downloaded source blocks). Default: <see cref="DefaultDataDirectory"/>.
    /// </summary>
    public string DataDirectory { get; init; } = DefaultDataDirectory();

    /// <summary>Never download: only tiles already on disk are used (missing ones fall back to coarser levels).</summary>
    public bool Offline { get; init; }

    /// <summary>Coarsest level the runtime loads and draws (level 4: 11.25° tiles, 4.9 km samples).</summary>
    public int MinLevel { get; init; } = 4;

    /// <summary>Finest level (11: 1.24″ ≈ 38 m samples, Copernicus GLO-30).</summary>
    public int MaxLevel { get; init; } = 11;

    /// <summary>Memory budget of decoded tiles (heights + water), bytes; the least recently used beyond it are evicted.</summary>
    public long MemoryBudgetBytes { get; init; } = 384L << 20;

    /// <summary>Background threads that load, download and build tiles.</summary>
    public int WorkerThreads { get; init; } = 3;

    /// <summary>
    /// Platform data directory: <c>$XDG_DATA_HOME/WingSim/world</c> or <c>~/.local/share/WingSim/world</c> on
    /// Linux, <c>%LOCALAPPDATA%\WingSim\world</c> on Windows, <c>~/Library/Application Support/WingSim/world</c>
    /// on macOS. <c>WINGSIM_WORLD_DATA</c> overrides it.
    /// </summary>
    public static string DefaultDataDirectory()
    {
        string? overridden = System.Environment.GetEnvironmentVariable("WINGSIM_WORLD_DATA");
        if (!string.IsNullOrWhiteSpace(overridden))
            return overridden;
        string? xdg = OperatingSystem.IsLinux() ? System.Environment.GetEnvironmentVariable("XDG_DATA_HOME") : null;
        string root = !string.IsNullOrWhiteSpace(xdg)
            ? xdg
            : System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData, System.Environment.SpecialFolderOption.DoNotVerify);
        if (string.IsNullOrEmpty(root))
            root = Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.UserProfile), ".local", "share");
        return Path.Combine(root, "WingSim", "world");
    }
}
