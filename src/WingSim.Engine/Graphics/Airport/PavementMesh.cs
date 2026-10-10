using System.Runtime.InteropServices;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using WingSim.World.Airports;

namespace WingSim.Engine.Graphics.Airport;

/// <summary>
/// Vertex of the pavement mesh (Ground.fx, technique Pavement). Markings are not geometry: every vertex
/// carries its element's local (along, across) coordinates and the parameters the pixel shader needs to
/// paint the ICAO markings analytically.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 1)]
public readonly struct PavementVertex(Vector4 position, Vector4 coords, Vector4 info, Vector4 info2) : IVertexType
{
    public static readonly VertexDeclaration Declaration = new(
        new VertexElement(0, VertexElementFormat.Vector4, VertexElementUsage.Position, 0),
        new VertexElement(16, VertexElementFormat.Vector4, VertexElementUsage.TextureCoordinate, 0),
        new VertexElement(32, VertexElementFormat.Vector4, VertexElementUsage.TextureCoordinate, 1),
        new VertexElement(48, VertexElementFormat.Vector4, VertexElementUsage.TextureCoordinate, 2));

    /// <summary>xyz: render position relative to the plan origin (curved onto the ellipsoid), m; w: depth layer.</summary>
    public readonly Vector4 Position = position;

    /// <summary>xy: element (along, across), zw: plan render xz (texture space), m.</summary>
    public readonly Vector4 Coords = coords;

    /// <summary>Kind, element length, half width, kind parameter (holding position / stand spacing).</summary>
    public readonly Vector4 Info = info;

    /// <summary>Runway index (marking atlas block), unused, element heading (rad, for the pixel footprint), taxiway cross-line flags.</summary>
    public readonly Vector4 Info2 = info2;

    VertexDeclaration IVertexType.VertexDeclaration => Declaration;
}

/// <summary>
/// Builds the static pavement mesh of an <see cref="AirportLayout"/>: one tessellated quad strip per
/// <see cref="PavementElement"/>, bent onto the ellipsoid (≤ 40 m cells keep the chord sag below 0.1 mm),
/// 1 cm above the terrain. Overlapping strips are ordered by a depth layer (<see cref="Layer"/>): each layer
/// sits 4 mm above the previous one (resolves the overlap near the camera, where a grazing view needs
/// geometric separation) and the pixel shader adds a log-depth bias per layer (resolves it far away,
/// where 4 mm is below the depth precision). The runway ends up 3.8 cm above the terrain.
/// </summary>
public static class PavementMesh
{
    /// <summary>Maximum cell size along and across an element, m.</summary>
    public const double CellSize = 40;

    /// <summary>Height of the lowest pavement layer above the terrain, and the step between layers, m.</summary>
    public const double BaseLift = 0.01, LayerLift = 0.004;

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

    /// <summary>Builds the mesh; <paramref name="ranges"/> receives (first index, triangle count) per <see cref="Variant"/>.</summary>
    public static (PavementVertex[] Vertices, int[] Indices) Build(AirportLayout layout, out (int Start, int Triangles)[] ranges)
    {
        var vertices = new List<PavementVertex>();
        var runs = new List<int>[4];
        for (int k = 0; k < runs.Length; k++)
            runs[k] = [];
        var elements = layout.Elements;
        for (int e = 0; e < elements.Count; e++)
        {
            var el = elements[e];
            var (info, info2) = Parameters(layout, el);
            float layer = Layer(layout, el);
            bool runway = el.Kind == PavementKind.Runway;
            foreach (var (s0, s1, isConcrete) in Pieces(layout, el))
            {
                var variant = runway ? (isConcrete ? Variant.RunwayConcrete : Variant.RunwayAsphalt)
                                     : (isConcrete ? Variant.OtherConcrete : Variant.OtherAsphalt);
                AddStrip(vertices, runs[(int)variant], layout, el, s0, s1, layer, info, info2);
            }
        }
        var indices = new List<int>();
        ranges = new (int, int)[runs.Length];
        for (int k = 0; k < runs.Length; k++)
        {
            ranges[k] = (indices.Count, runs[k].Count / 3);
            indices.AddRange(runs[k]);
        }
        return (vertices.ToArray(), indices.ToArray());
    }

    /// <summary>Material pieces of an element along its axis: concrete aprons and runway end slabs, asphalt elsewhere.</summary>
    private static IEnumerable<(double Start, double End, bool Concrete)> Pieces(AirportLayout layout, PavementElement el)
    {
        if (el.Kind == PavementKind.Apron)
        {
            yield return (el.Start, el.End, true);
            yield break;
        }
        double c = el.Kind == PavementKind.Runway ? layout.Runways[el.Owner].ConcreteEndLength : 0;
        if (c <= 0 || el.Length <= 2 * c)
        {
            yield return (el.Start, el.End, false);
            yield break;
        }
        yield return (el.Start, el.Start + c, true);
        yield return (el.Start + c, el.End - c, false);
        yield return (el.End - c, el.End, true);
    }

    /// <summary>
    /// Depth layer of an element: shoulders 1–2, blast pads 3, aprons 4, parallel taxiways 5, connectors and
    /// apron links 6 (they cross the parallel taxiway), runways 7.
    /// </summary>
    public static int Layer(AirportLayout layout, PavementElement el) => el.Kind switch
    {
        PavementKind.RunwayShoulder => 1,
        PavementKind.TaxiwayShoulder => 2,
        PavementKind.BlastPad => 3,
        PavementKind.Apron => 4,
        PavementKind.Taxiway => layout.Taxiways[el.Owner].Role == TaxiwayRole.Parallel ? 5 : 6,
        _ => 7,
    };

    private static void AddStrip(List<PavementVertex> vertices, List<int> indices, AirportLayout layout, PavementElement el,
        double s0, double s1, float layer, Vector4 info, Vector4 info2)
    {
        double lift = BaseLift + LayerLift * layer;
        double hw = el.HalfWidth;
        int na = Math.Max(1, (int)Math.Ceiling((s1 - s0) / CellSize));
        int nc = Math.Max(2, (int)Math.Ceiling(2 * hw / CellSize));
        int baseIndex = vertices.Count;
        for (int i = 0; i <= na; i++)
        {
            double s = s0 + (s1 - s0) * i / na;
            for (int j = 0; j <= nc; j++)
            {
                double t = el.Offset - hw + 2 * hw * j / nc;
                var p = el.ToPlan(s, t);
                double y = -layout.Curvature.Drop(p.East, p.North) + lift;
                var position = new Vector4((float)p.East, (float)y, (float)-p.North, layer);
                vertices.Add(new PavementVertex(position, new Vector4((float)s, (float)t, position.X, position.Z), info, info2));
            }
        }
        for (int i = 0; i < na; i++)
        {
            for (int j = 0; j < nc; j++)
            {
                int a = baseIndex + i * (nc + 1) + j;
                int b = a + nc + 1;
                indices.AddRange([a, b, b + 1, a, b + 1, a + 1]);
            }
        }
    }

    private static (Vector4 Info, Vector4 Info2) Parameters(AirportLayout layout, PavementElement el)
    {
        float kind = (int)el.Kind;
        switch (el.Kind)
        {
            case PavementKind.Runway or PavementKind.RunwayShoulder or PavementKind.BlastPad:
            {
                var r = layout.Runways[el.Owner];
                return (new Vector4(kind, (float)r.Runway.Length, (float)el.OuterHalfWidth, 0),
                    new Vector4(el.Owner, 0, (float)el.Heading, 0));
            }
            case PavementKind.Taxiway or PavementKind.TaxiwayShoulder:
            {
                var t = layout.Taxiways[el.Owner];
                // Cross lines where the segment meets another taxiway's (or the apron taxilane's) centre line.
                int flags = t.Role switch
                {
                    TaxiwayRole.Connector => 2,
                    TaxiwayRole.ApronLink => 3,
                    _ => 0,
                };
                return (new Vector4(kind, (float)t.Length, (float)el.OuterHalfWidth, (float)(t.HoldingPosition ?? -1)),
                    new Vector4(0, 0, (float)el.Heading, flags));
            }
            default:
            {
                var a = layout.Aprons[el.Owner];
                return (new Vector4(kind, (float)a.Length, (float)el.HalfWidth, (float)a.StandSpacing), new Vector4(0, 0, (float)el.Heading, 0));
            }
        }
    }
}
