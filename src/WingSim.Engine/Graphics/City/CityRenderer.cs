using System.Collections.Concurrent;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;
using WingSim.Engine.Graphics.Lighting;
using WingSim.Engine.Graphics.Terrain;
using WingSim.Engine.Settings;
using WingSim.World.City;
using WingSim.World.Terrain;

namespace WingSim.Engine.Graphics.City;

/// <summary>One level of a tile's mesh on the GPU.</summary>
internal sealed class CityGpuPart
{
    public VertexBuffer? Vertices { get; set; }
    public IndexBuffer? Indices { get; set; }
    public long Bytes { get; set; }

    public void Dispose()
    {
        Vertices?.Dispose();
        Indices?.Dispose();
        Vertices = null;
        Indices = null;
    }
}

/// <summary>A city tile's mesh on the GPU (or arriving), with its placement and per-frame selection scratch.</summary>
public sealed class CityGpuTile
{
    internal CityGpuTile(TileId id) => Id = id;

    public TileId Id { get; }

    /// <summary>The levels on the GPU (bit 0 near, 1 mid, 2 far).</summary>
    public int Resident { get; internal set; }
    public bool Ready => Resident != 0;
    internal readonly CityGpuPart?[] Parts = new CityGpuPart?[CityMeshBuilder.LevelCount];
    internal CityMeshData? Pending { get; set; }
    internal readonly CityGpuPart?[] Staged = new CityGpuPart?[CityMeshBuilder.LevelCount];
    internal int UploadLevel { get; set; }
    internal int UploadedVertices { get; set; }
    internal int UploadedIndices { get; set; }
    internal (int Start, int Triangles)[] Ranges { get; set; } = [];
    internal CityCellBounds[] Cells { get; set; } = [];
    internal Vec3d OriginEcef { get; set; }
    internal Mat3d EnuToEcef { get; set; }
    internal float BaseHeight { get; set; }
    internal int TerrainGeneration { get; set; }
    internal long LastUsed { get; set; }
    internal readonly long[] LastWanted = new long[CityMeshBuilder.LevelCount];
    internal bool Building { get; set; }
    internal int JobLevels { get; set; }

    // Per frame: the tile-frame → camera rows (for culling), the translation for drawing (origin lifted by the base
    // height), the drawn levels per cell (low nibble: shaded passes, high nibble: shadow casters), and each drawn level's
    // fade bands.
    internal Vector4 RowX, RowY, RowZ, DrawW;
    internal readonly byte[] CellLevels = new byte[CityMeshBuilder.CellCount];
    internal readonly Vector4[] Bands = new Vector4[CityMeshBuilder.LevelCount];
    internal float Distance;
}

/// <summary>
/// 3D city buildings and bridges (docs/WORLD_DATA.md §9): streams city tiles around the camera from the
/// <see cref="CityTileCache"/>, builds their meshes on a worker thread once the terrain under them is resident (the
/// buildings sit on the same surface the terrain draws and the physics rolls on), uploads them within a byte budget
/// per frame, selects a level of detail per 4 × 4 cell of each tile by distance (dithered cross-fade, see
/// <see cref="CityLodRanges"/>), culls by frustum and distance, and draws with <c>City.fx</c> in the depth pre-pass,
/// the view shadow cascades and the shaded pass.
/// <para>
/// Residency follows the levels' reach: every tile in range has its far level; the mid level is built for tiles within
/// its range, the near level only around the camera (the large parts: a dense São Paulo tile's near level is ~6 MB).
/// While a level is missing the next coarser one stands in, fading in where the missing one would have. Beyond the GPU
/// budget the near, then mid levels of tiles that no longer want them are released, then whole unused tiles. Nothing on
/// the per-frame path allocates.
/// </para>
/// </summary>
public sealed class CityRenderer : IDisposable
{
    /// <summary>Upload budget per frame, bytes (vertex + index data; a dense tile is a few MB, so it arrives over a few frames).</summary>
    public const int UploadBudgetBytes = 2 << 20;

    /// <summary>A level is resident within its fade-out end plus this margin, m (arrives before it is needed).</summary>
    public const double ResidencyMargin = 700;

    private readonly GraphicsDevice? _device;
    private readonly Effect? _effect;
    private readonly SceneUniforms? _uniforms;
    private readonly CityTileCache _cities;
    private readonly TerrainTileCache _terrain;
    private readonly RenderSpace _space;
    private readonly EffectTechnique? _shaded, _prepass, _caster;
    private readonly EffectParameter? _viewProj, _rowX, _rowY, _rowZ, _lodBand, _cityLights, _cityParams, _shadowViewProj;
    private readonly Dictionary<TileId, CityGpuTile> _gpu = [];
    private readonly List<CityGpuTile> _selected = [];
    private readonly List<CityGpuTile> _evictScratch = [];
    private readonly ConcurrentQueue<CityGpuTile> _built = new();
    private readonly Queue<CityGpuTile> _uploads = new();
    private readonly object _jobLock = new();
    private readonly PriorityQueue<CityGpuTile, double> _jobs = new();
    private readonly Thread _worker;
    private readonly AutoResetEvent _wake = new(false);
    private readonly TerrainFrustum _frustum = new();
    private readonly RasterizerState _cullBack = new() { CullMode = CullMode.CullClockwiseFace, Name = "City back faces" };
    private volatile bool _stop;
    private long _frame;
    private Vec3d _cameraEcef, _cameraRender;
    private CityLodRanges _ranges;
    private long _gpuBytes;

    public CityRenderer(GraphicsDevice device, Effect cityEffect, CityTileCache cities, TerrainTileCache terrain, RenderSpace space)
        : this(cities, terrain, space, device, cityEffect)
    {
    }

    /// <summary>Tests: streaming and selection without a device (meshes are built and marked resident, nothing is drawn).</summary>
    internal CityRenderer(CityTileCache cities, TerrainTileCache terrain, RenderSpace space)
        : this(cities, terrain, space, null, null)
    {
    }

    private CityRenderer(CityTileCache cities, TerrainTileCache terrain, RenderSpace space, GraphicsDevice? device, Effect? cityEffect)
    {
        ArgumentNullException.ThrowIfNull(cities);
        ArgumentNullException.ThrowIfNull(terrain);
        ArgumentNullException.ThrowIfNull(space);
        _device = device;
        _effect = cityEffect;
        _cities = cities;
        _terrain = terrain;
        _space = space;
        if (cityEffect is not null)
        {
            _uniforms = new SceneUniforms(cityEffect);
            _shaded = cityEffect.Techniques["City"];
            _prepass = cityEffect.Techniques["CityPrepass"];
            _caster = cityEffect.Techniques["CityShadowCaster"];
            var p = cityEffect.Parameters;
            _viewProj = p["ViewProj"];
            _rowX = p["TileToCameraX"];
            _rowY = p["TileToCameraY"];
            _rowZ = p["TileToCameraZ"];
            _lodBand = p["LodBand"];
            _cityLights = p["CityLights"];
            _cityParams = p["CityParams"];
            _shadowViewProj = p["ShadowViewProj"];
        }
        _worker = new Thread(WorkerLoop) { IsBackground = true, Name = "City meshes", Priority = ThreadPriority.BelowNormal };
        _worker.Start();
    }

    /// <summary>Buildings drawn elsewhere (the airports' own), skipped when meshing; set before streaming starts.</summary>
    public ICityExclusion? Exclusion { get; set; }

    /// <summary>Detail setting (reach of the levels, shadows); Off draws nothing.</summary>
    public CityDetail Detail { get; set; } = CityDetail.High;

    /// <summary>GPU memory budget of the meshes, bytes.</summary>
    public long GpuBudgetBytes { get; set; } = 320L << 20;

    /// <summary>Distance beyond which buildings use the cheaper distant shading (no shadow maps or GTAO), m.</summary>
    public float FullShadingDistance { get; set; } = 500;

    /// <summary>Reach of the view shadow cascades, m (LightingSettings.ShadowDistance): buildings within it cast.</summary>
    public double ShadowDistance { get; set; } = 1_500;

    /// <summary>
    /// Mean luminance of the lit ground around the camera at night, cd/m² (W2's night-light field, lights-on fade
    /// included): it lights the facades from below, more strongly near the street lamps (City.fx).
    /// </summary>
    public double GroundLuminance { get; set; }

    /// <summary>Local clock time at the camera, hours (night window occupancy).</summary>
    public double LocalHour { get; set; } = 12;

    /// <summary>Sun elevation, rad.</summary>
    public double SunElevation { get; set; } = 1;

    public GpuProfiler? Profiler { get; set; }

    // ---- Statistics (HUD, capture reports) ----
    public int DrawCalls { get; private set; }
    public int Triangles { get; private set; }
    public int ResidentMeshes => _gpu.Count;
    public long GpuBytes => _gpuBytes;
    public int TilesSelected => _selected.Count;

    /// <summary>GPU bytes and tile count of one level (diagnostics; walks the resident tiles).</summary>
    public (long Bytes, int Tiles) LevelBytes(int level)
    {
        long bytes = 0;
        int tiles = 0;
        foreach (var t in _gpu.Values)
        {
            if (t.Parts[level] is { } part)
            {
                bytes += part.Bytes;
                tiles++;
            }
        }
        return (bytes, tiles);
    }

    /// <summary>Managed bytes the last frame's city work allocated on the main thread (selection and every pass).</summary>
    public long AllocatedBytes { get; private set; }

    /// <summary>Buildings near enough to cast into the view shadow cascades this frame (after <see cref="Prepare"/>).</summary>
    public bool CastsShadows => _ranges.Shadows && _selected.Count > 0;

    /// <summary>True when every wanted level of every tile in range is on the GPU (capture runs wait for it).</summary>
    public bool IsSettled { get; private set; } = true;

    /// <summary>
    /// Main thread, once per frame before any city pass: streaming (tile and mesh requests, uploads, eviction) and the
    /// level-of-detail selection for this camera.
    /// </summary>
    public void Prepare(RenderContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        long allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
        _frame++;
        _cities.BeginFrame();
        _ranges = CityLodRanges.For(Detail).Scaled(ctx.PixelAngle);
        foreach (var t in _selected)
            Array.Clear(t.CellLevels);
        _selected.Clear();
        Upload();
        if (_ranges.Far <= 0)
        {
            IsSettled = true;
            AllocatedBytes = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;
            return;
        }
        _cameraRender = ctx.CameraPosition;
        _cameraEcef = _space.Anchor.LocalToEcef(new Vec3d(_cameraRender.X, -_cameraRender.Z, _cameraRender.Y));
        var camera = Wgs84.EcefToGeodetic(_cameraEcef);
        double lat = camera.Latitude * MathUtil.RadToDeg, lon = camera.Longitude * MathUtil.RadToDeg;
        _frustum.Set(ctx.UnjitteredViewProjection.ToNumerics());

        double reach = _ranges.Far;
        double nearReach = _ranges.Near * (1 + CityLodRanges.FadeBand) + ResidencyMargin;
        double midReach = _ranges.Mid * (1 + CityLodRanges.FadeBand) + ResidencyMargin;
        double height = Math.Max(0, camera.Height);
        double dLat = reach / TileId.MetresPerDegree;
        double dLon = dLat / Math.Max(0.05, Math.Cos(camera.Latitude));
        var nw = TileId.FromDegrees(CityTiles.Level, lat + dLat, lon - dLon);
        var se = TileId.FromDegrees(CityTiles.Level, lat - dLat, lon + dLon);
        bool settled = true;
        for (int y = nw.Y; y <= se.Y; y++)
        {
            for (int x = nw.X; x <= se.X; x++)
            {
                var id = new TileId(CityTiles.Level, x, y);
                if (!id.IsValid || _cities.IsAbsent(id))
                    continue;
                // Distance from the camera to the tile's nearest point (the height above it counts half, as a slant view does), m.
                double cLat = Math.Clamp(lat, id.South, id.North), cLon = Math.Clamp(lon, id.West, id.East);
                double dy = (cLat - lat) * TileId.MetresPerDegree, dx = (cLon - lon) * TileId.MetresPerDegree * Math.Cos(camera.Latitude);
                double distance = Math.Sqrt(dx * dx + dy * dy + 0.25 * height * height);
                if (distance > reach)
                    continue;
                int want = 4 | (distance < midReach ? 2 : 0) | (distance < nearReach ? 1 : 0);
                _gpu.TryGetValue(id, out var gpu);
                if (gpu is null || (!gpu.Ready && !gpu.Building))
                {
                    if (WantMesh(id, distance, want, ref gpu))
                        settled = false;
                    continue;
                }
                if (!gpu.Ready)
                {
                    settled = false;
                    continue;
                }
                gpu.LastUsed = _frame;
                for (int level = 0; level < CityMeshBuilder.LevelCount; level++)
                {
                    if ((want & (1 << level)) != 0)
                        gpu.LastWanted[level] = _frame;
                }
                if (!gpu.Building)
                {
                    bool stale = gpu.TerrainGeneration != _terrain.Generation
                                 && !_terrain.IsCurrent(TileId.FromDegrees(_terrain.MaxLevel, id.CentreLatitude, id.CentreLongitude), gpu.TerrainGeneration);
                    if (stale || (want & ~gpu.Resident) != 0)
                        Schedule(gpu, distance, want | gpu.Resident); // keeps drawing what it has meanwhile
                }
                if ((want & ~gpu.Resident) != 0)
                    settled = false;
                gpu.Distance = (float)distance;
                Select(gpu);
            }
        }
        IsSettled = settled && _uploads.Count == 0 && _built.IsEmpty;
        Evict();
        AllocatedBytes = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;
    }

    /// <summary>Asks for a tile's data and mesh; true while something is still missing.</summary>
    private bool WantMesh(TileId id, double distance, int levels, ref CityGpuTile? gpu)
    {
        var tile = _cities.TryGet(id);
        if (tile is null)
        {
            _cities.Request(id, distance);
            return !_cities.IsAbsent(id);
        }
        if (gpu is null)
        {
            gpu = new CityGpuTile(id);
            _gpu[id] = gpu;
        }
        // The ground under the tile at the terrain's finest level must be resident before the buildings are placed.
        var terrainId = TileId.FromDegrees(_terrain.MaxLevel, id.CentreLatitude, id.CentreLongitude);
        if (!_terrain.IsResident(terrainId) && !_terrain.IsAbsent(terrainId))
        {
            _terrain.Request(terrainId, 1 + distance / 1e5);
            return true;
        }
        Schedule(gpu, distance, levels);
        return true;
    }

    private void Schedule(CityGpuTile gpu, double priority, int levels)
    {
        lock (_jobLock)
        {
            if (gpu.Building)
                return;
            gpu.Building = true;
            gpu.JobLevels = levels;
            _jobs.Enqueue(gpu, priority);
        }
        _wake.Set();
    }

    /// <summary>The resident level standing in for <paramref name="level"/> (itself, or the next coarser one on the GPU), or −1.</summary>
    private static int Substitute(int resident, int level)
    {
        for (int l = level; l < CityMeshBuilder.LevelCount; l++)
        {
            if ((resident & (1 << l)) != 0)
                return l;
        }
        return -1;
    }

    private void Select(CityGpuTile gpu)
    {
        // Tile frame (east, up, south) → render axes, translation relative to the camera, in double.
        var m = gpu.EnuToEcef;
        var east = _space.DirectionToRender(new Vec3d(m.M11, m.M21, m.M31));
        var north = _space.DirectionToRender(new Vec3d(m.M12, m.M22, m.M32));
        var up = _space.DirectionToRender(new Vec3d(m.M13, m.M23, m.M33));
        var t = _space.ToRender(gpu.OriginEcef) - _cameraRender;
        gpu.RowX = new Vector4(east.X, up.X, -north.X, (float)t.X);
        gpu.RowY = new Vector4(east.Y, up.Y, -north.Y, (float)t.Y);
        gpu.RowZ = new Vector4(east.Z, up.Z, -north.Z, (float)t.Z);
        // Drawing: packed positions are relative to the origin lifted by the base height (added in double).
        var lifted = t + new Vec3d(up.X, up.Y, up.Z) * gpu.BaseHeight;
        gpu.DrawW = new Vector4((float)lifted.X, (float)lifted.Y, (float)lifted.Z, 0);

        // Fade bands of the drawn levels: a level standing in for missing finer ones fades in where the finest of them would.
        for (int level = 0; level < CityMeshBuilder.LevelCount; level++)
        {
            var (inStart, inEnd, outStart, outEnd) = _ranges.Band(level);
            gpu.Bands[level] = new Vector4(inStart, inEnd, outStart, outEnd);
        }
        for (int level = CityMeshBuilder.LevelCount - 1; level >= 0; level--)
        {
            int drawn = Substitute(gpu.Resident, level);
            if (drawn > level)
            {
                var (inStart, inEnd, _, _) = _ranges.Band(level);
                gpu.Bands[drawn].X = inStart;
                gpu.Bands[drawn].Y = inEnd;
            }
        }

        bool any = false;
        for (int c = 0; c < CityMeshBuilder.CellCount; c++)
        {
            var cell = gpu.Cells[c];
            if (cell.Empty)
                continue;
            var centre = new Vec3d(
                gpu.RowX.X * cell.Centre.X + gpu.RowX.Y * cell.Centre.Y + gpu.RowX.Z * cell.Centre.Z + gpu.RowX.W,
                gpu.RowY.X * cell.Centre.X + gpu.RowY.Y * cell.Centre.Y + gpu.RowY.Z * cell.Centre.Z + gpu.RowY.W,
                gpu.RowZ.X * cell.Centre.X + gpu.RowZ.Y * cell.Centre.Y + gpu.RowZ.Z * cell.Centre.Z + gpu.RowZ.W);
            double d = centre.Length;
            int desired = _ranges.Levels(Math.Max(0, d - cell.Radius), d + cell.Radius);
            if (desired == 0)
                continue;
            int levels = 0;
            for (int level = 0; level < CityMeshBuilder.LevelCount; level++)
            {
                if ((desired & (1 << level)) != 0 && Substitute(gpu.Resident, level) is >= 0 and var drawn)
                    levels |= 1 << drawn;
            }
            // High nibble: what casts into the view shadow cascades — the near and mid levels within the shadow distance,
            // also outside the view (a building behind the camera shades the street in front of it).
            int casters = 0;
            if (d - cell.Radius < ShadowDistance)
            {
                for (int level = 0; level < 2; level++)
                {
                    if ((desired & (1 << level)) != 0 && Substitute(gpu.Resident, level) is >= 0 and var drawn)
                        casters |= 1 << drawn;
                }
            }
            bool visible = !_frustum.Outside(centre, cell.Radius);
            if ((!visible || levels == 0) && casters == 0)
                continue;
            gpu.CellLevels[c] = (byte)((visible ? levels : 0) | (casters << 4));
            any = true;
        }
        if (any)
            _selected.Add(gpu);
    }

    /// <summary>Uploads finished meshes within <see cref="UploadBudgetBytes"/> (always some progress per frame).</summary>
    private void Upload()
    {
        while (_built.TryDequeue(out var t))
            _uploads.Enqueue(t);
        int budget = UploadBudgetBytes;
        while (budget > 0 && _uploads.TryPeek(out var gpu))
        {
            var data = gpu.Pending!;
            if (gpu.UploadLevel < CityMeshBuilder.LevelCount)
            {
                var part = data.Parts[gpu.UploadLevel];
                if (part is null)
                {
                    gpu.UploadLevel++;
                    continue;
                }
                var staged = gpu.Staged[gpu.UploadLevel] ??= new CityGpuPart
                {
                    Vertices = _device is not null && part.Vertices.Length > 0 ? new VertexBuffer(_device, CityVertex.Declaration, part.Vertices.Length, BufferUsage.WriteOnly) : null,
                    Indices = _device is not null && part.Indices.Length > 0 ? new IndexBuffer(_device, IndexElementSize.ThirtyTwoBits, part.Indices.Length, BufferUsage.WriteOnly) : null,
                    Bytes = part.Bytes,
                };
                int vertices = Math.Min(part.Vertices.Length - gpu.UploadedVertices, Math.Max(1, budget / CityVertex.SizeInBytes));
                if (vertices > 0)
                {
                    staged.Vertices?.SetData(gpu.UploadedVertices * CityVertex.SizeInBytes, part.Vertices, gpu.UploadedVertices, vertices, CityVertex.SizeInBytes);
                    gpu.UploadedVertices += vertices;
                    budget -= vertices * CityVertex.SizeInBytes;
                    continue;
                }
                int indices = Math.Min(part.Indices.Length - gpu.UploadedIndices, Math.Max(1, budget / 4));
                if (indices > 0)
                {
                    staged.Indices?.SetData(gpu.UploadedIndices * 4, part.Indices, gpu.UploadedIndices, indices);
                    gpu.UploadedIndices += indices;
                    budget -= indices * 4;
                    continue;
                }
                gpu.UploadedVertices = gpu.UploadedIndices = 0;
                gpu.UploadLevel++;
                continue;
            }
            // Complete: swap every level at once (ranges and base height belong to this build).
            _uploads.Dequeue();
            int resident = 0;
            for (int level = 0; level < CityMeshBuilder.LevelCount; level++)
            {
                if (gpu.Parts[level] is { } old)
                {
                    _gpuBytes -= old.Bytes;
                    old.Dispose();
                }
                gpu.Parts[level] = gpu.Staged[level];
                gpu.Staged[level] = null;
                if (gpu.Parts[level] is { } part)
                {
                    _gpuBytes += part.Bytes;
                    resident |= 1 << level;
                }
            }
            gpu.Resident = resident;
            gpu.UploadLevel = 0;
            gpu.Ranges = data.Ranges;
            gpu.Cells = data.Cells;
            gpu.OriginEcef = data.Frame.OriginEcef;
            gpu.EnuToEcef = data.Frame.EnuToEcef;
            gpu.BaseHeight = data.BaseHeight;
            gpu.TerrainGeneration = data.TerrainGeneration;
            gpu.Pending = null;
            lock (_jobLock)
                gpu.Building = false;
        }
    }

    /// <summary>
    /// Over budget: releases the near, then the mid levels of tiles that stopped wanting them, then whole tiles out of range,
    /// least recently wanted first.
    /// </summary>
    private void Evict()
    {
        for (int level = 0; level < 2 && _gpuBytes > GpuBudgetBytes; level++)
        {
            _evictScratch.Clear();
            foreach (var t in _gpu.Values)
            {
                if ((t.Resident & (1 << level)) != 0 && !t.Building && t.LastWanted[level] < _frame - 1)
                    _evictScratch.Add(t);
            }
            if (level == 0)
                _evictScratch.Sort(static (a, b) => a.LastWanted[0].CompareTo(b.LastWanted[0]));
            else
                _evictScratch.Sort(static (a, b) => a.LastWanted[1].CompareTo(b.LastWanted[1]));
            foreach (var t in _evictScratch)
            {
                if (_gpuBytes <= GpuBudgetBytes * 9 / 10)
                    return;
                if (t.Parts[level] is { } part)
                {
                    _gpuBytes -= part.Bytes;
                    part.Dispose();
                    t.Parts[level] = null;
                }
                t.Resident &= ~(1 << level);
            }
        }
        if (_gpuBytes <= GpuBudgetBytes)
            return;
        _evictScratch.Clear();
        foreach (var t in _gpu.Values)
        {
            if (t.Ready && t.LastUsed < _frame - 1 && !t.Building)
                _evictScratch.Add(t);
        }
        _evictScratch.Sort(static (a, b) => a.LastUsed.CompareTo(b.LastUsed));
        foreach (var t in _evictScratch)
        {
            if (_gpuBytes <= GpuBudgetBytes * 9 / 10)
                break;
            for (int level = 0; level < CityMeshBuilder.LevelCount; level++)
            {
                if (t.Parts[level] is { } part)
                {
                    _gpuBytes -= part.Bytes;
                    part.Dispose();
                }
            }
            _gpu.Remove(t.Id);
        }
    }

    private void WorkerLoop()
    {
        var ground = new TerrainGround(_terrain);
        while (!_stop)
        {
            CityGpuTile? job;
            int levels;
            lock (_jobLock)
            {
                if (!_jobs.TryDequeue(out job, out _))
                    job = null;
                levels = job?.JobLevels ?? 0;
            }
            if (job is null)
            {
                _wake.WaitOne(100);
                continue;
            }
            var tile = _cities.TryGet(job.Id);
            if (tile is null)
            {
                lock (_jobLock)
                    job.Building = false;
                continue;
            }
            try
            {
                int generation = _terrain.Generation;
                job.Pending = CityMeshBuilder.Build(tile, ground, generation, Exclusion, levels);
                _built.Enqueue(job);
            }
            catch (Exception e) when (e is InvalidOperationException or ArgumentException or IndexOutOfRangeException)
            {
                Console.WriteLine($"City mesh {job.Id}: {e.Message}");
                lock (_jobLock)
                    job.Building = false;
            }
        }
    }

    /// <summary>The finest resident terrain under a point (the triangle surface the terrain draws), from any thread.</summary>
    private sealed class TerrainGround(TerrainTileCache cache) : ICityGround
    {
        public bool TrySample(double latitudeDeg, double longitudeDeg, out double height, out bool water)
        {
            for (int level = cache.MaxLevel; level >= cache.MinLevel; level--)
            {
                var tile = cache.TryGet(TileId.FromDegrees(level, latitudeDeg, longitudeDeg));
                if (tile is null || !tile.TryAcquire())
                    continue;
                try
                {
                    height = tile.SampleSurface(latitudeDeg, longitudeDeg, out _, out double depth);
                    water = depth > 0.25;
                    return true;
                }
                finally
                {
                    tile.Release();
                }
            }
            height = 0;
            water = false;
            return false;
        }
    }

    // ---- Passes ------------------------------------------------------------------------------------------

    /// <summary>Shaded pass (MRT colour + linear depth bound).</summary>
    public void Draw(RenderContext ctx)
    {
        Profiler?.Begin(GpuSection.City);
        DrawPass(ctx, _shaded, ctx.ViewProjection, double.MaxValue, casters: false);
        Profiler?.End(GpuSection.City);
    }

    /// <summary>Depth/normal pre-pass for GTAO (and the terrain's hidden-fragment test).</summary>
    public void DrawPrepass(RenderContext ctx)
    {
        Profiler?.Begin(GpuSection.CityPrepass);
        DrawPass(ctx, _prepass, ctx.ViewProjection, double.MaxValue, casters: false);
        Profiler?.End(GpuSection.CityPrepass);
    }

    /// <summary>
    /// The near and mid levels within the shadow distance into a view shadow cascade; false when nothing was drawn
    /// (shadows off at this detail, or no city near).
    /// </summary>
    public bool DrawShadowCasters(RenderContext ctx, in ShadowCasterPass pass, double shadowDistance)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        if (!_ranges.Shadows || _selected.Count == 0)
            return false;
        Profiler?.Begin(GpuSection.CityShadows);
        _shadowViewProj?.SetValue(pass.ViewProjection);
        DrawPass(ctx, _caster, pass.ViewProjection, shadowDistance + 2_500, casters: true);
        Profiler?.End(GpuSection.CityShadows);
        return DrawCalls > 0;
    }

    private void DrawPass(RenderContext ctx, EffectTechnique? technique, Matrix viewProjection, double maxDistance, bool casters)
    {
        long allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
        DrawCalls = 0;
        Triangles = 0;
        if (_selected.Count == 0 || _device is null || _effect is null || _uniforms is null || technique is null)
            return;
        int shift = casters ? 4 : 0;
        _uniforms.Apply(ctx);
        _viewProj?.SetValue(viewProjection);
        _cityParams?.SetValue(new Vector4(ctx.Time * 60 % 64, FullShadingDistance, (float)GroundLuminance, 0));
        _cityLights?.SetValue(NightWindows.Uniform(LocalHour, SunElevation));
        _device.BlendState = BlendState.Opaque;
        _device.DepthStencilState = DepthStencilState.Default;
        _device.RasterizerState = _cullBack;
        _effect.CurrentTechnique = technique;
        var pass = technique.Passes[0];
        for (int level = 0; level < CityMeshBuilder.LevelCount; level++)
        {
            int bit = 1 << (level + shift);
            foreach (var gpu in _selected)
            {
                if (gpu.Parts[level] is not { Vertices: { } vb, Indices: { } ib } || gpu.Distance > maxDistance)
                    continue;
                bool bound = false;
                int c = 0;
                while (c < CityMeshBuilder.CellCount)
                {
                    if ((gpu.CellLevels[c] & bit) == 0 || gpu.Ranges[level * CityMeshBuilder.CellCount + c].Triangles == 0)
                    {
                        c++;
                        continue;
                    }
                    int start = gpu.Ranges[level * CityMeshBuilder.CellCount + c].Start;
                    int triangles = 0;
                    while (c < CityMeshBuilder.CellCount && (gpu.CellLevels[c] & bit) != 0)
                    {
                        triangles += gpu.Ranges[level * CityMeshBuilder.CellCount + c].Triangles;
                        c++;
                    }
                    if (triangles == 0)
                        continue;
                    if (!bound)
                    {
                        _rowX?.SetValue(new Vector4(gpu.RowX.X, gpu.RowX.Y, gpu.RowX.Z, gpu.DrawW.X));
                        _rowY?.SetValue(new Vector4(gpu.RowY.X, gpu.RowY.Y, gpu.RowY.Z, gpu.DrawW.Y));
                        _rowZ?.SetValue(new Vector4(gpu.RowZ.X, gpu.RowZ.Y, gpu.RowZ.Z, gpu.DrawW.Z));
                        _lodBand?.SetValue(gpu.Bands[level]);
                        pass.Apply();
                        _device.SetVertexBuffer(vb);
                        _device.Indices = ib;
                        bound = true;
                    }
                    _device.DrawIndexedPrimitives(PrimitiveType.TriangleList, 0, start, triangles);
                    DrawCalls++;
                    Triangles += triangles;
                }
            }
        }
        _device.RasterizerState = RasterizerState.CullCounterClockwise;
        AllocatedBytes += GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;
    }

    public void Dispose()
    {
        _stop = true;
        _wake.Set();
        _worker.Join(1000);
        _wake.Dispose();
        foreach (var t in _gpu.Values)
        {
            for (int level = 0; level < CityMeshBuilder.LevelCount; level++)
            {
                t.Parts[level]?.Dispose();
                t.Staged[level]?.Dispose();
            }
        }
        _gpu.Clear();
        _cullBack.Dispose();
    }
}
