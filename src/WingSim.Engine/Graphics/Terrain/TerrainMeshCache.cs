using System.Collections.Concurrent;
using Microsoft.Xna.Framework.Graphics;
using WingSim.Core.Mathematics;
using WingSim.World.Terrain;

namespace WingSim.Engine.Graphics.Terrain;

/// <summary>A tile mesh on the GPU (or on its way there), with what the LOD selection needs.</summary>
public sealed class TerrainGpuTile
{
    internal TerrainGpuTile(TileId id) => Id = id;

    public TileId Id { get; }
    internal VertexBuffer? Buffer { get; set; }
    internal VertexBuffer? PendingBuffer { get; set; }
    internal TerrainMeshData? Pending { get; set; }
    internal int UploadedBytes { get; set; }

    /// <summary>True once every vertex is on the GPU.</summary>
    public bool Ready { get; internal set; }
    public Vec3d CentreEcef { get; internal set; }
    public Mat3d EcefToLocal { get; internal set; }
    public TerrainNodeBounds[] Nodes { get; internal set; } = [];
    internal int Generation { get; set; }
    internal long LastUsed { get; set; }

    // Selection scratch: one bit per quadrant (64 nodes × 4), and whether the tile is in this frame's draw list.
    internal readonly ulong[] Mask = new ulong[4];
    internal bool Selected;
}

/// <summary>
/// Streams tile meshes to the GPU: mesh jobs on a background thread (the tile and its parent must be in the
/// <see cref="TerrainTileCache"/>), uploads on the main thread within a per-frame byte budget (one tile is
/// ~3 MB, so it arrives over a few frames instead of in one hitch), vertex buffers recycled from a pool, and
/// least-recently-used meshes evicted beyond <see cref="MaxTiles"/>. Nothing on the per-frame path allocates.
/// </summary>
public sealed class TerrainMeshCache : IDisposable
{
    private readonly GraphicsDevice? _device;
    private readonly TerrainTileCache _tiles;
    private readonly Dictionary<TileId, TerrainGpuTile> _gpu = [];
    private readonly Stack<VertexBuffer> _freeBuffers = new();
    private readonly object _jobLock = new();
    private readonly PriorityQueue<TileId, double> _jobs = new();
    private readonly HashSet<TileId> _queued = [];
    private readonly ConcurrentQueue<TerrainMeshData> _built = new();
    private readonly Queue<TerrainGpuTile> _uploads = new();
    private readonly List<TerrainGpuTile> _evictScratch = [];
    private readonly Thread _worker;
    private volatile bool _stop;
    private long _frame;

    public TerrainMeshCache(GraphicsDevice device, TerrainTileCache tiles)
        : this(tiles, device)
    {
    }

    /// <summary>
    /// Tests: the streaming protocol without a device (meshes are built and "uploaded" by the budget, no buffers).
    /// </summary>
    internal TerrainMeshCache(TerrainTileCache tiles)
        : this(tiles, null)
    {
    }

    private TerrainMeshCache(TerrainTileCache tiles, GraphicsDevice? device)
    {
        _device = device;
        _tiles = tiles;
        _worker = new Thread(WorkerLoop) { IsBackground = true, Name = "Terrain meshes", Priority = ThreadPriority.BelowNormal };
        _worker.Start();
    }

    public static readonly VertexDeclaration Declaration = new(
        new VertexElement(0, VertexElementFormat.Vector3, VertexElementUsage.Position, 0),
        new VertexElement(12, VertexElementFormat.Vector3, VertexElementUsage.TextureCoordinate, 0),
        new VertexElement(24, VertexElementFormat.NormalizedShort4, VertexElementUsage.Normal, 0),
        new VertexElement(32, VertexElementFormat.HalfVector2, VertexElementUsage.TextureCoordinate, 1),
        new VertexElement(36, VertexElementFormat.NormalizedShort2, VertexElementUsage.TextureCoordinate, 2));

    /// <summary>GPU meshes kept resident (≈ 3 MB each).</summary>
    public int MaxTiles { get; set; } = 160;

    /// <summary>Vertex bytes uploaded per frame at most.</summary>
    public int UploadBudgetBytes { get; set; } = 1 << 20;

    /// <summary>Meshes resident and in flight.</summary>
    public int ResidentCount => _gpu.Count;
    public int QueuedJobs
    {
        get
        {
            lock (_jobLock)
                return _queued.Count;
        }
    }

    /// <summary>True when no mesh is being built, waiting for upload or uploading.</summary>
    public bool Idle
    {
        get
        {
            lock (_jobLock)
            {
                if (_queued.Count > 0)
                    return false;
            }
            return _built.IsEmpty && _uploads.Count == 0;
        }
    }

    /// <summary>Bytes uploaded during the last <see cref="BeginFrame"/>.</summary>
    public int LastUploadBytes { get; private set; }

    /// <summary>The ready mesh of a tile, or null; marks it used.</summary>
    public TerrainGpuTile? Get(TileId id)
    {
        if (!_gpu.TryGetValue(id, out var tile) || !tile.Ready)
            return null;
        tile.LastUsed = _frame;
        return tile;
    }

    /// <summary>
    /// Asks for a tile's mesh: loads the tile (and its parent) into the tile cache, then builds the mesh.
    /// Lower priorities first. Call every frame while the tile is wanted.
    /// </summary>
    public void Request(TileId id, double priority)
    {
        if (_gpu.TryGetValue(id, out var existing))
        {
            // A mesh still uploading counts by its own generation. Checking the generation of the mesh already on
            // the GPU instead (0 for a tile never uploaded) re-queued a build every frame while a 3 MB mesh took
            // its three 1 MB frames to upload, and each new build restarted the upload: a livelock at 1 MB/frame
            // whenever the tile cache's generation had moved (any airport load), worse at high resolutions.
            bool current = existing.Pending is { } pending
                ? _tiles.IsCurrent(id, pending.Generation)
                : existing.Ready && _tiles.IsCurrent(id, existing.Generation);
            if (current)
            {
                existing.LastUsed = _frame;
                return;
            }
        }
        bool hasParent = id.Level > _tiles.MinLevel;
        var tile = _tiles.TryGet(id);
        var parent = hasParent ? _tiles.TryGet(id.Parent) : null;
        if (tile is null)
            _tiles.Request(id, priority);
        if (hasParent && parent is null)
            _tiles.Request(id.Parent, priority - 1);
        if (tile is null || (hasParent && parent is null))
            return;
        lock (_jobLock)
        {
            if (_queued.Add(id))
                _jobs.Enqueue(id, priority);
        }
    }

    /// <summary>Main thread, once per frame: receives built meshes, uploads within the budget, evicts.</summary>
    public void BeginFrame()
    {
        _frame++;
        while (_built.TryDequeue(out var mesh))
        {
            if (!_gpu.TryGetValue(mesh.Id, out var tile))
            {
                tile = new TerrainGpuTile(mesh.Id);
                _gpu.Add(mesh.Id, tile);
            }
            if (tile.Pending is { } stale)
            {
                // Never restart an upload for a mesh that is not newer: generations only grow.
                if (stale.Generation >= mesh.Generation)
                {
                    TerrainMeshBuilder.Return(mesh);
                    continue;
                }
                TerrainMeshBuilder.Return(stale);
            }
            else
            {
                _uploads.Enqueue(tile);
            }
            tile.Pending = mesh;
            tile.UploadedBytes = 0;
            tile.LastUsed = _frame;
        }

        int budget = UploadBudgetBytes;
        LastUploadBytes = 0;
        while (budget > 0 && _uploads.Count > 0)
        {
            var tile = _uploads.Peek();
            var mesh = tile.Pending;
            if (mesh is null)
            {
                _uploads.Dequeue();
                continue;
            }
            // A rebuilt tile keeps drawing its old buffer until the new one is complete.
            int count = Math.Min(budget, TerrainMeshBuilder.VertexBytes - tile.UploadedBytes);
            if (_device is not null)
            {
                var target = tile.Ready ? (tile.PendingBuffer ??= RentBuffer()) : (tile.Buffer ??= RentBuffer());
                target.SetData(tile.UploadedBytes, mesh.Vertices, tile.UploadedBytes, count, 1);
            }
            tile.UploadedBytes += count;
            budget -= count;
            LastUploadBytes += count;
            if (tile.UploadedBytes >= TerrainMeshBuilder.VertexBytes)
            {
                if (tile.PendingBuffer is { } fresh)
                {
                    if (tile.Buffer is { } old)
                        _freeBuffers.Push(old);
                    tile.Buffer = fresh;
                    tile.PendingBuffer = null;
                }
                tile.CentreEcef = mesh.CentreEcef;
                tile.EcefToLocal = mesh.EcefToLocal;
                tile.Nodes = (TerrainNodeBounds[])mesh.Nodes.Clone();
                tile.Generation = mesh.Generation;
                tile.Ready = true;
                tile.Pending = null;
                TerrainMeshBuilder.Return(mesh);
                _uploads.Dequeue();
            }
        }
        Evict();
    }

    private VertexBuffer RentBuffer() =>
        _freeBuffers.Count > 0 ? _freeBuffers.Pop() : new VertexBuffer(_device!, Declaration, TerrainPatchLayout.VertexCount, BufferUsage.WriteOnly);

    private void Evict()
    {
        if (_gpu.Count <= MaxTiles)
            return;
        _evictScratch.Clear();
        foreach (var tile in _gpu.Values)
        {
            if (tile.Ready && tile.Pending is null && tile.LastUsed < _frame - 2 && tile.Id.Level > _tiles.MinLevel)
                _evictScratch.Add(tile);
        }
        _evictScratch.Sort(static (a, b) => a.LastUsed.CompareTo(b.LastUsed));
        int excess = _gpu.Count - MaxTiles * 9 / 10;
        for (int k = 0; k < _evictScratch.Count && k < excess; k++)
        {
            var tile = _evictScratch[k];
            if (tile.Buffer is { } buffer)
                _freeBuffers.Push(buffer);
            _gpu.Remove(tile.Id);
        }
    }

    private void WorkerLoop()
    {
        while (!_stop)
        {
            TileId id;
            lock (_jobLock)
            {
                if (!_jobs.TryDequeue(out id, out _))
                {
                    Monitor.Wait(_jobLock, 20);
                    continue;
                }
            }
            try
            {
                Build(id);
            }
            finally
            {
                lock (_jobLock)
                    _queued.Remove(id);
            }
        }
    }

    private void Build(TileId id)
    {
        // Acquire on the worker: the main thread may evict either tile meanwhile.
        var tile = _tiles.TryGet(id);
        if (tile is null || !tile.TryAcquire())
            return;
        TerrainTile? parent = null;
        try
        {
            if (id.Level > _tiles.MinLevel)
            {
                parent = _tiles.TryGet(id.Parent);
                if (parent is null || !parent.TryAcquire())
                {
                    parent = null;
                    return;
                }
            }
            _built.Enqueue(TerrainMeshBuilder.Build(tile, parent, _tiles.Generation));
        }
        finally
        {
            tile.Release();
            parent?.Release();
        }
    }

    public void Dispose()
    {
        _stop = true;
        _worker.Join(TimeSpan.FromSeconds(2));
        foreach (var tile in _gpu.Values)
        {
            tile.Buffer?.Dispose();
            tile.PendingBuffer?.Dispose();
        }
        while (_freeBuffers.Count > 0)
            _freeBuffers.Pop().Dispose();
        _gpu.Clear();
    }
}
