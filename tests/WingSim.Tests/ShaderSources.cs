namespace WingSim.Tests;

/// <summary>Where the tests that read shader sources and compiled effects find them in the checkout.</summary>
internal static class ShaderSources
{
    /// <summary>The checkout's root (the directory of WingSim.sln).</summary>
    public static string Root()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "WingSim.sln")))
                return dir.FullName;
        }
        throw new DirectoryNotFoundException("WingSim.sln not found above " + AppContext.BaseDirectory);
    }

    /// <summary>The SM 6.0 shader library (src/WingSim.Shaders).</summary>
    public static string Library() => Path.Combine(Root(), "src", "WingSim.Shaders");

    /// <summary>The effects the engine loads (src/WingSim.Shaders/Passes).</summary>
    public static string Passes() => Path.Combine(Library(), "Passes");

    /// <summary>Every effect and include of the library (.fx, .hlsli), recursively.</summary>
    public static IEnumerable<string> Files() =>
        Directory.EnumerateFiles(Library(), "*.*", SearchOption.AllDirectories)
            .Where(f => (f.EndsWith(".fx", StringComparison.Ordinal) || f.EndsWith(".hlsli", StringComparison.Ordinal))
                        && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                        && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal);

    /// <summary>The C# sources (src).</summary>
    public static string SourceTree() => Path.Combine(Root(), "src");

    /// <summary>The compiled effects of the Game build in <paramref name="config"/> (Debug or Release).</summary>
    public static string CompiledEffects(string config) =>
        Path.Combine(Root(), "src", "WingSim.Game", "bin", config, "net10.0", "Content", "Shaders");
}
