using System.Buffers;

namespace WingSim.World.Terrain;

/// <summary>Produces tiles for the cache: from disk, a builder, or a test fixture.</summary>
public interface ITerrainTileSource
{
    /// <summary>The tile, or null when no data can be had for it (offline and not on disk). Called on worker threads.</summary>
    TerrainTile? Load(TileId id, CancellationToken cancellation);
}

/// <summary>Builds a tile from the source datasets (download on demand); see <c>Terrain/Sources</c>.</summary>
public interface ITerrainTileBuilder
{
    /// <summary>Builds the tile; null when the sources cannot be reached. May block on the network.</summary>
    TerrainTile? Build(TileId id, CancellationToken cancellation);
}

/// <summary>
/// Tiles on disk (<see cref="TerrainSettings.DataDirectory"/>/tiles), built and saved on first use when a
/// builder is available (online), read-only otherwise. Writes go through a temporary file and an atomic
/// rename, so a crash never leaves a half-written tile and concurrent builders of the same tile are harmless.
/// </summary>
public sealed class TerrainTileStore(string dataDirectory, ITerrainTileBuilder? builder) : ITerrainTileSource
{
    public string DataDirectory { get; } = dataDirectory;

    /// <summary>Builder for missing tiles (null = offline).</summary>
    public ITerrainTileBuilder? Builder { get; } = builder;

    public string PathOf(TileId id) => Path.Combine(DataDirectory, id.RelativePath);

    public bool Exists(TileId id) => File.Exists(PathOf(id));

    public TerrainTile? Load(TileId id, CancellationToken cancellation)
    {
        string path = PathOf(id);
        if (File.Exists(path))
        {
            try
            {
                return ReadFile(path);
            }
            catch (InvalidDataException) when (Builder is not null)
            {
                // Corrupt or from an older format: rebuild it below.
            }
        }
        if (Builder is null)
            return null;
        var tile = Builder.Build(id, cancellation);
        if (tile is not null)
            Save(tile);
        return tile;
    }

    /// <summary>Writes a tile (atomically) to its place in the data directory.</summary>
    public void Save(TerrainTile tile)
    {
        ArgumentNullException.ThrowIfNull(tile);
        if (tile.IsPlaceholder)
            return;
        string path = PathOf(tile.Id);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temp = path + "." + Environment.CurrentManagedThreadId + ".tmp";
        File.WriteAllBytes(temp, TerrainTileCodec.Encode(tile));
        File.Move(temp, path, overwrite: true);
    }

    /// <summary>Decodes a tile file through a pooled buffer.</summary>
    public static TerrainTile ReadFile(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.SequentialScan);
        int length = checked((int)stream.Length);
        byte[] buffer = ArrayPool<byte>.Shared.Rent(length);
        try
        {
            stream.ReadExactly(buffer, 0, length);
            return TerrainTileCodec.Decode(buffer.AsSpan(0, length));
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }
}
