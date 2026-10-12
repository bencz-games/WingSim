using WingSim.Engine.Graphics.Airport;
using WingSim.World.Airports;
using WingSim.World.Airports.Geometry;
using Xunit.Abstractions;

namespace WingSim.Tests;

/// <summary>
/// The pavement's geometric cost: service roads as lean strips that cover their own area once and stay off the
/// aprons and runways, skirts only on edges with nothing under them, and the per-layer ranges the two-pass renderer
/// (layer pre-pass, then each layer only where it is visible) draws. Pavement.fx writes its depth, so every triangle
/// and every covered pixel of every stacked layer used to be shaded in full.
/// </summary>
public class PavementCostTests(ITestOutputHelper output)
{
    private static double Area(PavementGeometry s, SurfacePiece piece)
    {
        double area = 0;
        for (int k = piece.FirstIndex; k < piece.FirstIndex + piece.IndexCount; k += 3)
        {
            var a = s.Vertices[s.Indices[k]].Position;
            var b = s.Vertices[s.Indices[k + 1]].Position;
            var c = s.Vertices[s.Indices[k + 2]].Position;
            area += Math.Abs(Polygons.Cross(a, b, c)) * 0.5;
        }
        return area;
    }

    private static bool IsRoad(SurfacePiece p) => p.Kind == PavementKind.Plain && p.Layer == PavementGeometry.LayerApron && p.Centreline is not null;

    [Fact]
    public void ServiceRoadsAreLeanStripsOffTheAprons()
    {
        // The fixture's 6 m road: 1 000 m west–east, 270 m south, then east into the apron (from east 800): clipped there.
        var layout = AirportDataTests.SyntheticOsmLayout();
        var s = layout.Surface;
        var roads = s.Pieces.Where(IsRoad).ToList();
        Assert.NotEmpty(roads);
        double length = roads.Sum(p => AirportFurniture.Length(p.Centreline!));
        double area = roads.Sum(p => Area(s, p));
        int triangles = roads.Sum(p => p.IndexCount / 3);
        output.WriteLine($"road: {length:0} m, {area:0} m², {triangles} triangles");
        Assert.InRange(length, 1365, 1380);
        // Pixels: the strips cover the road once (6 m wide; round ends and joins add < 1 %).
        Assert.InRange(area, length * 6 * 0.98, length * 6 * 1.03);
        // Triangles: 20 m segments, not a 5 m polyline with a round join at every vertex (2 500 here before).
        Assert.True(triangles <= 0.15 * length, $"{triangles} triangles for {length:0} m of road");
        // Nothing of it on the apron.
        Assert.True(s.TryLocate(new PlanPoint(850, 380), out var piece));
        Assert.False(IsRoad(piece));
        Assert.Equal(PavementKind.Apron, piece.Kind);
    }

    [Fact]
    public void SkirtsCloseOnlyEdgesWithNothingUnderThem()
    {
        var layout = AirportDataTests.SyntheticOsmLayout();
        var s = layout.Surface;
        var (_, _) = PavementMesh.Build(layout, out var ranges);
        int skirts = ranges.Where(r => r.Variant is PavementMesh.Variant.SkirtAsphalt or PavementMesh.Variant.SkirtConcrete).Sum(r => r.Triangles);
        int total = ranges.Sum(r => r.Triangles);
        output.WriteLine($"skirts {skirts} of {total} triangles");
        Assert.True(skirts < 0.35 * total, $"skirts {skirts} of {total} triangles");

        int open = 0;
        foreach (var piece in s.Pieces.Where(p => p.Visible && p.IndexCount > 0))
        {
            bool line = piece.Kind == PavementKind.Taxiway && piece.HalfWidth < 1 && piece.Layer >= PavementGeometry.LayerLine;
            foreach (var (a, b, third) in BoundaryEdges(s, piece))
            {
                bool needs = PavementMesh.NeedsSkirt(s, piece, a, b, third);
                if (line)
                    Assert.False(needs, $"painted line edge {a}–{b} over its taxiway got a skirt");
                if (piece.Kind == PavementKind.Runway && needs)
                    open++;
            }
        }
        Assert.True(open > 0, "the runway's edges over the grass keep their skirts");
    }

    [Fact]
    public void RangesComeByVariantThenLayerWithNonZeroStencils()
    {
        var layout = AirportDataTests.SyntheticOsmLayout();
        var (_, indices) = PavementMesh.Build(layout, out var ranges);
        int next = 0;
        for (int i = 0; i < ranges.Length; i++)
        {
            Assert.Equal(next, ranges[i].Start);
            next += ranges[i].Triangles * 3;
            if (i > 0)
                Assert.True((ranges[i - 1].Variant, ranges[i - 1].Layer).CompareTo((ranges[i].Variant, ranges[i].Layer)) < 0);
            int stencil = PavementRenderer.StencilOf(ranges[i].Layer);
            Assert.InRange(stencil, 1, PavementRenderer.MaxStencilLayer); // the terrain skips every non-zero stencil
        }
        Assert.Equal(indices.Length, next);
        Assert.Equal(ranges.Select(r => r.Layer).Distinct().Count(), ranges.Select(r => PavementRenderer.StencilOf(r.Layer)).Distinct().Count());
    }

    private static IEnumerable<(PlanPoint A, PlanPoint B, PlanPoint Third)> BoundaryEdges(PavementGeometry s, SurfacePiece piece)
    {
        var use = new Dictionary<(int, int), (int N, int Third)>();
        for (int k = piece.FirstIndex; k < piece.FirstIndex + piece.IndexCount; k += 3)
        {
            for (int e = 0; e < 3; e++)
            {
                int a = s.Indices[k + e], b = s.Indices[k + (e + 1) % 3], c = s.Indices[k + (e + 2) % 3];
                var key = a < b ? (a, b) : (b, a);
                use[key] = (use.GetValueOrDefault(key).N + 1, c);
            }
        }
        foreach (var (key, (n, third)) in use)
        {
            if (n == 1)
                yield return (s.Vertices[key.Item1].Position, s.Vertices[key.Item2].Position, s.Vertices[third].Position);
        }
    }
}
