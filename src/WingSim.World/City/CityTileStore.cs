using WingSim.World.Terrain;

namespace WingSim.World.City;

/// <summary>
/// City tiles on disk under the world data directory (<c>city/13/X/Y.wsc</c>, see <see cref="CityTiles"/>). A
/// missing file means "no buildings baked here"; the bake writes a <c>city/coverage.txt</c> line per region so
/// tools can tell an empty tile from an unbaked one.
/// </summary>
public sealed class CityTileStore(string dataDirectory)
{
    public string DataDirectory { get; } = dataDirectory;

    public string PathOf(TileId id) => Path.Combine(DataDirectory, CityTiles.RelativePath(id));

    public bool Exists(TileId id) => File.Exists(PathOf(id));

    /// <summary>The tile, or null when it has no file.</summary>
    public CityTile? Load(TileId id)
    {
        var path = PathOf(id);
        if (!File.Exists(path))
            return null;
        return CityTileCodec.Decode(File.ReadAllBytes(path));
    }

    /// <summary>Writes a tile atomically (temporary file, then rename).</summary>
    public void Save(CityTile tile)
    {
        ArgumentNullException.ThrowIfNull(tile);
        var path = PathOf(tile.Id);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        File.WriteAllBytes(temp, CityTileCodec.Encode(tile));
        File.Move(temp, path, overwrite: true);
    }

    /// <summary>Records a baked region (one line: S W N E, source, UTC time).</summary>
    public void AddCoverage(double south, double west, double north, double east, string source)
    {
        var path = Path.Combine(DataDirectory, "city", "coverage.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.AppendAllText(path, string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"{south:0.0000} {west:0.0000} {north:0.0000} {east:0.0000} {source} {DateTime.UtcNow:yyyy-MM-ddTHH:mm:ssZ}{System.Environment.NewLine}"));
    }
}
