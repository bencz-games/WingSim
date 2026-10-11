using System.Globalization;

namespace WingSim.World.Terrain.Layers;

/// <summary>
/// The per-tile layers of workstream W2 that sit next to the elevation tiles in the data directory
/// (docs/WORLD_DATA.md §7), addressed by the same <see cref="TileId"/>:
/// <code>
/// imagery/L/X/Y.jpg   satellite imagery, 1024² texels, sRGB-encoded linear albedo (Sentinel-2 L2A mosaic)
/// surface/L/X/Y.wsl   surface layer, 512² texels: water distance, land class, sea, night lights (SurfaceTile)
/// </code>
/// Both cover exactly the tile's footprint with texel centres at (i + ½)/N, so a shader samples them with the
/// tile's 0..1 uv (or an ancestor's, scaled), and the physics reads the same texels.
/// </summary>
public static class TerrainLayers
{
    /// <summary>Imagery texels per tile side (9.5 m at level 11, the 10 m of Sentinel-2).</summary>
    public const int ImagerySize = 1024;

    public static string ImageryPath(string dataDirectory, TileId id) =>
        Path.Combine(dataDirectory, "imagery", Relative(id) + ".jpg");

    public static string SurfacePath(string dataDirectory, TileId id) =>
        Path.Combine(dataDirectory, "surface", Relative(id) + ".wsl");

    private static string Relative(TileId id) => Path.Combine(
        id.Level.ToString(CultureInfo.InvariantCulture), id.X.ToString(CultureInfo.InvariantCulture), id.Y.ToString(CultureInfo.InvariantCulture));

    /// <summary>
    /// Scale and offset that map uv 0..1 of <paramref name="tile"/> onto uv 0..1 of its ancestor <paramref name="ancestor"/>
    /// (uv' = uv · scale + offset): a tile whose own layer is missing is drawn with a coarser one.
    /// </summary>
    public static (float Scale, float OffsetU, float OffsetV) UvToAncestor(TileId tile, TileId ancestor)
    {
        int shift = tile.Level - ancestor.Level;
        if (shift < 0 || tile.AncestorAt(ancestor.Level) != ancestor)
            throw new ArgumentException($"{ancestor} is not an ancestor of {tile}.", nameof(ancestor));
        float scale = 1f / (1 << shift);
        int mask = (1 << shift) - 1;
        return (scale, (tile.X & mask) * scale, (tile.Y & mask) * scale);
    }

    /// <summary>Writes a file atomically (temporary file + rename): a crash never leaves half a tile.</summary>
    public static void WriteAtomic(string path, ReadOnlySpan<byte> bytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temp = path + "." + Environment.CurrentManagedThreadId + ".tmp";
        File.WriteAllBytes(temp, bytes);
        File.Move(temp, path, overwrite: true);
    }
}
