using System.Globalization;
using System.Text;
using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;
using WingSim.Physics.Contact;
using WingSim.World;
using WingSim.World.Airports;
using WingSim.World.Airports.Database;
using WingSim.World.Airports.Geometry;
using WingSim.World.Airports.Osm;
using WingSim.World.Terrain;

namespace WingSim.Tests;

/// <summary>
/// World airports from open data (workstream W3): OurAirports parsing and the compiled index, runway
/// geometry against published values, OSM taxiway triangulation, the terrain flattening blend and the
/// surfaces the gear rolls on. The fixture (Data/OurAirports) is a public-domain extract of OurAirports.
/// </summary>
public class AirportDataTests
{
    private const double Deg = Math.PI / 180;

    private static readonly Lazy<AirportDatabase> Fixture = new(() =>
        AirportDatabaseBuilder.BuildFromDirectory(Path.Combine(AppContext.BaseDirectory, "Data", "OurAirports")));

    private static AirportDatabase Db => Fixture.Value;

    private static AirportLayout LayoutOf(string code, OsmData? osm = null)
    {
        int i = Db.Find(code);
        return AirportLayoutFactory.Build(Db.GetAirport(i), Db.GetRunways(i), osm);
    }

    // ---- CSV and vocabulary --------------------------------------------------------------------------

    [Fact]
    public void CsvReaderHandlesQuotesCommasAndLineBreaks()
    {
        const string text = "id,name,keywords,elev\n1,\"Plain\",,12\n2,\"Comma, Inc\",\"say \"\"hi\"\"\",-5\r\n3,\"Two\nlines\",x\n";
        var csv = new CsvReader(new StringReader(text));
        Assert.True(csv.Read());
        Assert.Equal("Plain", csv.Get("name"));
        Assert.Equal("", csv.Get("keywords"));
        Assert.Equal(12, csv.GetDouble(csv.Column("elev")));
        Assert.True(csv.Read());
        Assert.Equal("Comma, Inc", csv.Get("name"));
        Assert.Equal("say \"hi\"", csv.Get("keywords"));
        Assert.Equal(-5, csv.GetDouble(csv.Column("elev")));
        Assert.True(csv.Read());
        Assert.Equal("Two\nlines", csv.Get("name"));
        Assert.True(double.IsNaN(csv.GetDouble(csv.Column("elev")))); // missing trailing field
        Assert.False(csv.Read());
    }

    [Theory]
    [InlineData("ASP", RunwaySurface.Asphalt)]
    [InlineData("ASPH-G", RunwaySurface.Asphalt)]
    [InlineData("PEM", RunwaySurface.Asphalt)]
    [InlineData("CONC", RunwaySurface.Concrete)]
    [InlineData("TURF-DIRT", RunwaySurface.Grass)]
    [InlineData("GRS", RunwaySurface.Grass)]
    [InlineData("GRVL", RunwaySurface.Gravel)]
    [InlineData("PIÇARRA", RunwaySurface.Gravel)]
    [InlineData("GRE", RunwaySurface.Dirt)]
    [InlineData("WATER", RunwaySurface.Water)]
    [InlineData("", RunwaySurface.Unknown)]
    public void SurfaceCodesAreNormalised(string code, RunwaySurface expected) =>
        Assert.Equal(expected, OurAirportsVocabulary.ParseSurface(code));

    // ---- Database ------------------------------------------------------------------------------------

    [Fact]
    public void DatabaseExcludesClosedAirportsAndFindsCodes()
    {
        Assert.Equal(6, Db.Count); // SBGR, SBSP, KJFK, LOWI, SDRA, the heliport 00A; the closed one dropped
        Assert.Equal("SBGR", Db.GetAirport(Db.Find("sbgr")).Code);
        Assert.Equal("SBGR", Db.GetAirport(Db.Find("GRU")).Code);  // IATA
        Assert.Equal("SBSP", Db.GetAirport(Db.Find("CGH")).Code);
        Assert.Equal("KJFK", Db.GetAirport(Db.Find("JFK")).Code);
        Assert.Equal(-1, Db.Find("XXXX"));
        Assert.Equal(AirportType.Heliport, Db.TypeOf(Db.Find("00A")));
    }

    [Fact]
    public void DatabaseRoundTripsThroughTheBinaryFormat()
    {
        using var stream = new MemoryStream();
        Db.Write(stream);
        stream.Position = 0;
        var loaded = AirportDatabase.Load(stream);
        Assert.Equal(Db.Count, loaded.Count);
        Assert.Equal(Db.RunwayCount, loaded.RunwayCount);
        for (int i = 0; i < Db.Count; i++)
        {
            Assert.Equal(Db.GetAirport(i), loaded.GetAirport(i));
            Assert.Equal(Db.GetRunways(i), loaded.GetRunways(i));
        }
        Assert.Equal(Db.Find("KJFK"), loaded.Find("KJFK"));
    }

    [Fact]
    public void SpatialIndexFindsAirportsWithinARadius()
    {
        var near = new List<int>();
        Db.FindNear(-23.43, -46.47, 30_000, near);
        var codes = near.Select(i => Db.GetAirport(i).Code).OrderBy(c => c).ToArray();
        Assert.Equal(["SBGR", "SBSP"], codes); // Congonhas is 24 km away
        near.Clear();
        Db.FindNear(-23.43, -46.47, 10_000, near);
        Assert.Equal(["SBGR"], near.Select(i => Db.GetAirport(i).Code).ToArray());
        near.Clear();
        Db.FindNear(40.64, -73.78, 5000, near);
        Assert.Equal(["KJFK"], near.Select(i => Db.GetAirport(i).Code).ToArray());
        // Across the antimeridian and near the poles the box query must not throw or miss.
        near.Clear();
        Db.FindNear(0, 179.99, 50_000, near);
        Db.FindNear(89.9, 0, 50_000, near);
        Assert.Empty(near);
    }

    [Fact]
    public void FrequenciesMarkIlsEndsAndNavaidsGiveTheVariation()
    {
        var runways = Db.GetRunways(Db.Find("SBGR"));
        var r10L = runways.Single(r => r.Le.Ident == "10L");
        Assert.True(r10L.Le.Ils); // "RWY 10L - IUC"
        Assert.Equal(-20, Db.GetAirport(Db.Find("SBGR")).MagneticVariationDeg, 1.5);
    }

    // ---- Runway geometry and classification ------------------------------------------------------------

    [Fact]
    public void Sbgr10LGeometryMatchesThePublishedRunway()
    {
        // AIP Brasil: SBGR 10L/28R 3 700 m × 45 m, magnetic 095°/275° with ~21° W variation → ~074° true.
        var layout = LayoutOf("SBGR");
        var r = layout.Runways.Single(x => x.Primary.Designator == "10L");
        Assert.Equal("28R", r.Reciprocal.Designator);
        Assert.Equal(3700, r.Runway.Length, 1.0);
        Assert.Equal(45, r.Runway.Width, 0.1);
        Assert.Equal(74.0, r.Runway.Heading / Deg, 0.5);
        // The published threshold coordinates sit inside the runway: the ends are extended symmetrically.
        var le = PlanPoint.FromGeodetic(layout.Frame, GeodeticPosition.FromDegrees(-23.434059, -46.482548, 0));
        var axis = new PavementElement(PavementKind.Runway, layout.ThresholdOf(r), r.Runway.Heading, 0, r.Runway.Length, 0, 0);
        var (along, across) = axis.ToLocal(le);
        Assert.Equal((3700 - 3546.6) / 2, along, 3.0);
        Assert.Equal(0, across, 0.5);
        // Precision runway at a large airport: ALSF-2, TDZ, centre-line lights, full marking set.
        Assert.Equal(RunwayMarkingClass.Precision, r.Primary.Markings);
        Assert.Equal(ApproachLightingSystem.Alsf2, r.Primary.Approach);
        Assert.True(r.CentrelineLights && r.Primary.TouchdownZoneLights && r.Lighted);
        // Slope from the end elevations (2 445 / 2 440 ft).
        Assert.Equal((2440 - 2445) * 0.3048, r.ReciprocalEndHeight - r.PrimaryEndHeight, 0.01);
    }

    [Fact]
    public void GrassStripIsUnpavedUnlitAndUnmarked()
    {
        var layout = LayoutOf("SDRA");
        var r = Assert.Single(layout.Runways);
        Assert.Equal(PavementMaterial.Grass, r.Surface);
        Assert.False(r.Lighted);
        Assert.Equal(RunwayMarkingClass.None, r.Primary.Markings);
        Assert.Empty(RunwayMarkings.Build(r.Primary, r.Runway.Length, r.Runway.Width));
        Assert.Empty(AirportLightingGenerator.Generate(layout));
        // No pavement is drawn, but the gear finds grass on the strip.
        Assert.DoesNotContain(layout.Surface.Pieces, p => p.Visible && p.Kind == PavementKind.Runway);
        var mid = layout.ThresholdOf(r) + PlanPoint.FromHeading(r.Runway.Heading) * (r.Runway.Length / 2);
        Assert.True(layout.Surface.TryLocate(mid, out var piece));
        Assert.Equal(SurfaceType.Grass, piece.Material.ToSurfaceType());
    }

    [Fact]
    public void IntersectingRunwaysStackByImportance()
    {
        // KJFK 13R/31L (4 423 m, precision) crosses 04L/22R: the longer precision runway is drawn on top and
        // its markings win at the intersection (Annex 14 5.2.1.6).
        var layout = LayoutOf("KJFK");
        Assert.Equal(4, layout.Runways.Count);
        var r13R = layout.Runways.Single(r => r.Primary.Designator == "13R");
        var r04L = layout.Runways.Single(r => r.Primary.Designator == "04L");
        Assert.True(Intersect(layout, r13R, r04L, out var crossing));
        Assert.True(layout.Surface.TryLocate(crossing, out var top));
        Assert.Equal(PavementKind.Runway, top.Kind);
        Assert.Equal(layout.Runways.ToList().IndexOf(r13R), top.Owner);
        // Displaced thresholds from OurAirports (13R: 2 043 ft) move the threshold markings and lights.
        Assert.Equal(2043 * 0.3048, r13R.Primary.DisplacedThreshold, 0.5);
        var lights = AirportLightingGenerator.Generate(layout);
        Assert.Contains(lights, l => l.Function == LightFunction.Threshold
                                     && Math.Abs(new PavementElement(PavementKind.Runway, layout.ThresholdOf(r13R), r13R.Runway.Heading, 0, 0, 0, 0)
                                         .ToLocal(l.Position).Along - r13R.Primary.DisplacedThreshold) < 0.5);
        // Elevated edge lights never stand on another runway: those at the crossing are inset.
        foreach (var l in lights.Where(l => l.Function == LightFunction.RunwayEdge))
        {
            if (layout.Surface.TryLocate(l.Position, out var p) && p.Kind == PavementKind.Runway)
                Assert.True(l.Height < 0.1);
        }
    }

    [Fact]
    public void DisplacedThresholdMarkingsHaveArrowsAndABar()
    {
        var end = new RunwayEnd("13R") { DisplacedThreshold = 300 };
        var shapes = RunwayMarkings.Build(end, 4000, 60);
        // Threshold stripes start 6 m after the displaced threshold; a 1.8 m bar marks it.
        Assert.Contains(shapes, s => s.IsBox && s.S0 == 300 + RunwayMarkings.ThresholdStart);
        Assert.Contains(shapes, s => s.IsBox && s.S0 == 300 && s.S1 == 301.8);
        // Arrows (capsule strokes) only in the displaced part.
        var arrows = shapes.Where(s => !s.IsBox && Math.Max(s.S0, s.S1) < 300).ToList();
        Assert.True(arrows.Count >= 8);
        // Aiming point measured from the threshold.
        Assert.Contains(shapes, s => s.IsBox && s.S0 == 300 + RunwayMarkings.AimingStart);
    }

    [Fact]
    public void MarkingClassesFollowAnnex14()
    {
        // Visual code 2 runway: designation and centre line, no threshold stripes, no side stripes.
        var visual = RunwayMarkings.Build(new RunwayEnd("06") { Markings = RunwayMarkingClass.Visual }, 1000, 23);
        Assert.DoesNotContain(visual, s => s.IsBox && s.S0 == RunwayMarkings.ThresholdStart && s.S1 - s.S0 == RunwayMarkings.ThresholdLength);
        Assert.Contains(visual, s => !s.IsBox);
        // Non-precision 1 800 m: aiming point at 300 m (Table 5-1), no touchdown zone.
        var np = RunwayMarkings.Build(new RunwayEnd("17") { Markings = RunwayMarkingClass.NonPrecision }, 1800, 45);
        Assert.Contains(np, s => s.IsBox && s.S0 == 300 && s.S1 == 345);
        Assert.DoesNotContain(np, s => s.IsBox && Math.Abs(s.S1 - s.S0 - RunwayMarkings.TdzLength) < 1e-9);
    }

    [Fact]
    public void RunwayProfileFollowsTheEndElevations()
    {
        // SBSP 17R/35L: 2 615 ft → 2 633 ft over 1 940 m.
        var layout = LayoutOf("SBSP");
        var r = layout.Runways.Single(x => x.Primary.Designator == "17R");
        var t = layout.ThresholdOf(r);
        var dir = PlanPoint.FromHeading(r.Runway.Heading);
        double h0 = layout.Elevation.Height(t), h1 = layout.Elevation.Height(t + dir * r.Runway.Length);
        Assert.Equal(r.PrimaryEndHeight, h0, 0.05);
        Assert.Equal(r.ReciprocalEndHeight, h1, 0.05);
        Assert.Equal((2633 - 2615) * 0.3048, h1 - h0, 0.1);
        // Crown: 1 % down to the edges.
        var mid = t + dir * (r.Runway.Length / 2);
        double edge = layout.Elevation.Height(mid + PlanPoint.RightOf(r.Runway.Heading) * (r.Runway.Width / 2));
        Assert.Equal(-0.01 * r.Runway.Width / 2, edge - layout.Elevation.Height(mid), 0.02);
    }

    private static bool Intersect(AirportLayout layout, RunwayLayout a, RunwayLayout b, out PlanPoint x)
    {
        var p = layout.ThresholdOf(a);
        var d = PlanPoint.FromHeading(a.Runway.Heading);
        var q = layout.ThresholdOf(b);
        var e = PlanPoint.FromHeading(b.Runway.Heading);
        double den = d.East * e.North - d.North * e.East;
        var w = q - p;
        double s = (w.East * e.North - w.North * e.East) / den;
        double u = (w.East * d.North - w.North * d.East) / den;
        x = p + d * s;
        return s > 0 && s < a.Runway.Length && u > 0 && u < b.Runway.Length;
    }

    // ---- OSM taxiways, aprons, stands --------------------------------------------------------------------

    private static readonly GeodeticPosition OsmReference = GeodeticPosition.FromDegrees(-23.0, -47.0, 0);

    /// <summary>
    /// A small synthetic airfield as an Overpass response (no real OSM data in the repository): runway 09/27,
    /// parallel taxiway A, connector A1 with a holding position, link B into an apron, a stand, a terminal.
    /// </summary>
    private static string SyntheticOverpass()
    {
        var nodes = new Dictionary<int, (double E, double N)>
        {
            [1] = (0, 0), [2] = (3000, 0),
            [10] = (0, 200), [11] = (1000, 200), [12] = (1100, 200), [13] = (2000, 200), [14] = (3000, 200),
            [20] = (1000, 0), [21] = (1000, 90),
            [30] = (1100, 380),
            [40] = (800, 300), [41] = (1200, 300), [42] = (1200, 450), [43] = (800, 450),
            [50] = (1000, 420),
            [60] = (850, 460), [61] = (1150, 460), [62] = (1150, 520), [63] = (850, 520),
            [70] = (-300, 650), [71] = (700, 650), [72] = (700, 380), [73] = (900, 380),
        };
        var sb = new StringBuilder("{\"version\":0.6,\"elements\":[");
        double lat0 = OsmReference.LatitudeDegrees, lon0 = OsmReference.LongitudeDegrees;
        var frame = new LocalTangentFrame(OsmReference);
        foreach (var (id, (e, n)) in nodes)
        {
            var g = Wgs84.EcefToGeodetic(frame.LocalToEcef(new Vec3d(e, n, 0)));
            string tags = id switch
            {
                21 => ",\"tags\":{\"aeroway\":\"holding_position\",\"holding_position:type\":\"runway\"}",
                50 => ",\"tags\":{\"aeroway\":\"parking_position\",\"ref\":\"12\"}",
                _ => "",
            };
            sb.Append(CultureInfo.InvariantCulture, $"{{\"type\":\"node\",\"id\":{id},\"lat\":{g.LatitudeDegrees:R},\"lon\":{g.LongitudeDegrees:R}{tags}}},");
        }
        _ = lat0 + lon0;
        void Way(int id, string tags, params int[] refs) =>
            sb.Append(CultureInfo.InvariantCulture, $"{{\"type\":\"way\",\"id\":{id},\"nodes\":[{string.Join(',', refs)}],\"tags\":{{{tags}}}}},");
        Way(100, "\"aeroway\":\"runway\",\"ref\":\"09/27\",\"width\":\"45\"", 1, 2);
        Way(101, "\"aeroway\":\"taxiway\",\"ref\":\"A\"", 10, 11, 12, 13, 14);
        Way(102, "\"aeroway\":\"taxiway\",\"ref\":\"A1\",\"width\":\"18 m\"", 20, 21, 11);
        Way(103, "\"aeroway\":\"taxiway\",\"ref\":\"B\"", 12, 30);
        Way(104, "\"aeroway\":\"apron\",\"surface\":\"concrete\"", 40, 41, 42, 43, 40);
        Way(105, "\"building\":\"terminal\",\"building:levels\":\"3\",\"name\":\"T\"", 60, 61, 62, 63, 60);
        Way(106, "\"highway\":\"service\",\"width\":\"6\"", 70, 71, 72, 73); // ends 100 m into the apron
        sb.Length--; // trailing comma
        sb.Append("]}");
        return sb.ToString();
    }

    /// <summary>
    /// A 3 km runway 09/27 with taxiways A, A1 (holding position at 90 m), B, an apron, a stand, a terminal and a 6 m
    /// service road (west along north 650, south at east 700, then east into the apron), from OSM JSON.
    /// </summary>
    internal static AirportLayout SyntheticOsmLayout()
    {
        var airport = new AirportEntry(0, "TEST", AirportType.LargeAirport, "Test", OsmReference.LatitudeDegrees, OsmReference.LongitudeDegrees,
            2000, "BR", "BR-SP", "", true, "TEST", "", "TEST", "", -20);
        var frame = new LocalTangentFrame(OsmReference);
        var le = Wgs84.EcefToGeodetic(frame.LocalToEcef(new Vec3d(0, 0, 0)));
        var he = Wgs84.EcefToGeodetic(frame.LocalToEcef(new Vec3d(3000, 0, 0)));
        var runway = new RunwayEntry(3000 / 0.3048, 45 / 0.3048, "ASP", RunwaySurface.Asphalt, true, false,
            new RunwayEndEntry("09", le.LatitudeDegrees, le.LongitudeDegrees, 2000, 90, 0, true),
            new RunwayEndEntry("27", he.LatitudeDegrees, he.LongitudeDegrees, 2000, 270, 0, true));
        return AirportLayoutFactory.Build(airport, [runway], OsmData.Parse(SyntheticOverpass()));
    }

    [Fact]
    public void OsmTaxiwaysAreTriangulatedWithFilletsAndHoldingPositions()
    {
        var layout = SyntheticOsmLayout();
        var f = layout.Features;
        Assert.True(f.HasTaxiways);
        Assert.Empty(layout.Taxiways); // no synthesised fallback
        var a1 = f.Taxiways.Single(t => t.Name == "A1");
        Assert.Equal(18, a1.Width);
        Assert.Equal(23, f.Taxiways.Single(t => t.Name == "A").Width); // code E default (45 m runway)

        var s = layout.Surface;
        // The strips cover their centre lines and widths, and nothing beyond.
        Assert.True(s.TryLocate(new PlanPoint(500, 200), out var piece) && piece.Kind == PavementKind.Taxiway);
        Assert.True(s.TryLocate(new PlanPoint(500, 211), out _));
        Assert.False(s.TryLocate(new PlanPoint(500, 215), out _));
        Assert.True(s.TryLocate(new PlanPoint(1000, 150), out piece) && piece.Kind == PavementKind.Taxiway && Math.Abs(piece.HalfWidth - 9) < 1e-6);
        // Fillets in the inner corners of the T junction A/A1 and where A1 meets the runway.
        Assert.True(s.Fillets.Count >= 4);
        Assert.True(s.TryLocate(new PlanPoint(1000 - 9 - 3, 200 - 11.5 - 3), out piece));
        Assert.Equal(PavementKind.Plain, piece.Kind);
        Assert.True(s.TryLocate(new PlanPoint(1000 - 9 - 3, 22.5 + 3), out piece));
        Assert.Equal(PavementKind.Plain, piece.Kind);
        // Runway on top of the connector where they meet; apron concrete; the taxiway B stops being a strip on the apron.
        Assert.True(s.TryLocate(new PlanPoint(1000, 5), out piece) && piece.Kind == PavementKind.Runway);
        Assert.True(s.TryLocate(new PlanPoint(1150, 400), out piece) && piece.Material == PavementMaterial.Concrete);
        Assert.Contains(s.Pieces, p => p.Kind == PavementKind.Taxiway && p.HalfWidth < 1 && p.Layer >= PavementGeometry.LayerLine);
        // Overlapping strips never share a layer (no z-fighting): A and A1 at their junction.
        var layers = s.Pieces.Where(p => p.Kind == PavementKind.Taxiway && p.HalfWidth > 5).Select(p => p.Layer).Distinct().Count();
        Assert.True(layers >= 2);
        // Holding position: a pattern A marking patch, oriented away from the runway, with guard lights.
        var bar = Assert.Single(s.HoldingBars);
        Assert.Equal(90, bar.Position.North, 0.5);
        Assert.Equal(0, bar.HeadingAwayFromRunway, 1e-6); // north, away from the runway
        Assert.Contains(s.Pieces, p => p.Layer == PavementGeometry.LayerHolding && p.Param > 0);
        var lights = AirportLightingGenerator.Generate(layout);
        Assert.Equal(2, lights.Count(l => l.Function == LightFunction.RunwayGuard));
        // Blue edge lights stay off every pavement.
        foreach (var l in lights.Where(l => l.Function == LightFunction.TaxiwayEdge))
            Assert.False(s.IsPaved(l.Position));
        Assert.Contains(lights, l => l.Function == LightFunction.TaxiwayCentreline && l.Colour == AviationColour.Yellow);
    }

    [Fact]
    public void OsmStandsAndBuildingsAreExtracted()
    {
        var layout = SyntheticOsmLayout();
        var stand = Assert.Single(layout.Features.Stands);
        Assert.Equal("12", stand.Ref);
        Assert.Equal(0, stand.Heading, 0.05); // nose in, towards the terminal to the north
        var b = Assert.Single(layout.Features.Buildings);
        Assert.Equal(BuildingKind.Terminal, b.Kind);
        Assert.Equal(15, b.Height, 1e-9); // 3 levels × 5 m (terminal storeys)
        Assert.Equal(45, layout.Runways[0].Runway.Width, 1e-9);
        Assert.Equal(3000, layout.Runways[0].Runway.Length, 0.5);
    }

    [Fact]
    public void EveryTriangleLiesInsideItsSourceShape()
    {
        // Strips (taxiways, painted lines) are exactly the buffer of their centre line: round caps at junction ends
        // and round joins at sharp bends. Square extensions and long miters used to stick out of the other
        // taxiway's edge as grey shards in the grass. Aprons: every triangle inside its polygon.
        var layout = SyntheticOsmLayout();
        var s = layout.Surface;
        int strips = 0;
        foreach (var piece in s.Pieces)
        {
            for (int k = piece.FirstIndex; k < piece.FirstIndex + piece.IndexCount; k += 3)
            {
                var a = s.Vertices[s.Indices[k]].Position;
                var b = s.Vertices[s.Indices[k + 1]].Position;
                var c = s.Vertices[s.Indices[k + 2]].Position;
                var centroid = new PlanPoint((a.East + b.East + c.East) / 3, (a.North + b.North + c.North) / 3);
                if (piece.Centreline is { } line)
                {
                    strips++;
                    foreach (var p in new[] { a, b, c, centroid })
                        Assert.True(Polygons.DistanceToEdges(line, p, closed: false) <= piece.HalfWidth + 0.01,
                            $"strip vertex {p} lies {Polygons.DistanceToEdges(line, p, closed: false) - piece.HalfWidth:0.00} m outside its buffer");
                }
                else if (piece.Layer == PavementGeometry.LayerApron)
                {
                    var apron = layout.Features.Aprons[piece.Owner];
                    Assert.True(Polygons.Contains(apron.Outer, apron.Holes, centroid), $"apron triangle at {centroid} outside its polygon");
                }
            }
        }
        Assert.True(strips > 0);

        // Fillets: a fan from the corner where the two edges meet to its arc. Their straight sides (corner → arc ends)
        // must lie on the strip edges: just outside the fillet, across each side, there is other pavement. On a strip
        // curving away from the side's chord there was grass there instead (a sliver of fillet in the grass).
        int fillets = 0;
        foreach (var piece in s.Pieces.Where(p => p.Layer == PavementGeometry.LayerFillet))
        {
            var use = new Dictionary<int, int>();
            for (int k = piece.FirstIndex; k < piece.FirstIndex + piece.IndexCount; k++)
                use[s.Indices[k]] = use.GetValueOrDefault(s.Indices[k]) + 1;
            int triangles = piece.IndexCount / 3;
            var corner = s.Vertices[use.First(u => u.Value == triangles).Key].Position;
            var ends = use.Where(u => u.Value == 1).Select(u => s.Vertices[u.Key].Position).ToList();
            if (ends.Count != 2)
                continue;
            var inside = new PlanPoint(use.Keys.Average(i => s.Vertices[i].Position.East), use.Keys.Average(i => s.Vertices[i].Position.North));
            foreach (var end in ends)
            {
                var dir = end - corner;
                double len = dir.Length;
                if (len < 1)
                    continue;
                dir *= 1 / len;
                var normal = new PlanPoint(-dir.North, dir.East);
                if (PlanPoint.Dot(normal, inside - corner) > 0)
                    normal *= -1; // away from the fillet
                for (double f = 0.1; f < 0.95; f += 0.1)
                {
                    var p = corner + dir * (f * len) + normal * 0.3;
                    Assert.True(s.IsPaved(p, other => other.Layer == PavementGeometry.LayerFillet), $"grass beside a fillet side at {p}");
                }
            }
            fillets++;
        }
        Assert.True(fillets >= 4);
    }

    [Fact]
    public void PavementStepsAreClosedBySkirts()
    {
        // Pieces are stacked in 4 mm layers (a runway ≈ 6 cm above its shoulder) and the terrain is not drawn under
        // the pavement, so an open step showed the far background as a dark-blue line along the runway edges. Every
        // boundary edge with nothing under it (PavementMesh.NeedsSkirt) has a skirt reaching SkirtDepth below the
        // flattened terrain.
        var layout = SyntheticOsmLayout();
        var (vertices, _) = WingSim.Engine.Graphics.Airport.PavementMesh.Build(layout, out _);
        var points = new HashSet<(long, long, long)>(vertices.Select(v => Key(v.Position.X, v.Position.Y, v.Position.Z)));
        var s = layout.Surface;
        int checkedEdges = 0;
        foreach (var piece in s.Pieces.Where(p => p.Visible && p.IndexCount > 0))
        {
            var use = new Dictionary<(int, int), int>();
            for (int i = piece.FirstIndex; i < piece.FirstIndex + piece.IndexCount; i += 3)
            {
                for (int k = 0; k < 3; k++)
                {
                    int a = s.Indices[i + k], b = s.Indices[i + (k + 1) % 3];
                    var key = a < b ? (a, b) : (b, a);
                    use[key] = use.GetValueOrDefault(key) + 1;
                }
            }
            double lift = WingSim.Engine.Graphics.Airport.PavementMesh.BaseLift + WingSim.Engine.Graphics.Airport.PavementMesh.LayerLift * piece.Layer;
            foreach (var ((a, b), n) in use.Where(u => u.Value == 1))
            {
                if (!WingSim.Engine.Graphics.Airport.PavementMesh.NeedsSkirt(s, piece, s.Vertices[a].Position, s.Vertices[b].Position, Third(piece, a, b)))
                    continue;
                foreach (int vi in new[] { a, b })
                {
                    var p = s.Vertices[vi].Position;
                    double ground = layout.HeightOffset(p) - layout.Curvature.Drop(p.East, p.North);
                    Assert.Contains(Key((float)p.East, (float)(ground - WingSim.Engine.Graphics.Airport.PavementMesh.SkirtDepth), (float)-p.North), points);
                }
                checkedEdges++;
            }
        }
        Assert.True(checkedEdges > 10);

        PlanPoint Third(SurfacePiece piece, int a, int b)
        {
            for (int i = piece.FirstIndex; i < piece.FirstIndex + piece.IndexCount; i += 3)
            {
                for (int k = 0; k < 3; k++)
                {
                    int x = s.Indices[i + k], y = s.Indices[i + (k + 1) % 3];
                    if ((x == a && y == b) || (x == b && y == a))
                        return s.Vertices[s.Indices[i + (k + 2) % 3]].Position;
                }
            }
            throw new InvalidOperationException("edge not in piece");
        }

        static (long, long, long) Key(float x, double y, float z) => ((long)Math.Round(x * 100), (long)Math.Round(y * 100), (long)Math.Round(z * 100));
    }

    [Fact]
    public void GroundMapOutlineIgnoresTheSeamsBetweenPieces()
    {
        // The runway/shoulder seam and a strip lying on an apron are inside the pavement: the terrain must be dropped
        // there (signed distance well below 0), not left to poke through as grey verge blobs.
        var layout = SyntheticOsmLayout();
        var outline = WingSim.Engine.Graphics.Airport.AirportGroundMap.OutlineEdges(layout.Surface);
        var r = layout.Runways[0];
        var t0 = layout.ThresholdOf(r);
        var seam = t0 + PlanPoint.FromHeading(r.Runway.Heading) * 1500 + PlanPoint.RightOf(r.Runway.Heading) * (r.Runway.Width / 2);
        double nearest = outline.Min(e => Polygons.DistanceToSegment(seam, e.A, e.B));
        Assert.Equal(r.ShoulderWidth, nearest, 0.5); // the outline is the shoulder's outer edge, 7.5 m away
        var map = WingSim.Engine.Graphics.Airport.AirportGroundMap.Build(new LoadedAirport(-1, null, layout, [], AirportDetail.Full));
        double cell = map.Extent / WingSim.Engine.Graphics.Airport.AirportGroundMap.Size;
        int col = (int)((seam.East - map.MinCorner.East) / cell);
        int row = WingSim.Engine.Graphics.Airport.AirportGroundMap.Size - 1 - (int)((seam.North - map.MinCorner.North) / cell);
        double edge = map.Rgba[(row * WingSim.Engine.Graphics.Airport.AirportGroundMap.Size + col) * 4] / 255.0 * 40 - 8;
        Assert.True(edge < -4, $"signed distance at the seam {edge:0.0} m");
    }

    [Fact]
    public void BuildingsGetFacadeCoordinatesAndRoofColours()
    {
        var layout = SyntheticOsmLayout();
        var groups = WingSim.Engine.Graphics.Airport.BuildingMesh.Build(new LoadedAirport(-1, null, layout, [], AirportDetail.Full));
        var walls = groups.Single(g => g.Material == WingSim.Engine.Graphics.Airport.BuildingMaterial.Terminal);
        Assert.Contains(groups, g => g.Material == WingSim.Engine.Graphics.Airport.BuildingMaterial.RoofWhite); // terminal roof
        // Facade v = −(height above the ground): storeys line up all round; u runs along the perimeter in metres.
        Assert.Equal(-15, walls.Vertices.Min(v => v.TexCoord0.Y), 0.01);
        Assert.Equal(0.5, walls.Vertices.Max(v => v.TexCoord0.Y), 0.01); // sunk 0.5 m into the ground
        foreach (var v in walls.Vertices)
        {
            Assert.Equal(0, Microsoft.Xna.Framework.Vector3.Dot(v.Normal, new Microsoft.Xna.Framework.Vector3(v.Tangent.X, v.Tangent.Y, v.Tangent.Z)), 1e-5);
            // Bitangent (texture v) points down the wall.
            var bitangent = Microsoft.Xna.Framework.Vector3.Cross(v.Normal, new Microsoft.Xna.Framework.Vector3(v.Tangent.X, v.Tangent.Y, v.Tangent.Z)) * v.Tangent.W;
            Assert.True(bitangent.Y < -0.99f);
        }
        var b = layout.Features.Buildings[0];
        Assert.Equal(WingSim.Engine.Graphics.Airport.BuildingMaterial.RoofTerracotta, WingSim.Engine.Graphics.Airport.BuildingMesh.RoofOf(b with { Colour = "#a0522d" }));
        Assert.Equal(WingSim.Engine.Graphics.Airport.BuildingMaterial.RoofBlue, WingSim.Engine.Graphics.Airport.BuildingMesh.RoofOf(b with { Colour = "blue" }));
        Assert.Equal(WingSim.Engine.Graphics.Airport.BuildingMaterial.RoofMetal, WingSim.Engine.Graphics.Airport.BuildingMesh.RoofOf(b with { Kind = BuildingKind.Hangar }));
    }

    [Fact]
    public void OsmStandsGetMarkingsAndFloodlights()
    {
        var layout = SyntheticOsmLayout();
        var stand = layout.Features.Stands.Single();
        var s = layout.Surface;
        var fwd = PlanPoint.FromHeading(stand.Heading);
        var right = PlanPoint.RightOf(stand.Heading);
        // Stop line across the lead-in at the nose-wheel stop.
        Assert.True(s.TryLocate(stand.Position + right * 2.5, out var piece));
        Assert.Equal(PavementGeometry.LayerLine + 1, piece.Layer);
        Assert.True(s.TryLocate(stand.Position + right * 4, out piece));
        Assert.NotEqual(PavementGeometry.LayerLine + 1, piece.Layer); // 3 m each side only
        // Stand identification "12", 2.4 m characters 9 m short of the stop: the "1" upright at 0.9 m left.
        Assert.True(s.TryLocate(stand.Position - fwd * (PavementGeometry.StandTextSetback - 1.2) - right * 0.9, out piece));
        Assert.Equal(PavementGeometry.LayerLine + 1, piece.Layer);
        // The floodlight masts stand clear of the stand (the parked aircraft and its clearance) and light it to the ICAO level.
        var envelope = Assert.Single(StandEnvelope.Of(layout.Features));
        Assert.NotEmpty(layout.Floodlighting.Masts);
        Assert.DoesNotContain(layout.Floodlighting.Masts, m => envelope.Contains(m.Position, ApronFloodlighting.EnvelopeMargin));
        Assert.InRange(layout.Floodlighting.Illuminance(stand.Position), 15, 60);
    }

    [Fact]
    public void TerminalGlassSpillsOntoTheApron()
    {
        // Each 6 m bay of lit glass is a Lambertian emitter (≈ 25 cd/m² averaged over lit and unlit windows). A long
        // 15 m wall with 65 % glass seen from 10 m: E = π·L·0.65·F with the wall-to-ground view factor
        // F = ½(1 − x/√(x² + H²)) = 0.22 → ≈ 11 lux; nothing behind it, fading within some 50 m.
        var layout = SyntheticOsmLayout();
        var facades = layout.Floodlighting.Facades;
        Assert.NotEmpty(facades);
        var spill = new ApronFloodlighting([], facades);
        var f = facades[facades.Count / 2];
        double near = spill.Illuminance(f.Position + f.Normal * 10);
        Assert.InRange(near, 5, 20);
        Assert.True(spill.Illuminance(f.Position + f.Normal * 50) < near / 5);
        Assert.Equal(0, new ApronFloodlighting([], [f]).Illuminance(f.Position - f.Normal * 10));
    }

    [Fact]
    public void OsmCacheExpiresAfterThirtyDays()
    {
        string dir = Path.Combine(Path.GetTempPath(), "wingsim-osm-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var now = new DateTime(2026, 10, 11, 12, 0, 0, DateTimeKind.Utc);
            using var client = new OverpassClient(dir) { UtcNow = () => now };
            Assert.False(client.IsStale("SBGR")); // nothing cached: fetched, not refreshed
            File.WriteAllText(client.CachePath("SBGR"), "{\"elements\":[]}");
            File.SetLastWriteTimeUtc(client.CachePath("SBGR"), now.AddDays(-29));
            Assert.Equal(1, client.CachedVersion("SBGR"));
            Assert.True(client.IsStale("SBGR")); // fetched by an older query (no signs, windsocks, roads, fences)
            File.WriteAllText(client.CachePath("SBGR") + ".v", OverpassClient.QueryVersion.ToString(CultureInfo.InvariantCulture));
            Assert.False(client.IsStale("SBGR"));
            Assert.Null(client.RefreshIfStale("SBGR", default, null)); // fresh: no download
            File.SetLastWriteTimeUtc(client.CachePath("SBGR"), now.AddDays(-31));
            Assert.True(client.IsStale("SBGR"));
            Assert.NotNull(client.TryLoadCached("SBGR")); // still served at once while it refreshes
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Theory]
    [InlineData("23", 23)]
    [InlineData("23 m", 23)]
    [InlineData("75'", 22.86)]
    [InlineData("75 ft", 22.86)]
    [InlineData("12,5", 12.5)]
    public void OsmLengthsParse(string value, double metres) => Assert.Equal(metres, OsmAirportExtractor.ParseLength(value), 1e-6);

    // ---- Geometry ----------------------------------------------------------------------------------------

    [Fact]
    public void PolygonWithHoleTriangulatesToItsArea()
    {
        PlanPoint[] outer = [new(0, 0), new(100, 0), new(100, 60), new(50, 30), new(0, 60)];
        PlanPoint[] hole = [new(10, 5), new(20, 5), new(20, 15), new(10, 15)];
        var (v, t) = Polygons.Triangulate(outer, [hole]);
        double area = 0;
        for (int i = 0; i < t.Length; i += 3)
        {
            double a = Polygons.Cross(v[t[i]], v[t[i + 1]], v[t[i + 2]]) * 0.5;
            Assert.True(a >= -1e-9);
            area += a;
        }
        Assert.Equal(Polygons.SignedArea(outer) - 100, area, 1e-6);
        var (rv, rt) = Polygons.Refine(v, t, 10);
        double refined = 0;
        for (int i = 0; i < rt.Length; i += 3)
            refined += Polygons.Cross(rv[rt[i]], rv[rt[i + 1]], rv[rt[i + 2]]) * 0.5;
        Assert.Equal(area, refined, 1e-6);
    }

    [Fact]
    public void DistanceFieldMeasuresTheSignedDistance()
    {
        var field = DistanceField.Build(new PlanPoint(-500, -500), 2, 500, c =>
            c.Rectangle(new PavementElement(PavementKind.Runway, new PlanPoint(0, 0), Math.PI / 2, -100.5, 100.5, 24.5, 0)));
        // (Edges between cell centres: an edge through the centres would be rasterised unevenly.)
        Assert.Equal(-24.5, field.Sample(new PlanPoint(0, 0)), 1.5);
        Assert.Equal(75.5, field.Sample(new PlanPoint(0, 100)), 1.5);
        Assert.Equal(49.5, field.Sample(new PlanPoint(150, 0)), 1.5);
        Assert.Equal(Math.Sqrt(29.5 * 29.5 + 40.5 * 40.5), field.Sample(new PlanPoint(130, 65)), 1.5);
    }

    // ---- Terrain contract: flattening and surfaces ------------------------------------------------------

    [Fact]
    public void TerrainFlattensUnderTheAirportAndBlendsBack()
    {
        var layout = LayoutOf("SBSP");
        var airport = new LoadedAirport(Db.Find("SBSP"), null, layout, [], AirportDetail.Full);
        var r = layout.Runways.Single(x => x.Primary.Designator == "17R");
        var mid = layout.ThresholdOf(r) + PlanPoint.FromHeading(r.Runway.Heading) * (r.Runway.Length / 2);
        var right = PlanPoint.RightOf(r.Runway.Heading);
        double natural = layout.FieldElevation - 40; // a valley floor 40 m below the field

        // On the runway strip the terrain takes the airport's height field.
        Assert.True(airport.TryFlatten(mid + right * 60, natural, out double h));
        Assert.Equal(layout.Elevation.Height(mid + right * 60), h, 1e-6);
        // Far away: untouched.
        Assert.False(airport.TryFlatten(mid + right * 3000, natural, out h));
        Assert.Equal(natural, h);
        // Across the ring the height moves continuously from the airport to the terrain (other paved areas
        // of the airport further out pull it back up, so it need not be monotonic).
        double previous = double.NaN;
        double footprintEdge = 0;
        for (double d = 0; d < 1500; d += 2)
        {
            var p = mid + right * d;
            if (airport.Footprint.Sample(p) < 0)
                footprintEdge = d;
            if (!airport.TryFlatten(p, natural, out h))
                break;
            if (!double.IsNaN(previous))
                Assert.True(Math.Abs(previous - h) < 1.0, $"step at {d} m: {previous:0.00} → {h:0.00}"); // < 50 % slope
            previous = h;
        }
        Assert.True(footprintEdge > 70); // the graded strip is flattened too
        Assert.Equal(natural, previous, 1.0);

        // The contract by latitude/longitude, through the set.
        var set = new AirportSet();
        set.Add(airport);
        var geo = Wgs84.EcefToGeodetic(layout.Frame.LocalToEcef(new Vec3d(mid.East, mid.North, 0)));
        Assert.True(set.TryGetSurface(geo.Latitude, geo.Longitude, out double surfaceHeight, out int type));
        Assert.Equal((int)SurfaceType.Asphalt, type);
        Assert.InRange(surfaceHeight - layout.Elevation.Height(mid), 0.01, 0.15);
        Assert.True(set.TryFlatten(geo.Latitude, geo.Longitude, natural, out h));
        Assert.Equal(layout.Elevation.Height(mid), h, 0.01);
    }

    [Fact]
    public void GroundProviderRollsOnTheRunwayProfile()
    {
        var layout = LayoutOf("SBSP");
        var set = new AirportSet();
        set.Add(new LoadedAirport(Db.Find("SBSP"), null, layout, [], AirportDetail.Full));
        var world = new AirportWorld(set, layout.FieldElevation);
        var r = layout.Runways.Single(x => x.Primary.Designator == "17R");
        var t = layout.ThresholdOf(r);
        var dir = PlanPoint.FromHeading(r.Runway.Heading);
        GroundSample At(PlanPoint p) => world.Query(layout.Frame.LocalToEcef(new Vec3d(p.East, p.North, 50)));
        var a = At(t + dir * 100);
        var b = At(t + dir * 1800);
        Assert.Equal(SurfaceType.Asphalt, a.Surface);
        Assert.True(b.GroundElevation > a.GroundElevation + 4); // 17R climbs 5.5 m
        // The normal tilts uphill-down along the runway: its slope is the profile's.
        var n = layout.Frame.EcefToEnu * b.NormalEcef;
        double slope = -(n.X * dir.East + n.Y * dir.North) / n.Z;
        Assert.Equal((r.ReciprocalEndHeight - r.PrimaryEndHeight) / r.Runway.Length, slope, 0.0015);
        // Off the airport: grass at the interim base level.
        var far = world.Query(layout.Frame.LocalToEcef(new Vec3d(8000, 8000, 50)));
        Assert.Equal(SurfaceType.Grass, far.Surface);
    }

    [Fact]
    public void ZeroGeoidKeepsMslHeights()
    {
        Assert.Equal(123.4, WingSim.World.Terrain.ZeroGeoid.Instance.MslToEllipsoid(0.3, 1.2, 123.4));
    }

    // ---- Catalog for menus -------------------------------------------------------------------------------

    [Fact]
    public void CatalogSearchesByCodeNameAndCity()
    {
        var catalog = new AirportCatalog(Db);
        Assert.Equal("SBGR", catalog.Search("SBGR")[0].Ident);
        Assert.Equal("SBGR", catalog.Search("guarulhos")[0].Ident);
        Assert.Equal("SBSP", catalog.Search("congonhas")[0].Ident);
        Assert.Contains(catalog.Search("são paulo"), a => a.Ident == "SBGR");
        Assert.Contains(catalog.Search("sao paulo"), a => a.Ident == "SBGR"); // accents folded under invariant globalization
        Assert.Equal("KJFK", catalog.Search("jfk")[0].Ident);
        Assert.NotEmpty(catalog.Search(""));
        var gru = catalog.GetAirport("GRU"); // by IATA code
        Assert.NotNull(gru);
        Assert.Equal("SBGR", gru.Ident);
        Assert.Equal("GRU", gru.Iata);
        Assert.Equal(AirportKind.LargeAirport, gru.Kind);
        Assert.Equal(2461 * 0.3048, gru.Elevation, 0.1); // OurAirports: 2 461 ft
        Assert.Null(catalog.GetAirport("XXXX"));
    }

    [Fact]
    public void CatalogRunwaysAndStandsComeFromTheLayout()
    {
        var catalog = new AirportCatalog(Db);
        var runways = catalog.GetRunways("SBGR");
        Assert.Equal(4, runways.Count);
        // The main runway first (the menu's default start): 10L, 3 700 m, then its reciprocal.
        Assert.Equal("10L", runways[0].Designator);
        Assert.Equal("28R", runways[1].Designator);
        Assert.Equal("28R", runways[0].ReciprocalDesignator);
        var r10L = runways[0];
        Assert.Equal(74, r10L.HeadingDeg, 1.0);
        Assert.Equal(3.0, r10L.GlideSlopeDeg ?? 0, 0.5);
        Assert.Equal(45, r10L.Width, 0.5);
        Assert.Equal("ASP", r10L.Surface);
        // Threshold on OurAirports' 10L position (no displaced threshold), height MSL.
        var published = GeodeticPosition.FromDegrees(-23.434059, -46.482548, 0);
        var frame = new LocalTangentFrame(published);
        var enu = frame.EcefToLocal(Wgs84.GeodeticToEcef(r10L.Threshold with { Height = 0 }));
        // On the published centre line; OurAirports' end coordinates span 3 552 m of the published 3 700 m, so the
        // factory extends the pavement 74 m beyond each and the runway (and its threshold markings) starts there.
        var along10L = PlanPoint.FromHeading(r10L.Heading);
        double along = enu.X * along10L.East + enu.Y * along10L.North;
        double lateral = enu.X * along10L.North - enu.Y * along10L.East;
        Assert.True(Math.Abs(lateral) < 3, $"10L threshold {lateral:0.0} m off the centre line");
        Assert.InRange(along, -80, 0);
        Assert.Equal(2445 * 0.3048, r10L.Threshold.Height, 3.0); // 10L end: 2 445 ft MSL
        // The reciprocal's threshold is the far end.
        Assert.Equal(r10L.Length, PlanPoint.Distance(PlanPoint.FromGeodetic(frame, r10L.Threshold), PlanPoint.FromGeodetic(frame, runways[1].Threshold)), 5.0);

        // No OSM cache: the synthesised apron's stands and taxiways.
        Assert.NotEmpty(catalog.GetParking("SBGR"));
        Assert.NotEmpty(catalog.GetDiagram("SBGR"));
        Assert.Contains(catalog.GetDiagram("SBGR"), d => d.Kind == DiagramPathKind.Taxiway);
        Assert.Same(catalog.GetLayout("SBGR"), catalog.GetLayout("sbgr")); // cached
    }

}
