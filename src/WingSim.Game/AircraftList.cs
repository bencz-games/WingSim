using WingSim.Aircraft.Packages;

namespace WingSim.Game;

/// <summary>
/// <c>--list-aircraft</c>: the installed packages with their names, validated the way the simulator loads
/// them, so a package under construction shows its error here instead of at the in-game switch.
/// </summary>
public static class AircraftList
{
    public static void Print(string root, TextWriter output)
    {
        ArgumentNullException.ThrowIfNull(output);
        var ids = AircraftPackage.FindInstalled(root);
        if (ids.Count == 0)
        {
            output.WriteLine($"No aircraft packages under {root}.");
            return;
        }
        foreach (string id in ids)
        {
            try
            {
                var manifest = AircraftPackage.Load(Path.Combine(root, id)).Manifest;
                output.WriteLine($"{id,-16} {manifest.Name}  [{manifest.Category}]");
            }
            catch (PackageException ex)
            {
                output.WriteLine($"{id,-16} (invalid: {ex.Message})");
            }
        }
    }
}
