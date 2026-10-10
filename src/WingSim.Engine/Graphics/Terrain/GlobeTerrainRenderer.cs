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

    private static readonly Vector3 GrassMean = new(0.0748f, 0.0945f, 0.0204f);
    private static readonly Vector3 GrassDirtMean = new(0.1216f, 0.1134f, 0.0423f);

    /// <summary>
    /// Palette slots 9–12 of TerrainMaterial.fxh (linear albedo): weathered rock (granite/gneiss and andesite
    /// screes, ~0.1), old snow (~0.8), the diffuse body of deep sea water (~0.01, blue-green) and of
    /// shallow water over sand (seabed attenuated by a few metres of water).
    /// </summary>
    public static readonly Vector3[] ExtraPalette =
    [
        new(0.110f, 0.100f, 0.088f), // 9 rock
        new(0.780f, 0.800f, 0.830f), // 10 snow
        new(0.004f, 0.011f, 0.016f), // 11 deep water body
        new(0.060f, 0.085f, 0.070f), // 12 shallow water over sand
    ];

    private readonly GraphicsDevice _device;
    private readonly Effect _effect;
    private readonly SceneUniforms _uniforms;
    private readonly TerrainTileCache _tiles;
    private readonly TerrainMeshCache _meshes;
    private readonly RenderSpace _space;
    private readonly IndexBuffer _indices;
    private readonly Texture2D _noise, _palette;
    private readonly Texture2D? _airportMap;
    private readonly EffectTechnique _shaded, _prepass;
    private readonly EffectParameter? _viewProj, _pixelAngle, _tileToCamera, _morphRange, _patternOrigin, _patternExtent,
        _mapCorner, _runwayAxis, _cameraAltitude;
    private readonly TerrainLod _lod = new();
    private readonly TerrainFrustum _frustum = new();
    private readonly List<TerrainGpuTile> _selected = [];
    private readonly (Vec3d Centre, double Radius, Vec3d Horizon)[] _roots;
    private readonly int _rootColumns;

    // Airport ground map (synthetic layout until W3): plan placement, refreshed each frame from ECEF.
    private readonly AirportLayout? _layout;
    private readonly AirportGroundMap? _map;

    private Vec3d _cameraEcef, _cameraScaled, _cameraRender;
    private int _maxLevel;
    private bool _prepared;

    /// <param name="device">Graphics device.</param>
    /// <param name="terrainEffect">Compiled Terrain.fx.</param>
    /// <param name="loadTexture">Loads a texture by name relative to Content/Textures/Ground.</param>
    /// <param name="tiles">The shared tile cache (also used by the physics).</param>
    /// <param name="space">Render space (its anchor may move).</param>
    /// <param name="layout">The aerodrome whose grounds the material mows (null = none).</param>
    public GlobeTerrainRenderer(GraphicsDevice device, Effect terrainEffect, Func<string, Texture2D> loadTexture,
        TerrainTileCache tiles, RenderSpace space, AirportLayout? layout)
    {
        ArgumentNullException.ThrowIfNull(terrainEffect);
        ArgumentNullException.ThrowIfNull(tiles);
        _device = device;
        _effect = terrainEffect;
        _tiles = tiles;
        _space = space;
        _layout = layout;
        _meshes = new TerrainMeshCache(device, tiles);
        _uniforms = new SceneUniforms(terrainEffect);
        _shaded = terrainEffect.Techniques["GlobeTerrain"];
        _prepass = terrainEffect.Techniques["GlobeTerrainPrepass"];
        var p = terrainEffect.Parameters;
        _viewProj = p["ViewProj"];
        _pixelAngle = p["PixelAngleGround"];
        _tileToCamera = p["TileToCamera"];
        _morphRange = p["MorphRange"];
        _patternOrigin = p["PatternOrigin"];
        _patternExtent = p["PatternExtent"];
        _mapCorner = p["AirportMapCorner"];
        _runwayAxis = p["RunwayAxis"];
        _cameraAltitude = p["TerrainCameraAltitude"];

        p["GrassMean"]?.SetValue(GrassMean);
        p["GrassDirtMean"]?.SetValue(GrassDirtMean);
        foreach (var (parameter, texture) in new[]
                 {
                     ("GrassAlbedoTexture", "grass_albedo"), ("GrassNormalTexture", "grass_n"), ("GrassOrhTexture", "grass_orh"),
                     ("GrassDirtAlbedoTexture", "grassdirt_albedo"), ("GrassDirtOrhTexture", "grassdirt_orh"),
                 })
            GroundTextures.Bind(terrainEffect, loadTexture, parameter, texture);
        _palette = new Texture2D(device, 16, 1, false, SurfaceFormat.Vector4);
        var palette = new Vector4[16];
        for (int k = 0; k < TerrainRenderer.Palette.Length; k++)
            palette[k] = new Vector4(TerrainRenderer.Palette[k], 1);
        for (int k = 0; k < ExtraPalette.Length; k++)
            palette[TerrainRenderer.Palette.Length + k] = new Vector4(ExtraPalette[k], 1);
        _palette.SetData(palette);
        p["PaletteTexture"]?.SetValue(_palette);
        _noise = GroundTextures.CreateNoise(device);
        p["NoiseTexture"]?.SetValue(_noise);

        if (layout is not null)
        {
            _map = AirportGroundMap.Build(layout);
            _airportMap = new Texture2D(device, AirportGroundMap.Size, AirportGroundMap.Size, false, SurfaceFormat.Color);
            _airportMap.SetData(_map.Rgba);
            p["AirportMapTexture"]?.SetValue(_airportMap);
            p["AirportMapInvSize"]?.SetValue((float)(1 / _map.Extent));
        }
        else
        {
            // No airport: an all-"far away" map (1×1, distance fields at their maximum).
            _airportMap = new Texture2D(device, 1, 1, false, SurfaceFormat.Color);
            _airportMap.SetData([Color.White]);
            p["AirportMapTexture"]?.SetValue(_airportMap);
            p["AirportMapInvSize"]?.SetValue(1e-9f);
        }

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
    public int FinestLevelDrawn { get; private set; }

    /// <summary>False to skip drawing the airport grounds' material (e.g. when the layout is far away).</summary>
    public bool ShowAirportGrounds { get; set; } = true;

    /// <summary>
    /// Main thread, once per frame before any terrain pass: streaming housekeeping and the LOD selection for
    /// this camera (unjittered view-projection).
    /// </summary>
    public void Prepare(RenderContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        _tiles.BeginFrame();
        _meshes.BeginFrame();
        var cp = ctx.CameraPosition;
        _cameraRender = cp;
        _cameraEcef = _space.Anchor.LocalToEcef(new Vec3d(cp.X, -cp.Z, cp.Y));
        _cameraScaled = TerrainMeshBuilder.Scaled(_cameraEcef);
        _lod.Update(ctx.PixelAngle);
        _frustum.Set(ctx.UnjitteredViewProjection.ToNumerics());
        _maxLevel = _tiles.MaxLevel;

        foreach (var tile in _selected)
        {
            Array.Clear(tile.Mask);
            tile.Selected = false;
        }
        _selected.Clear();
        FinestLevelDrawn = 0;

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
                continue;
            }
            for (int node = 0; node < TerrainPatchLayout.NodeCount; node++)
                SelectNode(tile, node, root: true);
        }
        _prepared = true;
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
                _meshes.Request(childId, level + 1 + distance / _lod.Range(level + 1));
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

    private void Draw(RenderContext ctx, EffectTechnique technique)
    {
        if (!_prepared)
            Prepare(ctx);
        _uniforms.Apply(ctx);
        _viewProj?.SetValue(ctx.ViewProjection);
        _pixelAngle?.SetValue(ctx.PixelAngle);
        _cameraAltitude?.SetValue((float)Wgs84.EcefToGeodetic(_cameraEcef).Height);
        SetAirportMap(ctx);
        Layers?.BeginPass(_effect, ctx);

        _device.BlendState = BlendState.Opaque;
        _device.DepthStencilState = DepthStencilState.Default;
        _device.RasterizerState = RasterizerState.CullNone;
        GroundTextures.Begin(_device);
        _device.Indices = _indices;
        _effect.CurrentTechnique = technique;
        var pass = technique.Passes[0];
        int calls = 0;
        foreach (var tile in _selected)
        {
            SetTileParameters(tile);
            Layers?.BindTile(_effect, tile.Id);
            pass.Apply();
            _device.SetVertexBuffer(tile.Buffer);
            // Runs of consecutive selected quadrants → one draw call each.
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
                while (bit < bits && (tile.Mask[bit >> 6] & (1UL << (bit & 63))) != 0)
                    bit++;
                _device.DrawIndexedPrimitives(PrimitiveType.TriangleList, 0, start * TerrainPatchLayout.QuadrantIndices,
                    (bit - start) * TerrainPatchLayout.QuadrantTriangles);
                calls++;
            }
        }
        GroundTextures.End(_device);
        _device.RasterizerState = RasterizerState.CullCounterClockwise;
        if (technique == _shaded)
        {
            DrawCalls = calls;
            DrawnTiles = _selected.Count;
            _prepared = false; // the next frame selects again
        }
    }

    private void SetTileParameters(TerrainGpuTile tile)
    {
        // Tile frame (east, up, south) → render axes; translation relative to the camera, in double.
        var m = tile.EcefToLocal;
        var x = _space.DirectionToRender(m.Row1);
        var y = _space.DirectionToRender(m.Row2);
        var z = _space.DirectionToRender(m.Row3);
        var t = ToCamera(tile.CentreEcef);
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
        if (_layout is null || _map is null || !ShowAirportGrounds)
        {
            _mapCorner?.SetValue(new Vector2(-1e9f, -1e9f));
            _runwayAxis?.SetValue(new Vector4(1e9f, 1e9f, 1, 0));
            return;
        }
        // Plan axes ≈ render axes near the airport; the corner moves with the anchor.
        var planOrigin = _space.ToRender(_layout.Frame.OriginEcef);
        var corner = planOrigin + new Vec3d(_map.MinCorner.East, 0, -(_map.MinCorner.North + _map.Extent));
        var c = ctx.Relative(corner);
        _mapCorner?.SetValue(new Vector2(c.X, c.Z));
        var runway = _layout.Runways[0];
        var threshold = _layout.ThresholdOf(runway);
        var r = ctx.Relative(planOrigin + new Vec3d(threshold.East, 0, -threshold.North));
        _runwayAxis?.SetValue(new Vector4(r.X, r.Z, (float)Math.Sin(runway.Runway.Heading), (float)-Math.Cos(runway.Runway.Heading)));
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
        _palette.Dispose();
        _airportMap?.Dispose();
    }
}
