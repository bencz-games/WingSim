using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;
using WingSim.Engine.Graphics.Airport;
using WingSim.World.Airports;
using WingSim.World.Terrain;

namespace WingSim.Engine.Graphics.Terrain;

/// <summary>
/// The whole globe's terrain (<c>Terrain.fx</c>): streamed tiles of real elevation drawn with CDLOD
/// (<see cref="TerrainLod"/>) through the HDR pipeline (<c>ShadeSurface</c>: shadows, IBL, GTAO, local lights,
/// aerial perspective), plus a basic ocean at sea level.
/// <para>
/// Per frame (<see cref="Prepare"/>): the tile and mesh caches advance, and the selection walks the
/// quadtree from the coarsest level's tiles (horizon and frustum culled) down to the nodes whose sample
/// spacing projects to about <see cref="TerrainLod.PixelsPerCell"/> pixels, requesting finer tiles where it
/// would like to go deeper and drawing the finest resident level meanwhile. The selection is kept for the
/// depth pre-pass and the shaded pass. A tile's draw calls are its runs of consecutive selected quadrants
/// (Morton order makes a whole node, or a whole tile, one call).
/// </para>
/// <para>
/// Precision: vertices are floats in their tile's frame; the tile → camera transform is composed in double
/// each frame (rotation into the render frame, translation relative to the camera), so the render anchor can
/// move freely (re-anchoring) and nothing jitters near the camera.
/// </para>
/// </summary>
public sealed class GlobeTerrainRenderer : IDisposable
{
    private const double DetailWrap = 16_384, MacroWrap = 262_144;
    private const double MercatorRadius = Wgs84.SemiMajorAxis;

    /// <summary>
    /// Palette slots 9–14 of TerrainMaterial.fxh (linear albedo): weathered rock (granite/gneiss and andesite
    /// screes, ~0.1), old snow (~0.8), the diffuse body of deep sea water (~0.01, blue-green) and of
    /// shallow water over sand (seabed attenuated by a few metres of water); 13–14 are the mean colours of the
    /// grass detail textures (the material divides by them so near and far agree; texture, not uniforms, to
    /// spare ps_3_0 constant registers).
    /// </summary>
    public static readonly Vector3[] ExtraPalette =
    [
        new(0.110f, 0.100f, 0.088f), // 9 rock
        new(0.780f, 0.800f, 0.830f), // 10 snow
        new(0.004f, 0.011f, 0.016f), // 11 deep water body
        new(0.060f, 0.085f, 0.070f), // 12 shallow water over sand
        new(0.0748f, 0.0945f, 0.0204f), // 13 mean of grass_albedo (tools/textures/prepare_ground_textures.py)
        new(0.1216f, 0.1134f, 0.0423f), // 14 mean of grassdirt_albedo
    ];

    private readonly GraphicsDevice _device;
    private readonly Effect _effect;
    private readonly SceneUniforms _uniforms;
    private readonly TerrainTileCache _tiles;
    private readonly TerrainMeshCache _meshes;
    private readonly RenderSpace _space;
    private readonly IndexBuffer _indices;
    private readonly Texture2D _noise;
    // The palette carries per-frame parameters, so it is a ring: SetData on a texture that frames still in flight
    // sample stalls the main thread until the GPU catches up (~7 ms on the GTX 1050 Ti).
    private readonly Texture2D[] _palettes = new Texture2D[3];
    private int _paletteIndex;
    private EffectParameter? _paletteParameter;
    private readonly Texture2D _noAirportMap;
    private readonly EffectTechnique _shaded, _prepass;
    private readonly EffectTechnique? _layered;
    private readonly EffectTechnique? _layeredDebug;
    private readonly EffectTechnique? _layeredNight;
    private readonly EffectTechnique? _layeredFar;
    private readonly EffectTechnique? _layeredMid;
    private readonly EffectTechnique? _layeredUnlit;

    /// <summary>
    /// Nodes wholly beyond this distance (m) draw with the mid variant by day: the distant lighting model and the
    /// 40 m photo detail, without the 3.2 m detail and magnified-imagery tint (zero beyond ~450 m) or the full
    /// lighting (the distant model already beyond 1.5 × the full-shading distance: 900 m of view depth, which is
    /// at most 1150 m of distance within the frustum's corners).
    /// </summary>
    public double MidShadingDistance { get; set; } = 1_150;

    /// <summary>
    /// Nodes wholly beyond this distance (m) draw with the far variant of the layered shader by day: imagery, class
    /// material, water and the distant lighting model. Every near term (3.2 m and 40 m photo detail, mown grass,
    /// magnified-imagery tint) is zero beyond ~3.5 km and the full lighting gives way to the distant model beyond
    /// 1.5 × the full-shading distance, so the image does not change; the shorter shader runs with more pixels in
    /// flight (its registers, not its branches, set the cost: a branch daylight never takes still costs).
    /// </summary>
    public double FarShadingDistance { get; set; } = 4_000;
    private readonly Vector4[] _paletteData = new Vector4[ITerrainMaterialLayers.PaletteTexels];
    private readonly Vector4[] _paletteUploaded = new Vector4[ITerrainMaterialLayers.PaletteTexels];
    private readonly EffectParameter? _viewProj, _pixelAngle, _tileToCameraX, _tileToCameraY, _tileToCameraZ, _morphRange, _patternOrigin, _patternExtent,
        _mapPlacement, _mapAxes, _mapTexture, _runwayAxis, _terrainParams;
    // SM 6.0 library (Vulkan): one TileToCamera matrix, the unpacked scalars, and the palette and the layer parameters as
    // constant arrays instead of the palette texture. The DesktopGL shader has the packed forms; each build finds its own.
    private readonly EffectParameter? _tileToCamera, _cameraAltitude, _curvature, _snowCover, _landPalette, _layerParams;
    private readonly Vector4[] _landPaletteData = new Vector4[ITerrainMaterialLayers.FirstParameter];
    private readonly Vector4[] _layerParamData = new Vector4[ITerrainMaterialLayers.PaletteTexels - ITerrainMaterialLayers.FirstParameter];
    private readonly TerrainLod _lod = new();
    private readonly TerrainFrustum _frustum = new();
    private readonly List<TerrainGpuTile> _selected = [];
    private readonly (Vec3d Centre, double Radius, Vec3d Horizon)[] _roots;
    private readonly int _rootColumns;

    // Ground map of the nearest fully loaded airport (W3): grounds, verges, strips, unpaved runways, and
    // the pavement mask under which the terrain is dropped.
    private AirportGpu? _airport;

    private Vec3d _cameraEcef, _cameraScaled, _cameraRender;
    private readonly (Vec3d Position, double Reach)[] _lightReach = new (Vec3d, double)[Lights.LocalLightBudget.MaxLights];
    private readonly (System.Numerics.Vector3 Axis, float CosCutoff)[] _lightCone = new (System.Numerics.Vector3, float)[Lights.LocalLightBudget.MaxLights];
    private readonly EffectParameter? _localLightCount, _lightReachParameter;

    /// <summary>Curvature drop per squared horizontal distance, 1 / (2 R), 1/m (Terrain.fx TerrainParams.y).</summary>
    private const float Curvature = (float)(0.5 / 6_371_000.0);
    private int _lightCount;
    private long _cpuTicks, _allocated;

    /// <summary>Managed bytes the last frame's terrain work allocated on the main thread (0 when nothing streamed in).</summary>
    public long AllocatedBytes { get; private set; }

    /// <summary>Main-thread time of the last frame's terrain work (streaming housekeeping, selection, both passes' submission), ms.</summary>
    public double CpuMilliseconds { get; private set; }
    private int _maxLevel, _wanted;
    private bool _prepared;

    /// <summary>
    /// True when the last selection wanted no tile it did not have and nothing is loading, building or
    /// uploading (capture runs wait for it).
    /// </summary>
    public bool IsSettled => _wanted == 0 && _meshes.Idle && _tiles.PendingCount == 0 && (Layers?.Idle ?? true);

    /// <summary>Tiles the last selection wanted but did not have yet.</summary>
    public int Wanted => _wanted;

    /// <param name="device">Graphics device.</param>
    /// <param name="terrainEffect">Compiled Terrain.fx.</param>
    /// <param name="loadTexture">Loads a texture by name relative to Content/Textures/Ground.</param>
    /// <param name="tiles">The shared tile cache (also used by the physics).</param>
    /// <param name="space">Render space (its anchor may move).</param>
    public GlobeTerrainRenderer(GraphicsDevice device, Effect terrainEffect, Func<string, Texture2D> loadTexture,
        TerrainTileCache tiles, RenderSpace space)
    {
        ArgumentNullException.ThrowIfNull(terrainEffect);
        ArgumentNullException.ThrowIfNull(tiles);
        _device = device;
        _effect = terrainEffect;
        _tiles = tiles;
        _space = space;
        _meshes = new TerrainMeshCache(device, tiles);
        _uniforms = new SceneUniforms(terrainEffect);
        _shaded = terrainEffect.Techniques["GlobeTerrain"];
        _prepass = terrainEffect.Techniques["GlobeTerrainPrepass"];
        _layered = terrainEffect.Techniques["GlobeTerrainLayered"];
        _layeredDebug = terrainEffect.Techniques["GlobeTerrainLayeredDebug"]; // the same shader with the layer debug views
        _layeredNight = terrainEffect.Techniques["GlobeTerrainLayeredNight"]; // with the street lights (the day shader has none)
        _layeredFar = terrainEffect.Techniques["GlobeTerrainLayeredFar"];     // far nodes by day
        _layeredMid = terrainEffect.Techniques["GlobeTerrainLayeredMid"];     // mid-distance nodes by day
        _layeredUnlit = terrainEffect.Techniques["GlobeTerrainLayeredUnlit"]; // near nodes out of every lamp's reach
        var p = terrainEffect.Parameters;
        _viewProj = p["ViewProj"];
        _pixelAngle = p["PixelAngleGround"];
        _tileToCameraX = p["TileToCameraX"];
        _tileToCameraY = p["TileToCameraY"];
        _tileToCameraZ = p["TileToCameraZ"];
        _morphRange = p["MorphRange"];
        _patternOrigin = p["PatternOrigin"];
        _patternExtent = p["PatternExtent"];
        _mapPlacement = p["AirportMapPlacement"];
        _mapAxes = p["AirportMapAxes"];
        _mapTexture = p["AirportMapTexture"];
        _runwayAxis = p["RunwayAxis"];
        // Camera altitude, curvature and lying snow share one float4 (Terrain.fx TerrainParams: constant budget).
        _terrainParams = p["TerrainParams"];
        _tileToCamera = p["TileToCamera"];
        _cameraAltitude = p["TerrainCameraAltitude"];
        _curvature = p["TerrainCurvature"];
        _snowCover = p["WeatherSnowCover"];
        _landPalette = p["LandPalette"];
        _layerParams = p["TerrainLayerParams"];
        _localLightCount = p["LocalLightCount"];
        _lightReachParameter = p["LocalLightReach"];


        foreach (var (parameter, texture) in new[]
                 {
                     ("GrassAlbedoTexture", "grass_albedo"), ("GrassNormalTexture", "grass_n"), ("GrassOrhTexture", "grass_orh"),
                     ("GrassDirtAlbedoTexture", "grassdirt_albedo"), ("GrassDirtOrhTexture", "grassdirt_orh"),
                 })
            GroundTextures.Bind(terrainEffect, loadTexture, parameter, texture);
        // 16 land-cover colours, then the W2 layers' per-frame parameters (PALETTE_TEXELS in Terrain.fx).
        for (int k = 0; k < _palettes.Length; k++)
            _palettes[k] = new Texture2D(device, ITerrainMaterialLayers.PaletteTexels, 1, false, SurfaceFormat.Vector4);
        for (int k = 0; k < TerrainRenderer.Palette.Length; k++)
            _paletteData[k] = new Vector4(TerrainRenderer.Palette[k], 1);
        for (int k = 0; k < ExtraPalette.Length; k++)
            _paletteData[TerrainRenderer.Palette.Length + k] = new Vector4(ExtraPalette[k], 1);
        foreach (var palette in _palettes)
            palette.SetData(_paletteData);
        _paletteParameter = p["PaletteTexture"];
        _paletteParameter?.SetValue(_palettes[0]);
        _noise = GroundTextures.CreateNoise(device);
        p["NoiseTexture"]?.SetValue(_noise);

        // No airport: an all-"far away" map (1×1, distance fields at their maximum).
        _noAirportMap = new Texture2D(device, 1, 1, false, SurfaceFormat.Color);
        _noAirportMap.SetData([Color.White]);

        _indices = new IndexBuffer(device, IndexElementSize.ThirtyTwoBits, TerrainPatchLayout.IndexCount, BufferUsage.WriteOnly);
        _indices.SetData(TerrainPatchLayout.BuildIndices());

        // Bounds of the coarsest level's tiles (the roots of the selection), computed once.
        int level = tiles.MinLevel;
        _rootColumns = TileId.Columns(level);
        _roots = new (Vec3d, double, Vec3d)[_rootColumns * TileId.Rows(level)];
        for (int y = 0; y < TileId.Rows(level); y++)
        {
            for (int x = 0; x < _rootColumns; x++)
                _roots[y * _rootColumns + x] = RootBounds(new TileId(level, x, y));
        }
    }

    /// <summary>Level-of-detail ranges (pixels per cell).</summary>
    public TerrainLod Lod => _lod;

    /// <summary>The GPU side of the streaming (diagnostics, budgets).</summary>
    public TerrainMeshCache Meshes => _meshes;

    /// <summary>Optional per-tile material layers (workstream W2).</summary>
    public ITerrainMaterialLayers? Layers { get; set; }

    /// <summary>Tiles drawn and draw calls issued in the last shaded pass, and the finest level drawn.</summary>
    public int DrawnTiles { get; private set; }
    public int DrawCalls { get; private set; }
    public int Triangles { get; private set; }
    public int FinestLevelDrawn { get; private set; }

    /// <summary>
    /// Camera-relative sphere (xyz centre, w radius) outside which no local light is perceptible, from the last shaded
    /// pass (Terrain.fx LocalLightReach); other renderers drawn after the terrain (the city) skip the light loop outside it.
    /// </summary>
    public Vector4 LocalLightReach { get; private set; }

    /// <summary>Tiles drawn with the W2 layered technique in the last shaded pass.</summary>
    public int LayeredTiles { get; private set; }

    /// <summary>False to skip drawing the airport grounds' material (e.g. when the layout is far away).</summary>
    public bool ShowAirportGrounds { get; set; } = true;

    /// <summary>The airport whose ground map shapes the terrain material and masks the terrain under its pavement (null = none).</summary>
    public AirportGpu? Airport => _airport;

    /// <summary>Sets the airport of the ground map (the nearest fully loaded one; only its map is sampled).</summary>
    public void SetAirport(AirportGpu? airport) => _airport = airport is { GroundMap: not null } ? airport : null;

    /// <summary>Lying snow from the weather, 0 none … 1 snow-covered ground (AtmosphericMedium.SnowCover).</summary>
    public float WeatherSnowCover { get; set; }

    /// <summary>
    /// Main thread, once per frame before any terrain pass: streaming housekeeping and the LOD selection for
    /// this camera (unjittered view-projection).
    /// </summary>
    public void Prepare(RenderContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        long start = System.Diagnostics.Stopwatch.GetTimestamp();
        long allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
        _tiles.BeginFrame();
        _meshes.BeginFrame();
        var cp = ctx.CameraPosition;
        _cameraRender = cp;
        _cameraEcef = _space.Anchor.LocalToEcef(new Vec3d(cp.X, -cp.Z, cp.Y));
        _cameraScaled = TerrainMeshBuilder.Scaled(_cameraEcef);
        _lod.Update(ctx.PixelAngle);
        _frustum.Set(ctx.UnjitteredViewProjection.ToNumerics());
        _maxLevel = _tiles.MaxLevel;
        if (Layers is { } layers)
        {
            layers.BeginFrame(ctx, _paletteData.AsSpan(ITerrainMaterialLayers.FirstParameter));
            // Upload only on change: SetData ends with glFinish on DesktopGL (a GPU drain per call).
            if (!_paletteData.AsSpan().SequenceEqual(_paletteUploaded))
            {
                _paletteIndex = (_paletteIndex + 1) % _palettes.Length;
                _palettes[_paletteIndex].SetData(_paletteData);
                _paletteData.CopyTo(_paletteUploaded, 0);
            }
            // Texture.SetData binds the texture on whichever unit is active without telling MonoGame's slot cache
            // (DesktopGL): forget every binding so the next pass rebinds what its samplers expect. Without this the
            // wave sampler read the palette every frame.
            for (int i = 0; i < 16; i++)
                _device.Textures[i] = null;
        }

        foreach (var tile in _selected)
        {
            Array.Clear(tile.Mask);
            tile.Selected = false;
        }
        _selected.Clear();
        FinestLevelDrawn = 0;
        _wanted = 0;

        for (int r = 0; r < _roots.Length; r++)
        {
            var (centre, radius, horizon) = _roots[r];
            if (TerrainMeshBuilder.IsOccluded(horizon, _cameraScaled) || _frustum.Outside(ToCamera(centre), radius))
                continue;
            var id = new TileId(_tiles.MinLevel, r % _rootColumns, r / _rootColumns);
            var tile = _meshes.Get(id);
            if (tile is null)
            {
                _meshes.Request(id, -10 + Vec3d.Distance(_cameraEcef, centre) / 1e7);
                _wanted++;
                continue;
            }
            for (int node = 0; node < TerrainPatchLayout.NodeCount; node++)
                SelectNode(tile, node, root: true);
        }
        _prepared = true;
        _cpuTicks += System.Diagnostics.Stopwatch.GetTimestamp() - start;
        _allocated += GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;
    }

    /// <summary>
    /// CDLOD node selection. Returns false when the node is beyond its level's range (the parent draws that
    /// area); otherwise the node is handled: culled, drawn, or split into finer nodes and quadrants.
    /// </summary>
    private bool SelectNode(TerrainGpuTile tile, int node, bool root)
    {
        var bounds = tile.Nodes[node];
        int level = tile.Id.Level;
        var centre = ToCamera(bounds.CentreEcef);
        double distance = Math.Max(0, centre.Length - bounds.Radius);
        if (!root && distance > _lod.Range(level))
            return false;
        if (TerrainMeshBuilder.IsOccluded(bounds.HorizonPoint, _cameraScaled) || _frustum.Outside(centre, bounds.Radius))
            return true;
        // Keep the CPU tile alive while its mesh is drawn: the physics must see the level that is on screen.
        _tiles.TryGet(tile.Id);
        if (level >= _maxLevel || distance > _lod.Range(level + 1))
        {
            Add(tile, node, 0b1111);
            return true;
        }
        var (u, v) = TerrainPatchLayout.NodeCoordinates(node);
        var childId = new TileId(level + 1, 2 * tile.Id.X + (u >= TerrainPatchLayout.NodesPerSide / 2 ? 1 : 0), 2 * tile.Id.Y + (v >= TerrainPatchLayout.NodesPerSide / 2 ? 1 : 0));
        var child = _meshes.Get(childId);
        if (child is null)
        {
            if (!_tiles.IsAbsent(childId))
            {
                _meshes.Request(childId, level + 1 + distance / _lod.Range(level + 1));
                _wanted++;
            }
            Add(tile, node, 0b1111);
            return true;
        }
        int cu = (2 * u) % TerrainPatchLayout.NodesPerSide, cv = (2 * v) % TerrainPatchLayout.NodesPerSide;
        int missing = 0;
        for (int q = 0; q < 4; q++)
        {
            int childNode = TerrainPatchLayout.NodeIndex(cu + (q & 1), cv + (q >> 1));
            if (!SelectNode(child, childNode, root: false))
                missing |= 1 << q;
        }
        if (missing != 0)
            Add(tile, node, missing);
        return true;
    }

    private void Add(TerrainGpuTile tile, int node, int quadrants)
    {
        if (!tile.Selected)
        {
            tile.Selected = true;
            _selected.Add(tile);
            FinestLevelDrawn = Math.Max(FinestLevelDrawn, tile.Id.Level);
        }
        int bit = node * 4;
        tile.Mask[bit >> 6] |= (ulong)quadrants << (bit & 63);
    }

    private Vec3d ToCamera(Vec3d ecef) => _space.ToRender(ecef) - _cameraRender;

    /// <summary>Draws the terrain (MRT colour + linear depth bound).</summary>
    public void Draw(RenderContext ctx) => Draw(ctx, _shaded);

    /// <summary>Depth/normal pre-pass for GTAO.</summary>
    public void DrawPrepass(RenderContext ctx) => Draw(ctx, _prepass);

    /// <summary>GPU timestamps (<c>--gpu-timing</c>): <see cref="GpuSection.Terrain"/> and <see cref="GpuSection.TerrainPrepass"/>.</summary>
    public GpuProfiler? Profiler { get; set; }

    private void Draw(RenderContext ctx, EffectTechnique technique)
    {
        var section = technique == _shaded ? GpuSection.Terrain : GpuSection.TerrainPrepass;
        Profiler?.Begin(section);
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        long a0 = GC.GetAllocatedBytesForCurrentThread();
        DrawPass(ctx, technique);
        _cpuTicks += System.Diagnostics.Stopwatch.GetTimestamp() - t0;
        _allocated += GC.GetAllocatedBytesForCurrentThread() - a0;
        if (technique == _shaded)
        {
            CpuMilliseconds = _cpuTicks * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
            _cpuTicks = 0;
            AllocatedBytes = _allocated;
            _allocated = 0;
        }
        Profiler?.End(section);
    }

    private void DrawPass(RenderContext ctx, EffectTechnique technique)
    {
        if (!_prepared)
            Prepare(ctx);
        _uniforms.Apply(ctx);
        _viewProj?.SetValue(ctx.ViewProjection);
        _pixelAngle?.SetValue(ctx.PixelAngle);
        float cameraAltitude = (float)Wgs84.EcefToGeodetic(_cameraEcef).Height;
        _terrainParams?.SetValue(new Vector4(cameraAltitude, Curvature, WeatherSnowCover, 0));
        _cameraAltitude?.SetValue(cameraAltitude);
        _curvature?.SetValue(Curvature);
        _snowCover?.SetValue(WeatherSnowCover);
        SetAirportMap(ctx);
        _paletteParameter?.SetValue(_palettes[_paletteIndex]);
        if (_landPalette is not null || _layerParams is not null)
        {
            _paletteData.AsSpan(0, _landPaletteData.Length).CopyTo(_landPaletteData);
            _paletteData.AsSpan(_landPaletteData.Length).CopyTo(_layerParamData);
            _landPalette?.SetValue(_landPaletteData);
            _layerParams?.SetValue(_layerParamData);
        }
        bool shaded = technique == _shaded;
        if (shaded)
            Layers?.BeginPass(_effect, ctx);

        _device.BlendState = BlendState.Opaque;
        _device.DepthStencilState = DepthStencilState.Default;
        _device.RasterizerState = RasterizerState.CullNone;
        GroundTextures.Begin(_device);
        _device.Indices = _indices;
        _effect.CurrentTechnique = technique;
        var basePass = technique.Passes[0];
        bool debugView = Layers is TerrainLayerTextures { DebugView: > 0 };
        bool night = Layers is TerrainLayerTextures { StreetLightsOn: true };
        var layeredPass = (debugView ? _layeredDebug : night ? _layeredNight ?? _layered : _layered)?.Passes[0];
        var layeredFarPass = !debugView && !night ? _layeredFar?.Passes[0] : null;
        var layeredMidPass = !debugView && !night ? _layeredMid?.Passes[0] : null;
        var layeredUnlitPass = !debugView && !night ? _layeredUnlit?.Passes[0] : null;
        bool variants = layeredFarPass is not null && layeredMidPass is not null && layeredUnlitPass is not null;
        LayeredTiles = 0;
        int calls = 0, triangles = 0;
        int lights = technique == _shaded ? PrepareLightReach(ctx) : 0;
        Span<bool> lit = stackalloc bool[TerrainPatchLayout.NodeCount];
        // Shader variant per node by day: 0 the full layered shader (in a lamp's reach), 1 the same without the light
        // loop, 2 mid, 3 far (DistanceClass).
        Span<byte> far = stackalloc byte[TerrainPatchLayout.NodeCount];
        foreach (var tile in _selected)
        {
            SetTileParameters(tile);
            // Tiles with W2 layers use the layered pixel shader (shaded pass only; the pre-pass is the same for all).
            var pass = basePass;
            bool layered = false;
            if (shaded && layeredPass is not null && Layers is { } layers && layers.BindTile(_effect, tile.Id))
            {
                pass = layeredPass;
                layered = true;
                LayeredTiles++;
            }
            for (int node = 0; node < TerrainPatchLayout.NodeCount; node++)
            {
                lit[node] = lights > 0 && InLightReach(tile.Nodes[node]);
                far[node] = layered && variants && !lit[node] ? (byte)(1 + DistanceClass(tile.Nodes[node])) : (byte)0;
            }
            bool currentLit = lights > 0;
            byte currentFar = 0;
            _localLightCount?.SetValue((float)lights);
            pass.Apply();
            _device.SetVertexBuffer(tile.Buffer);
            // Runs of consecutive selected quadrants → one draw call each; a run also ends where the aircraft's
            // lights stop reaching (the local-light loop is ~2 ms of a full-screen ground at 1600×900).
            int bit = 0;
            const int bits = TerrainPatchLayout.NodeCount * 4;
            while (bit < bits)
            {
                if ((tile.Mask[bit >> 6] & (1UL << (bit & 63))) == 0)
                {
                    bit++;
                    continue;
                }
                int start = bit;
                bool runLit = lit[bit >> 2];
                byte runFar = far[bit >> 2];
                while (bit < bits && (tile.Mask[bit >> 6] & (1UL << (bit & 63))) != 0 && lit[bit >> 2] == runLit && far[bit >> 2] == runFar)
                    bit++;
                if ((lights > 0 && runLit != currentLit) || runFar != currentFar)
                {
                    currentLit = runLit;
                    currentFar = runFar;
                    _localLightCount?.SetValue(runLit ? (float)lights : 0f);
                    (runFar switch { 3 => layeredFarPass!, 2 => layeredMidPass!, 1 => layeredUnlitPass!, _ => pass }).Apply();
                }
                _device.DrawIndexedPrimitives(PrimitiveType.TriangleList, 0, start * TerrainPatchLayout.QuadrantIndices,
                    (bit - start) * TerrainPatchLayout.QuadrantTriangles);
                calls++;
                triangles += (bit - start) * TerrainPatchLayout.QuadrantTriangles;
            }
        }
        GroundTextures.End(_device);
        _device.RasterizerState = RasterizerState.CullCounterClockwise;
        if (technique == _shaded)
        {
            DrawCalls = calls;
            Triangles = triangles;
            DrawnTiles = _selected.Count;
            _prepared = false; // the next frame selects again
        }
    }

    /// <summary>
    /// Reach of each local light this frame: beyond √(luminance / 10⁻⁴) its pre-exposed illuminance is under
    /// the shader's cut-off (Lighting.fxh, AddLocalLights), so nodes farther away skip the light loop.
    /// </summary>
    private int PrepareLightReach(RenderContext ctx)
    {
        if (ctx.Lighting is not { } lighting)
            return 0;
        // The pools' bounce lights (last) shade models only.
        int count = Math.Min(lighting.LocalLightCountExceptBounces, _lightReach.Length);
        // A lamp is imperceptible where it adds less than 0.3 % of the ambient illuminance (sun and sky,
        // pre-exposed like the lamps), and the shader drops it below 1e-4 of display white anyway: by day the
        // aircraft's lamps reach tens of metres, at night the full beam.
        var sun = ctx.SunColor;
        var sky = ctx.SkyAmbient;
        double ambient = Math.Max(0, 0.2126 * sun.X + 0.7152 * sun.Y + 0.0722 * sun.Z) * Math.Max(0, ctx.SunDirection.Y)
                         + Math.PI * (0.2126 * sky.X + 0.7152 * sky.Y + 0.0722 * sky.Z);
        double threshold = Math.Max(1e-4, 0.003 * ambient);
        var centroid = Vec3d.Zero;
        for (int i = 0; i < count; i++)
        {
            var p = lighting.LocalLightPosition[i];
            var c = lighting.LocalLightColor[i];
            double luminance = 0.2126 * c.X + 0.7152 * c.Y + 0.0722 * c.Z;
            double reach = Math.Sqrt(Math.Max(luminance, 0) / threshold);
            _lightReach[i] = (new Vec3d(p.X, p.Y, p.Z), reach);
            var axis = lighting.LocalLightAxis[i];
            _lightCone[i] = (new System.Numerics.Vector3(axis.X, axis.Y, axis.Z), c.W);
            centroid += _lightReach[i].Position;
        }
        double radius = 0;
        if (count > 0)
        {
            centroid /= count;
            for (int i = 0; i < count; i++)
                radius = Math.Max(radius, Vec3d.Distance(_lightReach[i].Position, centroid) + _lightReach[i].Reach);
        }
        LocalLightReach = new Vector4((float)centroid.X, (float)centroid.Y, (float)centroid.Z, (float)radius);
        _lightReachParameter?.SetValue(LocalLightReach);
        _lightCount = count;
        return count;
    }

    // 2 if the node's nearest point is beyond FarShadingDistance from the camera, 1 beyond MidShadingDistance, else 0.
    private byte DistanceClass(in TerrainNodeBounds node)
    {
        double near = ToCamera(node.CentreEcef).Length - node.Radius;
        return near > FarShadingDistance ? (byte)2 : near > MidShadingDistance ? (byte)1 : (byte)0;
    }

    private bool InLightReach(in TerrainNodeBounds node)
    {
        var centre = ToCamera(node.CentreEcef);
        for (int i = 0; i < _lightCount; i++)
        {
            var (position, reach) = _lightReach[i];
            double limit = reach + node.Radius;
            if ((centre - position).LengthSquared >= limit * limit)
                continue;
            // Outside a lamp's cut-off cone its lobe is exactly zero (FloodlightLobe.MayReach): no cut edge.
            var (axis, cosCutoff) = _lightCone[i];
            if (Lights.FloodlightLobe.MayReach(new System.Numerics.Vector3((float)position.X, (float)position.Y, (float)position.Z), axis, cosCutoff,
                    new System.Numerics.Vector3((float)centre.X, (float)centre.Y, (float)centre.Z), (float)node.Radius))
                return true;
        }
        return false;
    }

    private void SetTileParameters(TerrainGpuTile tile)
    {
        // Tile frame (east, up, south) → render axes; translation relative to the camera, in double.
        var m = tile.EcefToLocal;
        var x = _space.DirectionToRender(m.Row1);
        var y = _space.DirectionToRender(m.Row2);
        var z = _space.DirectionToRender(m.Row3);
        var t = ToCamera(tile.CentreEcef);
        // Columns of the row-vector matrix (rows x, y, z, t): Terrain.fx TileToCamera{X,Y,Z}.
        _tileToCameraX?.SetValue(new Vector4(x.X, y.X, z.X, (float)t.X));
        _tileToCameraY?.SetValue(new Vector4(x.Y, y.Y, z.Y, (float)t.Y));
        _tileToCameraZ?.SetValue(new Vector4(x.Z, y.Z, z.Z, (float)t.Z));
        _tileToCamera?.SetValue(new Matrix(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, (float)t.X, (float)t.Y, (float)t.Z, 1));
        var (start, inv) = _lod.MorphParameters(tile.Id.Level);
        _morphRange?.SetValue(new Vector2(start, inv));

        // World-anchored pattern coordinates (Mercator metres, x east, y south), wrapped per tile in double.
        var id = tile.Id;
        double x0 = id.West * MathUtil.DegToRad * MercatorRadius, x1 = id.East * MathUtil.DegToRad * MercatorRadius;
        double y0 = -MercatorY(id.North), y1 = -MercatorY(id.South);
        _patternOrigin?.SetValue(new Vector4((float)Wrap(x0, DetailWrap), (float)Wrap(y0, DetailWrap), (float)Wrap(x0, MacroWrap), (float)Wrap(y0, MacroWrap)));
        _patternExtent?.SetValue(new Vector2((float)(x1 - x0), (float)(y1 - y0)));
    }

    private static double MercatorY(double latitudeDeg)
    {
        double lat = Math.Clamp(latitudeDeg, -85, 85) * MathUtil.DegToRad;
        return MercatorRadius * Math.Log(Math.Tan(Math.PI / 4 + lat / 2));
    }

    private static double Wrap(double x, double period) => x - period * Math.Floor(x / period);

    private void SetAirportMap(RenderContext ctx)
    {
        if (_airport is { GroundMap: { } map } a && ShowAirportGrounds && a.TryMapUniforms(ctx, out var placement, out var axes, out var runway))
        {
            _mapPlacement?.SetValue(placement);
            _mapAxes?.SetValue(axes);
            _runwayAxis?.SetValue(runway);
            _mapTexture?.SetValue(map);
            return;
        }
        _mapPlacement?.SetValue(new Vector4(0, 0, 1e-9f, 0));
        _mapAxes?.SetValue(new Vector4(1, 0, 0, 1));
        _runwayAxis?.SetValue(new Vector4(1e9f, 1e9f, 1, 0));
        _mapTexture?.SetValue(_noAirportMap);
    }

    /// <summary>Bounds of a root tile from a 5 × 5 grid of its surface at −500 m and +9 000 m.</summary>
    private static (Vec3d Centre, double Radius, Vec3d Horizon) RootBounds(TileId id)
    {
        Span<Vec3d> points = stackalloc Vec3d[50];
        int n = 0;
        foreach (double h in (ReadOnlySpan<double>)[-500.0, 9000.0])
        {
            for (int a = 0; a <= 4; a++)
            {
                for (int b = 0; b <= 4; b++)
                {
                    double lat = (id.North - id.Span * a / 4) * MathUtil.DegToRad, lon = (id.West + id.Span * b / 4) * MathUtil.DegToRad;
                    points[n++] = Wgs84.GeodeticToEcef(new GeodeticPosition(lat, lon, h));
                }
            }
        }
        var centre = Vec3d.Zero;
        foreach (var p in points)
            centre += p;
        centre /= n;
        double radius = 0;
        foreach (var p in points)
            radius = Math.Max(radius, Vec3d.Distance(p, centre));
        var direction = TerrainMeshBuilder.Scaled(centre).Normalized();
        double magnitude = 0;
        for (int k = 25; k < 50; k++)
            magnitude = Math.Max(magnitude, TerrainMeshBuilder.HorizonMagnitude(TerrainMeshBuilder.Scaled(points[k]), direction));
        // Coarse tiles span up to 11°: their own surface can curve away from a single culling point, so
        // only use it when it is finite (otherwise never horizon-cull the root).
        return (centre, radius * 1.05, double.IsFinite(magnitude) ? direction * magnitude : Vec3d.Zero);
    }

    /// <summary>Terrain height (m, ellipsoidal) under a render position from the finest resident tile, or null.</summary>
    public double? HeightBelow(Vec3d renderPosition)
    {
        var ecef = _space.Anchor.LocalToEcef(new Vec3d(renderPosition.X, -renderPosition.Z, renderPosition.Y));
        var geo = Wgs84.EcefToGeodetic(ecef);
        double lat = geo.Latitude * MathUtil.RadToDeg, lon = geo.Longitude * MathUtil.RadToDeg;
        return _tiles.Finest(lat, lon)?.SampleSurface(lat, lon, out _, out _);
    }

    public void Dispose()
    {
        _meshes.Dispose();
        _indices.Dispose();
        _noise.Dispose();
        foreach (var palette in _palettes)
            palette.Dispose();
        _noAirportMap.Dispose();
    }
}
