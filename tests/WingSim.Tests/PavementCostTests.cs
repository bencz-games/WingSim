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
        // Nothing of it on the apron (a concrete piece without a centre line).
        Assert.True(s.TryLocate(new PlanPoint(850, 380), out var piece));
        Assert.False(IsRoad(piece));
        Assert.Null(piece.Centreline);
        Assert.Equal(PavementMaterial.Concrete, piece.Material);
    }

    [Fact]
    public void SkirtsCloseOnlyEdgesWithNothingUnderThem()
    {
        var layout = AirportDataTests.SyntheticOsmLayout();
        var s = layout.Surface;
        var (_, _) = PavementMesh.Build(layout, out var ranges);
        int skirts = ranges.Where(r => r.Variant is PavementMesh.Variant.SkirtAsphalt or PavementMesh.Variant.SkirtConcrete).Sum(r => r.Triangles);
        int total = ranges.Sum(r => r.Triangles);

        int open = 0, boundary = 0, runwayOpen = 0;
        foreach (var piece in s.Pieces.Where(p => p.Visible && p.IndexCount > 0))
        {
            bool line = piece.Kind == PavementKind.Taxiway && piece.HalfWidth < 1 && piece.Layer >= PavementGeometry.LayerLine;
            foreach (var (a, b, third) in BoundaryEdges(s, piece))
            {
                boundary++;
                bool needs = PavementMesh.NeedsSkirt(s, piece, a, b, third);
                if (line)
                    Assert.False(needs, $"painted line edge {a}–{b} over its taxiway got a skirt");
                if (needs)
                    open++;
                if (piece.Kind == PavementKind.Runway && needs)
                    runwayOpen++;
            }
        }
        output.WriteLine($"skirts {skirts} of {total} triangles; {open} open of {boundary} boundary edges");
        Assert.True(runwayOpen > 0, "the runway's edges over the grass keep their skirts");
        Assert.Equal(2 * open, skirts); // a quad per open edge, none elsewhere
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

    [Fact]
    public void PavementNightLightFollowsTheFloodlightPhotometry()
    {
        // At night the pavement is lit only by the apron masts (per vertex): each vertex carries the masts' illuminance,
        // which peaks under a mast, falls off away from it and is zero beyond every mast's 75° cut-off. (Uniformly lit
        // polygons at SBGR were the satellite night radiance emitted by the terrain inside the airport grounds,
        // now suppressed in TerrainLayeredPS.fxh: the airport draws its own lights.)
        var layout = AirportLayout.Synthesize(WingSim.Core.Geodesy.GeodeticPosition.FromDegrees(-23.0, -47.0, 600), 600,
            new WingSim.World.Runway("09", WingSim.Core.Geodesy.GeodeticPosition.FromDegrees(-23.0, -47.0, 600), Math.PI / 2, 3000, 45));
        var flood = layout.Floodlighting;
        Assert.NotEmpty(flood.Masts);
        double reach = ApronFloodlighting.MastHeight * Math.Tan(ApronFloodlighting.CutoffAngle);
        var (vertices, _) = PavementMesh.Build(layout, out _);
        int lit = 0, dark = 0;
        foreach (var v in vertices)
        {
            var p = new PlanPoint(v.Position.X, -v.Position.Z);
            double nearest = flood.Masts.Min(m => PlanPoint.Distance(m.Position, p));
            float lux = v.Info2.Y;
            if (v.Info.X == (int)PavementKind.Runway || v.Info.X == (int)PavementKind.RunwayShoulder)
                continue; // runways carry their owner there, and are not floodlit
            Assert.Equal(flood.Illuminance(p), lux, 1e-3);
            if (nearest > reach + 1)
            {
                Assert.Equal(0, lux);
                dark++;
            }
            else if (nearest < 5)
            {
                Assert.True(lux > 15, $"{lux:0.0} lx under a mast");
                lit++;
            }
        }
        Assert.True(lit > 0 && dark > 0, $"{lit} vertices under masts, {dark} beyond their reach");
        // Falloff along a line away from a mast: non-increasing from the pool's edge outwards, zero at the cut-off.
        var mast = flood.Masts[0];
        double previous = double.MaxValue;
        for (double d = 40; d <= reach + 5; d += 5)
        {
            var p = mast.Position + new PlanPoint(0, -1) * d;
            double e = flood.Illuminance(p) - Others(p);
            Assert.True(e <= previous + 1e-9, $"illuminance rises again at {d} m");
            previous = e;
        }
        Assert.Equal(0, previous, 1e-9);

        double Others(PlanPoint p) => flood.Masts.Skip(1).Sum(m =>
        {
            double d = PlanPoint.Distance(m.Position, p);
            double r = Math.Sqrt(d * d + m.Height * m.Height);
            return ApronFloodlighting.NadirIntensity * ApronFloodlighting.EdgeFade(m.Height / r) / (m.Height * r);
        });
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
