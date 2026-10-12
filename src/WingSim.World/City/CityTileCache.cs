using System.Collections.Concurrent;
using WingSim.World.Terrain;

namespace WingSim.World.City;

/// <summary>
/// Decoded city tiles in memory, shared by the renderer (meshes) and the physics queries (<see cref="CityObstacles"/>),
/// with one background loader. The protocol mirrors the terrain cache: callers <see cref="Request"/> the tiles they
/// want every frame with a priority (lower loads sooner), requests not renewed for <see cref="StaleFrames"/> frames
/// are dropped, and <see cref="BeginFrame"/> (main thread) evicts the least recently used tiles beyond the budget.
/// Lookups are lock-free and allocation-free; tiles are immutable.
/// </summary>
public sealed class CityTileCache : IDisposable
{
    public const int StaleFrames = 60;

    private sealed class Entry(CityTile tile)
    {
        public readonly CityTile Tile = tile;
        public long LastUsed;
    }

    private readonly CityTileStore _store;
    private readonly ConcurrentDictionary<TileId, Entry> _tiles = new();
    private readonly ConcurrentDictionary<TileId, byte> _absent = new();
    private readonly object _lock = new();
    private readonly PriorityQueue<TileId, double> _queue = new();
    private readonly Dictionary<TileId, (double Priority, long Frame)> _pending = [];
    private readonly List<(TileId Id, long LastUsed)> _evictScratch = [];
    private readonly Thread _worker;
    private readonly AutoResetEvent _wake = new(false);
    private readonly Action<string>? _log;
    private volatile bool _stop;
    private long _frame;
    private long _bytes;
    private int _version;
    private TileId _inFlight = new(-1, 0, 0);

    public CityTileCache(CityTileStore store, long memoryBudgetBytes = 192L << 20, Action<string>? log = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        _store = store;
        _log = log;
        MemoryBudgetBytes = memoryBudgetBytes;
        _worker = new Thread(WorkerLoop) { IsBackground = true, Name = "City tile loader", Priority = ThreadPriority.BelowNormal };
        _worker.Start();
    }

    public long MemoryBudgetBytes { get; set; }
    public long Frame => Interlocked.Read(ref _frame);

    /// <summary>Changes whenever a tile is added or evicted.</summary>
    public int Version => Volatile.Read(ref _version);
    public int Count => _tiles.Count;
    public long Bytes => Interlocked.Read(ref _bytes);

    public int PendingCount
    {
        get
        {
            lock (_lock)
                return _pending.Count + (_inFlight.Level >= 0 ? 1 : 0);
        }
    }

    /// <summary>The resident tile or null; marks it used.</summary>
    public CityTile? TryGet(TileId id)
    {
        if (!_tiles.TryGetValue(id, out var e))
            return null;
        e.LastUsed = Interlocked.Read(ref _frame);
        return e.Tile;
    }

    /// <summary>True when the tile has no file (nothing baked there).</summary>
    public bool IsAbsent(TileId id) => _absent.ContainsKey(id);

    /// <summary>Asks for a tile (no-op when resident or known absent).</summary>
    public void Request(TileId id, double priority)
    {
        if (_tiles.ContainsKey(id) || _absent.ContainsKey(id))
            return;
        lock (_lock)
        {
            if (_inFlight == id)
                return;
            if (_pending.TryGetValue(id, out var existing))
            {
                _pending[id] = (Math.Min(existing.Priority, priority), _frame);
                if (priority < existing.Priority)
                    _queue.Enqueue(id, priority);
                return;
            }
            _pending[id] = (priority, _frame);
            _queue.Enqueue(id, priority);
        }
        _wake.Set();
    }

    /// <summary>Loads a tile now on the calling thread (tools, tests, start-up).</summary>
    public CityTile? LoadBlocking(TileId id)
    {
        if (TryGet(id) is { } t)
            return t;
        if (_absent.ContainsKey(id))
            return null;
        Load(id);
        return TryGet(id);
    }

    /// <summary>Main thread, once per frame: advances the frame and evicts beyond the budget.</summary>
    public void BeginFrame()
    {
        long frame = Interlocked.Increment(ref _frame);
        if (Interlocked.Read(ref _bytes) <= MemoryBudgetBytes)
            return;
        _evictScratch.Clear();
        foreach (var (id, e) in _tiles)
            _evictScratch.Add((id, e.LastUsed));
        _evictScratch.Sort((a, b) => a.LastUsed.CompareTo(b.LastUsed));
        foreach (var (id, lastUsed) in _evictScratch)
        {
            if (Interlocked.Read(ref _bytes) <= MemoryBudgetBytes * 9 / 10 || lastUsed >= frame - 1)
                break;
            if (_tiles.TryRemove(id, out var e))
            {
                Interlocked.Add(ref _bytes, -e.Tile.Bytes);
                Interlocked.Increment(ref _version);
            }
        }
    }

    private void WorkerLoop()
    {
        while (!_stop)
        {
            TileId id;
            lock (_lock)
            {
                id = new TileId(-1, 0, 0);
                while (_queue.TryDequeue(out var next, out double priority))
                {
                    if (!_pending.TryGetValue(next, out var p) || p.Priority != priority)
                        continue; // superseded entry
                    _pending.Remove(next);
                    if (_frame - p.Frame > StaleFrames)
                        continue;
                    id = next;
                    break;
                }
                _inFlight = id;
            }
            if (id.Level < 0)
            {
                _wake.WaitOne(100);
                continue;
            }
            Load(id);
            lock (_lock)
                _inFlight = new TileId(-1, 0, 0);
        }
    }

    private void Load(TileId id)
    {
        try
        {
            var tile = _store.Load(id);
            if (tile is null)
            {
                _absent[id] = 0;
                return;
            }
            if (_tiles.TryAdd(id, new Entry(tile) { LastUsed = Interlocked.Read(ref _frame) }))
            {
                Interlocked.Add(ref _bytes, tile.Bytes);
                Interlocked.Increment(ref _version);
            }
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            _log?.Invoke($"City tile {id}: {e.Message}");
            _absent[id] = 0;
        }
    }

    public void Dispose()
    {
        _stop = true;
        _wake.Set();
        _worker.Join(1000);
        _wake.Dispose();
    }
}
