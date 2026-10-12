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
    /// (runway: atlas markings and rubber; other: taxiway, apron and blast-pad lines). Splitting them keeps
    /// each pixel shader within the 224 constant registers of ps_3_0 and drops dead code per variant.
    /// </summary>
    public enum Variant
    {
        RunwayAsphalt,
        RunwayConcrete,
        OtherAsphalt,
        OtherConcrete,
    }

    /// <summary>Depth of the skirts below a piece's edges, beyond its own lift, m.</summary>
    public const double SkirtDepth = 0.3;

    /// <summary>
    /// Skirts: a vertical strip down from every boundary edge of a piece (an edge of only one of its triangles), to
    /// <see cref="SkirtDepth"/> below the flattened terrain. Pieces are stacked in 4 mm layers (a runway sits some
    /// 6 cm above its shoulders) and the terrain under the pavement is not drawn, so the step at a seam showed what
    /// lay far behind — a thin dark-blue line along every runway edge seen from low down. The skirt carries its
    /// edge's own attributes, so it shades like the surface it closes.
    /// </summary>
    private static void AddSkirts(SurfacePiece piece, List<PavementVertex> vertices, List<int> run, Dictionary<int, int> remap,
        Dictionary<(int, int), int> edgeUse, IReadOnlyList<int> srcIndex, double lift)
    {
        edgeUse.Clear();
        for (int i = piece.FirstIndex; i < piece.FirstIndex + piece.IndexCount; i += 3)
        {
            for (int k = 0; k < 3; k++)
            {
                int a = srcIndex[i + k], b = srcIndex[i + (k + 1) % 3];
                var key = a < b ? (a, b) : (b, a);
                edgeUse[key] = edgeUse.GetValueOrDefault(key) + 1;
            }
        }
        float drop = (float)(lift + SkirtDepth);
        foreach (var (key, count) in edgeUse)
        {
            if (count != 1)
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

    /// <summary>Builds the mesh; <paramref name="ranges"/> receives (first index, triangle count) per <see cref="Variant"/>.</summary>
    public static (PavementVertex[] Vertices, int[] Indices) Build(AirportLayout layout, out (int Start, int Triangles)[] ranges)
    {
        var surface = layout.Surface;
        var src = surface.Vertices;
        var srcIndex = surface.Indices;
        var vertices = new List<PavementVertex>(src.Count);
        var runs = new List<int>[4];
        for (int k = 0; k < runs.Length; k++)
            runs[k] = [];
        var remap = new Dictionary<int, int>();
        var edgeUse = new Dictionary<(int, int), int>();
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
            var run = runs[(int)variant];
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
            AddSkirts(piece, vertices, run, remap, edgeUse, srcIndex, lift);
        }
        var indices = new List<int>();
        ranges = new (int, int)[runs.Length];
        for (int k = 0; k < runs.Length; k++)
        {
            ranges[k] = (indices.Count, runs[k].Count / 3);
            indices.AddRange(runs[k]);
        }
        return ([.. vertices], [.. indices]);
    }
}
