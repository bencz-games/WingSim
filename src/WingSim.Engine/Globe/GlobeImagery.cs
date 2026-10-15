using System.Buffers.Binary;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using StbImageSharp;
using WingSim.Engine.Graphics.Terrain;
using WingSim.World.Terrain;
using WingSim.World.Terrain.Layers;

namespace WingSim.Engine.Globe;

/// <summary>
/// The globe's imagery: the base map of the whole Earth as two level-0 textures (the western and eastern hemispheres,
/// 2048² each, ≈ 10 km a texel), always resident, and the scenery's imagery tiles (<c>data/world/imagery</c>: the Blue
/// Marble base map at levels 4–6 everywhere, Sentinel-2 to level 11 where baked) streamed in by view.
/// <para>
/// The level-0 base map is built once from the 512 level-4 tiles (decoded, box-filtered in linear light to 128² each,
/// BC1-compressed with mips) on a worker and cached in <c>data/cache/globe</c>; later launches read the 5.6 MB cache.
/// Streamed tiles follow the terrain layers' scheme (<see cref="TerrainLayerTextures"/>): two workers decode JPEG and
/// compress BC1, the main thread uploads within a byte budget per frame, the least recently used tiles beyond
/// <see cref="MaxTiles"/> are evicted and their textures recycled, missing files are remembered, and a request not renewed
/// for 30 frames is dropped (the view moved on). <see cref="TryGet"/> binds the finest resident ancestor meanwhile.
/// Nothing on the per-frame path allocates once the tiles in view are resident.
/// </para>
/// </summary>
public sealed class GlobeImagery : IDisposable
{
    /// <summary>Texels per side of each level-0 base map texture.</summary>
    public const int BaseMapSize = 2048;

    /// <summary>Coarsest streamed level (the base map's own tiles).</summary>
    public const int MinStreamedLevel = 4;

    /// <summary>Finest imagery level.</summary>
    public const int MaxLevel = 11;

    private const int CacheMagic = 0x4D425357; // "WSBM"
    private const int CacheVersion = 1;
    private const int StaleFrames = 30;

    private sealed class Entry
    {
        public Texture2D? Texture;
        public long LastUsed;
    }

    private sealed class Prepared
    {
        public TileId Id;
        public int Size;
        public byte[][] Levels = [];
    }

    private readonly GraphicsDevice _device;
    private readonly string _sceneryDirectory;
    private readonly string _cacheDirectory;
    private readonly Action<string>? _log;
    private readonly Dictionary<TileId, Entry> _resident = [];
    private readonly HashSet<TileId> _absent = [];
    private readonly Dictionary<TileId, long> _queued = [];
    private readonly PriorityQueue<TileId, double> _jobs = new();
    private readonly System.Collections.Concurrent.ConcurrentQueue<Prepared> _prepared = new();
    private readonly System.Collections.Concurrent.ConcurrentQueue<TileId> _missing = new();
    private readonly Queue<Prepared> _uploads = new();
    private readonly Stack<Texture2D> _free = new();
    private readonly Stack<Entry> _freeEntries = new();
    private readonly List<TileId> _evictIds = new(256);
    private long[] _evictKeys = new long[256];
    private readonly object _jobLock = new();
    private readonly Thread[] _workers;
    private readonly Texture2D _fallback;
    private readonly bool _dxt;
    private volatile bool _stop;
    private long _frame;
    private int _uploadBytes;

    /// <param name="device">Graphics device.</param>
    /// <param name="sceneryDirectory">The generated scenery (<c>data/world</c>, holding <c>imagery/</c>).</param>
    /// <param name="cacheDirectory">Where the level-0 base map is cached (<c>data/cache/globe</c>).</param>
    /// <param name="log">Diagnostics.</param>
    public GlobeImagery(GraphicsDevice device, string sceneryDirectory, string cacheDirectory, Action<string>? log = null)
    {
        _device = device ?? throw new ArgumentNullException(nameof(device));
        _sceneryDirectory = sceneryDirectory ?? throw new ArgumentNullException(nameof(sceneryDirectory));
        _cacheDirectory = cacheDirectory ?? throw new ArgumentNullException(nameof(cacheDirectory));
        _log = log;
        _dxt = SupportsDxt(device);
        // Until the base map arrives: the mean colour of the open ocean in the Blue Marble (sRGB).
        _fallback = new Texture2D(device, 1, 1, false, SurfaceFormat.Color);
        _fallback.SetData([new Color(12, 26, 52, 255)]);
        _workers = new Thread[2];
        for (int i = 0; i < _workers.Length; i++)
        {
            _workers[i] = new Thread(WorkerLoop) { IsBackground = true, Name = $"Globe imagery {i}", Priority = ThreadPriority.BelowNormal };
            _workers[i].Start();
        }
        // The base map first: both hemispheres in one job (they share the 512 source tiles' pass).
        lock (_jobLock)
        {
            _queued[new TileId(0, 0, 0)] = long.MaxValue;
            _queued[new TileId(0, 1, 0)] = long.MaxValue;
            _jobs.Enqueue(new TileId(0, 0, 0), -1);
            Monitor.Pulse(_jobLock);
        }
    }

    /// <summary>Most streamed tiles kept on the GPU (BC1 1024² with mips: 0.7 MB each).</summary>
    public int MaxTiles { get; set; } = 120;

    /// <summary>Bytes uploaded per frame at most.</summary>
    public int UploadBudgetBytes { get; set; } = 3 << 20;

    /// <summary>The base map is on the GPU.</summary>
    public bool BaseMapReady => _resident.ContainsKey(new TileId(0, 0, 0)) && _resident.ContainsKey(new TileId(0, 1, 0));

    /// <summary>Nothing requested is loading or waiting for upload.</summary>
    public bool Idle
    {
        get
        {
            lock (_jobLock)
                return _queued.Count == 0 && _uploads.Count == 0 && _prepared.IsEmpty;
        }
    }

    /// <summary>Streamed tiles resident.</summary>
    public int TileCount => _resident.Count;

    /// <summary>Main thread, once per frame: arrivals, uploads within the budget, eviction.</summary>
    public void BeginFrame()
    {
        Interlocked.Increment(ref _frame);
        while (_missing.TryDequeue(out var miss))
        {
            _absent.Add(miss);
            lock (_jobLock)
                _queued.Remove(miss);
        }
        while (_prepared.TryDequeue(out var p))
            _uploads.Enqueue(p);
        _uploadBytes = 0;
        while (_uploads.Count > 0 && _uploadBytes < UploadBudgetBytes)
            Upload(_uploads.Dequeue());
        Evict();
    }

    /// <summary>
    /// The texture to draw <paramref name="tile"/> with: its own imagery or its finest resident ancestor (the level-0 base
    /// map at worst), and the transform from the tile's uv to the texture's (scale u, scale v, offset u, offset v). Asks for
    /// the tile's own imagery and the levels between when they are missing. False only before the base map exists (the
    /// texture is then a flat ocean colour).
    /// </summary>
    public bool TryGet(TileId tile, out Texture2D texture, out Vector4 transform)
    {
        long frame = Interlocked.Read(ref _frame);
        for (var id = tile; ; id = id.Parent)
        {
            if (_resident.TryGetValue(id, out var entry) && entry.Texture is { } t)
            {
                entry.LastUsed = frame;
                for (var want = tile; want.Level > id.Level && want.Level >= MinStreamedLevel; want = want.Parent)
                {
                    if (!_absent.Contains(want))
                        Request(want, frame);
                }
                var (s, u, v) = TerrainLayers.UvToAncestor(tile, id);
                texture = t;
                transform = new Vector4(s, s, u, v);
                return true;
            }
            if (id.Level == 0)
                break;
        }
        texture = _fallback;
        transform = new Vector4(0, 0, 0.5f, 0.5f);
        return false;
    }

    private void Request(TileId id, long frame)
    {
        lock (_jobLock)
        {
            if (_queued.TryGetValue(id, out long last))
            {
                if (last != long.MaxValue)
                    _queued[id] = frame; // renewed: still wanted
                return;
            }
            _queued[id] = frame;
            _jobs.Enqueue(id, id.Level);
            Monitor.Pulse(_jobLock);
        }
    }

    private void Upload(Prepared p)
    {
        int size = p.Size;
        var format = _dxt ? SurfaceFormat.Dxt1 : SurfaceFormat.Color;
        Texture2D texture;
        if (size == TerrainLayers.ImagerySize && _free.Count > 0)
            texture = _free.Pop();
        else
            texture = new Texture2D(_device, size, size, true, format);
        int levels = Math.Min(texture.LevelCount, p.Levels.Length);
        for (int l = 0; l < levels; l++)
        {
            texture.SetData(l, null, p.Levels[l], 0, p.Levels[l].Length);
            _uploadBytes += p.Levels[l].Length;
        }
        if (!_resident.TryGetValue(p.Id, out var entry))
        {
            entry = _freeEntries.Count > 0 ? _freeEntries.Pop() : new Entry();
            _resident.Add(p.Id, entry);
        }
        else if (entry.Texture is { } old)
        {
            Recycle(old);
        }
        entry.Texture = texture;
        entry.LastUsed = Interlocked.Read(ref _frame);
        lock (_jobLock)
            _queued.Remove(p.Id);
    }

    private void Recycle(Texture2D texture)
    {
        if (texture.Width == TerrainLayers.ImagerySize)
            _free.Push(texture);
        else
            texture.Dispose();
    }

    private void Evict()
    {
        int streamed = _resident.Count - 2;
        if (streamed <= MaxTiles)
            return;
        long frame = Interlocked.Read(ref _frame);
        // Least recently used first: packed (last use, index) keys sorted as plain longs, which allocates nothing.
        _evictIds.Clear();
        if (_evictKeys.Length < _resident.Count)
            _evictKeys = new long[_resident.Count * 2]; // only when MaxTiles is raised
        foreach (var (id, entry) in _resident)
        {
            if (id.Level >= MinStreamedLevel && entry.LastUsed < frame - 2)
            {
                _evictKeys[_evictIds.Count] = (entry.LastUsed << 16) | (uint)_evictIds.Count;
                _evictIds.Add(id);
            }
        }
        var keys = _evictKeys.AsSpan(0, _evictIds.Count);
        keys.Sort();
        int excess = streamed - MaxTiles * 9 / 10;
        for (int k = 0; k < keys.Length && k < excess; k++)
        {
            var id = _evictIds[(int)(keys[k] & 0xFFFF)];
            var entry = _resident[id];
            if (entry.Texture is { } texture)
                Recycle(texture);
            entry.Texture = null;
            _resident.Remove(id);
            _freeEntries.Push(entry);
        }
    }

    // ---- Workers ----------------------------------------------------------------------------------------------------

    private void WorkerLoop()
    {
        while (!_stop)
        {
            TileId id;
            lock (_jobLock)
            {
                if (!_jobs.TryDequeue(out id, out _))
                {
                    Monitor.Wait(_jobLock, 50);
                    continue;
                }
                // Dropped when the view stopped asking for it.
                if (_queued.TryGetValue(id, out long asked) && asked != long.MaxValue && Interlocked.Read(ref _frame) - asked > StaleFrames)
                {
                    _queued.Remove(id);
                    continue;
                }
            }
            try
            {
                if (id.Level == 0)
                {
                    var maps = BaseMap();
                    foreach (var p in maps)
                        _prepared.Enqueue(p);
                    if (maps.Length == 0)
                    {
                        _missing.Enqueue(new TileId(0, 0, 0));
                        _missing.Enqueue(new TileId(0, 1, 0));
                    }
                    continue;
                }
                var prepared = PrepareTile(id);
                if (prepared is null)
                    _missing.Enqueue(id);
                else
                    _prepared.Enqueue(prepared);
            }
            catch (Exception e) when (e is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException or ArgumentException)
            {
                _log?.Invoke($"Globe imagery: {id} failed: {e.Message}");
                _missing.Enqueue(id);
            }
        }
    }

    private Prepared? PrepareTile(TileId id)
    {
        string path = TerrainLayers.ImageryPath(_sceneryDirectory, id);
        if (!File.Exists(path))
            return null;
        var image = ImageResult.FromMemory(File.ReadAllBytes(path), ColorComponents.RedGreenBlueAlpha);
        if (image.Width != TerrainLayers.ImagerySize || image.Height != TerrainLayers.ImagerySize)
            throw new InvalidDataException($"Imagery tile {id} is {image.Width}×{image.Height}.");
        return new Prepared { Id = id, Size = image.Width, Levels = MipChain(image.Data, image.Width) };
    }

    private byte[][] MipChain(byte[] rgba, int size)
    {
        int levels = TextureCompression.MipCount(size);
        var output = new byte[levels][];
        for (int l = 0; l < levels; l++)
        {
            output[l] = _dxt ? TextureCompression.CompressBc1(rgba, size) : rgba;
            if (size > 1)
            {
                rgba = TextureCompression.Downsample(rgba, size);
                size /= 2;
            }
        }
        return output;
    }

    // ---- The level-0 base map -----------------------------------------------------------------------------------------

    private string CachePath(int hemisphere) => Path.Combine(_cacheDirectory, $"basemap-L0-{hemisphere}-{(_dxt ? "bc1" : "rgba")}.bin");

    /// <summary>Both hemispheres of the base map: from the cache, else built from the level-4 imagery tiles (and cached).</summary>
    private Prepared[] BaseMap()
    {
        var cached = new Prepared?[2];
        for (int h = 0; h < 2; h++)
            cached[h] = ReadCache(h);
        if (cached[0] is not null && cached[1] is not null)
            return [cached[0]!, cached[1]!];
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var built = BuildBaseMap();
        if (built is null)
        {
            _log?.Invoke("Globe: no level-4 imagery under data/world/imagery; the globe shows a plain ocean.");
            return [];
        }
        for (int h = 0; h < 2; h++)
            WriteCache(h, built[h]);
        _log?.Invoke(FormattableString.Invariant($"Globe: base map built from the level-4 imagery in {watch.Elapsed.TotalSeconds:0.0} s, cached in {_cacheDirectory}"));
        return built;
    }

    private Prepared[]? BuildBaseMap()
    {
        const int level = 4, sub = TerrainLayers.ImagerySize * 16 / BaseMapSize; // 16 tiles of 1024 px across 2048 px: 8 × 8 boxes
        int perTile = TerrainLayers.ImagerySize / sub;
        if (!File.Exists(TerrainLayers.ImageryPath(_sceneryDirectory, new TileId(level, 0, 0))))
            return null;
        // Linear light for the box filter: the tiles hold linear albedo encoded in sRGB.
        Span<float> toLinear = stackalloc float[256];
        for (int i = 0; i < 256; i++)
        {
            double c = i / 255.0;
            toLinear[i] = (float)(c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4));
        }
        var result = new Prepared[2];
        for (int h = 0; h < 2; h++)
        {
            var rgba = new byte[BaseMapSize * BaseMapSize * 4];
            for (int ty = 0; ty < 16; ty++)
            {
                for (int tx = 0; tx < 16; tx++)
                {
                    if (_stop)
                        return null;
                    var id = new TileId(level, h * 16 + tx, ty);
                    string path = TerrainLayers.ImageryPath(_sceneryDirectory, id);
                    if (!File.Exists(path))
                        continue;
                    var image = ImageResult.FromMemory(File.ReadAllBytes(path), ColorComponents.RedGreenBlueAlpha);
                    if (image.Width != TerrainLayers.ImagerySize || image.Height != TerrainLayers.ImagerySize)
                        continue;
                    var src = image.Data;
                    for (int y = 0; y < perTile; y++)
                    {
                        for (int x = 0; x < perTile; x++)
                        {
                            float r = 0, g = 0, b = 0;
                            for (int sy = 0; sy < sub; sy++)
                            {
                                int row = ((y * sub + sy) * TerrainLayers.ImagerySize + x * sub) * 4;
                                for (int sx = 0; sx < sub; sx++)
                                {
                                    int s = row + sx * 4;
                                    r += toLinear[src[s]];
                                    g += toLinear[src[s + 1]];
                                    b += toLinear[src[s + 2]];
                                }
                            }
                            float n = 1f / (sub * sub);
                            int d = ((ty * perTile + y) * BaseMapSize + tx * perTile + x) * 4;
                            rgba[d] = Encode(r * n);
                            rgba[d + 1] = Encode(g * n);
                            rgba[d + 2] = Encode(b * n);
                            rgba[d + 3] = 255;
                        }
                    }
                }
            }
            result[h] = new Prepared { Id = new TileId(0, h, 0), Size = BaseMapSize, Levels = MipChain(rgba, BaseMapSize) };
        }
        return result;
    }

    private static byte Encode(float linear)
    {
        double c = linear <= 0.0031308 ? linear * 12.92 : 1.055 * Math.Pow(linear, 1 / 2.4) - 0.055;
        return (byte)Math.Clamp((int)Math.Round(c * 255), 0, 255);
    }

    private Prepared? ReadCache(int hemisphere)
    {
        string path = CachePath(hemisphere);
        if (!File.Exists(path))
            return null;
        try
        {
            var bytes = File.ReadAllBytes(path);
            var span = bytes.AsSpan();
            if (span.Length < 16 || BinaryPrimitives.ReadInt32LittleEndian(span) != CacheMagic || BinaryPrimitives.ReadInt32LittleEndian(span[4..]) != CacheVersion)
                return null;
            int size = BinaryPrimitives.ReadInt32LittleEndian(span[8..]);
            int levels = BinaryPrimitives.ReadInt32LittleEndian(span[12..]);
            if (size != BaseMapSize || levels != TextureCompression.MipCount(size))
                return null;
            var output = new byte[levels][];
            int offset = 16;
            int s = size;
            for (int l = 0; l < levels; l++)
            {
                int length = _dxt ? TextureCompression.Bc1Size(s) : s * s * 4;
                if (offset + length > span.Length)
                    return null;
                output[l] = span.Slice(offset, length).ToArray();
                offset += length;
                s = Math.Max(1, s / 2);
            }
            return new Prepared { Id = new TileId(0, hemisphere, 0), Size = size, Levels = output };
        }
        catch (IOException e)
        {
            _log?.Invoke($"Globe: base map cache unreadable ({e.Message}); rebuilding.");
            return null;
        }
    }

    private void WriteCache(int hemisphere, Prepared p)
    {
        try
        {
            Directory.CreateDirectory(_cacheDirectory);
            using var stream = new MemoryStream();
            Span<byte> header = stackalloc byte[16];
            BinaryPrimitives.WriteInt32LittleEndian(header, CacheMagic);
            BinaryPrimitives.WriteInt32LittleEndian(header[4..], CacheVersion);
            BinaryPrimitives.WriteInt32LittleEndian(header[8..], p.Size);
            BinaryPrimitives.WriteInt32LittleEndian(header[12..], p.Levels.Length);
            stream.Write(header);
            foreach (var level in p.Levels)
                stream.Write(level);
            TerrainLayers.WriteAtomic(CachePath(hemisphere), stream.ToArray());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _log?.Invoke($"Globe: base map not cached ({e.Message}).");
        }
    }

    private static bool SupportsDxt(GraphicsDevice device)
    {
        try
        {
            using var probe = new Texture2D(device, 4, 4, false, SurfaceFormat.Dxt1);
            probe.SetData(new byte[8]);
            return true;
        }
        catch (NotSupportedException)
        {
            return false;
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _stop = true;
        lock (_jobLock)
            Monitor.PulseAll(_jobLock);
        foreach (var worker in _workers)
            worker.Join(TimeSpan.FromSeconds(2));
        foreach (var entry in _resident.Values)
            entry.Texture?.Dispose();
        _resident.Clear();
        while (_free.Count > 0)
            _free.Pop().Dispose();
        _fallback.Dispose();
    }
}
