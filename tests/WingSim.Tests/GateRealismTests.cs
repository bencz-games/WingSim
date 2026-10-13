using System.Globalization;
using System.Text;
using WingSim.Aircraft.Packages;
using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;
using WingSim.Environment.Atmosphere;
using WingSim.Environment.Weather;
using WingSim.Simulation;
using WingSim.World;
using WingSim.World.Airports;
using WingSim.World.Airports.Database;
using WingSim.World.Airports.Geometry;
using WingSim.World.Airports.Osm;
using Xunit.Abstractions;

namespace WingSim.Tests;

/// <summary>
/// At the gates: every stand is paved (the parked aircraft, its clearance and the way to the pier), no light mast stands
/// in a stand's envelope or a taxilane's object-free distance, and the aircraft parks with its nose gear on the stop
/// point. A synthetic pier mapped the way SBGR is (stands as taxilanes carrying the gate's reference, an apron polygon
/// hugging the pier) checks the rules; the real extracts of SBGR and EGLL are checked when present in data/world/osm.
/// </summary>
public class GateRealismTests(ITestOutputHelper output)
{
    private static readonly GeodeticPosition Reference = GeodeticPosition.FromDegrees(-23.0, -47.0, 0);

    /// <summary>
    /// Runway 09/27 at north 0, taxiway A from it to the apron taxilane K along north 430; a 1 km pier (terminal) from north 520 to 560 with
    /// a 20 m apron strip in front of it (north 500–520); stands 101–103, 70 m apart, as taxilanes from K to north 505,
    /// with their gates on the pier.
    /// </summary>
    private static AirportLayout Pier()
    {
        var nodes = new Dictionary<int, (double E, double N)>
        {
            [1] = (0, 0), [2] = (3000, 0),
            [10] = (400, 430), [11] = (1600, 430),
            [20] = (500, 520), [21] = (1500, 520), [22] = (1500, 560), [23] = (500, 560),
            [30] = (500, 500), [31] = (1500, 500), [32] = (1500, 520), [33] = (500, 520),
            [40] = (700, 445), [41] = (700, 505), [42] = (770, 445), [43] = (770, 505), [44] = (840, 445), [45] = (840, 505),
            [50] = (700, 515), [51] = (770, 515), [52] = (840, 515),
            [60] = (1000, 0), [61] = (1000, 430),
        };
        var frame = new LocalTangentFrame(Reference);
        var sb = new StringBuilder("{\"version\":0.6,\"elements\":[");
        foreach (var (id, (e, n)) in nodes)
        {
            var g = Wgs84.EcefToGeodetic(frame.LocalToEcef(new Vec3d(e, n, 0)));
            string tags = id switch
            {
                50 => ",\"tags\":{\"aeroway\":\"gate\",\"ref\":\"101\"}",
                51 => ",\"tags\":{\"aeroway\":\"gate\",\"ref\":\"102\"}",
                52 => ",\"tags\":{\"aeroway\":\"gate\",\"ref\":\"103\"}",
                _ => "",
            };
            sb.Append(CultureInfo.InvariantCulture, $"{{\"type\":\"node\",\"id\":{id},\"lat\":{g.LatitudeDegrees:R},\"lon\":{g.LongitudeDegrees:R}{tags}}},");
        }
        void Way(int id, string tags, params int[] refs) =>
            sb.Append(CultureInfo.InvariantCulture, $"{{\"type\":\"way\",\"id\":{id},\"nodes\":[{string.Join(',', refs)}],\"tags\":{{{tags}}}}},");
        Way(100, "\"aeroway\":\"runway\",\"ref\":\"09/27\",\"width\":\"45\"", 1, 2);
        Way(101, "\"aeroway\":\"taxilane\",\"ref\":\"K\"", 10, 61, 11);
        Way(107, "\"aeroway\":\"taxiway\",\"ref\":\"A\"", 60, 61);
        Way(102, "\"building\":\"terminal\",\"building:levels\":\"2\"", 20, 21, 22, 23, 20);
        Way(103, "\"aeroway\":\"apron\",\"surface\":\"concrete\"", 30, 31, 32, 33, 30);
        Way(104, "\"aeroway\":\"taxilane\",\"ref\":\"101\"", 40, 41);
        Way(105, "\"aeroway\":\"taxilane\",\"ref\":\"102\"", 42, 43);
        Way(106, "\"aeroway\":\"taxilane\",\"ref\":\"103\"", 44, 45);
        sb.Length--;
        sb.Append("]}");
        var airport = new AirportEntry(0, "TEST", AirportType.LargeAirport, "Test", Reference.LatitudeDegrees, Reference.LongitudeDegrees,
            0, "BR", "BR-SP", "", true, "TEST", "", "TEST", "", -20);
        var le = Wgs84.EcefToGeodetic(frame.LocalToEcef(new Vec3d(0, 0, 0)));
        var he = Wgs84.EcefToGeodetic(frame.LocalToEcef(new Vec3d(3000, 0, 0)));
        var runway = new RunwayEntry(3000 / 0.3048, 45 / 0.3048, "ASP", RunwaySurface.Asphalt, true, false,
            new RunwayEndEntry("09", le.LatitudeDegrees, le.LongitudeDegrees, 0, 90, 0, true),
            new RunwayEndEntry("27", he.LatitudeDegrees, he.LongitudeDegrees, 0, 270, 0, true));
        return AirportLayoutFactory.Build(airport, [runway], OsmData.Parse(sb.ToString()));
    }

    [Fact]
    public void StandsMappedAsTaxilanesWithGatesAreStands()
    {
        var layout = Pier();
        var stands = layout.Features.Stands.Where(s => s.Kind == StandKind.ParkingPosition).OrderBy(s => s.Ref).ToList();
        Assert.Equal(["101", "102", "103"], stands.Select(s => s.Ref));
        foreach (var s in stands)
        {
            Assert.Equal(505, s.Position.North, 0.5); // the stop end is the one away from the taxilane
            Assert.Equal(0, Math.Sin(s.Heading), 1e-6);
            Assert.Equal(1, Math.Cos(s.Heading), 1e-6); // nose in, towards the pier
        }
        var envelope = StandEnvelope.Of(layout.Features).First();
        Assert.Equal(50, envelope.Wingspan, 1e-6); // 60 m lead-in less the taxilane side
        Assert.Equal(7.5, envelope.Clearance);     // code D (Annex 14 3.13.6)
        Assert.Single(layout.Features.Taxiways, t => t.Name == "K" && t.Kind == TaxiwayPathKind.Taxilane);
    }

    [Fact]
    public void StandsAndTheWayToThePierArePaved()
    {
        var layout = Pier();
        var problems = GrassAtStands(layout, StandEnvelope.Of(layout.Features));
        Assert.True(problems.Count == 0, string.Join("\n", problems.Take(10)));
        // The fill stays local: far from the stands, between taxilane and runway, there is grass.
        Assert.False(layout.Surface.IsPaved(new PlanPoint(800, 250)));
        Assert.False(layout.Surface.IsPaved(new PlanPoint(2500, 500)));
        // It lies under everything mapped.
        Assert.True(layout.Surface.TryLocate(new PlanPoint(1000, 510), out var piece));
        Assert.NotEqual(PavementGeometry.LayerApronFill, piece.Layer);
    }

    [Fact]
    public void NoMastInAStandOrATaxilaneObjectFreeArea()
    {
        var layout = Pier();
        var envelopes = StandEnvelope.Of(layout.Features);
        var masts = layout.Floodlighting.Masts;
        Assert.NotEmpty(masts);
        var problems = MastsInTheWay(layout, envelopes);
        Assert.True(problems.Count == 0, string.Join("\n", problems));
        // The stands are still lit to the ICAO level (≈ 20 lux, here without the masts in them).
        foreach (var s in envelopes)
            Assert.InRange(layout.Floodlighting.Illuminance(s.Stop - PlanPoint.FromHeading(s.Heading) * 20), 10, 80);
    }

    [Fact]
    public void TracedOutlinesRunCounterClockwiseRoundFilledCellsAndClockwiseRoundHoles()
    {
        // A 6×6 block with a 2×2 hole: one outer loop (area +36 − 0) and one hole loop (area −4).
        const int n = 8;
        var mask = new bool[n * n];
        for (int y = 1; y <= 6; y++)
        {
            for (int x = 1; x <= 6; x++)
                mask[y * n + x] = !(x is 3 or 4 && y is 3 or 4);
        }
        var loops = ApronInference.Trace(mask, n);
        Assert.Equal(2, loops.Count);
        var areas = loops.Select(l => Polygons.SignedArea([.. l.Select(p => new PlanPoint(p.X, p.Y))])).OrderBy(a => a).ToArray();
        Assert.Equal(-4, areas[0], 1e-9);
        Assert.Equal(36, areas[1], 1e-9);
    }

    [Fact]
    public void TheNoseGearStopsOnTheStopPoint()
    {
        // The stop line marks the nose wheel's stop: the CG goes the nose gear's distance behind it, on the stand heading.
        var world = new FlatAirportWorld(SimHarness.Airport, fieldElevation: 0);
        world.AddRunway(new Runway("09", SimHarness.Airport, Math.PI / 2, 3000, 45));
        var dir = Path.Combine(AppContext.BaseDirectory, "data", "aircraft", "b737-max8");
        using var entity = AircraftEntity.Create(AircraftPackage.Load(dir), world, new AtmosphereModel(), new WindModel());
        var (_, noseAhead) = entity.GearBase()!.Value;
        double heading = 30 * Math.PI / 180;
        var stop = SimHarness.Airport;
        var cg = entity.CgForNoseGearAt(stop, heading);
        var frame = new LocalTangentFrame(stop);
        var enu = frame.EcefToLocal(Wgs84.GeodeticToEcef(cg with { Height = stop.Height }));
        Assert.Equal(noseAhead, Math.Sqrt(enu.X * enu.X + enu.Y * enu.Y), 0.01);
        Assert.Equal(heading + Math.PI, Math.Atan2(enu.X, enu.Y) + 2 * Math.PI, 1e-3); // straight behind on the stand heading
        // Placed there, the nose gear stays on the stop point (within 0.3 m after the settle).
        entity.PlaceOnGround(cg, heading);
        var after = frame.EcefToLocal(entity.State.PositionEcef);
        var fwd = new Vec3d(Math.Sin(heading), Math.Cos(heading), 0);
        var noseGear = new Vec3d(after.X, after.Y, 0) + fwd * noseAhead;
        Assert.True(Math.Sqrt(noseGear.X * noseGear.X + noseGear.Y * noseGear.Y) < 0.3, $"nose gear {noseGear} off the stop point");
    }

    // ---- The real airports (when their OSM extracts are in data/world/osm) ----------------------------------------

    public static readonly TheoryData<string> Airports = new() { "SBGR", "EGLL" };

    [Theory]
    [MemberData(nameof(Airports))]
    public void RealGatesArePavedAndClearOfMasts(string code)
    {
        var osm = new OverpassClient().TryLoadCached(code);
        if (osm is null)
        {
            output.WriteLine($"{code}: no OSM extract in data/world/osm (fetched on the first load of the airport); nothing to check");
            return;
        }
        var (airport, runways) = Records(code);
        var layout = AirportLayoutFactory.Build(airport, runways, osm);
        var envelopes = StandEnvelope.Of(layout.Features);
        output.WriteLine($"{code}: {envelopes.Count} stands, {layout.Floodlighting.Masts.Count} masts, " +
                         $"{layout.Surface.Pieces.Count(p => p.Layer == PavementGeometry.LayerApronFill)} inferred apron pieces");
        Assert.True(envelopes.Count >= 10, $"{code}: only {envelopes.Count} stands");
        var grass = GrassAtStands(layout, envelopes);
        Assert.True(grass.Count == 0, $"{code}: {grass.Count} grass samples at stands, e.g.\n" + string.Join("\n", grass.Take(10)));
        var masts = MastsInTheWay(layout, envelopes);
        Assert.True(masts.Count == 0, $"{code}: " + string.Join("\n", masts.Take(10)));
    }

    private static (AirportEntry, List<RunwayEntry>) Records(string code) => code switch
    {
        // OurAirports (public domain): airports.csv and runways.csv rows.
        "SBGR" => (new AirportEntry(0, "SBGR", AirportType.LargeAirport, "Guarulhos", -23.431944, -46.467778, 2459, "BR", "BR-SP", "São Paulo",
                true, "SBGR", "GRU", "SBGR", "", -21.5),
            [
                new RunwayEntry(12139, 148, "ASP", RunwaySurface.Asphalt, true, false,
                    new RunwayEndEntry("10L", -23.434059, -46.482548, 2445, 74, 0, true), new RunwayEndEntry("28R", -23.425043, -46.449203, 2440, 254, 0, true)),
                new RunwayEntry(9843, 148, "ASP", RunwaySurface.Asphalt, true, false,
                    new RunwayEndEntry("10R", -23.438801, -46.487, 2450, 74, 0, true), new RunwayEndEntry("28L", -23.4312, -46.4589, 2445, 254, 0, true)),
            ]),
        _ => (new AirportEntry(0, "EGLL", AirportType.LargeAirport, "Heathrow", 51.4706, -0.461941, 83, "GB", "GB-ENG", "London",
                true, "EGLL", "LHR", "EGLL", "", 0.5),
            [
                new RunwayEntry(12799, 164, "ASP", RunwaySurface.Asphalt, true, false,
                    new RunwayEndEntry("09L", 51.47749, -0.489439, 79, 90, 1007, true), new RunwayEndEntry("27R", 51.477681, -0.433227, 78, 270, 0, true)),
                new RunwayEntry(12001, 164, "ASP", RunwaySurface.Asphalt, true, false,
                    new RunwayEndEntry("09R", 51.46478, -0.486808, 75, 90, 1013, true), new RunwayEndEntry("27L", 51.464957, -0.434048, 77, 270, 0, true)),
            ]),
    };

    /// <summary>
    /// Grass samples (2 m grid) in the stands — the envelope less 3 m (the raster and outline tolerance) — and on the
    /// way from each stop point to its pier (the nearest building within 30 m ahead), excluding the buildings.
    /// </summary>
    private static List<string> GrassAtStands(AirportLayout layout, List<StandEnvelope> stands)
    {
        var s = layout.Surface;
        var buildings = layout.Features.Buildings.Where(b => b.Footprint.Length >= 3).ToList();
        bool Building(PlanPoint p) => buildings.Any(b => Polygons.Contains(b.Footprint, p));
        var problems = new List<string>();
        foreach (var e in stands)
        {
            var fwd = PlanPoint.FromHeading(e.Heading);
            var right = PlanPoint.RightOf(e.Heading);
            var (ahead, behind) = e.Extent;
            for (double a = -behind + 3; a <= ahead - 3; a += 2)
            {
                for (double c = -e.HalfWidth + 3; c <= e.HalfWidth - 3; c += 2)
                {
                    var p = e.Stop + fwd * a + right * c;
                    if (!s.IsPaved(p) && !Building(p))
                        problems.Add($"stand {e.Ref}: grass at {a:0} m along, {c:0} m across ({p.East:0}, {p.North:0}; span {e.Wingspan:0})");
                }
            }
            for (double a = 0; a <= 30; a += 1)
            {
                var p = e.Stop + fwd * a;
                if (Building(p))
                    break;
                if (!s.IsPaved(p) && buildings.Any(b => Polygons.DistanceToEdges(b.Footprint, p) < 30 - a))
                    problems.Add($"stand {e.Ref}: grass {a:0} m ahead of the stop, before the pier");
            }
        }
        return problems;
    }

    private static List<string> MastsInTheWay(AirportLayout layout, List<StandEnvelope> stands)
    {
        var clear = ApronFloodlighting.ObjectDistance(stands.Count > 0 ? stands.Max(s => s.Wingspan) : StandEnvelope.CodeC);
        var mapped = layout.Features.LightMasts;
        var problems = new List<string>();
        foreach (var m in layout.Floodlighting.Masts)
        {
            if (mapped.Any(q => PlanPoint.Distance(q, m.Position) < 0.5))
                continue; // a mast where OSM has one is real
            foreach (var s in stands.Where(s => s.Contains(m.Position)))
                problems.Add($"mast at {m.Position} inside stand {s.Ref}");
            foreach (var t in layout.Features.Taxiways.Where(t => t.Kind == TaxiwayPathKind.Taxilane))
            {
                if (Polygons.DistanceToEdges(t.Points, m.Position, closed: false) < clear.Taxilane)
                    problems.Add($"mast at {m.Position} within {clear.Taxilane} m of taxilane {t.Name}");
            }
        }
        return problems;
    }
}
