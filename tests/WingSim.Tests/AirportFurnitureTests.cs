using WingSim.Core.Geodesy;
using WingSim.Engine.Graphics.Airport;
using WingSim.World;
using WingSim.World.Airports;
using WingSim.World.Airports.Geometry;

namespace WingSim.Tests;

/// <summary>
/// Airport furniture placed by ICAO Annex 14 (signs, wind direction indicators, approach light structures) and
/// Annex 10 (ILS localizer and glide path) rules where OpenStreetMap has none, and its batched meshes.
/// </summary>
public class AirportFurnitureTests
{
    private const double Deg = Math.PI / 180;
    private static readonly float[] DrawDistances = [600f, 2000f, 1500f, 6000f];
    private static readonly GeodeticPosition Reference = GeodeticPosition.FromDegrees(-23.0, -47.0, 0);

    /// <summary>A synthesised precision runway 09/27, 3000 m × 45 m, with its taxiways and lights.</summary>
    private static AirportLayout Synthesized() =>
        AirportLayout.Synthesize(Reference, 600, new Runway("09", Reference with { Height = 600 }, Math.PI / 2, 3000, 45));

    private static (PlanPoint Threshold, PlanPoint Direction) Landing(AirportLayout layout, bool reciprocal)
    {
        var r = layout.Runways[0];
        var t = layout.ThresholdOf(r);
        var d = PlanPoint.FromHeading(r.Runway.Heading);
        return reciprocal ? (t + d * r.Runway.Length, d * -1) : (t, d);
    }

    private static (double Along, double Left) Relative(PlanPoint p, (PlanPoint Threshold, PlanPoint Direction) landing)
    {
        var d = p - landing.Threshold;
        var dir = landing.Direction;
        return (PlanPoint.Dot(d, dir), PlanPoint.Dot(d, new PlanPoint(-dir.North, dir.East)));
    }

    [Fact]
    public void IlsAntennasStandWhereAnnex10PutsThem()
    {
        var layout = Synthesized();
        var f = AirportFurniture.Generate(layout, AirportLightingGenerator.Generate(layout));
        Assert.Equal(2, f.Localizers.Count);
        Assert.Equal(2, f.GlideSlopes.Count);
        foreach (bool reciprocal in new[] { false, true })
        {
            var landing = Landing(layout, reciprocal);
            double heading = Math.Atan2(landing.Direction.East, landing.Direction.North);
            // Localizer: on the extended centre line, 300 m beyond the stop end, across the runway.
            var loc = Assert.Single(f.Localizers, l => Relative(l.Centre, landing).Along > 3000);
            var (along, left) = Relative(loc.Centre, landing);
            Assert.Equal(3000 + AirportFurniture.LocalizerBeyondEnd, along, 0.5);
            Assert.Equal(0, left, 0.5);
            Assert.Equal(0, Math.Sin(loc.Heading - heading), 1e-9);
            Assert.Equal(1, Math.Cos(loc.Heading - heading), 1e-9);
            // Glide path: 300 m in from the threshold, 150 m to the side, antennas facing the approach, off the pavement.
            var gs = Assert.Single(f.GlideSlopes, g => Math.Abs(Relative(g.Position, landing).Along - AirportFurniture.GlideSlopeAlong) < 1);
            Assert.Equal(AirportFurniture.GlideSlopeLateral, Math.Abs(Relative(gs.Position, landing).Left), 0.5);
            Assert.Equal(-1, Math.Cos(gs.Facing - heading), 1e-9);
            Assert.False(layout.Surface.IsPaved(gs.Position));
        }
    }

    [Fact]
    public void WindsocksStandBesideEachLandingThresholdOffThePavement()
    {
        // Annex 14 5.1.1: a wind direction indicator at each end; here 300 m in and 75 m beyond the edge, on the left.
        var layout = Synthesized();
        var f = AirportFurniture.Generate(layout, []);
        Assert.Equal(2, f.Windsocks.Count);
        foreach (bool reciprocal in new[] { false, true })
        {
            var landing = Landing(layout, reciprocal);
            var sock = Assert.Single(f.Windsocks, w => Math.Abs(Relative(w, landing).Along - AirportFurniture.WindsockAlong) < 1);
            Assert.Equal(22.5 + AirportFurniture.WindsockBeyondEdge, Math.Abs(Relative(sock, landing).Left), 0.5);
            Assert.False(layout.Surface.IsPaved(sock));
        }
    }

    [Fact]
    public void MappedWindsocksReplaceTheRule()
    {
        var layout = AirportDataTests.SyntheticOsmLayout();
        Assert.Empty(layout.Features.Windsocks);
        Assert.Equal(2, AirportFurniture.Generate(layout, []).Windsocks.Count);
    }

    [Fact]
    public void HoldingPositionSignsReadTheRunwayFromTheLeft()
    {
        // OSM holding position on A1 at (1000, 90), 90 m north of runway 09/27. A pilot on A1 facing the runway (south)
        // reads, on the left of the taxiway, the location sign A1 outboard of the mandatory sign; the 27 end is to the
        // pilot's left (east), so it is written first: "27-09".
        var layout = AirportDataTests.SyntheticOsmLayout();
        var f = AirportFurniture.Generate(layout, []);
        var bar = Assert.Single(layout.Surface.HoldingBars);
        var sign = Assert.Single(f.Signs, s => s.Panels.Any(p => p.Kind == SignKind.Mandatory));
        Assert.Equal(bar.Position.East + bar.Width * 0.5 + AirportFurniture.SignSetback, sign.Position.East, 0.5);
        Assert.Equal(bar.Position.North, sign.Position.North, 0.5);
        Assert.Equal(0, sign.Facing, 1e-6); // the face looks north, at the pilot coming to hold
        Assert.Equal([new SignPanel(SignKind.Location, "A1"), new SignPanel(SignKind.Mandatory, "27-09")], sign.Panels);
        Assert.False(layout.Surface.IsPaved(sign.Position));
    }

    [Fact]
    public void JunctionSignsStandBeforeTheJunctionOnTheLeft()
    {
        // A runs east-west at north 200; A1 leaves it southwards at east 1000. Coming east along A: 45 m before the
        // junction, 12 m beyond A's north (left) edge, "A" then "A1 →". Coming north along A1: "← A", "A1", "A →".
        var layout = AirportDataTests.SyntheticOsmLayout();
        var f = AirportFurniture.Generate(layout, []);
        var east = Assert.Single(f.Signs, s => PlanPoint.Distance(s.Position, new PlanPoint(1000 - AirportFurniture.JunctionSignDistance, 200 + 11.5 + AirportFurniture.SignSetback)) < 1);
        Assert.Equal(-Math.PI / 2, east.Facing, 1e-6);
        Assert.Equal([new SignPanel(SignKind.Location, "A"), new SignPanel(SignKind.Direction, "A1" + AirportFurniture.ArrowRight)], east.Panels);

        var north = Assert.Single(f.Signs, s => PlanPoint.Distance(s.Position, new PlanPoint(1000 - 9 - AirportFurniture.SignSetback, 200 - AirportFurniture.JunctionSignDistance)) < 1);
        Assert.Equal(Math.PI, Math.Abs(north.Facing), 1e-6);
        Assert.Equal(
            [new SignPanel(SignKind.Direction, AirportFurniture.ArrowLeft + "A"), new SignPanel(SignKind.Location, "A1"), new SignPanel(SignKind.Direction, "A" + AirportFurniture.ArrowRight)],
            north.Panels);
        foreach (var s in f.Signs)
            Assert.False(layout.Surface.IsPaved(s.Position), $"sign at {s.Position} stands on pavement");
    }

    [Fact]
    public void DirectionSignsFollowTheTurn()
    {
        var north = new PlanPoint(0, 1);
        var panels = AirportFurniture.JunctionPanels("B", north,
        [
            ("E", new PlanPoint(1, 0)),                 // right
            ("W", new PlanPoint(-1, 0)),                // left
            ("NE", new PlanPoint(0.7071, 0.7071)),      // ahead right
            ("N", new PlanPoint(0.05, 1)),              // ahead
            ("S", new PlanPoint(0, -1)),                // behind: no sign
        ]);
        Assert.Equal(
        [
            new SignPanel(SignKind.Direction, AirportFurniture.ArrowLeft + "W"),
            new SignPanel(SignKind.Direction, "N" + AirportFurniture.ArrowAhead),
            new SignPanel(SignKind.Location, "B"),
            new SignPanel(SignKind.Direction, "NE" + AirportFurniture.ArrowAheadRight),
            new SignPanel(SignKind.Direction, "E" + AirportFurniture.ArrowRight),
        ], panels);
        Assert.Equal(AirportFurniture.ArrowAheadLeft + "X", AirportFurniture.Arrowed("X", 40 * Deg));
    }

    [Theory]
    [InlineData("A", true)]
    [InlineData("BB", true)]
    [InlineData("Y2E", true)]
    [InlineData("a10w", true)]
    [InlineData("113L", false)]
    [InlineData("202", false)]
    [InlineData("Apron 3", false)]
    public void OnlyTaxiwayDesignatorsAreSigned(string name, bool designator) => Assert.Equal(designator, AirportFurniture.IsTaxiwayDesignator(name));

    [Fact]
    public void SameNamedWaysAreChainedAcrossTheirSplits()
    {
        TaxiwayPath Path(string name, params (double E, double N)[] pts) =>
            new(name, [.. pts.Select(p => new PlanPoint(p.E, p.N))], 23, TaxiwayPathKind.Taxiway, PavementMaterial.Asphalt);
        var chained = AirportFurniture.Chain(
        [
            Path("A", (0, 0), (100, 0)),
            Path("A", (200, 0), (100, 0)),   // reversed, meets the first at (100, 0)
            Path("A", (200, 0), (300, 0)),
            Path("B", (100, 0), (100, 100)),
        ]);
        var a = Assert.Single(chained, c => c.Name == "A");
        Assert.Equal(300, AirportFurniture.Length(a.Points), 1e-9);
        Assert.Equal(4, a.Points.Length);
        Assert.Single(chained, c => c.Name == "B");
        var walk = AirportFurniture.Walk(a.Points, 0, 1, 150);
        Assert.NotNull(walk);
        Assert.Equal(150, Math.Abs(walk.Value.Point.East - a.Points[0].East), 1e-9);
        Assert.Null(AirportFurniture.Walk(a.Points, 0, 1, 301));
    }

    [Fact]
    public void BoundaryBecomesThePerimeterFenceUnlessFencesAreMapped()
    {
        PlanPoint[] square = [new(0, 0), new(1000, 0), new(1000, 1000), new(0, 1000)];
        var onlyBoundary = AirportFurniture.PlaceFences(new AirportFeatures { Boundary = [square] });
        var ring = Assert.Single(onlyBoundary);
        Assert.Equal(ring[0], ring[^1]); // closed
        var fewFences = AirportFurniture.PlaceFences(new AirportFeatures { Boundary = [square], Fences = [[new(10, 10), new(110, 10)]] });
        Assert.Equal(2, fewFences.Count);
        var perimeter = AirportFurniture.PlaceFences(new AirportFeatures { Boundary = [square], Fences = [[.. square, square[0]]] });
        Assert.Single(perimeter);
    }

    [Fact]
    public void ApproachLightsGetBarsAndPoles()
    {
        var layout = Synthesized();
        var lights = AirportLightingGenerator.Generate(layout);
        var lamps = lights.Where(l => l.Function is LightFunction.Approach or LightFunction.ApproachSideRow or LightFunction.SequencedFlasher).ToList();
        Assert.NotEmpty(lamps);
        var bars = AirportFurniture.BuildApproachBars(lights);
        Assert.InRange(bars.Count, 1, lamps.Count - 1); // barrettes and crossbars group their lamps
        foreach (var lamp in lamps)
            Assert.Contains(bars, b => Polygons.DistanceToSegment(lamp.Position, b.A, b.B) < 1e-6);
        // A crossbar is never longer than the widest ALSF-2 crossbar (30 m) plus a lamp spacing.
        Assert.All(bars, b => Assert.True(PlanPoint.Distance(b.A, b.B) < 35, $"bar {PlanPoint.Distance(b.A, b.B):0.0} m"));
    }

    [Fact]
    public void FurnitureMeshesAreBatchedPerCellWithDrawDistances()
    {
        var layout = AirportDataTests.SyntheticOsmLayout();
        var airport = new LoadedAirport(0, null, layout, AirportLightingGenerator.Generate(layout), AirportDetail.Full);
        var data = FurnitureMesh.Build(airport, null);
        Assert.NotEmpty(data.Meshes);
        Assert.Equal(airport.Furniture.Windsocks.Count, data.WindsockPivots.Length);
        foreach (var (material, vertices, indices, batches) in data.Meshes)
        {
            Assert.Equal(0, indices.Length % 3);
            Assert.All(indices, i => Assert.InRange(i, 0, vertices.Length - 1));
            // The batches tile the index buffer in order, so consecutive visible cells merge into one draw.
            int next = 0;
            foreach (var b in batches)
            {
                Assert.Equal(next, b.StartIndex);
                next += b.Triangles * 3;
                Assert.Contains(b.MaxDistance, DrawDistances);
                Assert.True(b.Radius < FurnitureMesh.LargeCell * 2, $"{material} batch radius {b.Radius}");
            }
            Assert.Equal(indices.Length, next);
        }
        Assert.Contains(data.Meshes, m => m.Material == FurnitureMaterial.SignFace);
    }

    [Fact]
    public void WindsockPointsDownwindAndRisesWithTheWind()
    {
        var (heading, calm) = FurnitureRenderer.WindsockPose(270 * Deg, 0);
        Assert.Equal(90 * Deg, heading, 1e-9); // wind from the west: the cone points east
        Assert.Equal(82 * Deg, calm, 1e-9);
        var (_, full) = FurnitureRenderer.WindsockPose(0, FurnitureRenderer.FullExtensionKnots);
        Assert.Equal(2 * Deg, full, 1e-9);
        var (_, gale) = FurnitureRenderer.WindsockPose(0, 40);
        Assert.Equal(full, gale, 1e-12);
        double previous = calm;
        for (double kt = 1; kt <= 15; kt++)
        {
            var (_, droop) = FurnitureRenderer.WindsockPose(0, kt);
            Assert.True(droop < previous);
            previous = droop;
        }
    }

    [Fact]
    public void SignAtlasHasEveryDesignatorCharacter()
    {
        foreach (char c in "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ-/")
            Assert.NotEqual(SignAtlas.Blank, SignAtlas.CellOf(c));
        Assert.NotEqual(SignAtlas.Blank, SignAtlas.CellOf(AirportFurniture.ArrowAheadLeft));
        Assert.Equal(SignAtlas.CellOf('a'), SignAtlas.CellOf('A'));
        for (int row = 0; row < 3; row++)
        {
            var uv = SignAtlas.Uv(row, SignAtlas.EndRight, SignAtlas.Half.Right);
            Assert.InRange(uv.X, 0, 1);
            Assert.InRange(uv.Z, 0, 1);
            Assert.True(uv.W <= (row + 1) / 3f);
        }
        // Mandatory: white on red; the inscription of a "1" crosses the cell's middle column.
        var (background, ink) = SignAtlas.Scheme((int)SignKind.Mandatory);
        Assert.True(background.X > 5 * background.Y);
        Assert.True(ink.Y > 0.8f);
    }
}
