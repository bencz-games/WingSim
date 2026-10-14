using System.Collections.Concurrent;
using WingSim.Core.Mathematics;

namespace WingSim.World.Terrain;

/// <summary>
/// The decoded tiles in memory, shared by the physics (<see cref="GlobalWorld"/>) and the renderer, and the
/// background workers that fill it.
/// <para>
/// Streaming: callers <see cref="Request"/> the tiles they want every frame with a priority (lower = sooner);
/// workers take the most urgent request, load it from the <see cref="ITerrainTileSource"/> (disk, or a build
/// from the source datasets), apply the airport <see cref="Flattening"/> and publish it. A request that is not
/// renewed for <see cref="StaleFrames"/> frames is dropped, so a fast aircraft never waits behind tiles it has
/// already left. <see cref="BeginFrame"/> (main thread) evicts the least recently used tiles beyond the memory
/// budget; tiles of <see cref="MinLevel"/> are never evicted, and a missing one is replaced by a flat
/// placeholder, so every point on Earth always has a surface.
/// </para>
/// <para>
/// Threading: lookups (<see cref="TryGet"/>, <see cref="Finest"/>) are lock-free and allocation-free; only
/// requests take a short lock. Physics and eviction run on the main thread; readers on other threads must
/// <see cref="TerrainTile.TryAcquire"/> a tile they keep.
/// </para>
/// </summary>
public sealed class TerrainTileCache : IDisposable
{
    /// <summary>Requests older than this many frames are dropped.</summary>
    public const int StaleFrames = 30;

    private sealed class Entry(TerrainTile tile)
    {
        public readonly TerrainTile Tile = tile;
        public long LastUsed;
    }

    private readonly ITerrainTileSource _source;
    private readonly ConcurrentDictionary<TileId, Entry> _tiles = new();
    private readonly ConcurrentDictionary<TileId, byte> _absent = new();
    private readonly object _lock = new();
    private readonly PriorityQueue<TileId, double> _queue = new();
    private readonly Dictionary<TileId, (double Priority, long Frame)> _pending = [];
    private readonly HashSet<TileId> _inFlight = [];
    private readonly Thread[] _workers;
    private readonly CancellationTokenSource _shutdown = new();
    private readonly List<(TileId Id, long LastUsed)> _evictionScratch = [];
    private readonly Action<string>? _log;
    private long _frame;
    private int _version;
    private int _generation;
    private int _fullGeneration;
    private InvalidatedRegion[] _regions = [];

    /// <summary>A box whose tiles were reloaded at <see cref="Generation"/> (degrees).</summary>
    private readonly record struct InvalidatedRegion(int Generation, double South, double West, double North, double East);

    /// <summary>Region invalidations remembered for <see cref="IsCurrent"/> (older meshes are simply rebuilt).</summary>
    private const int RegionHistory = 64;
    private long _bytes;
    private ITerrainFlattening? _flattening;

    // Last tile returned by Finest (physics locality), valid while _version is unchanged.
    private TerrainTile? _lastFinest;
    private int _lastFinestVersion = -1;

    public TerrainTileCache(ITerrainTileSource source, TerrainSettings settings, ITerrainFlattening? flattening = null, Action<string>? log = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _source = source;
        _flattening = flattening;
        _log = log;
        MinLevel = settings.MinLevel;
        MaxLevel = settings.MaxLevel;
        MemoryBudgetBytes = settings.MemoryBudgetBytes;
        _workers = new Thread[Math.Max(0, settings.WorkerThreads)];
        for (int i = 0; i < _workers.Length; i++)
        {
            _workers[i] = new Thread(WorkerLoop) { IsBackground = true, Name = $"Terrain loader {i}", Priority = ThreadPriority.BelowNormal };
            _workers[i].Start();
        }
    }

    public int MinLevel { get; }
    public int MaxLevel { get; }
    public long MemoryBudgetBytes { get; set; }

    /// <summary>Frame counter advanced by <see cref="BeginFrame"/>.</summary>
    public long Frame => Interlocked.Read(ref _frame);

    /// <summary>Changes whenever a tile is added or evicted (consumers re-check what they cached).</summary>
    public int Version => Volatile.Read(ref _version);

    /// <summary>
    /// Changes whenever tile data was reloaded (<see cref="Invalidate"/>, <see cref="InvalidateRegion"/>); stamp
    /// derived data (meshes) with it and check it with <see cref="IsCurrent"/>.
    /// </summary>
    public int Generation => Volatile.Read(ref _generation);

    /// <summary>
    /// True when data derived from tile <paramref name="id"/> at generation <paramref name="builtGeneration"/> is
    /// still valid: no reload since then touched the tile (a region invalidation elsewhere — an airport loaded
    /// 50 km away — leaves it current). Allocation-free; called per tile and frame.
    /// </summary>
    public bool IsCurrent(TileId id, int builtGeneration)
    {
        int now = Volatile.Read(ref _generation);
        if (builtGeneration == now)
            return true;
        if (builtGeneration < Volatile.Read(ref _fullGeneration))
            return false;
        var regions = Volatile.Read(ref _regions);
        if (regions.Length == 0 || builtGeneration < regions[0].Generation - 1)
            return false; // older than the remembered history
        foreach (var r in regions)
        {
            if (r.Generation > builtGeneration && !(id.South > r.North || id.North < r.South || id.West > r.East || id.East < r.West))
                return false;
        }
        return true;
    }

    /// <summary>Number of resident tiles and their memory, bytes.</summary>
    public int Count => _tiles.Count;
    public long Bytes => Interlocked.Read(ref _bytes);

    /// <summary>Requests waiting or being loaded.</summary>
    public int PendingCount
    {
        get
        {
            lock (_lock)
                return _pending.Count + _inFlight.Count;
        }
    }

    /// <summary>
    /// Flattening applied to tiles as they load (airports). Setting it reloads the resident tiles so
    /// physics and rendering pick the change up.
    /// </summary>
    public ITerrainFlattening? Flattening
    {
        get => _flattening;
        set
        {
            _flattening = value;
            Invalidate();
        }
    }

    /// <summary>The resident tile, or null; marks it as used this frame.</summary>
    public TerrainTile? TryGet(TileId id)
    {
        if (!_tiles.TryGetValue(id, out var entry))
            return null;
        entry.LastUsed = _frame;
        return entry.Tile;
    }

    public bool IsResident(TileId id) => _tiles.ContainsKey(id);

    /// <summary>True when the tile was requested but no data exists for it (offline and not on disk).</summary>
    public bool IsAbsent(TileId id) => _absent.ContainsKey(id);

    /// <summary>
    /// The finest resident tile containing a point (degrees), or null when not even <see cref="MinLevel"/>
    /// is loaded there. Allocation-free.
    /// </summary>
    public TerrainTile? Finest(double latitudeDeg, double longitudeDeg)
    {
        int version = Version;
        if (_lastFinest is { } last && _lastFinestVersion == version && last.Id.Contains(latitudeDeg, longitudeDeg)
            && (last.Id.Level == MaxLevel || !_tiles.ContainsKey(TileId.FromDegrees(last.Id.Level + 1, latitudeDeg, longitudeDeg))))
        {
            return TryGet(last.Id) ?? last; // marks it used
        }
        for (int level = MaxLevel; level >= MinLevel; level--)
        {
            var tile = TryGet(TileId.FromDegrees(level, latitudeDeg, longitudeDeg));
            if (tile is not null)
            {
                _lastFinest = tile;
                _lastFinestVersion = version;
                return tile;
            }
        }
        return null;
    }

    /// <summary>Asks for a tile (no-op when resident or known absent). Lower priority values load first.</summary>
    public void Request(TileId id, double priority)
    {
        if (!id.IsValid || id.Level > MaxLevel || _tiles.ContainsKey(id) || _absent.ContainsKey(id))
            return;
        lock (_lock)
        {
            if (_inFlight.Contains(id))
                return;
            long frame = _frame;
            if (_pending.TryGetValue(id, out var existing))
            {
                // Renew; re-queue only when the priority improved (the old queue entry is skipped later).
                _pending[id] = (Math.Min(existing.Priority, priority), frame);
                if (priority < existing.Priority)
                    _queue.Enqueue(id, priority);
                return;
            }
            _pending[id] = (priority, frame);
            _queue.Enqueue(id, priority);
            Monitor.Pulse(_lock);
        }
    }

    /// <summary>
    /// Loads a tile on the calling thread if it is not resident (start-up, tests). Null when no data exists
    /// above <see cref="MinLevel"/>; the coarsest level always yields a tile (a placeholder at worst).
    /// </summary>
    public TerrainTile? LoadBlocking(TileId id)
    {
        if (TryGet(id) is { } resident)
            return resident;
        if (_absent.ContainsKey(id))
            return null;
        var tile = id.Level <= MinLevel ? LoadAndPrepare(id, CancellationToken.None) : LoadOptional(id, CancellationToken.None);
        if (tile is null)
        {
            _absent.TryAdd(id, 0);
            return null;
        }
        Publish(tile);
        return TryGet(id) ?? tile;
    }

    /// <summary>
    /// The finest tile with data at a point (degrees) from <paramref name="maxLevel"/> down, loading it on the calling
    /// thread when it is not resident: the answer depends on the data, not on what the background workers have loaded
    /// (the deterministic physics of <see cref="GlobalWorld"/>). Null only when not even <see cref="MinLevel"/> exists.
    /// Allocation-free while the tile is resident.
    /// </summary>
    public TerrainTile? FinestBlocking(double latitudeDeg, double longitudeDeg, int maxLevel)
    {
        for (int level = Math.Min(maxLevel, MaxLevel); level >= MinLevel; level--)
        {
            var id = TileId.FromDegrees(level, latitudeDeg, longitudeDeg);
            if (TryGet(id) is { } resident)
                return resident;
            if (_absent.ContainsKey(id))
                continue;
            if (LoadBlocking(id) is { } loaded)
                return loaded;
        }
        return null;
    }

    /// <summary>
    /// Loads the tiles around a point synchronously, from <see cref="MinLevel"/> to <paramref name="level"/>
    /// (start-up: the aircraft is placed on real ground, and the first frame has terrain).
    /// </summary>
    public void PreloadBlocking(double latitudeDeg, double longitudeDeg, int level)
    {
        for (int l = MinLevel; l <= Math.Min(level, MaxLevel); l++)
        {
            var tile = LoadBlocking(TileId.FromDegrees(l, latitudeDeg, longitudeDeg));
            if (tile is null || tile.IsPlaceholder)
                break;
        }
    }

    /// <summary>
    /// Main-thread housekeeping, once per frame: advances the frame counter, drops stale requests and evicts
    /// least-recently-used tiles beyond the memory budget (never <see cref="MinLevel"/>, never a tile used
    /// in the last two frames).
    /// </summary>
    public void BeginFrame()
    {
        long frame = Interlocked.Increment(ref _frame);
        if (Bytes <= MemoryBudgetBytes)
            return;
        _evictionScratch.Clear();
        foreach (var (id, entry) in _tiles)
        {
            if (id.Level > MinLevel && entry.LastUsed < frame - 2)
                _evictionScratch.Add((id, entry.LastUsed));
        }
        _evictionScratch.Sort(static (a, b) => a.LastUsed.CompareTo(b.LastUsed));
        foreach (var (id, _) in _evictionScratch)
        {
            if (Bytes <= MemoryBudgetBytes * 9 / 10)
                break;
            Evict(id);
        }
    }

    /// <summary>Drops every resident tile above <see cref="MinLevel"/> and reloads the coarsest ones (flattening changed).</summary>
    public void Invalidate()
    {
        foreach (var id in _tiles.Keys)
        {
            if (id.Level > MinLevel)
                Evict(id);
        }
        foreach (var id in _tiles.Keys)
        {
            var tile = LoadAndPrepare(id, CancellationToken.None);
            Replace(id, tile);
        }
        _absent.Clear();
        Volatile.Write(ref _fullGeneration, Interlocked.Increment(ref _generation));
    }

    /// <summary>
    /// Reloads the resident tiles overlapping a box (degrees) after the flattening changed there (an airport
    /// was loaded or unloaded, workstream W3): finer tiles are dropped and stream back in, the coarsest are
    /// reloaded at once so there is never a hole. Main thread.
    /// </summary>
    public void InvalidateRegion(double southDeg, double westDeg, double northDeg, double eastDeg)
    {
        bool any = false;
        foreach (var id in _tiles.Keys)
        {
            if (id.South > northDeg || id.North < southDeg || id.West > eastDeg || id.East < westDeg)
                continue;
            any = true;
            if (id.Level > MinLevel)
                Evict(id);
            else
                Replace(id, LoadAndPrepare(id, CancellationToken.None));
        }
        if (!any)
            return;
        _absent.Clear();
        // Only the meshes of tiles overlapping the box are rebuilt (IsCurrent): the generation and the box are
        // published together, the box first, so a reader never sees the new generation without it.
        int next = Volatile.Read(ref _generation) + 1;
        var old = Volatile.Read(ref _regions);
        int keep = Math.Min(old.Length, RegionHistory - 1);
        var regions = new InvalidatedRegion[keep + 1];
        Array.Copy(old, old.Length - keep, regions, 0, keep);
        regions[keep] = new InvalidatedRegion(next, southDeg, westDeg, northDeg, eastDeg);
        Volatile.Write(ref _regions, regions);
        Volatile.Write(ref _generation, next);
    }

    private void Evict(TileId id)
    {
        if (_tiles.TryRemove(id, out var entry))
        {
            Interlocked.Add(ref _bytes, -SizeOf(entry.Tile));
            Interlocked.Increment(ref _version);
            entry.Tile.Release();
        }
    }

    private void Replace(TileId id, TerrainTile tile)
    {
        var entry = new Entry(tile) { LastUsed = _frame };
        TerrainTile? old = null;
        _tiles.AddOrUpdate(id, entry, (_, existing) =>
        {
            old = existing.Tile;
            return entry;
        });
        Interlocked.Add(ref _bytes, SizeOf(tile) - (old is null ? 0 : SizeOf(old)));
        Interlocked.Increment(ref _version);
        old?.Release();
    }

    private static long SizeOf(TerrainTile tile) => (tile.WaterDepth is null ? 1 : 2) * (long)TerrainGrid.SampleCount * sizeof(float);

    private void Publish(TerrainTile tile)
    {
        var entry = new Entry(tile) { LastUsed = _frame };
        if (_tiles.TryAdd(tile.Id, entry))
        {
            Interlocked.Add(ref _bytes, SizeOf(tile));
            Interlocked.Increment(ref _version);
        }
        else
        {
            tile.Release(); // loaded twice (blocking load raced a worker): keep the first
        }
    }

    /// <summary>Loads through the source and flattens; a missing coarsest-level tile becomes a placeholder.</summary>
    private TerrainTile LoadAndPrepare(TileId id, CancellationToken cancellation)
    {
        TerrainTile? tile = null;
        try
        {
            tile = _source.Load(id, cancellation);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or HttpRequestException or TimeoutException or UnauthorizedAccessException)
        {
            _log?.Invoke($"Terrain: tile {id} failed to load: {e.Message}");
        }
        tile ??= TerrainTile.CreatePlaceholder(id);
        if (_flattening is { } flattening)
            ApplyFlattening(tile, flattening);
        return tile;
    }

    /// <summary>Replaces the heights of every sample (border included) that <paramref name="flattening"/> affects.</summary>
    public static void ApplyFlattening(TerrainTile tile, ITerrainFlattening flattening)
    {
        ArgumentNullException.ThrowIfNull(tile);
        ArgumentNullException.ThrowIfNull(flattening);
        var id = tile.Id;
        var heights = tile.Heights;
        bool changed = false;
        bool coarse = TileId.SpacingMetres(id.Level) > CoarseFlatteningSpacing;
        for (int j = -TerrainGrid.Border; j < TerrainGrid.Samples + TerrainGrid.Border; j++)
        {
            double lat = id.SampleLatitude(j) * MathUtil.DegToRad;
            for (int i = -TerrainGrid.Border; i < TerrainGrid.Samples + TerrainGrid.Border; i++)
            {
                int k = TerrainGrid.Index(i, j);
                double lon = id.SampleLongitude(i) * MathUtil.DegToRad;
                if (flattening.TryFlatten(lat, lon, heights[k], out double h))
                {
                    heights[k] = (float)h;
                    changed = true;
                }
            }
        }
        if (coarse)
            changed |= LowerCellsOverFlattening(tile, flattening);
        if (changed)
            tile.UpdateRange();
    }

    /// <summary>
    /// Samples coarser than this (m) also look one spacing around themselves: an airport smaller than a cell
    /// would otherwise touch no sample, and the coarse triangles over it stay at the surrounding terrain's
    /// height — above the runway, so a camera on the runway sees the terrain's underside as a sheet in the sky
    /// until finer tiles stream in.
    /// </summary>
    public const double CoarseFlatteningSpacing = 100;

    /// <summary>
    /// Probes the interior of every cell on a 4 × 4 pattern; where any probe is flattened, the cell's four corner
    /// samples come down to at most the lowest flattened height (only ever lowered: terrain under the pavement is
    /// not drawn). Catches anything wider than ~0.18 of a cell (0.9 km at level 4).
    /// </summary>
    private static bool LowerCellsOverFlattening(TerrainTile tile, ITerrainFlattening flattening)
    {
        var id = tile.Id;
        var heights = tile.Heights;
        bool changed = false;
        for (int j = -TerrainGrid.Border; j < TerrainGrid.Samples; j++)
        {
            for (int i = -TerrainGrid.Border; i < TerrainGrid.Samples; i++)
            {
                double lowest = double.MaxValue;
                for (int b = 0; b < 4; b++)
                {
                    double lat = (id.North - (j + (b + 0.5) / 4) * id.Spacing) * MathUtil.DegToRad;
                    for (int a = 0; a < 4; a++)
                    {
                        double lon = (id.West + (i + (a + 0.5) / 4) * id.Spacing) * MathUtil.DegToRad;
                        if (flattening.TryFlatten(lat, lon, heights[TerrainGrid.Index(i, j)], out double h))
                            lowest = Math.Min(lowest, h);
                    }
                }
                if (lowest == double.MaxValue)
                    continue;
                for (int c = 0; c < 4; c++)
                {
                    int k = TerrainGrid.Index(i + (c & 1), j + (c >> 1));
                    if (heights[k] > lowest)
                    {
                        heights[k] = (float)lowest;
                        changed = true;
                    }
                }
            }
        }
        return changed;
    }

    private void WorkerLoop()
    {
        var token = _shutdown.Token;
        while (!token.IsCancellationRequested)
        {
            TileId id;
            lock (_lock)
            {
                if (!TryDequeue(out id))
                {
                    Monitor.Wait(_lock, 100);
                    continue;
                }
                _inFlight.Add(id);
            }
            try
            {
                TerrainTile? tile = null;
                try
                {
                    tile = id.Level == MinLevel ? LoadAndPrepare(id, token) : LoadOptional(id, token);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                if (tile is null)
                    _absent.TryAdd(id, 0);
                else
                    Publish(tile);
            }
            finally
            {
                lock (_lock)
                    _inFlight.Remove(id);
            }
        }
    }

    /// <summary>Above the coarsest level, no data means "use the parent", not a placeholder.</summary>
    private TerrainTile? LoadOptional(TileId id, CancellationToken cancellation)
    {
        TerrainTile? tile;
        try
        {
            tile = _source.Load(id, cancellation);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or HttpRequestException or TimeoutException or UnauthorizedAccessException)
        {
            _log?.Invoke($"Terrain: tile {id} failed to load: {e.Message}");
            return null;
        }
        if (tile is not null && _flattening is { } flattening)
            ApplyFlattening(tile, flattening);
        return tile;
    }

    /// <summary>Most urgent live request (caller holds the lock).</summary>
    private bool TryDequeue(out TileId id)
    {
        long frame = _frame;
        while (_queue.TryDequeue(out id, out double priority))
        {
            if (!_pending.TryGetValue(id, out var pending) || pending.Priority < priority)
                continue; // superseded by a better entry, or already taken
            _pending.Remove(id);
            if (pending.Frame < frame - StaleFrames || _tiles.ContainsKey(id))
                continue;
            return true;
        }
        return false;
    }

    public void Dispose()
    {
        _shutdown.Cancel();
        lock (_lock)
            Monitor.PulseAll(_lock);
        foreach (var worker in _workers)
            worker.Join(TimeSpan.FromSeconds(2));
        _shutdown.Dispose();
        foreach (var id in _tiles.Keys)
            Evict(id);
    }
}
