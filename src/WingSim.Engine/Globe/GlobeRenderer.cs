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
/// Draws the flight setup's globe (<c>Globe.fx</c>) into the bound target: the atmosphere and deep space (one full-screen
/// pass), the Earth's surface as geographic patches (the <see cref="TileId"/> quadtree from level 2, refined until a patch
/// covers about <see cref="SplitPixels"/> pixels, horizon- and frustum-culled, each draped with the finest resident
/// imagery of <see cref="GlobeImagery"/>), and every airport marker in one instanced draw (positions as two float parts,
/// so markers do not jitter at the airport scale).
/// <para>
/// A patch is a 33 × 33 grid on the WGS-84 ellipsoid, in metres about its centre (the centre minus the camera is formed in
/// double each frame), built on the main thread within <see cref="BuildBudget"/> patches a frame and recycled from a pool,
/// so nothing allocates once the view has been visited. The surface is convex and the patches do not overlap, so no depth
/// buffer is needed: back faces are culled, and the markers' own horizon test hides the far side.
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
    private const int MaxPatches = 640;

    private sealed class Patch
    {
        public TileId Id;
        public VertexBuffer Vertices = null!;
        public Vec3d Origin;
        public long LastUsed;
    }

    private readonly GraphicsDevice _device;
    private readonly Effect _effect;
    private readonly GlobeImagery _imagery;
    private readonly FullScreenTriangle _triangle;
    private readonly IndexBuffer _patchIndices;
    private readonly Dictionary<TileId, Patch> _patches = [];
    private readonly Stack<Patch> _freePatches = new();
    private readonly List<Patch> _selected = new(256);
    private readonly List<(TileId Id, long LastUsed)> _evictScratch = [];
    private readonly PatchVertex[] _scratch = new PatchVertex[VerticesPerSide * VerticesPerSide];
    private readonly TerrainFrustum _frustum = new();
    private readonly EffectTechnique _atmosphere, _surface, _markers;
    private readonly EffectParameter? _viewProj, _cameraKm, _cameraHigh, _cameraLow, _sun, _viewRight, _viewUp, _viewBack, _viewport;
    private readonly EffectParameter? _range0, _range1, _markerState, _patchOffset, _imageryTransform, _imageryTexture;
    private readonly VertexBuffer _markerCorners;
    private readonly IndexBuffer _markerIndices;
    private VertexBuffer? _markerInstances;
    private readonly VertexBufferBinding[] _markerBindings = new VertexBufferBinding[2];
    private int _markerCount;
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
        _range0 = p["MarkerRange0"];
        _range1 = p["MarkerRange1"];
        _markerState = p["MarkerState"];
        _patchOffset = p["PatchOffset"];
        _imageryTransform = p["ImageryTransform"];
        _imageryTexture = p["Imagery"];

        // Two triangles per cell, clockwise seen from outside (rows run north to south, columns west to east).
        var indices = new ushort[PatchCells * PatchCells * 6];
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
        _patchIndices = new IndexBuffer(device, IndexElementSize.SixteenBits, indices.Length, BufferUsage.WriteOnly);
        _patchIndices.SetData(indices);

        _markerCorners = new VertexBuffer(device, CornerVertex.Declaration, 4, BufferUsage.WriteOnly);
        _markerCorners.SetData(new[] { new CornerVertex(-1, -1), new CornerVertex(1, -1), new CornerVertex(1, 1), new CornerVertex(-1, 1) });
        _markerIndices = new IndexBuffer(device, IndexElementSize.SixteenBits, 6, BufferUsage.WriteOnly);
        _markerIndices.SetData(new ushort[] { 0, 1, 2, 0, 2, 3 });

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

    /// <summary>The marker positions to draw (from <see cref="GlobeMarkerLayout.Ecef"/>); the marker index is the position's index.</summary>
    public void SetMarkers(GlobeMarkerLayout layout)
    {
        ArgumentNullException.ThrowIfNull(layout);
        var ecef = layout.Ecef;
        var classes = layout.Markers.Classes;
        _markerInstances?.Dispose();
        _markerInstances = null;
        _markerCount = ecef.Length;
        if (_markerCount == 0)
            return;
        var data = new MarkerInstance[_markerCount];
        for (int i = 0; i < data.Length; i++)
        {
            var (hx, lx) = Split(ecef[i].X);
            var (hy, ly) = Split(ecef[i].Y);
            var (hz, lz) = Split(ecef[i].Z);
            data[i] = new MarkerInstance(new Vector3(hx, hy, hz), new Vector3(lx, ly, lz), new Vector4((float)classes[i], i, 0, 0));
        }
        _markerInstances = new VertexBuffer(_device, MarkerInstance.Declaration, data.Length, BufferUsage.WriteOnly);
        _markerInstances.SetData(data);
        _markerBindings[0] = new VertexBufferBinding(_markerCorners, 0, 0);
        _markerBindings[1] = new VertexBufferBinding(_markerInstances, 0, 1);
    }

    /// <summary>Draws the globe for <paramref name="view"/> into the bound target (which it clears).</summary>
    public void Draw(in GlobeView view, in GlobeDrawState state)
    {
        _frame++;
        _view = view;
        _camera = view.CameraEcef;
        _imagery.BeginFrame();
        _built = 0;
        _frustum.Set(view.ViewProjection.ToNumerics());

        // Frame constants.
        _viewProj?.SetValue(view.ViewProjection);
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
        _range0?.SetValue(new Vector4(
            (float)GlobeMarkerLayout.VisibleDistance(World.Airports.AirportMarkerClass.Large),
            (float)GlobeMarkerLayout.VisibleDistance(World.Airports.AirportMarkerClass.Medium),
            (float)GlobeMarkerLayout.VisibleDistance(World.Airports.AirportMarkerClass.Small),
            (float)GlobeMarkerLayout.VisibleDistance(World.Airports.AirportMarkerClass.Unpaved)));
        _range1?.SetValue(new Vector4(
            (float)GlobeMarkerLayout.VisibleDistance(World.Airports.AirportMarkerClass.Seaplane),
            (float)GlobeMarkerLayout.VisibleDistance(World.Airports.AirportMarkerClass.Heliport), state.MarkerScale, state.Time));
        _markerState?.SetValue(new Vector4(state.SelectedMarker, state.HoveredMarker, 0, 0));

        _device.Clear(Color.Black);
        _device.DepthStencilState = DepthStencilState.None;
        _device.BlendState = BlendState.Opaque;
        _device.RasterizerState = RasterizerState.CullNone;
        _device.SamplerStates[0] = SamplerState.LinearClamp;

        // Space, the limb and the haze in front of the ground.
        _effect.CurrentTechnique = _atmosphere;
        _triangle.Draw(_effect);

        // The surface.
        Select();
        _effect.CurrentTechnique = _surface;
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
            _device.DrawIndexedPrimitives(PrimitiveType.TriangleList, 0, 0, PatchCells * PatchCells * 2);
        }
        _device.RasterizerState = RasterizerState.CullNone;

        // Markers.
        if (_markerInstances is not null)
        {
            _effect.CurrentTechnique = _markers;
            _device.BlendState = BlendState.AlphaBlend;
            _device.SetVertexBuffers(_markerBindings);
            _device.Indices = _markerIndices;
            _effect.CurrentTechnique.Passes[0].Apply();
            _device.DrawInstancedPrimitives(PrimitiveType.TriangleList, 0, 0, 2, _markerCount);
            _device.BlendState = BlendState.Opaque;
        }
        _device.Textures[0] = null;
        Evict();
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
        // Behind the horizon: the whole bounding sphere below the tangent plane through its nearest point.
        double cr = _camera.Length;
        if (Vec3d.Dot(centre, _camera) + radius * cr < Wgs84.SemiMinorAxis * Wgs84.SemiMinorAxis * 0.995)
            return;
        var relative = centre - _camera;
        if (_frustum.Outside(relative, radius))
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

    /// <summary>Bounding sphere of a tile's surface: its centre point, and the farthest of its corners and edge midpoints.</summary>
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

    private void Build(TileId id)
    {
        _built++;
        var patch = _freePatches.Count > 0 ? _freePatches.Pop() : new Patch
        {
            Vertices = new VertexBuffer(_device, PatchVertex.Declaration, VerticesPerSide * VerticesPerSide, BufferUsage.WriteOnly),
        };
        double north = id.North, west = id.West, span = id.Span;
        var origin = Wgs84.GeodeticToEcef(GeodeticPosition.FromDegrees(north - 0.5 * span, west + 0.5 * span, 0));
        for (int j = 0; j < VerticesPerSide; j++)
        {
            double lat = Math.Clamp(north - span * j / PatchCells, -90, 90);
            for (int i = 0; i < VerticesPerSide; i++)
            {
                double lon = west + span * i / PatchCells;
                var p = Wgs84.GeodeticToEcef(GeodeticPosition.FromDegrees(lat, lon, 0)) - origin;
                _scratch[j * VerticesPerSide + i] = new PatchVertex(new Vector3((float)p.X, (float)p.Y, (float)p.Z),
                    new Vector2(i / (float)PatchCells, j / (float)PatchCells));
            }
        }
        patch.Vertices.SetData(_scratch);
        patch.Id = id;
        patch.Origin = origin;
        patch.LastUsed = _frame;
        _patches[id] = patch;
    }

    private void Evict()
    {
        if (_patches.Count <= MaxPatches)
            return;
        _evictScratch.Clear();
        foreach (var (id, patch) in _patches)
        {
            if (id.Level > RootLevel && patch.LastUsed < _frame - 2)
                _evictScratch.Add((id, patch.LastUsed));
        }
        _evictScratch.Sort(static (a, b) => a.LastUsed.CompareTo(b.LastUsed));
        int excess = _patches.Count - MaxPatches * 9 / 10;
        for (int k = 0; k < _evictScratch.Count && k < excess; k++)
        {
            var patch = _patches[_evictScratch[k].Id];
            _patches.Remove(_evictScratch[k].Id);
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
        _markerInstances?.Dispose();
        _triangle.Dispose();
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private readonly struct PatchVertex(Vector3 position, Vector2 uv) : IVertexType
    {
        public static readonly VertexDeclaration Declaration = new(
            new VertexElement(0, VertexElementFormat.Vector3, VertexElementUsage.Position, 0),
            new VertexElement(12, VertexElementFormat.Vector2, VertexElementUsage.TextureCoordinate, 0));

        public readonly Vector3 Position = position;
        public readonly Vector2 Uv = uv;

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
