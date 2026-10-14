using System.Collections.Concurrent;

namespace WingSim.World.Terrain.Layers;

/// <summary>
/// Surface tiles (<see cref="SurfaceTile"/>) for the physics: what is under the wheels — water (the coastline
/// and inland water of the surface layer, not only the ocean of the elevation tiles) and the land class.
/// <para>
/// Only the few tiles around the aircraft are needed, so this is a small cache with one background loader:
/// <see cref="Finest"/> answers from the finest resident tile and asks for the next finer one that may exist;
/// tiles that are not on disk are remembered as absent, so a query walks down to the finest level that exists.
/// Lookups are lock-free and allocation-free (main thread, physics step).
/// </para>
/// </summary>
public sealed class SurfaceTileCache : IDisposable
{
    private readonly string _dataDirectory;
    private readonly ConcurrentDictionary<TileId, SurfaceTile> _tiles = new();
    private readonly ConcurrentDictionary<TileId, long> _lastUsed = new();
    private readonly ConcurrentDictionary<TileId, byte> _absent = new();
    private readonly BlockingCollection<TileId> _queue = new(new ConcurrentQueue<TileId>(), 64);
    private readonly ConcurrentDictionary<TileId, byte> _queued = new();
    private readonly Thread _worker;
    private readonly CancellationTokenSource _shutdown = new();
    private readonly List<TileId> _evictScratch = [];
    private long _uses;
    private int _generation;

    /// <param name="dataDirectory">World data directory (the <c>surface/</c> folder is read from it).</param>
    /// <param name="minLevel">Coarsest level searched.</param>
    /// <param name="maxLevel">Finest level searched.</param>
    public SurfaceTileCache(string dataDirectory, int minLevel = 4, int maxLevel = 11)
    {
        _dataDirectory = dataDirectory;
        MinLevel = minLevel;
        MaxLevel = maxLevel;
        _worker = new Thread(WorkerLoop) { IsBackground = true, Name = "Surface layer loader", Priority = ThreadPriority.BelowNormal };
        _worker.Start();
    }

    public int MinLevel { get; }
    public int MaxLevel { get; }

    /// <summary>Tiles kept in memory (1 MB each, 4 MB at level 11): the few under the aircraft plus the coarse ones of <see cref="NightLightField"/>.</summary>
    public int Capacity { get; set; } = 32;

    /// <summary>Incremented whenever a tile arrives, so data derived from the tiles (<see cref="NightLightField"/>) is rebuilt only on new data.</summary>
    public int Generation => Volatile.Read(ref _generation);

    public int Count => _tiles.Count;

    /// <summary>
    /// The finest resident surface tile containing a point (degrees), or null. When <paramref name="refine"/>
    /// is set, the next finer level that may exist on disk is requested.
    /// </summary>
    public SurfaceTile? Finest(double latitudeDeg, double longitudeDeg, bool refine)
    {
        for (int level = MaxLevel; level >= MinLevel; level--)
        {
            var id = TileId.FromDegrees(level, latitudeDeg, longitudeDeg);
            if (_tiles.TryGetValue(id, out var tile))
            {
                _lastUsed[id] = Interlocked.Increment(ref _uses);
                if (refine && level < MaxLevel)
                    RequestFirstMissing(latitudeDeg, longitudeDeg, level + 1);
                return tile;
            }
        }
        if (refine)
            RequestFirstMissing(latitudeDeg, longitudeDeg, MinLevel);
        return null;
    }

    /// <summary>
    /// The resident tile at <paramref name="level"/> containing a point, else its finest resident ancestor, else
    /// null; a missing tile at or above <paramref name="level"/> is requested. For coarse aggregates (the night-light
    /// field) that want a fixed texel size rather than the finest data. Lock-free, allocation-free.
    /// </summary>
    public SurfaceTile? AtLevel(int level, double latitudeDeg, double longitudeDeg)
    {
        level = Math.Clamp(level, MinLevel, MaxLevel);
        for (int l = level; l >= MinLevel; l--)
        {
            var id = TileId.FromDegrees(l, latitudeDeg, longitudeDeg);
            if (_tiles.TryGetValue(id, out var tile))
            {
                _lastUsed[id] = Interlocked.Increment(ref _uses);
                if (l < level)
                    RequestFirstMissing(latitudeDeg, longitudeDeg, l + 1, level);
                return tile;
            }
        }
        RequestFirstMissing(latitudeDeg, longitudeDeg, MinLevel, level);
        return null;
    }

    /// <summary>
    /// The finest surface tile that exists on disk over a point (degrees), loaded on the calling thread if needed: the
    /// answer does not depend on the background loading (the deterministic physics of <see cref="GlobalWorld"/>).
    /// </summary>
    public SurfaceTile? FinestBlocking(double latitudeDeg, double longitudeDeg)
    {
        PreloadBlocking(latitudeDeg, longitudeDeg);
        return Finest(latitudeDeg, longitudeDeg, refine: false);
    }

    /// <summary>Loads the tiles over a point synchronously (start-up and tests).</summary>
    public void PreloadBlocking(double latitudeDeg, double longitudeDeg)
    {
        for (int level = MinLevel; level <= MaxLevel; level++)
            Load(TileId.FromDegrees(level, latitudeDeg, longitudeDeg));
    }

    /// <summary>
    /// Asks for the coarsest tile at or below <paramref name="fromLevel"/> that is neither resident nor known absent:
    /// absent levels are skipped, because a region may be baked only from some level on.
    /// </summary>
    private void RequestFirstMissing(double latitudeDeg, double longitudeDeg, int fromLevel, int toLevel = int.MaxValue)
    {
        for (int level = fromLevel; level <= Math.Min(toLevel, MaxLevel); level++)
        {
            var id = TileId.FromDegrees(level, latitudeDeg, longitudeDeg);
            if (_absent.ContainsKey(id) || _tiles.ContainsKey(id))
                continue;
            if (_queued.TryAdd(id, 0) && !_queue.TryAdd(id))
                _queued.TryRemove(id, out _);
            return;
        }
    }

    private void WorkerLoop()
    {
        try
        {
            foreach (var id in _queue.GetConsumingEnumerable(_shutdown.Token))
            {
                Load(id);
                _queued.TryRemove(id, out _);
            }
        }
        catch (OperationCanceledException)
        {
            // Shutting down.
        }
    }

    private void Load(TileId id)
    {
        if (_tiles.ContainsKey(id) || _absent.ContainsKey(id))
            return;
        string path = TerrainLayers.SurfacePath(_dataDirectory, id);
        SurfaceTile? tile = null;
        try
        {
            if (File.Exists(path))
                tile = SurfaceTileCodec.Decode(File.ReadAllBytes(path));
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            tile = null;
        }
        if (tile is null)
        {
            _absent.TryAdd(id, 0);
            return;
        }
        _tiles[id] = tile;
        _lastUsed[id] = Interlocked.Increment(ref _uses);
        Interlocked.Increment(ref _generation);
        if (_tiles.Count > Capacity)
            EvictOldest();
    }

    private void EvictOldest()
    {
        lock (_evictScratch)
        {
            _evictScratch.Clear();
            foreach (var id in _tiles.Keys)
                _evictScratch.Add(id);
            _evictScratch.Sort((a, b) => _lastUsed.GetValueOrDefault(a).CompareTo(_lastUsed.GetValueOrDefault(b)));
            for (int i = 0; i < _evictScratch.Count && _tiles.Count > Capacity; i++)
            {
                _tiles.TryRemove(_evictScratch[i], out _);
                _lastUsed.TryRemove(_evictScratch[i], out _);
            }
        }
    }

    public void Dispose()
    {
        _shutdown.Cancel();
        _worker.Join(TimeSpan.FromSeconds(2));
        _shutdown.Dispose();
        _queue.Dispose();
    }
}
