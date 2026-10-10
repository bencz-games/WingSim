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

    /// <summary>Designator codes of both ends, concrete end length, taxiway cross-line flags.</summary>
    public readonly Vector4 Info2 = info2;

    VertexDeclaration IVertexType.VertexDeclaration => Declaration;
}

/// <summary>
/// Builds the static pavement mesh of an <see cref="AirportLayout"/>: one tessellated quad strip per
/// <see cref="PavementElement"/>, bent onto the ellipsoid (≤ 40 m cells keep the chord sag below 0.1 mm),
/// 1 cm above the terrain. Overlapping strips are ordered by a depth layer (kind, then order inside the
/// kind) that the pixel shader turns into a log-depth bias: a geometric stack fine enough to keep the
/// wheels on the paint would z-fight at 10 NM, a coarse one would float the runway visibly.
/// </summary>
public static class PavementMesh
{
    /// <summary>Maximum cell size along and across an element, m.</summary>
    public const double CellSize = 40;

    public static (PavementVertex[] Vertices, int[] Indices) Build(AirportLayout layout)
    {
        var vertices = new List<PavementVertex>();
        var indices = new List<int>();
        var elements = layout.Elements;
        int ordinal = 0;
        for (int e = 0; e < elements.Count; e++)
        {
            var el = elements[e];
            var (info, info2) = Parameters(layout, el);
            // Layer: kind order first, then element order inside a kind (connectors over the parallel taxiway).
            ordinal = e > 0 && elements[e - 1].Kind == el.Kind ? Math.Min(ordinal + 1, 7) : 0;
            float layer = 1 + (int)el.Kind * 8 + ordinal;
            const double lift = 0.01;
            double hw = el.HalfWidth;
            int na = Math.Max(1, (int)Math.Ceiling(el.Length / CellSize));
            int nc = Math.Max(2, (int)Math.Ceiling(2 * hw / CellSize));
            int baseIndex = vertices.Count;
            for (int i = 0; i <= na; i++)
            {
                double s = el.Start + el.Length * i / na;
                for (int j = 0; j <= nc; j++)
                {
                    double t = -hw + 2 * hw * j / nc;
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
        return (vertices.ToArray(), indices.ToArray());
    }

    /// <summary>Designator code for the shader: number + 100 × letter (1 L, 2 R, 3 C).</summary>
    public static float DesignatorCode(RunwayEnd end) =>
        end.Number + 100 * end.Letter switch { 'L' => 1, 'R' => 2, 'C' => 3, _ => 0 };

    private static (Vector4 Info, Vector4 Info2) Parameters(AirportLayout layout, PavementElement el)
    {
        float kind = (int)el.Kind;
        switch (el.Kind)
        {
            case PavementKind.Runway or PavementKind.RunwayShoulder or PavementKind.BlastPad:
            {
                var r = layout.Runways[el.Owner];
                return (new Vector4(kind, (float)r.Runway.Length, (float)el.HalfWidth, 0),
                    new Vector4(DesignatorCode(r.Primary), DesignatorCode(r.Reciprocal), (float)r.ConcreteEndLength, 0));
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
                return (new Vector4(kind, (float)t.Length, (float)el.HalfWidth, (float)(t.HoldingPosition ?? -1)),
                    new Vector4(0, 0, 0, flags));
            }
            default:
            {
                var a = layout.Aprons[el.Owner];
                return (new Vector4(kind, (float)a.Length, (float)el.HalfWidth, (float)a.StandSpacing), Vector4.Zero);
            }
        }
    }
}
