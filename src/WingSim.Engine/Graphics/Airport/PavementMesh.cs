using System.Runtime.InteropServices;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using WingSim.World.Airports;

namespace WingSim.Engine.Graphics.Airport;

/// <summary>
/// Vertex of the pavement mesh (Pavement.fx). Markings are not geometry: every vertex carries its piece's
/// local (along, across) coordinates and the parameters the pixel shader needs to paint the ICAO markings
/// analytically.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 1)]
public readonly struct PavementVertex(Vector4 position, Vector4 coords, Vector4 info, Vector4 info2) : IVertexType
{
    public static readonly VertexDeclaration Declaration = new(
        new VertexElement(0, VertexElementFormat.Vector4, VertexElementUsage.Position, 0),
        new VertexElement(16, VertexElementFormat.Vector4, VertexElementUsage.TextureCoordinate, 0),
        new VertexElement(32, VertexElementFormat.Vector4, VertexElementUsage.TextureCoordinate, 1),
        new VertexElement(48, VertexElementFormat.Vector4, VertexElementUsage.TextureCoordinate, 2));

    /// <summary>xyz: position in the airport's plan render axes (curved onto the ellipsoid, on the height field), m; w: depth layer.</summary>
    public readonly Vector4 Position = position;

    /// <summary>xy: piece (along, across), zw: plan render xz (texture space), m.</summary>
    public readonly Vector4 Coords = coords;

    /// <summary>Kind, marking length, half width, kind parameter (holding position / stand spacing).</summary>
    public readonly Vector4 Info = info;

    /// <summary>Runway index (marking atlas block), apron floodlight illuminance (lux), piece axis heading (rad, for the pixel footprint), taxiway cross-line flags.</summary>
    public readonly Vector4 Info2 = info2;

    VertexDeclaration IVertexType.VertexDeclaration => Declaration;
}

/// <summary>
/// Builds the static pavement mesh of an <see cref="AirportLayout"/> from its triangulated surfaces
/// (<see cref="PavementGeometry"/>): every visible piece, bent onto the ellipsoid and laid on the airport's
/// height field (runway profiles and crown), 1 cm above the flattened terrain. Overlapping pieces are
/// ordered by their depth layer: each layer sits 4 mm above the previous one (resolves the overlap near the
/// camera, where a grazing view needs geometric separation) and the pixel shader adds a log-depth bias per
/// layer (resolves it far away, where 4 mm is below the depth precision).
/// </summary>
public static class PavementMesh
{
    /// <summary>Height of the lowest pavement layer above the terrain, and the step between layers, m.</summary>
    public const double BaseLift = LoadedAirport.BaseLift, LayerLift = LoadedAirport.LayerLift;

    /// <summary>
    /// Shader variants of Pavement.fx, one index run each: material (asphalt or concrete) × markings
    /// (runway: atlas markings and rubber; other: taxiway, apron and blast-pad lines). Splitting them drops dead code
    /// and branches per variant (each pixel shader evaluates only its own markings and material). The skirts
    /// have runs of their own, per material, drawn with a flat shader.
    /// </summary>
    public enum Variant
    {
        RunwayAsphalt,
        RunwayConcrete,
        OtherAsphalt,
        OtherConcrete,
        SkirtAsphalt,
        SkirtConcrete,
    }

    /// <summary>Depth of the skirts below a piece's edges, beyond its own lift, m.</summary>
    public const double SkirtDepth = 0.3;

    /// <summary>
    /// Skirts: a vertical strip down from the open boundary edges of a piece, to <see cref="SkirtDepth"/> below the
    /// flattened terrain. Pieces are stacked in 4 mm layers (a runway sits some 6 cm above its shoulders) and the
    /// terrain under the pavement is not drawn, so where nothing lies under a piece's edge the step showed what lay
    /// far behind — a thin dark-blue line along every runway edge seen from low down. Only those edges get a skirt
    /// (<see cref="NeedsSkirt"/>): where a lower piece continues under the edge (a painted line on its taxiway, a
    /// taxiway strip over an apron) the step shows that piece. Skirting every boundary edge made skirts two thirds of
    /// the pavement's triangles (SBGR: 146 000 of 216 000), each shaded in full. The skirt carries its edge's own
    /// attributes, so it shades like the surface it closes.
    /// </summary>
    private static void AddSkirts(PavementGeometry surface, SurfacePiece piece, List<PavementVertex> vertices, List<int> run, Dictionary<int, int> remap,
        Dictionary<(int, int), (int Count, int Third)> edgeUse, IReadOnlyList<int> srcIndex, double lift)
    {
        edgeUse.Clear();
        for (int i = piece.FirstIndex; i < piece.FirstIndex + piece.IndexCount; i += 3)
        {
            for (int k = 0; k < 3; k++)
            {
                int a = srcIndex[i + k], b = srcIndex[i + (k + 1) % 3], c = srcIndex[i + (k + 2) % 3];
                var key = a < b ? (a, b) : (b, a);
                edgeUse[key] = (edgeUse.GetValueOrDefault(key).Count + 1, c);
            }
        }
        float drop = (float)(lift + SkirtDepth);
        var src = surface.Vertices;
        foreach (var (key, (count, third)) in edgeUse)
        {
            if (count != 1 || !NeedsSkirt(surface, piece, src[key.Item1].Position, src[key.Item2].Position, src[third].Position))
                continue;
            int ta = remap[key.Item1], tb = remap[key.Item2];
            int ba = vertices.Count;
            vertices.Add(Lowered(vertices[ta], drop));
            vertices.Add(Lowered(vertices[tb], drop));
            run.Add(ta);
            run.Add(tb);
            run.Add(ba + 1);
            run.Add(ta);
            run.Add(ba + 1);
            run.Add(ba);
        }

        static PavementVertex Lowered(PavementVertex v, float drop) =>
            new(new Vector4(v.Position.X, v.Position.Y - drop, v.Position.Z, v.Position.W), v.Coords, v.Info, v.Info2);
    }

    /// <summary>
    /// Whether a piece's boundary edge a–b (<paramref name="third"/>: the opposite vertex of its triangle) is open
    /// underneath: some point just inside it (5 cm in, at a quarter, half and three quarters along) has no lower
    /// visible piece under it.
    /// </summary>
    public static bool NeedsSkirt(PavementGeometry surface, SurfacePiece piece, PlanPoint a, PlanPoint b, PlanPoint third)
    {
        ArgumentNullException.ThrowIfNull(surface);
        ArgumentNullException.ThrowIfNull(piece);
        double len = PlanPoint.Distance(a, b);
        if (len < 1e-6)
            return false;
        var dir = (b - a) * (1 / len);
        var inward = new PlanPoint(-dir.North, dir.East);
        if (PlanPoint.Dot(inward, third - a) < 0)
            inward *= -1;
        int layer = piece.Layer;
        foreach (double f in (ReadOnlySpan<double>)[0.25, 0.5, 0.75])
        {
            if (!surface.IsPaved(a + (b - a) * f + inward * 0.05, p => p.Layer >= layer))
                return true;
        }
        return false;
    }

    /// <summary>An index range of one shader variant and depth layer (drawn with stencil = layer + 1, see PavementRenderer).</summary>
    public readonly record struct Range(Variant Variant, int Layer, int Start, int Triangles);

    /// <summary>Builds the mesh; <paramref name="ranges"/> receives the index range of every (variant, layer) used, by variant then layer.</summary>
    public static (PavementVertex[] Vertices, int[] Indices) Build(AirportLayout layout, out Range[] ranges)
    {
        var surface = layout.Surface;
        var src = surface.Vertices;
        var srcIndex = surface.Indices;
        var vertices = new List<PavementVertex>(src.Count);
        var runs = new SortedDictionary<(int Variant, int Layer), List<int>>();
        List<int> Run(Variant v, int layer)
        {
            if (!runs.TryGetValue(((int)v, layer), out var list))
                runs[((int)v, layer)] = list = [];
            return list;
        }
        var remap = new Dictionary<int, int>();
        var edgeUse = new Dictionary<(int, int), (int Count, int Third)>();
        var flood = layout.Floodlighting;
        foreach (var piece in surface.Pieces)
        {
            if (!piece.Visible || piece.IndexCount == 0)
                continue;
            bool runway = piece.Kind == PavementKind.Runway;
            bool concrete = piece.Material == PavementMaterial.Concrete;
            var variant = runway ? (concrete ? Variant.RunwayConcrete : Variant.RunwayAsphalt) : (concrete ? Variant.OtherConcrete : Variant.OtherAsphalt);
            var info = new Vector4((int)piece.Kind, piece.Length, piece.HalfWidth, piece.Param);
            double lift = BaseLift + LayerLift * piece.Layer;
            remap.Clear();
            var run = Run(variant, piece.Layer);
            var skirts = Run(concrete ? Variant.SkirtConcrete : Variant.SkirtAsphalt, piece.Layer);
            for (int i = piece.FirstIndex; i < piece.FirstIndex + piece.IndexCount; i++)
            {
                int s = srcIndex[i];
                if (!remap.TryGetValue(s, out int d))
                {
                    var v = src[s];
                    var p = v.Position;
                    double y = layout.HeightOffset(p) - layout.Curvature.Drop(p.East, p.North) + lift;
                    var position = new Vector4((float)p.East, (float)y, (float)-p.North, piece.Layer);
                    float lux = runway ? 0 : (float)flood.Illuminance(p);
                    var info2 = new Vector4(runway ? piece.Owner : 0, lux, v.Heading, piece.Flags);
                    d = vertices.Count;
                    vertices.Add(new PavementVertex(position, new Vector4(v.S, v.T, position.X, position.Z), info, info2));
                    remap[s] = d;
                }
                run.Add(d);
            }
            AddSkirts(surface, piece, vertices, skirts, remap, edgeUse, srcIndex, lift);
        }
        var indices = new List<int>();
        var list = new List<Range>();
        foreach (var ((v, layer), run) in runs)
        {
            if (run.Count == 0)
                continue;
            list.Add(new Range((Variant)v, layer, indices.Count, run.Count / 3));
            indices.AddRange(run);
        }
        ranges = [.. list];
        return ([.. vertices], [.. indices]);
    }
}
