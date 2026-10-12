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

/// <summary>One part of a tile's mesh on the GPU (or arriving in chunks).</summary>
internal sealed class CityGpuPart
{
    public VertexBuffer? Vertices;
    public IndexBuffer? Indices;
    public long Bytes;

    public void Dispose()
    {
        Vertices?.Dispose();
        Indices?.Dispose();
        Vertices = null;
        Indices = null;
        Bytes = 0;
    }
}

/// <summary>A city tile's mesh on the GPU (or arriving), with its placement and per-frame selection scratch.</summary>
public sealed class CityGpuTile
{
    internal CityGpuTile(TileId id) => Id = id;

    public TileId Id { get; }
    internal CityGpuPart Far { get; } = new();
    internal CityGpuPart Detail { get; } = new();
    internal CityMeshData? Pending { get; set; }
    internal CityGpuPart? Uploading { get; set; }
    internal CityGpuPart? StashedFar { get; set; }
    internal int UploadPart { get; set; }
    internal int UploadedVertices { get; set; }
    internal int UploadedIndices { get; set; }
    internal (int Start, int Triangles)[] Ranges { get; set; } = [];
    internal CityCellBounds[] Cells { get; set; } = [];
    internal Vec3d OriginEcef { get; set; }
    internal Mat3d EnuToEcef { get; set; }
    internal int TerrainGeneration { get; set; }
    internal long LastUsed { get; set; }
    internal long LastWantedDetail { get; set; }
    public bool Ready { get; internal set; }

    /// <summary>The near and mid levels are on the GPU.</summary>
    public bool HasDetail { get; internal set; }
    internal bool Building { get; set; }
    internal bool JobDetail { get; set; }

    // Per frame: rows of the tile → camera transform, the selected levels per cell (bit masks), and whether the far
    // level stands in for missing detail.
    internal Vector4 RowX, RowY, RowZ;
    internal readonly byte[] CellLevels = new byte[CityMeshBuilder.CellCount];
    internal bool FarFallback;
    internal float Distance;
}

/// <summary>
/// 3D city buildings and bridges (docs/WORLD_DATA.md §9): streams city tiles around the camera from the
/// <see cref="CityTileCache"/>, builds their meshes on a worker thread once the terrain under them is resident (the
/// buildings sit on the same surface the terrain draws and the physics rolls on), uploads them within a byte budget
/// per frame, selects a level of detail per 4 × 4 cell of each tile by distance (dithered cross-fade, see
/// <see cref="CityLodRanges"/>), culls by frustum and distance, and draws with <c>City.fx</c> in the depth pre-pass,
/// the view shadow cascades and the shaded pass. Only tiles within reach of the mid level carry the near and mid
/// meshes (the large part); the rest have the far level alone, and stand-in far blocks cover a near tile until its
/// detail arrives. Nothing on the per-frame path allocates.
/// </summary>
public sealed class CityRenderer : IDisposable
{
    /// <summary>Upload budget per frame, bytes (vertex + index data; a dense tile is a few MB, so it arrives over a few frames).</summary>
    public const int UploadBudgetBytes = 2 << 20;

    /// <summary>Tiles carry their near and mid meshes within the mid range plus this margin, m.</summary>
    public const double DetailMargin = 1_500;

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

    /// <summary>Tests: streaming and selection without a device (meshes are built and marked ready, nothing is drawn).</summary>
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

    /// <summary>GPU memory budget of the meshes, bytes (least recently used detail, then whole tiles, are released beyond it).</summary>
    public long GpuBudgetBytes { get; set; } = 256L << 20;

    /// <summary>Distance beyond which buildings use the cheaper distant shading (no shadow maps or GTAO), m.</summary>
    public float FullShadingDistance { get; set; } = 1_500;

    /// <summary>Reach of the view shadow cascades, m (LightingSettings.ShadowDistance): buildings within it cast.</summary>
    public double ShadowDistance { get; set; } = 1_500;

    /// <summary>Local clock time at the camera, hours (night window occupancy).</summary>
    public double LocalHour { get; set; } = 12;

    /// <summary>
    /// Mean luminance of the lit ground around the camera at night, cd/m² (W2's night-light field, lights-on fade
    /// included): it lights the facades from below, more strongly near the street lamps (City.fx).
    /// </summary>
    public double GroundLuminance { get; set; }

    /// <summary>Sun elevation, rad.</summary>
    public double SunElevation { get; set; } = 1;

    public GpuProfiler? Profiler { get; set; }

    // ---- Statistics (HUD, capture reports) ----
    public int DrawCalls { get; private set; }
    public int Triangles { get; private set; }
    public int ResidentMeshes => _gpu.Count;
    public long GpuBytes => _gpuBytes;
    public int TilesSelected => _selected.Count;

    /// <summary>Managed bytes the last frame's city work allocated on the main thread (selection and every pass).</summary>
    public long AllocatedBytes { get; private set; }

    /// <summary>Buildings near enough to cast into the view shadow cascades this frame (after <see cref="Prepare"/>).</summary>
    public bool CastsShadows => _ranges.Shadows && _selected.Count > 0;

    /// <summary>True when every wanted tile is resident and meshed (capture runs wait for it).</summary>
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

        // The tiles within reach (horizontal distance; the height above the city counts half, as an oblique view does).
        double reach = _ranges.Far;
        double detailReach = _ranges.Mid * (1 + CityLodRanges.FadeBand) + DetailMargin;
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
                // Distance from the camera to the tile's nearest point, m.
                double cLat = Math.Clamp(lat, id.South, id.North), cLon = Math.Clamp(lon, id.West, id.East);
                double dy = (cLat - lat) * TileId.MetresPerDegree, dx = (cLon - lon) * TileId.MetresPerDegree * Math.Cos(camera.Latitude);
                double distance = Math.Sqrt(dx * dx + dy * dy + 0.25 * height * height);
                if (distance > reach)
                    continue;
                bool wantDetail = distance < detailReach;
                _gpu.TryGetValue(id, out var gpu);
                if (gpu is null || (!gpu.Ready && !gpu.Building))
                {
                    if (WantMesh(id, distance, wantDetail, ref gpu))
                        settled = false;
                    continue;
                }
                if (!gpu.Ready)
                {
                    settled = false;
                    continue;
                }
                gpu.LastUsed = _frame;
                if (wantDetail)
                    gpu.LastWantedDetail = _frame;
                if (!gpu.Building)
                {
                    bool stale = gpu.TerrainGeneration != _terrain.Generation
                                 && !_terrain.IsCurrent(TileId.FromDegrees(_terrain.MaxLevel, id.CentreLatitude, id.CentreLongitude), gpu.TerrainGeneration);
                    if (stale || (wantDetail && !gpu.HasDetail))
                        Schedule(gpu, distance, wantDetail || gpu.HasDetail); // keep drawing what it has meanwhile
                }
                if (wantDetail && !gpu.HasDetail)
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
    private bool WantMesh(TileId id, double distance, bool detail, ref CityGpuTile? gpu)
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
        Schedule(gpu, distance, detail);
        return true;
    }

    private void Schedule(CityGpuTile gpu, double priority, bool detail)
    {
        lock (_jobLock)
        {
            if (gpu.Building)
                return;
            gpu.Building = true;
            gpu.JobDetail = detail;
            _jobs.Enqueue(gpu, priority);
        }
        _wake.Set();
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
        gpu.FarFallback = !gpu.HasDetail;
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
            int levels = _ranges.Levels(Math.Max(0, d - cell.Radius), d + cell.Radius);
            if (!gpu.HasDetail && levels != 0)
                levels = 4; // the far blocks stand in until the detail arrives
            if (levels == 0)
                continue;
            // High nibble: what casts into the view shadow cascades — the near and mid levels within the shadow distance,
            // also outside the view (a building behind the camera shades the street in front of it).
            int casters = d - cell.Radius < ShadowDistance ? (gpu.HasDetail ? levels & 3 : 4) : 0;
            bool visible = !_frustum.Outside(centre, cell.Radius);
            if (!visible && casters == 0)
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
            // Parts in order: far (0), then detail (1) when it was built.
            var part = gpu.UploadPart == 0 ? data.Far : data.Detail;
            if (part is not null && _device is not null)
            {
                if (gpu.Uploading is null)
                {
                    gpu.Uploading = new CityGpuPart
                    {
                        Vertices = part.Vertices.Length > 0 ? new VertexBuffer(_device, CityVertex.Declaration, part.Vertices.Length, BufferUsage.WriteOnly) : null,
                        Indices = part.Indices.Length > 0 ? new IndexBuffer(_device, IndexElementSize.ThirtyTwoBits, part.Indices.Length, BufferUsage.WriteOnly) : null,
                        Bytes = part.Bytes,
                    };
                }
                int vertices = Math.Min(part.Vertices.Length - gpu.UploadedVertices, Math.Max(1, budget / CityVertex.SizeInBytes));
                if (vertices > 0)
                {
                    gpu.Uploading.Vertices!.SetData(gpu.UploadedVertices * CityVertex.SizeInBytes, part.Vertices, gpu.UploadedVertices, vertices, CityVertex.SizeInBytes);
                    gpu.UploadedVertices += vertices;
                    budget -= vertices * CityVertex.SizeInBytes;
                    continue;
                }
                int indices = Math.Min(part.Indices.Length - gpu.UploadedIndices, Math.Max(1, budget / 4));
                if (indices > 0)
                {
                    gpu.Uploading.Indices!.SetData(gpu.UploadedIndices * 4, part.Indices, gpu.UploadedIndices, indices);
                    gpu.UploadedIndices += indices;
                    budget -= indices * 4;
                    continue;
                }
            }
            gpu.UploadedVertices = gpu.UploadedIndices = 0;
            if (gpu.UploadPart == 0)
            {
                gpu.UploadPart = 1;
                if (data.Detail is not null)
                {
                    gpu.StashedFar = gpu.Uploading;
                    gpu.Uploading = null;
                    continue;
                }
            }
            // Complete: swap in both parts at once (a near tile never shows a half-updated mix).
            _uploads.Dequeue();
            var farUploaded = data.Detail is null ? gpu.Uploading : gpu.StashedFar;
            var detailUploaded = data.Detail is null ? null : gpu.Uploading;
            ReplacePart(gpu.Far, farUploaded, data.Far);
            if (detailUploaded is not null || data.Detail is not null)
                ReplacePart(gpu.Detail, detailUploaded, data.Detail!);
            else
            {
                _gpuBytes -= gpu.Detail.Bytes;
                gpu.Detail.Dispose();
            }
            gpu.HasDetail = data.Detail is not null;
            gpu.Uploading = null;
            gpu.StashedFar = null;
            gpu.UploadPart = 0;
            gpu.Ranges = data.Ranges;
            gpu.Cells = data.Cells;
            gpu.OriginEcef = data.Frame.OriginEcef;
            gpu.EnuToEcef = data.Frame.EnuToEcef;
            gpu.TerrainGeneration = data.TerrainGeneration;
            gpu.Pending = null;
            gpu.Ready = true;
            lock (_jobLock)
                gpu.Building = false;
        }
    }

    private void ReplacePart(CityGpuPart target, CityGpuPart? uploaded, CityMeshPart data)
    {
        _gpuBytes -= target.Bytes;
        target.Dispose();
        if (uploaded is not null)
        {
            target.Vertices = uploaded.Vertices;
            target.Indices = uploaded.Indices;
        }
        target.Bytes = data.Bytes;
        _gpuBytes += target.Bytes;
    }

    /// <summary>Over budget: drops the detail of tiles that no longer want it, then whole tiles, least recently used first.</summary>
    private void Evict()
    {
        if (_gpuBytes <= GpuBudgetBytes)
            return;
        _evictScratch.Clear();
        foreach (var t in _gpu.Values)
        {
            if (t.HasDetail && !t.Building && t.LastWantedDetail < _frame - 1)
                _evictScratch.Add(t);
        }
        _evictScratch.Sort(static (a, b) => a.LastWantedDetail.CompareTo(b.LastWantedDetail));
        foreach (var t in _evictScratch)
        {
            if (_gpuBytes <= GpuBudgetBytes * 9 / 10)
                return;
            _gpuBytes -= t.Detail.Bytes;
            t.Detail.Dispose();
            t.HasDetail = false;
        }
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
            _gpuBytes -= t.Far.Bytes + t.Detail.Bytes;
            t.Far.Dispose();
            t.Detail.Dispose();
            _gpu.Remove(t.Id);
        }
    }

    private void WorkerLoop()
    {
        var ground = new TerrainGround(_terrain);
        while (!_stop)
        {
            CityGpuTile? job;
            bool detail;
            lock (_jobLock)
            {
                if (!_jobs.TryDequeue(out job, out _))
                    job = null;
                detail = job?.JobDetail ?? false;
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
                job.Pending = CityMeshBuilder.Build(tile, ground, generation, Exclusion, detail);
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
        DrawPass(ctx, _shaded, ctx.ViewProjection, 7, double.MaxValue);
        Profiler?.End(GpuSection.City);
    }

    /// <summary>Depth/normal pre-pass for GTAO (and the terrain's hidden-fragment test).</summary>
    public void DrawPrepass(RenderContext ctx)
    {
        Profiler?.Begin(GpuSection.CityPrepass);
        DrawPass(ctx, _prepass, ctx.ViewProjection, 7, double.MaxValue);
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
        DrawPass(ctx, _caster, pass.ViewProjection, 7, shadowDistance, casters: true);
        Profiler?.End(GpuSection.CityShadows);
        return DrawCalls > 0;
    }

    private void DrawPass(RenderContext ctx, EffectTechnique? technique, Matrix viewProjection, int levelMask, double maxDistance, bool casters = false)
    {
        int shift = casters ? 4 : 0;
        long allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
        DrawCalls = 0;
        Triangles = 0;
        if (_selected.Count == 0 || _device is null || _effect is null || _uniforms is null || technique is null)
            return;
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
            var (inStart, inEnd, outStart, outEnd) = _ranges.Band(level);
            var band = new Vector4(inStart, inEnd, outStart, outEnd);
            // Stand-in far blocks of a near tile without its detail yet: no fade-in.
            var fallbackBand = new Vector4(-2, -1, outStart, outEnd);
            bool bandIsFallback = false;
            _lodBand?.SetValue(band);
            // Far blocks stand in for missing detail even in passes that skip the far level (shadows).
            foreach (var gpu in _selected)
            {
                var part = level < 2 ? gpu.Detail : gpu.Far;
                if (part.Vertices is null || part.Indices is null)
                    continue;
                bool fallback = level == 2 && gpu.FarFallback;
                if ((levelMask & (1 << level)) == 0 && !fallback)
                    continue;
                if (maxDistance < double.MaxValue && gpu.Distance > maxDistance)
                    continue;
                if (level == 2 && fallback != bandIsFallback)
                {
                    _lodBand?.SetValue(fallback ? fallbackBand : band);
                    bandIsFallback = fallback;
                }
                bool bound = false;
                int c = 0;
                while (c < CityMeshBuilder.CellCount)
                {
                    if ((gpu.CellLevels[c] & (1 << (level + shift))) == 0 || gpu.Ranges[level * CityMeshBuilder.CellCount + c].Triangles == 0)
                    {
                        c++;
                        continue;
                    }
                    int start = gpu.Ranges[level * CityMeshBuilder.CellCount + c].Start;
                    int triangles = 0;
                    while (c < CityMeshBuilder.CellCount && (gpu.CellLevels[c] & (1 << (level + shift))) != 0)
                    {
                        triangles += gpu.Ranges[level * CityMeshBuilder.CellCount + c].Triangles;
                        c++;
                    }
                    if (triangles == 0)
                        continue;
                    if (!bound)
                    {
                        _rowX?.SetValue(gpu.RowX);
                        _rowY?.SetValue(gpu.RowY);
                        _rowZ?.SetValue(gpu.RowZ);
                        pass.Apply();
                        _device.SetVertexBuffer(part.Vertices);
                        _device.Indices = part.Indices;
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
            t.Far.Dispose();
            t.Detail.Dispose();
            t.Uploading?.Dispose();
            t.StashedFar?.Dispose();
        }
        _gpu.Clear();
        _cullBack.Dispose();
    }
}
