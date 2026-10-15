using System.Runtime.InteropServices;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;
using WingSim.Engine.Graphics;
using WingSim.Engine.Graphics.Post;
using WingSim.Engine.Graphics.Terrain;
using WingSim.World.Terrain;

namespace WingSim.Engine.Globe;

/// <summary>What the globe draws this frame besides the view: the Sun and the marker highlights.</summary>
/// <param name="SunDirectionEcef">Unit vector to the Sun, ECEF (the session's date and time).</param>
/// <param name="SelectedMarker">Marker of the selected airport, or −1.</param>
/// <param name="HoveredMarker">Marker under the pointer, or −1.</param>
/// <param name="MarkerScale">Marker size scale (the UI scale).</param>
/// <param name="Time">Seconds, for the selected marker's pulse.</param>
public readonly record struct GlobeDrawState(Vec3d SunDirectionEcef, int SelectedMarker, int HoveredMarker, float MarkerScale, float Time);

/// <summary>
/// Draws the flight setup's globe (<c>Globe.fx</c>) into the bound target, which needs a depth buffer: the atmosphere and
/// deep space (one full-screen pass), the Earth's surface as geographic patches (the <see cref="TileId"/> quadtree from
/// level 2, refined until a patch covers about <see cref="SplitPixels"/> pixels, horizon- and frustum-culled, each draped
/// with the finest resident imagery of <see cref="GlobeImagery"/> and raised by the <see cref="Relief"/> near the selected
/// airport), and the airport markers the <see cref="GlobeMarkerLayout"/> shows this frame in one instanced draw (positions
/// as two float parts, so they do not jitter at the airport scale; the layout decides visibility, so the labels, the
/// picking and the drawn markers agree by construction).
/// <para>
/// A patch is a 33 × 33 grid on the WGS-84 ellipsoid (raised by the relief inside its disc), in metres about its centre
/// (the centre minus the camera is formed in double each frame), built on the main thread within
/// <see cref="BuildBudget"/> patches a frame and recycled from a pool, and rebuilt when the relief's tiles change. Nothing
/// allocates once the view has been visited.
/// </para>
/// </summary>
public sealed class GlobeRenderer : IDisposable
{
    /// <summary>Cells per patch side.</summary>
    public const int PatchCells = 32;

    /// <summary>Coarsest level drawn (8 × 4 patches of 45°).</summary>
    public const int RootLevel = 2;

    /// <summary>A patch is split when its bounding sphere spans more pixels than this.</summary>
    public const double SplitPixels = 560;

    private const int VerticesPerSide = PatchCells + 1;
    private const int SurfaceVertices = VerticesPerSide * VerticesPerSide;
    private const int PatchVertices = SurfaceVertices + 4 * VerticesPerSide;
    private const int IndexCount = PatchCells * PatchCells * 6 + 4 * PatchCells * 12;
    private const int MaxPatches = 640;

    /// <summary>The grid vertex at position <paramref name="k"/> (0 … 32) along an edge: 0 north, 1 east, 2 south, 3 west.</summary>
    private static int EdgeVertex(int edge, int k) => edge switch
    {
        0 => k,
        1 => k * VerticesPerSide + PatchCells,
        2 => PatchCells * VerticesPerSide + k,
        _ => k * VerticesPerSide,
    };

    private sealed class Patch
    {
        public TileId Id;
        public VertexBuffer Vertices = null!;
        public Vec3d Origin;
        public long LastUsed;
        public GlobeRelief? Relief;   // the relief the patch was built with (null: the ellipsoid)
        public int ReliefVersion;
    }

    private readonly GraphicsDevice _device;
    private readonly Effect _effect;
    private readonly GlobeImagery _imagery;
    private readonly FullScreenTriangle _triangle;
    private readonly IndexBuffer _patchIndices;
    private readonly Dictionary<TileId, Patch> _patches = [];
    private readonly Stack<Patch> _freePatches = new();
    private readonly List<Patch> _selected = new(256);
    private readonly List<TileId> _evictIds = new(MaxPatches + 128);
    private readonly long[] _evictKeys = new long[MaxPatches + 128];
    private readonly PatchVertex[] _scratch = new PatchVertex[PatchVertices];
    private readonly Vec3d[] _grid = new Vec3d[(VerticesPerSide + 2) * (VerticesPerSide + 2)];
    private readonly TerrainFrustum _frustum = new();
    private readonly EffectTechnique _atmosphere, _surface, _markers;
    private readonly EffectParameter? _viewProj, _cameraKm, _cameraHigh, _cameraLow, _sun, _viewRight, _viewUp, _viewBack, _viewport;
    private readonly EffectParameter? _markerStyle, _markerState, _patchOffset, _imageryTransform, _imageryTexture;
    private readonly VertexBuffer _markerCorners;
    private readonly IndexBuffer _markerIndices;
    private readonly DynamicVertexBuffer _markerInstances;
    private readonly MarkerInstance[] _markerData = new MarkerInstance[GlobeMarkerLayout.MaxVisible];
    private readonly VertexBufferBinding[] _markerBindings = new VertexBufferBinding[2];
    private long _frame;
    private int _built;
    private Vec3d _camera;
    private GlobeView _view;

    /// <param name="device">Graphics device.</param>
    /// <param name="effect">The compiled <c>Globe.fx</c>.</param>
    /// <param name="imagery">The imagery the patches are draped with (owned by the caller).</param>
    public GlobeRenderer(GraphicsDevice device, Effect effect, GlobeImagery imagery)
    {
        _device = device ?? throw new ArgumentNullException(nameof(device));
        _effect = effect ?? throw new ArgumentNullException(nameof(effect));
        _imagery = imagery ?? throw new ArgumentNullException(nameof(imagery));
        _triangle = new FullScreenTriangle(device);
        _atmosphere = effect.Techniques["Atmosphere"];
        _surface = effect.Techniques["Surface"];
        _markers = effect.Techniques["Markers"];
        var p = effect.Parameters;
        _viewProj = p["ViewProj"];
        _cameraKm = p["CameraKm"];
        _cameraHigh = p["CameraHigh"];
        _cameraLow = p["CameraLow"];
        _sun = p["SunDirection"];
        _viewRight = p["ViewRight"];
        _viewUp = p["ViewUp"];
        _viewBack = p["ViewBack"];
        _viewport = p["Viewport"];
        _markerStyle = p["MarkerStyle"];
        _markerState = p["MarkerState"];
        _patchOffset = p["PatchOffset"];
        _imageryTransform = p["ImageryTransform"];
        _imageryTexture = p["Imagery"];

        // Two triangles per cell, clockwise seen from outside (rows run north to south, columns west to east); then the
        // skirts: each edge vertex joined to its copy lowered below the surface, both windings, so the cracks between
        // patches of different levels (their edges sample the relief differently) are filled from any side.
        var indices = new ushort[IndexCount];
        int n = 0;
        for (int j = 0; j < PatchCells; j++)
        {
            for (int i = 0; i < PatchCells; i++)
            {
                ushort a = (ushort)(j * VerticesPerSide + i), b = (ushort)(a + 1), c = (ushort)(a + VerticesPerSide), d = (ushort)(c + 1);
                indices[n++] = a;
                indices[n++] = b;
                indices[n++] = c;
                indices[n++] = b;
                indices[n++] = d;
                indices[n++] = c;
            }
        }
        for (int edge = 0; edge < 4; edge++)
        {
            for (int k = 0; k < PatchCells; k++)
            {
                ushort a = (ushort)EdgeVertex(edge, k), b = (ushort)EdgeVertex(edge, k + 1);
                ushort sa = (ushort)(SurfaceVertices + edge * VerticesPerSide + k), sb = (ushort)(sa + 1);
                ReadOnlySpan<ushort> quad = [a, b, sa, b, sb, sa, a, sa, b, b, sa, sb];
                quad.CopyTo(indices.AsSpan(n));
                n += quad.Length;
            }
        }
        _patchIndices = new IndexBuffer(device, IndexElementSize.SixteenBits, indices.Length, BufferUsage.WriteOnly);
        _patchIndices.SetData(indices);

        _markerCorners = new VertexBuffer(device, CornerVertex.Declaration, 4, BufferUsage.WriteOnly);
        _markerCorners.SetData(new[] { new CornerVertex(-1, -1), new CornerVertex(1, -1), new CornerVertex(1, 1), new CornerVertex(-1, 1) });
        _markerIndices = new IndexBuffer(device, IndexElementSize.SixteenBits, 6, BufferUsage.WriteOnly);
        _markerIndices.SetData(new ushort[] { 0, 1, 2, 0, 2, 3 });
        _markerInstances = new DynamicVertexBuffer(device, MarkerInstance.Declaration, GlobeMarkerLayout.MaxVisible, BufferUsage.WriteOnly);
        _markerBindings[0] = new VertexBufferBinding(_markerCorners, 0, 0);
        _markerBindings[1] = new VertexBufferBinding(_markerInstances, 0, 1);

        // The roots, so there is always a surface.
        for (int y = 0; y < TileId.Rows(RootLevel); y++)
        {
            for (int x = 0; x < TileId.Columns(RootLevel); x++)
                Build(new TileId(RootLevel, x, y));
        }
    }

    /// <summary>Patches built per frame at most (≈ 0.1 ms each).</summary>
    public int BuildBudget { get; set; } = 12;

    /// <summary>Patches drawn in the last frame.</summary>
    public int DrawnPatches => _selected.Count;

    /// <summary>Patches resident.</summary>
    public int PatchCount => _patches.Count;

    /// <summary>The relief near the selected airport (null: the ellipsoid everywhere).</summary>
    public GlobeRelief? Relief { get; set; }

    /// <summary>
    /// Draws the globe for <paramref name="view"/> into the bound target (which it clears, depth included), with the markers
    /// <paramref name="markers"/> shows (null: none yet).
    /// </summary>
    public void Draw(in GlobeView view, in GlobeDrawState state, GlobeMarkerLayout? markers)
    {
        _frame++;
        _view = view;
        _camera = view.CameraEcef;
        _imagery.BeginFrame();
        Relief?.BeginFrame();
        _built = 0;
        var viewProjection = view.ViewProjection;
        _frustum.Set(viewProjection.ToNumerics());

        // Frame constants.
        _viewProj?.SetValue(viewProjection);
        _cameraKm?.SetValue(new Vector4((float)(_camera.X / 1000), (float)(_camera.Y / 1000), (float)(_camera.Z / 1000), (float)(Wgs84.SemiMajorAxis / 1000)));
        var (hx, lx) = Split(_camera.X);
        var (hy, ly) = Split(_camera.Y);
        var (hz, lz) = Split(_camera.Z);
        _cameraHigh?.SetValue(new Vector4(hx, hy, hz, 0));
        _cameraLow?.SetValue(new Vector4(lx, ly, lz, 0));
        var sun = state.SunDirectionEcef;
        _sun?.SetValue(new Vector4((float)sun.X, (float)sun.Y, (float)sun.Z, 1.6f));
        float tanY = (float)view.TanHalfFovY;
        _viewRight?.SetValue(new Vector4(view.Right.ToVector3(), tanY * (float)view.Aspect));
        _viewUp?.SetValue(new Vector4(view.Up.ToVector3(), tanY));
        _viewBack?.SetValue(new Vector4(view.Back.ToVector3(), (float)view.ShiftNdc));
        _viewport?.SetValue(new Vector4(view.Width, view.Height, 1f / view.Width, 1f / view.Height));
        _markerStyle?.SetValue(new Vector4(state.MarkerScale, state.Time, 0, 0));
        _markerState?.SetValue(new Vector4(state.SelectedMarker, state.HoveredMarker, 0, 0));

        _device.Clear(ClearOptions.Target | ClearOptions.DepthBuffer, Color.Black, 1, 0);
        _device.BlendState = BlendState.Opaque;
        _device.RasterizerState = RasterizerState.CullNone;
        _device.SamplerStates[0] = SamplerState.LinearClamp;

        // Space, the limb and the haze in front of the ground (no depth: the surface is drawn over it).
        _device.DepthStencilState = DepthStencilState.None;
        _effect.CurrentTechnique = _atmosphere;
        _triangle.Draw(_effect);

        // The surface, depth-tested: the relief can hide itself.
        Select();
        _effect.CurrentTechnique = _surface;
        _device.DepthStencilState = DepthStencilState.Default;
        _device.RasterizerState = RasterizerState.CullCounterClockwise;
        _device.Indices = _patchIndices;
        var pass = _effect.CurrentTechnique.Passes[0];
        for (int i = 0; i < _selected.Count; i++)
        {
            var patch = _selected[i];
            _imagery.TryGet(patch.Id, out var texture, out var transform);
            var offset = patch.Origin - _camera;
            _patchOffset?.SetValue(new Vector4((float)offset.X, (float)offset.Y, (float)offset.Z, 0));
            _imageryTransform?.SetValue(transform);
            _imageryTexture?.SetValue(texture);
            _device.SetVertexBuffer(patch.Vertices);
            pass.Apply();
            _device.DrawIndexedPrimitives(PrimitiveType.TriangleList, 0, 0, IndexCount / 3);
        }
        _device.RasterizerState = RasterizerState.CullNone;
        _device.DepthStencilState = DepthStencilState.None;

        // The markers the layout shows, over the surface.
        int count = markers is null ? 0 : FillMarkers(markers);
        if (count > 0)
        {
            _markerInstances.SetData(_markerData, 0, count, SetDataOptions.Discard);
            _effect.CurrentTechnique = _markers;
            _device.BlendState = BlendState.AlphaBlend;
            _device.SetVertexBuffers(_markerBindings);
            _device.Indices = _markerIndices;
            _effect.CurrentTechnique.Passes[0].Apply();
            _device.DrawInstancedPrimitives(PrimitiveType.TriangleList, 0, 0, 2, count);
            _device.BlendState = BlendState.Opaque;
        }
        _device.DepthStencilState = DepthStencilState.Default;
        _device.Textures[0] = null;
        Evict();
    }

    /// <summary>The instances of the markers shown: positions in two float parts, class, index and opacity.</summary>
    private int FillMarkers(GlobeMarkerLayout layout)
    {
        var visible = layout.Visible;
        var positions = layout.Positions;
        var alpha = layout.Alpha;
        var classes = layout.Markers.Classes;
        int count = Math.Min(visible.Length, _markerData.Length);
        for (int k = 0; k < count; k++)
        {
            var p = positions[k];
            var (hx, lx) = Split(p.X);
            var (hy, ly) = Split(p.Y);
            var (hz, lz) = Split(p.Z);
            int m = visible[k];
            _markerData[k] = new MarkerInstance(new Vector3(hx, hy, hz), new Vector3(lx, ly, lz), new Vector4((float)classes[m], m, alpha[k], 0));
        }
        return count;
    }

    // ---- Patch selection ---------------------------------------------------------------------------------------------

    private void Select()
    {
        _selected.Clear();
        for (int y = 0; y < TileId.Rows(RootLevel); y++)
        {
            for (int x = 0; x < TileId.Columns(RootLevel); x++)
                SelectNode(new TileId(RootLevel, x, y));
        }
    }

    private void SelectNode(TileId id)
    {
        var (centre, radius) = Bounds(id);
        bool relief = Relief is { } r && r.Covers(centre, radius);
        // Culling allows for the relief's heights; the level of detail below does not (a 2 km patch is not 20 km wide).
        double cullRadius = relief ? radius + GlobeRelief.MaximumHeight : radius;
        // Behind the horizon: the whole bounding sphere below the tangent plane through its nearest point.
        double cr = _camera.Length;
        if (Vec3d.Dot(centre, _camera) + cullRadius * cr < Wgs84.SemiMinorAxis * Wgs84.SemiMinorAxis * 0.995)
            return;
        var relative = centre - _camera;
        if (_frustum.Outside(relative, cullRadius))
            return;
        double distance = Math.Max(relative.Length - radius, _view.Near);
        double pixels = 2 * radius / _view.MetresPerPixel(distance);
        if (id.Level < GlobeImagery.MaxLevel && pixels > SplitPixels && ChildrenReady(id))
        {
            for (int q = 0; q < 4; q++)
                SelectNode(id.Child(q & 1, q >> 1));
            return;
        }
        if (_patches.TryGetValue(id, out var patch))
        {
            if (relief)
            {
                Relief!.Request(id, id.Level + distance / 1e6);
                // Rebuilt when the relief's tiles changed since (within the frame's budget).
                if ((!ReferenceEquals(patch.Relief, Relief) || patch.ReliefVersion != Relief.Version) && _built < BuildBudget)
                    patch = Build(id);
            }
            else if (patch.Relief is not null && _built < BuildBudget)
            {
                patch = Build(id); // the relief moved away: back to the ellipsoid
            }
            patch.LastUsed = _frame;
            _selected.Add(patch);
        }
    }

    /// <summary>The four children have meshes, or can be built within this frame's budget.</summary>
    private bool ChildrenReady(TileId id)
    {
        int missing = 0;
        for (int q = 0; q < 4; q++)
        {
            if (!_patches.ContainsKey(id.Child(q & 1, q >> 1)))
                missing++;
        }
        if (missing == 0)
            return true;
        if (_built + missing > BuildBudget || _patches.Count + missing > MaxPatches + 64)
            return false;
        for (int q = 0; q < 4; q++)
        {
            var child = id.Child(q & 1, q >> 1);
            if (!_patches.ContainsKey(child))
                Build(child);
        }
        return true;
    }

    /// <summary>Bounding sphere of a tile's surface on the ellipsoid: its centre point, and the farthest of its corners and edge midpoints.</summary>
    private static (Vec3d Centre, double Radius) Bounds(TileId id)
    {
        double north = id.North, south = id.South, west = id.West, east = id.East;
        double midLat = 0.5 * (north + south), midLon = 0.5 * (west + east);
        var centre = Wgs84.GeodeticToEcef(GeodeticPosition.FromDegrees(midLat, midLon, 0));
        double r2 = 0;
        Span<double> lats = [north, midLat, south];
        Span<double> lons = [west, midLon, east];
        for (int a = 0; a < 3; a++)
        {
            for (int b = 0; b < 3; b++)
            {
                if (a == 1 && b == 1)
                    continue;
                var p = Wgs84.GeodeticToEcef(GeodeticPosition.FromDegrees(lats[a], lons[b], 0));
                r2 = Math.Max(r2, (p - centre).LengthSquared);
            }
        }
        // The surface bulges above the chords between the samples: add the sagitta of half the tile's span.
        double sagitta = Wgs84.SemiMajorAxis * (1 - Math.Cos(id.Span * Math.PI / 360));
        return (centre, Math.Sqrt(r2) + sagitta);
    }

    private Patch Build(TileId id)
    {
        _built++;
        if (!_patches.TryGetValue(id, out var patch))
        {
            patch = _freePatches.Count > 0 ? _freePatches.Pop() : new Patch
            {
                Vertices = new VertexBuffer(_device, PatchVertex.Declaration, PatchVertices, BufferUsage.WriteOnly),
            };
            _patches[id] = patch;
        }
        double north = id.North, west = id.West, span = id.Span;
        var origin = Wgs84.GeodeticToEcef(GeodeticPosition.FromDegrees(north - 0.5 * span, west + 0.5 * span, 0));
        var (centre, radius) = Bounds(id);
        var relief = Relief is { } r && r.Covers(centre, radius) ? r : null;
        // Positions on a grid one cell wider than the patch on every side: central differences give the normals at the
        // patch's own edges too, so neighbouring patches shade their shared edge alike.
        for (int j = -1; j <= VerticesPerSide; j++)
        {
            double lat = Math.Clamp(north - span * j / PatchCells, -90, 90);
            for (int i = -1; i <= VerticesPerSide; i++)
            {
                double lon = west + span * i / PatchCells;
                double h = relief?.HeightAt(lat, lon) ?? 0;
                _grid[(j + 1) * (VerticesPerSide + 2) + i + 1] = Wgs84.GeodeticToEcef(GeodeticPosition.FromDegrees(lat, lon, h));
            }
        }
        const int stride = VerticesPerSide + 2;
        for (int j = 0; j < VerticesPerSide; j++)
        {
            for (int i = 0; i < VerticesPerSide; i++)
            {
                int g = (j + 1) * stride + i + 1;
                var p = _grid[g];
                // East × north = up: rows run south, columns east.
                var normal = Vec3d.Cross(_grid[g + 1] - _grid[g - 1], _grid[g - stride] - _grid[g + stride]);
                normal = normal.LengthSquared > 1e-12 ? normal.Normalized() : p.Normalized();
                var local = p - origin;
                _scratch[j * VerticesPerSide + i] = new PatchVertex(new Vector3((float)local.X, (float)local.Y, (float)local.Z),
                    new Vector2(i / (float)PatchCells, j / (float)PatchCells), normal.ToVector3());
            }
        }
        // Skirts: the edge vertices lowered towards the Earth's centre by 2 % of the patch's width (50 m … 3 km), deeper
        // than any crack a neighbour of another level leaves.
        double depth = Math.Clamp(span * TileId.MetresPerDegree * 0.02, 50, 3000);
        for (int edge = 0; edge < 4; edge++)
        {
            for (int k = 0; k < VerticesPerSide; k++)
            {
                var v = _scratch[EdgeVertex(edge, k)];
                var world = origin + new Vec3d(v.Position.X, v.Position.Y, v.Position.Z);
                var lowered = world - world.Normalized() * depth - origin;
                _scratch[SurfaceVertices + edge * VerticesPerSide + k] = new PatchVertex(
                    new Vector3((float)lowered.X, (float)lowered.Y, (float)lowered.Z), v.Uv, v.Normal);
            }
        }
        patch.Vertices.SetData(_scratch);
        patch.Id = id;
        patch.Origin = origin;
        patch.LastUsed = _frame;
        patch.Relief = relief;
        patch.ReliefVersion = relief?.Version ?? 0;
        return patch;
    }

    private void Evict()
    {
        if (_patches.Count <= MaxPatches)
            return;
        // Least recently used first: packed (last use, index) keys sorted as plain longs, which allocates nothing.
        _evictIds.Clear();
        foreach (var (id, patch) in _patches)
        {
            if (id.Level > RootLevel && patch.LastUsed < _frame - 2 && _evictIds.Count < _evictKeys.Length)
            {
                _evictKeys[_evictIds.Count] = (patch.LastUsed << 16) | (uint)_evictIds.Count;
                _evictIds.Add(id);
            }
        }
        var keys = _evictKeys.AsSpan(0, _evictIds.Count);
        keys.Sort();
        int excess = _patches.Count - MaxPatches * 9 / 10;
        for (int k = 0; k < keys.Length && k < excess; k++)
        {
            var id = _evictIds[(int)(keys[k] & 0xFFFF)];
            var patch = _patches[id];
            _patches.Remove(id);
            _freePatches.Push(patch);
        }
    }

    /// <summary>A double as a float plus the float of the remainder (the marker shader adds them back after subtracting the camera's).</summary>
    public static (float High, float Low) Split(double value)
    {
        float high = (float)value;
        return (high, (float)(value - high));
    }

    /// <inheritdoc />
    public void Dispose()
    {
        foreach (var patch in _patches.Values)
            patch.Vertices.Dispose();
        foreach (var patch in _freePatches)
            patch.Vertices.Dispose();
        _patches.Clear();
        _patchIndices.Dispose();
        _markerCorners.Dispose();
        _markerIndices.Dispose();
        _markerInstances.Dispose();
        _triangle.Dispose();
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private readonly struct PatchVertex(Vector3 position, Vector2 uv, Vector3 normal) : IVertexType
    {
        public static readonly VertexDeclaration Declaration = new(
            new VertexElement(0, VertexElementFormat.Vector3, VertexElementUsage.Position, 0),
            new VertexElement(12, VertexElementFormat.Vector2, VertexElementUsage.TextureCoordinate, 0),
            new VertexElement(20, VertexElementFormat.Vector3, VertexElementUsage.Normal, 0));

        public readonly Vector3 Position = position;
        public readonly Vector2 Uv = uv;
        public readonly Vector3 Normal = normal;

        VertexDeclaration IVertexType.VertexDeclaration => Declaration;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private readonly struct CornerVertex(float x, float y) : IVertexType
    {
        public static readonly VertexDeclaration Declaration = new(
            new VertexElement(0, VertexElementFormat.Vector2, VertexElementUsage.Position, 0));

        public readonly Vector2 Corner = new(x, y);

        VertexDeclaration IVertexType.VertexDeclaration => Declaration;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private readonly struct MarkerInstance(Vector3 high, Vector3 low, Vector4 info) : IVertexType
    {
        public static readonly VertexDeclaration Declaration = new(
            new VertexElement(0, VertexElementFormat.Vector3, VertexElementUsage.TextureCoordinate, 1),
            new VertexElement(12, VertexElementFormat.Vector3, VertexElementUsage.TextureCoordinate, 2),
            new VertexElement(24, VertexElementFormat.Vector4, VertexElementUsage.TextureCoordinate, 3));

        public readonly Vector3 High = high;
        public readonly Vector3 Low = low;
        public readonly Vector4 Info = info;

        VertexDeclaration IVertexType.VertexDeclaration => Declaration;
    }
}
