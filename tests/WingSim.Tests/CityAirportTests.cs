using WingSim.Core.Geodesy;
using WingSim.World;
using WingSim.World.Airports;
using WingSim.World.Airports.Geometry;
using WingSim.World.City;
using WingSim.World.City.Osm;
using WingSim.World.Terrain;

namespace WingSim.Tests;

/// <summary>
/// The city stays off airports and out of places where nothing is built (the owner found procedural houses on SBGR's
/// taxiways and under its piers). Synthetic geometry only; the real airports are checked by <c>worldgen city-check</c>
/// (SBGR, SBRJ, SBSP, SBKP: 0 violations, docs/WORLD_DATA.md §9.8).
/// </summary>
public sealed class CityAirportTests
{
    private static readonly double Lat0 = CityFixtures.Tile.CentreLatitude, Lon0 = CityFixtures.Tile.CentreLongitude;

    private static (double, double)[] Ring(params PlanPoint[] points) =>
        [.. points.Select(p => FootprintGeometry.ToGeodetic(p, Lat0, Lon0)), FootprintGeometry.ToGeodetic(points[0], Lat0, Lon0)];

    private static PlanPoint[] Rect(double w, double s, double e, double n) => [new(w, s), new(e, s), new(e, n), new(w, n)];

    private static OsmLineFeature Street(long id, params PlanPoint[] points) => new()
    {
        Id = id, Tags = new() { ["highway"] = "residential" }, Points = [.. points.Select(p => FootprintGeometry.ToGeodetic(p, Lat0, Lon0))],
    };

    /// <summary>Built-up dry land everywhere (the WorldCover the infill needs).</summary>
    private sealed class AllBuiltUp : CityInfill.ISurfaceClass
    {
        public bool TrySample(double lat, double lon, out bool builtUp, out bool water)
        {
            builtUp = true;
            water = false;
            return true;
        }
    }

    private static readonly PlanPoint[] Aerodrome = Rect(-1000, 200, 0, 1000);
    private static readonly PlanPoint[] Parking = Rect(100, 10, 300, 80);
    private static readonly PlanPoint[] Park = Rect(400, -300, 600, -10);

    private static OsmCityExtract Extract()
    {
        var extract = new OsmCityExtract();
        extract.Areas.Add(new OsmAreaFeature { Id = 1, Kind = OsmAreaKind.Aerodrome, Rings = [Ring(Aerodrome)] });
        extract.Areas.Add(new OsmAreaFeature { Id = 2, Kind = OsmAreaKind.Parking, Rings = [Ring(Parking)] });
        extract.Areas.Add(new OsmAreaFeature { Id = 3, Kind = OsmAreaKind.NotBuiltUp, Rings = [Ring(Park)] });
        // A street along y = 0 from x = −1 100 to 1 000 (it passes south of the aerodrome, along the parking and the park),
        // and one going north into the aerodrome.
        extract.Roads.Add(Street(10, new PlanPoint(-1100, 0), new PlanPoint(1000, 0)));
        extract.Roads.Add(Street(11, new PlanPoint(-500, 0), new PlanPoint(-500, 900)));
        extract.Railways.Add(new OsmLineFeature
        {
            Id = 20, Tags = new() { ["railway"] = "rail" },
            Points = [FootprintGeometry.ToGeodetic(new PlanPoint(-1100, -200), Lat0, Lon0), FootprintGeometry.ToGeodetic(new PlanPoint(1000, -200), Lat0, Lon0)],
        });
        // OSM buildings: one inside the aerodrome (the airport's own), one straddling its edge, one in town.
        extract.Buildings.Add(new OsmBuildingFeature { Id = 100, Tags = new() { ["building"] = "terminal" }, Rings = [Ring(Rect(-600, 500, -560, 540))] });
        extract.Buildings.Add(new OsmBuildingFeature { Id = 101, Tags = new() { ["building"] = "yes" }, Rings = [Ring(Rect(-300, 190, -280, 215))] });
        extract.Buildings.Add(new OsmBuildingFeature { Id = 102, Tags = new() { ["building"] = "yes" }, Rings = [Ring(Rect(700, -60, 720, -40))] });
        return extract;
    }

    [Fact]
    public void OsmBuildingsOnAnAerodromeAreLeftToTheAirport()
    {
        var report = new CityBakeReport();
        var buildings = CityBaker.Buildings(Extract(), report);
        Assert.Equal(2, report.InsideAerodromes);
        Assert.Equal([102L], buildings.Select(b => b.Record.OsmId));
    }

    [Fact]
    public void InfillAvoidsAerodromesParkingParksRoadsAndRailways()
    {
        var extract = Extract();
        var constraints = new CityConstraints(extract.Areas, extract.Aeroways, extract.Railways);
        var mapped = CityBaker.Buildings(extract, new CityBakeReport());
        var t = CityFixtures.Tile;
        var infill = CityInfill.Generate(new AllBuiltUp(), mapped, extract.Roads, constraints, t.South, t.West, t.North, t.East, 1);
        Assert.NotEmpty(infill); // the street still gets houses where nothing forbids them
        foreach (var house in infill)
        {
            Assert.True((house.Record.Flags & BuildingTraits.Synthetic) != 0);
            var ring = house.Rings[0].Select(p => FootprintGeometry.ToLocal(p.Lat, p.Lon, Lat0, Lon0)).ToArray();
            foreach (var p in ring)
            {
                Assert.False(Polygons.Contains(Aerodrome, p) || Polygons.DistanceToEdges(Aerodrome, p) < CityConstraints.AerodromeBuffer - 6, $"house at {p} on or near the aerodrome");
                Assert.False(Polygons.Contains(Parking, p), $"house at {p} on the parking lot");
                Assert.False(Polygons.Contains(Park, p), $"house at {p} in the park");
                Assert.True(Math.Abs(p.North) >= 3 + CityInfill.RoadClearance - 4, $"house at {p} on the street");
                Assert.True(Math.Abs(p.North + 200) >= CityConstraints.RailwayClearance - 4, $"house at {p} on the railway");
            }
        }
    }

    /// <summary>A synthesised 3 000 m runway with its taxiways and apron at the fixture tile.</summary>
    private static AirportLayout Layout()
    {
        var reference = GeodeticPosition.FromDegrees(Lat0, Lon0, 0);
        return AirportLayout.Synthesize(reference, 10, new Runway("09", reference with { Height = 10 }, Math.PI / 2, 3000, 45));
    }

    [Fact]
    public void KeepOutCatchesBuildingsOnPavement()
    {
        var layout = Layout();
        var keepOut = new AirportKeepOut(layout);
        var runwayMiddle = layout.Runways[0];
        // A 10 m box centred on the runway's centre line, 500 m from the threshold, and one 2 km away.
        var threshold = layout.ThresholdOf(runwayMiddle);
        var along = PlanPoint.FromHeading(runwayMiddle.Runway.Heading);
        var c = threshold + along * 500;
        var frame = layout.Frame;
        (double, double)[] Box(PlanPoint centre)
        {
            var ring = Rect(centre.East - 5, centre.North - 5, centre.East + 5, centre.North + 5);
            return [.. ring.Select(p =>
            {
                var geo = Wgs84.EcefToGeodetic(frame.LocalToEcef(new WingSim.Core.Mathematics.Vec3d(p.East, p.North, 0)));
                return (geo.LatitudeDegrees, geo.LongitudeDegrees);
            })];
        }
        Assert.NotNull(keepOut.Violation(Box(c)));
        Assert.Null(keepOut.Violation(Box(c + new PlanPoint(0, 2_000))));

        // The runtime exclusion (data baked before the bake learned this, airports without a mapped boundary).
        var set = new AirportSet();
        set.Add(new LoadedAirport(-1, null, layout, [], AirportDetail.Full));
        var exclusion = new CityAirportExclusion(set);
        static (double S, double W, double N, double E) Bounds((double Lat, double Lon)[] r) => (r.Min(p => p.Lat), r.Min(p => p.Lon), r.Max(p => p.Lat), r.Max(p => p.Lon));
        var (s0, w0, n0, e0) = Bounds(Box(c));
        Assert.True(exclusion.Excludes(s0, w0, n0, e0));
        var (s1, w1, n1, e1) = Bounds(Box(c + new PlanPoint(0, 2_000)));
        Assert.False(exclusion.Excludes(s1, w1, n1, e1));
    }

    [Fact]
    public void CheckCountsViolationsInTiles()
    {
        var layout = Layout();
        var frame = layout.Frame;
        var threshold = layout.ThresholdOf(layout.Runways[0]);
        var along = PlanPoint.FromHeading(layout.Runways[0].Runway.Heading);
        BakedBuilding At(PlanPoint centre, BuildingTraits flags)
        {
            var ring = Rect(centre.East - 6, centre.North - 6, centre.East + 6, centre.North + 6).Select(p =>
            {
                var geo = Wgs84.EcefToGeodetic(frame.LocalToEcef(new WingSim.Core.Mathematics.Vec3d(p.East, p.North, 0)));
                return (geo.LatitudeDegrees, geo.LongitudeDegrees);
            }).ToList();
            ring.Add(ring[0]);
            var g = Wgs84.EcefToGeodetic(frame.LocalToEcef(new WingSim.Core.Mathematics.Vec3d(centre.East, centre.North, 0)));
            return new BakedBuilding { Record = new CityBuilding { Height = 6, Flags = flags }, Rings = [[.. ring]], CentroidLat = g.LatitudeDegrees, CentroidLon = g.LongitudeDegrees };
        }
        var buildings = new[]
        {
            At(threshold + along * 1000, BuildingTraits.Synthetic), At(threshold + along * 1500, BuildingTraits.None),
            At(threshold + along * 1000 + new PlanPoint(0, 3_000), BuildingTraits.Synthetic),
        };
        var tiles = CityBaker.Tiles(buildings, [], -90, -180, 90, 180).Values;
        var violations = CityAirportCheck.Check(layout, tiles);
        Assert.Equal(2, violations.Count);
        Assert.Single(violations, v => v.Synthetic);
    }
}
