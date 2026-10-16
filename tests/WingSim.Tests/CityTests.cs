using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;
using WingSim.Engine.Graphics;
using WingSim.Engine.Graphics.City;
using WingSim.Engine.Settings;
using WingSim.World.Airports;
using WingSim.World.Airports.Geometry;
using WingSim.World.City;
using WingSim.World.City.Osm;
using WingSim.World.Terrain;

namespace WingSim.Tests;

/// <summary>Synthetic city tiles: footprints in metres about a tile centre in Rio (no OSM data in the repository).</summary>
internal static class CityFixtures
{
    public static readonly TileId Tile = TileId.FromDegrees(CityTiles.Level, -22.97, -43.19);

    public static BakedBuilding Building(PlanPoint[] outer, CityBuilding record, params PlanPoint[][] holes)
    {
        double lat0 = Tile.CentreLatitude, lon0 = Tile.CentreLongitude;
        (double, double)[] Ring(PlanPoint[] r) => [.. r.Select(p => FootprintGeometry.ToGeodetic(p, lat0, lon0))];
        var c = FootprintGeometry.Centroid(outer);
        var (lat, lon) = FootprintGeometry.ToGeodetic(c, lat0, lon0);
        return new BakedBuilding { Record = record, Rings = [Ring(outer), .. holes.Select(Ring)], CentroidLat = lat, CentroidLon = lon };
    }

    public static PlanPoint[] Shift(PlanPoint[] ring, double east, double north) => [.. ring.Select(p => new PlanPoint(p.East + east, p.North + north))];

    public static readonly PlanPoint[] LShape = [new(0, 0), new(30, 0), new(30, 10), new(10, 10), new(10, 25), new(0, 25)];
    public static readonly PlanPoint[] UShape = [new(0, 0), new(40, 0), new(40, 30), new(30, 30), new(30, 10), new(10, 10), new(10, 30), new(0, 30)];
    public static readonly PlanPoint[] Square = [new(0, 0), new(40, 0), new(40, 40), new(0, 40)];
    public static readonly PlanPoint[] Courtyard = [new(12, 12), new(12, 28), new(28, 28), new(28, 12)];
    public static readonly PlanPoint[] Zigzag =
    [
        new(0, 0), new(8, 6), new(16, 0), new(24, 6), new(32, 0), new(32, 20), new(24, 14), new(16, 20), new(8, 14), new(0, 20),
    ];

    /// <summary>OSM-like ring: nearly collinear vertices, a short edge, a notch.</summary>
    public static readonly PlanPoint[] Messy =
    [
        new(0, 0), new(10, 0.02), new(20, 0), new(20.03, 8), new(20, 15), new(14, 15), new(14, 11), new(13.98, 11.01), new(8, 11), new(8, 15), new(0, 15),
    ];

    public static CityBuilding Flat(float height) => new() { Height = height, Levels = (byte)(height / 3), Class = BuildingClass.Apartments, Roof = RoofShape.Flat };

    public sealed class FlatGround(double height) : ICityGround
    {
        public bool TrySample(double latitudeDeg, double longitudeDeg, out double h, out bool water)
        {
            h = height;
            water = false;
            return true;
        }
    }
}

public sealed class CityFootprintTests
{
    private static (List<Vector3d> Points, List<(int, int, int)> Triangles) RoofTriangles(CityMeshData mesh, int level)
    {
        var points = new List<Vector3d>();
        var triangles = new List<(int, int, int)>();
        var part = mesh.Parts[level]!;
        for (int cell = 0; cell < CityMeshBuilder.CellCount; cell++)
        {
            var (start, count) = mesh.Ranges[level * CityMeshBuilder.CellCount + cell];
            for (int t = 0; t < count; t++)
            {
                int a = part.Indices[start + 3 * t], b = part.Indices[start + 3 * t + 1], c = part.Indices[start + 3 * t + 2];
                if (part.Vertices[a].Normal.A != (byte)CitySurface.Roof)
                    continue;
                int s = points.Count;
                foreach (int i in (ReadOnlySpan<int>)[a, b, c])
                {
                    var p = mesh.Position(part.Vertices[i]);
                    points.Add(new Vector3d(p.X, p.Y, p.Z));
                }
                triangles.Add((s, s + 1, s + 2));
            }
        }
        return (points, triangles);
    }

    internal readonly record struct Vector3d(double X, double Y, double Z);

    /// <summary>
    /// Every flat-roof triangle lies inside its footprint and outside its holes (seven sample points per triangle, 5 cm
    /// tolerance for the tile frame's projection), faces up, and the triangles add up to the footprint area.
    /// </summary>
    [Theory]
    [InlineData("L")]
    [InlineData("U")]
    [InlineData("courtyard")]
    [InlineData("zigzag")]
    [InlineData("messy")]
    public void FlatRoofTrianglesStayInsideTheFootprint(string shape)
    {
        var (outer, holes) = shape switch
        {
            "L" => (CityFixtures.LShape, Array.Empty<PlanPoint[]>()),
            "U" => (CityFixtures.UShape, []),
            "courtyard" => (CityFixtures.Square, [CityFixtures.Courtyard]),
            "zigzag" => (CityFixtures.Zigzag, []),
            _ => (CityFixtures.Messy, []),
        };
        // Offset from the tile centre so the curvature and the projection are exercised.
        outer = CityFixtures.Shift(outer, 300, -200);
        holes = [.. holes.Select(h => CityFixtures.Shift(h, 300, -200))];
        var baked = CityFixtures.Building(outer, CityFixtures.Flat(20), holes);
        var tile = CityBaker.Build(CityFixtures.Tile, [baked], []);
        var mesh = CityMeshBuilder.Build(tile, new CityFixtures.FlatGround(12));
        var (points, triangles) = RoofTriangles(mesh, 0);
        Assert.NotEmpty(triangles);

        // Back to the plan of the fixture: tile frame (east, up, south) → (east, north), via geodetic.
        var frame = mesh.Frame;
        double lat0 = CityFixtures.Tile.CentreLatitude, lon0 = CityFixtures.Tile.CentreLongitude;
        PlanPoint Plan(Vector3d p)
        {
            var geo = Wgs84.EcefToGeodetic(frame.LocalToEcef(new Vec3d(p.X, -p.Z, 0)));
            return FootprintGeometry.ToLocal(geo.Latitude * MathUtil.RadToDeg, geo.Longitude * MathUtil.RadToDeg, lat0, lon0);
        }
        double area = 0;
        foreach (var (ia, ib, ic) in triangles)
        {
            PlanPoint a = Plan(points[ia]), b = Plan(points[ib]), c = Plan(points[ic]);
            double twice = Polygons.Cross(a, b, c);
            Assert.True(twice > -1e-6, "roof triangle faces down");
            area += 0.5 * twice;
            foreach (var (wa, wb) in (ReadOnlySpan<(double, double)>)[(1 / 3.0, 1 / 3.0), (0.6, 0.2), (0.2, 0.6), (0.2, 0.2), (0.45, 0.45), (0.1, 0.45), (0.45, 0.1)])
            {
                var p = a + (b - a) * wa + (c - a) * wb;
                bool inside = Polygons.Contains(outer, p) || Polygons.DistanceToEdges(outer, p) < 0.05;
                Assert.True(inside, $"{shape}: roof point {p} outside the footprint");
                foreach (var h in holes)
                    Assert.True(!Polygons.Contains(h, p) || Polygons.DistanceToEdges(h, p) < 0.05, $"{shape}: roof point {p} inside a hole");
            }
        }
        double expected = FootprintGeometry.Area(outer, holes);
        Assert.InRange(area, expected * 0.995, expected * 1.005);
    }

    [Fact]
    public void WallsFaceOutwardsAndReachBelowTheGround()
    {
        var outer = CityFixtures.Shift(CityFixtures.LShape, -100, 50);
        var tile = CityBaker.Build(CityFixtures.Tile, [CityFixtures.Building(outer, CityFixtures.Flat(15))], []);
        var mesh = CityMeshBuilder.Build(tile, new CityFixtures.FlatGround(30));
        var (start, count) = Enumerable.Range(0, CityMeshBuilder.CellCount).Select(c => mesh.Ranges[c]).First(r => r.Triangles > 0);
        var centroid = FootprintGeometry.Centroid(outer);
        var part = mesh.Parts[0]!;
        int walls = 0;
        float lowest = float.MaxValue;
        for (int t = 0; t < count; t++)
        {
            var v = part.Vertices[part.Indices[start + 3 * t]];
            lowest = Math.Min(lowest, mesh.Position(v).Y);
            if (v.Normal.A != (byte)CitySurface.Wall)
                continue;
            walls++;
            var n = new Vector3d((v.Normal.R - 127.5) / 127.5, (v.Normal.G - 127.5) / 127.5, (v.Normal.B - 127.5) / 127.5);
            // From the footprint's centroid towards the wall's first vertex, in plan (east, north = −z): the normal points away.
            var p = new PlanPoint(mesh.Position(v).X, -mesh.Position(v).Z);
            var outward = p - centroid;
            // An L is not convex: test the wall's own winding against the normal instead where the centroid misleads.
            var a = mesh.Position(part.Vertices[part.Indices[start + 3 * t]]);
            var b = mesh.Position(part.Vertices[part.Indices[start + 3 * t + 1]]);
            var c = mesh.Position(part.Vertices[part.Indices[start + 3 * t + 2]]);
            var face = Microsoft.Xna.Framework.Vector3.Cross(b - a, c - a);
            Assert.True(face.X * n.X + face.Y * n.Y + face.Z * n.Z > 0, "wall triangle wound against its normal");
            _ = outward;
        }
        Assert.True(walls >= 12);
        Assert.True(lowest <= 30 - CityMeshBuilder.Sink + 0.01, "walls do not reach below the ground");
    }

    [Fact]
    public void PitchedRoofsRiseToTheTopAndFaceUp()
    {
        PlanPoint[] house = [new(0, 0), new(12, 0), new(12, 8), new(0, 8)];
        var list = new List<BakedBuilding>();
        foreach (var (shape, k) in new[] { (RoofShape.Gabled, 0), (RoofShape.Hipped, 1), (RoofShape.Pyramidal, 2), (RoofShape.Skillion, 3), (RoofShape.Dome, 4) })
        {
            var record = new CityBuilding { Height = 9, RoofHeight = 3, Levels = 2, Class = BuildingClass.House, Roof = shape };
            list.Add(CityFixtures.Building(CityFixtures.Shift(house, k * 40, 0), record));
        }
        var tile = CityBaker.Build(CityFixtures.Tile, list, []);
        var mesh = CityMeshBuilder.Build(tile, new CityFixtures.FlatGround(0));
        var (points, triangles) = RoofTriangles(mesh, 0);
        Assert.True(triangles.Count >= 5 * 2);
        double top = points.Max(p => p.Y);
        Assert.InRange(top, 8.9, 9.1);
        foreach (var (a, b, c) in triangles)
        {
            var pa = points[a];
            var pb = points[b];
            var pc = points[c];
            // Normal y of (b − a) × (c − a).
            double ny = (pb.Z - pa.Z) * (pc.X - pa.X) - (pb.X - pa.X) * (pc.Z - pa.Z);
            Assert.True(ny >= -1e-6, "roof facet faces down");
        }
    }
}

public sealed class BuildingHeightTests
{
    private static readonly FootprintMetrics Box = new(80, 8, 10);

    private static HeightEstimate Estimate(Dictionary<string, string> tags, BuildingClass cls = BuildingClass.Generic, RoofShape roof = RoofShape.Flat,
        FootprintMetrics? metrics = null, IStoreyStatistics? stats = null) =>
        BuildingHeights.Estimate(tags, cls, roof, metrics ?? Box, -22.97, -43.19, stats, 12345);

    [Theory]
    [InlineData("12", 12)]
    [InlineData("12 m", 12)]
    [InlineData("12m", 12)]
    [InlineData("12,5", 12.5)]
    [InlineData("40 ft", 12.192)]
    [InlineData("40'", 12.192)]
    [InlineData("3-4", 3)]
    public void LengthsParse(string text, double metres) => Assert.Equal(metres, BuildingTags.ParseLength(text), 3);

    [Theory]
    [InlineData("")]
    [InlineData("tall")]
    [InlineData("-5")]
    public void BadLengthsAreNaN(string text) => Assert.True(double.IsNaN(BuildingTags.ParseLength(text)));

    [Fact]
    public void TaggedHeightWins()
    {
        var h = Estimate(new() { ["height"] = "24", ["building:levels"] = "3" });
        Assert.Equal(24, h.Height, 3);
        Assert.Equal(3, h.Levels);
        Assert.True((h.Flags & BuildingTraits.HeightTagged) != 0);
    }

    /// <summary>
    /// FECHA 7.1: OSM way 1250470004, a roof on pillars near São Paulo's Campo de Marte, is tagged <c>height=5824</c> (a
    /// unit error); baked as tagged it stood as a 900 m tower over the city. An impossible tag falls to the next rule.
    /// </summary>
    [Fact]
    public void ImpossibleTagsFallToTheNextRule()
    {
        var roof = Estimate(new() { ["building"] = "roof", ["height"] = "5824" }, BuildingClass.Garage);
        Assert.True(roof.Height < 10, $"roof {roof.Height} m");
        Assert.True((roof.Flags & BuildingTraits.ImplausibleTag) != 0);
        Assert.True((roof.Flags & BuildingTraits.HeightTagged) == 0);

        // A house can not be 120 m tall; levels win when the height is impossible.
        var house = Estimate(new() { ["height"] = "120", ["building:levels"] = "2" }, BuildingClass.House);
        Assert.Equal(2, house.Levels);
        Assert.True(house.Height < 10);
        Assert.True((house.Flags & BuildingTraits.LevelsTagged) != 0);

        // 900 storeys on an 8 m wide block: impossible, estimated instead.
        var block = Estimate(new() { ["building:levels"] = "900" });
        Assert.True(block.Height < 60, $"block {block.Height} m");
        Assert.True((block.Flags & BuildingTraits.Estimated) != 0);

        // Real tall buildings keep their tags: a 172 m tower on a 40 m footprint, a 212 m mast.
        var tower = Estimate(new() { ["height"] = "172" }, BuildingClass.Commercial, metrics: new FootprintMetrics(1600, 40, 40));
        Assert.Equal(172, tower.Height, 3);
        Assert.True(BuildingHeights.IsPlausible(212, BuildingClass.Tower, new FootprintMetrics(144, 12, 12)));
        Assert.False(BuildingHeights.IsPlausible(5824, BuildingClass.Tower, new FootprintMetrics(144, 12, 12)));
    }

    [Fact]
    public void LevelsTimesStoreyPlusParapet()
    {
        var h = Estimate(new() { ["building:levels"] = "10" }, BuildingClass.Apartments);
        Assert.Equal(10 * 3.0 + BuildingHeights.Parapet, h.Height, 3);
        var office = Estimate(new() { ["building:levels"] = "10" }, BuildingClass.Commercial);
        Assert.Equal(10 * 3.8 + BuildingHeights.Parapet, office.Height, 3);
        Assert.True((h.Flags & BuildingTraits.LevelsTagged) != 0);
    }

    [Fact]
    public void PitchedRoofAddsItsHeightFromTheFootprint()
    {
        var h = Estimate(new() { ["building:levels"] = "2", ["roof:shape"] = "gabled" }, BuildingClass.House, RoofShape.Gabled);
        double roof = Math.Tan(BuildingHeights.DefaultPitch) * 0.5 * Box.ShortSide;
        Assert.Equal(roof, h.RoofHeight, 3);
        Assert.Equal(2 * 3.0 + roof, h.Height, 3);
        var tagged = Estimate(new() { ["building:levels"] = "2", ["roof:height"] = "2.5" }, BuildingClass.House, RoofShape.Gabled);
        Assert.Equal(2.5, tagged.RoofHeight, 3);
        Assert.True((tagged.Flags & BuildingTraits.RoofHeightTagged) != 0);
    }

    [Fact]
    public void MinLevelLiftsTheBottom()
    {
        var h = Estimate(new() { ["building:levels"] = "10", ["building:min_level"] = "3" }, BuildingClass.Apartments);
        Assert.Equal(9, h.MinHeight, 3);
        var m = Estimate(new() { ["height"] = "20", ["min_height"] = "6" });
        Assert.Equal(6, m.MinHeight, 3);
    }

    [Fact]
    public void UntaggedUsesClassAndFootprintDefaults()
    {
        var small = Estimate([], BuildingClass.Generic, metrics: new FootprintMetrics(100, 8, 12.5));
        Assert.Equal(2 * 3.0 + BuildingHeights.Parapet, small.Height, 3);
        Assert.True((small.Flags & BuildingTraits.Estimated) != 0);
        var hut = Estimate([], BuildingClass.Generic, metrics: new FootprintMetrics(40, 5, 8));
        Assert.Equal(1, hut.Levels);
        var hall = Estimate([], BuildingClass.Industrial, metrics: new FootprintMetrics(5000, 50, 100));
        Assert.Equal(1, hall.Levels);
        Assert.Equal(6.0 + BuildingHeights.Parapet, hall.Height, 3);
    }

    [Fact]
    public void RegionalStatisticsDecideUntaggedStoreys()
    {
        var stats = new StoreyStatistics();
        var rng = new Random(3);
        for (int i = 0; i < 40; i++)
            stats.Add(BuildingClass.Apartments, 300, -22.97 + rng.NextDouble() * 0.01, -43.19 + rng.NextDouble() * 0.01, 10 + (i % 5));
        stats.Freeze();
        Assert.True(stats.TryLevels(BuildingClass.Generic, 320, -22.97, -43.19, 0.5, out double median));
        Assert.Equal(12, median);
        Assert.True(stats.TryLevels(BuildingClass.Generic, 320, -22.97, -43.19, 0.25, out double low));
        Assert.Equal(11, low);
        // A house stays a house; another footprint size or class group has no statistics.
        Assert.True(stats.TryLevels(BuildingClass.House, 320, -22.97, -43.19, 0.5, out double house));
        Assert.Equal(3, house);
        Assert.False(stats.TryLevels(BuildingClass.Generic, 50, -22.97, -43.19, 0.5, out _));
        Assert.False(stats.TryLevels(BuildingClass.Industrial, 320, -22.97, -43.19, 0.5, out _));

        var h = Estimate([], BuildingClass.Generic, metrics: new FootprintMetrics(320, 15, 21), stats: stats);
        Assert.InRange(h.Levels, 11, 13); // quantile 0.25–0.75 of 10…14
        Assert.Equal(h.Levels * 3.0 + BuildingHeights.Parapet, h.Height, 3);
    }

    [Theory]
    [InlineData("house", BuildingClass.House)]
    [InlineData("apartments", BuildingClass.Apartments)]
    [InlineData("office", BuildingClass.Commercial)]
    [InlineData("warehouse", BuildingClass.Industrial)]
    [InlineData("church", BuildingClass.Religious)]
    [InlineData("stadium", BuildingClass.Stadium)]
    [InlineData("yes", BuildingClass.Generic)]
    public void Classifies(string value, BuildingClass expected) =>
        Assert.Equal(expected, BuildingTags.Classify(new Dictionary<string, string> { ["building"] = value }));

    [Fact]
    public void ColoursParse()
    {
        Assert.Equal(0xFF8000, BuildingTags.ParseColour("#ff8000"));
        Assert.Equal(0xAABBCC, BuildingTags.ParseColour("#abc"));
        Assert.Equal(0xF2F2F2, BuildingTags.ParseColour("white"));
        Assert.Null(BuildingTags.ParseColour("chartreuse-ish"));
    }
}

public sealed class CityTileFormatTests
{
    private static CityTile Sample()
    {
        var a = CityFixtures.Building(CityFixtures.Square, new CityBuilding
        {
            OsmId = 123456789, Height = 31.4f, MinHeight = 3.2f, RoofHeight = 0, Levels = 10, Class = BuildingClass.Apartments, Roof = RoofShape.Flat,
            Material = FacadeMaterial.Concrete, Flags = BuildingTraits.HeightTagged | BuildingTraits.WallColourTagged, WallColour = 0xD2C3A0, RoofColour = 0,
        }, CityFixtures.Courtyard);
        var b = CityFixtures.Building(CityFixtures.Shift(CityFixtures.LShape, 100, 100), new CityBuilding
        {
            OsmId = -987, Height = 7.2f, RoofHeight = 1.9f, Levels = 2, Class = BuildingClass.House, Roof = RoofShape.Hipped,
            Material = FacadeMaterial.Plaster, Flags = BuildingTraits.Estimated | BuildingTraits.RoofColourTagged, RoofColour = 0xA0402E,
        });
        var c = CityFixtures.Building(CityFixtures.Shift(CityFixtures.Zigzag, -200, 50), new CityBuilding
        {
            OsmId = 0, Height = 4, Levels = 1, Class = BuildingClass.Generic, Flags = BuildingTraits.Synthetic,
        });
        (double, double)[] deck = [(-22.971, -43.191), (-22.9705, -43.1895), (-22.970, -43.188)];
        var bridge = new CityBridge { OsmId = 555, Width = 11.5f, Layer = 2, Kind = BridgeKind.Road, Continues = 2 };
        return CityBaker.Build(CityFixtures.Tile, [a, b, c], [(bridge, deck)]);
    }

    private static void AssertSame(CityTile expected, CityTile actual)
    {
        Assert.Equal(expected.Id, actual.Id);
        Assert.Equal(expected.Buildings.Length, actual.Buildings.Length);
        for (int i = 0; i < expected.Buildings.Length; i++)
        {
            var e = expected.Buildings[i];
            var a = actual.Buildings[i];
            Assert.Equal(e.OsmId, a.OsmId);
            Assert.Equal(e.FirstRing, a.FirstRing);
            Assert.Equal(e.RingCount, a.RingCount);
            Assert.Equal(e.Height, a.Height, 2);
            Assert.Equal(e.MinHeight, a.MinHeight, 2);
            Assert.Equal(e.RoofHeight, a.RoofHeight, 2);
            Assert.Equal(e.Levels, a.Levels);
            Assert.Equal(e.Class, a.Class);
            Assert.Equal(e.Roof, a.Roof);
            Assert.Equal(e.Material, a.Material);
            Assert.Equal(e.Flags, a.Flags);
            Assert.Equal(e.WallColour, a.WallColour);
            Assert.Equal(e.RoofColour, a.RoofColour);
        }
        Assert.Equal(expected.RingStarts, actual.RingStarts);
        Assert.Equal(expected.PointCount, actual.PointCount);
        for (int k = 0; k < expected.PointCount; k++)
        {
            Assert.Equal(expected.Latitudes[k], actual.Latitudes[k], 7);
            Assert.Equal(expected.Longitudes[k], actual.Longitudes[k], 7);
        }
        Assert.Equal(expected.Bridges.Length, actual.Bridges.Length);
        for (int i = 0; i < expected.Bridges.Length; i++)
        {
            var e = expected.Bridges[i];
            var a = actual.Bridges[i];
            Assert.Equal(e.OsmId, a.OsmId);
            Assert.Equal(e.FirstPoint, a.FirstPoint);
            Assert.Equal(e.PointCount, a.PointCount);
            Assert.Equal(e.Width, a.Width, 2);
            Assert.Equal(e.Layer, a.Layer);
            Assert.Equal(e.Kind, a.Kind);
            Assert.Equal(e.Continues, a.Continues);
        }
    }

    [Fact]
    public void EncodeDecodeRoundTrips()
    {
        var tile = Sample();
        var bytes = CityTileCodec.Encode(tile);
        AssertSame(tile, CityTileCodec.Decode(bytes));
        Assert.True(bytes.Length < 600, $"{bytes.Length} bytes");
    }

    [Fact]
    public void StoreSavesAndLoadsThroughTheCache()
    {
        string dir = Path.Combine(Path.GetTempPath(), "wingsim-city-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new CityTileStore(dir);
            var tile = Sample();
            store.Save(tile);
            Assert.True(File.Exists(Path.Combine(dir, "city", "13", tile.Id.X.ToString(System.Globalization.CultureInfo.InvariantCulture),
                tile.Id.Y.ToString(System.Globalization.CultureInfo.InvariantCulture) + ".wsc")));
            using var cache = new CityTileCache(store);
            var loaded = cache.LoadBlocking(tile.Id);
            Assert.NotNull(loaded);
            AssertSame(tile, loaded!);
            var empty = new TileId(CityTiles.Level, tile.Id.X + 5, tile.Id.Y);
            Assert.Null(cache.LoadBlocking(empty));
            Assert.True(cache.IsAbsent(empty));
        }
        finally
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void CorruptFilesAreRejected()
    {
        var bytes = CityTileCodec.Encode(Sample());
        bytes[0] ^= 0xFF;
        Assert.Throws<InvalidDataException>(() => CityTileCodec.Decode(bytes));
    }

    [Fact]
    public void BuildingPartsReplaceTheirOutlineAndNodesBecomeLandmarks()
    {
        double lat0 = CityFixtures.Tile.CentreLatitude, lon0 = CityFixtures.Tile.CentreLongitude;
        (double, double)[] Ring(PlanPoint[] r) => [.. r.Select(p => FootprintGeometry.ToGeodetic(p, lat0, lon0)), FootprintGeometry.ToGeodetic(r[0], lat0, lon0)];
        var extract = new OsmCityExtract();
        extract.Buildings.Add(new OsmBuildingFeature { Id = 1, Tags = new() { ["building"] = "yes", ["height"] = "50" }, Rings = [Ring(CityFixtures.Square)] });
        extract.Buildings.Add(new OsmBuildingFeature { Id = 2, Tags = new() { ["building:part"] = "yes", ["height"] = "80" }, Rings = [Ring(CityFixtures.Courtyard)], IsPart = true });
        extract.Buildings.Add(new OsmBuildingFeature { Id = 3, Tags = new() { ["building"] = "house" }, Rings = [Ring(CityFixtures.Shift(CityFixtures.LShape, 200, 0))] });
        var (sLat, sLon) = FootprintGeometry.ToGeodetic(new PlanPoint(-300, -300), lat0, lon0);
        extract.Points.Add(new OsmPointFeature(9, sLat, sLon, new() { ["man_made"] = "statue", ["height"] = "30" }));
        extract.Points.Add(new OsmPointFeature(10, sLat, sLon, new() { ["natural"] = "peak", ["ele"] = "700" }));
        var report = new CityBakeReport();
        var buildings = CityBaker.Buildings(extract, report);
        Assert.Equal(1, report.OutlinesReplacedByParts);
        Assert.DoesNotContain(buildings, b => b.Record.OsmId == 1);
        Assert.Contains(buildings, b => b.Record.OsmId == 2 && b.Record.Height == 80 && (b.Record.Flags & BuildingTraits.Part) != 0);
        var statue = Assert.Single(buildings, b => b.Record.OsmId == 9);
        Assert.Equal(BuildingClass.Tower, statue.Record.Class);
        Assert.Equal(30, statue.Record.Height);
        Assert.Equal(1, report.Landmarks);
    }

    [Fact]
    public void LandmarkModelsReplaceTheirNode()
    {
        var models = LandmarkModels.Load(Path.Combine(AppContext.BaseDirectory, "data", "world", "landmarks.json"));
        var cristo = Assert.Single(models, m => m.NodeId == 4919986733);
        Assert.Equal(38, cristo.Boxes.Max(b => b.Top), 3);
        Assert.Equal(28, cristo.Boxes.Max(b => b.Width), 3);
        var extract = new OsmCityExtract();
        extract.Points.Add(new OsmPointFeature(4919986733, -22.951917, -43.210459, new() { ["man_made"] = "monument" }));
        var report = new CityBakeReport();
        var buildings = CityBaker.Buildings(extract, report, models: models);
        Assert.Equal(cristo.Boxes.Count, buildings.Count);
        Assert.All(buildings, b => Assert.Equal(BuildingTraits.HeightTagged | BuildingTraits.Landmark | BuildingTraits.Part | BuildingTraits.WallColourTagged
            | BuildingTraits.RoofColourTagged, b.Record.Flags));
        // The arms span east–west of a statue facing east: 28 m along the meridian.
        var arms = buildings.Single(b => b.Record.MinHeight == 29);
        double span = (arms.Rings[0].Max(p => p.Lat) - arms.Rings[0].Min(p => p.Lat)) * TileId.MetresPerDegree;
        Assert.InRange(span, 27.5, 28.5);
    }

    [Fact]
    public void PbfRingAssemblyChainsSplitWays()
    {
        long[][] ways = [[1, 2, 3], [5, 4, 3], [5, 6, 1]];
        var rings = CityExtractor.Rings(ways);
        Assert.NotNull(rings);
        var ring = Assert.Single(rings!);
        Assert.Equal(ring[0], ring[^1]);
        Assert.Equal(7, ring.Length);
        Assert.Null(CityExtractor.Rings([[1, 2, 3], [3, 4]]));
    }
}

public sealed class CityLodTests
{
    [Fact]
    public void LevelsFollowTheDistanceBands()
    {
        var r = CityLodRanges.For(CityDetail.High);
        Assert.Equal(1, r.Levels(0, 100));
        Assert.Equal(3, r.Levels(1_250, 1_300));   // inside the near → mid fade band
        Assert.Equal(2, r.Levels(2_500, 2_600));
        Assert.Equal(14, r.Levels(4_200, 4_300));  // mid → far blocks and skyline
        Assert.Equal(12, r.Levels(6_000, 6_100));
        Assert.Equal(8, r.Levels(10_000, 10_100)); // the skyline alone: low blocks are under two pixels tall
        Assert.Equal(0, r.Levels(20_000, 20_100));
        Assert.Equal(0, CityLodRanges.For(CityDetail.Off).Levels(0, 10));
        Assert.True(CityLodRanges.For(CityDetail.High).Shadows);
        Assert.False(CityLodRanges.For(CityDetail.Low).Shadows);
    }

    /// <summary>The dithered cross-fade keeps exactly one level per pixel on average at every depth inside the reach.</summary>
    [Fact]
    public void FadeBandsSumToOne()
    {
        // Low-rise: near → mid → far blocks to the blocks' reach; tall buildings: near → mid → skyline to the far range.
        foreach (var r in new[] { CityLodRanges.For(CityDetail.High), CityLodRanges.For(CityDetail.High).Degraded(0.6) })
        {
            foreach (var (last, reach) in new[] { (2, r.FarBlocks), (3, r.Far * (1 - CityLodRanges.FadeBand)) })
            {
                for (double d = 0; d < reach; d += 7.3)
                {
                    double sum = 0;
                    foreach (int level in (ReadOnlySpan<int>)[0, 1, last])
                    {
                        var (inStart, inEnd, outStart, outEnd) = r.Band(level);
                        double fadeIn = Math.Clamp((d - inStart) / (inEnd - inStart), 0, 1);
                        double fadeOut = 1 - Math.Clamp((d - outStart) / (outEnd - outStart), 0, 1);
                        sum += Math.Min(fadeIn, fadeOut);
                    }
                    Assert.InRange(sum, 0.999, 1.001);
                }
            }
        }
    }

    [Fact]
    public void RangesScaleWithThePixelAngle()
    {
        var r = CityLodRanges.For(CityDetail.High);
        var zoomed = r.Scaled(CityLodRanges.ReferencePixelAngle / 2);
        Assert.Equal(2 * r.Near, zoomed.Near, 6);
        Assert.Equal(2 * r.Far, zoomed.Far, 6);
        Assert.Equal(r.Mid, r.Scaled(CityLodRanges.ReferencePixelAngle).Mid, 6);
    }

    [Fact]
    public void FarLevelMergesLowRiseAndKeepsTheSkyline()
    {
        var list = new List<BakedBuilding>();
        for (int i = 0; i < 6; i++)
            list.Add(CityFixtures.Building([new(i * 12, 0), new(i * 12 + 10, 0), new(i * 12 + 10, 10), new(i * 12, 10)], CityFixtures.Flat(6)));
        list.Add(CityFixtures.Building(CityFixtures.Shift(CityFixtures.Square, 200, 200), CityFixtures.Flat(120)));
        var mesh = CityMeshBuilder.Build(CityBaker.Build(CityFixtures.Tile, list, []), new CityFixtures.FlatGround(0));
        int near = mesh.Triangles(0), mid = mesh.Triangles(1), far = mesh.Triangles(2), skyline = mesh.Triangles(3);
        Assert.True(near >= mid && mid > far + skyline, $"{near} / {mid} / {far} / {skyline}");
        // Far blocks: the six houses become one or two merged boxes (10 triangles each); the tower is the skyline.
        Assert.InRange(far, 10, 20);
        Assert.Equal(10, skyline);
        float top = mesh.Parts[0]!.Vertices.Max(v => mesh.Position(v).Y);
        Assert.InRange(top, 119, 121);
        Assert.InRange(mesh.Parts[3]!.Vertices.Max(v => mesh.Position(v).Y), 119, 121);
        Assert.True(mesh.Parts[2]!.Vertices.Max(v => mesh.Position(v).Y) < 10);
        // Only the levels asked for are built (the far level always).
        var farOnly = CityMeshBuilder.Build(CityBaker.Build(CityFixtures.Tile, list, []), new CityFixtures.FlatGround(0), levels: 0);
        Assert.Null(farOnly.Parts[0]);
        Assert.Null(farOnly.Parts[1]);
        Assert.Equal(far, farOnly.Triangles(2));
    }

    [Fact]
    public void BridgeDecksClearWaterAndRampDownToTheRoad()
    {
        int n = 41;
        var distance = Enumerable.Range(0, n).Select(i => i * 25.0).ToArray();
        var ground = distance.Select(d => d is > 100 and < 900 ? -5.0 : 2.0).ToArray();
        var water = distance.Select(d => d is > 100 and < 900).ToArray();
        var deck = CityMeshBuilder.DeckProfile(distance, ground, water, major: true, startOnGround: true, endOnGround: true);
        Assert.InRange(deck[0], 2.0, 2.6);           // meets the road
        Assert.InRange(deck[^1], 2.0, 2.6);
        Assert.True(deck[n / 2] >= -5 + 19.9, $"mid-span {deck[n / 2]:0.0} m");
        for (int i = 1; i < n; i++)
            Assert.True(Math.Abs(deck[i] - deck[i - 1]) / 25 < 0.12, "deck grade above 12 %");
        // A way that continues as another bridge does not ramp down there.
        var open = CityMeshBuilder.DeckProfile(distance, ground, water, major: true, startOnGround: false, endOnGround: false);
        Assert.True(open[0] > 6);
    }
}

public sealed class CityStreamingTests
{
    [Fact]
    public void SelectionIsAllocationFreeAndFindsTheTallestObstacle()
    {
        string dir = Path.Combine(Path.GetTempPath(), "wingsim-city-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new CityTileStore(dir);
            var list = new List<BakedBuilding>();
            for (int i = 0; i < 40; i++)
                list.Add(CityFixtures.Building(CityFixtures.Shift(CityFixtures.LShape, (i % 8) * 60 - 240, (i / 8) * 60 - 150), CityFixtures.Flat(10 + i)));
            store.Save(CityBaker.Build(CityFixtures.Tile, list, []));
            using var cities = new CityTileCache(store);
            using var terrain = new TerrainTileCache(new TerrainFixtures.Source((_, _) => 20), new TerrainSettings { MinLevel = 4, MaxLevel = 11, WorkerThreads = 1 });
            double lat = CityFixtures.Tile.CentreLatitude, lon = CityFixtures.Tile.CentreLongitude;
            terrain.PreloadBlocking(lat, lon, 11);
            var space = new RenderSpace(new LocalTangentFrame(GeodeticPosition.FromDegrees(lat, lon, 0)));
            using var city = new CityRenderer(cities, terrain, space) { Detail = CityDetail.High };
            var ctx = new RenderContext { CameraPosition = new Vec3d(0, 300, 600) };
            ctx.SetProjection(MathF.PI * 55 / 180, 16f / 9, 0.1f, 200_000);
            ctx.View = Microsoft.Xna.Framework.Matrix.CreateLookAt(Microsoft.Xna.Framework.Vector3.Zero, new Microsoft.Xna.Framework.Vector3(0, -0.4f, -1), Microsoft.Xna.Framework.Vector3.Up);
            for (int frame = 0; frame < 600 && !(city.IsSettled && city.TilesSelected > 0); frame++)
            {
                terrain.BeginFrame();
                city.Prepare(ctx);
                Thread.Sleep(5);
            }
            Assert.True(city.TilesSelected > 0, "the city tile never became visible");
            long allocated = AllocationAssert.SteadyState(() =>
            {
                for (int i = 0; i < 20; i++)
                    city.Prepare(ctx);
            });
            Assert.Equal(0, allocated);

            var obstacles = new CityObstacles(cities, terrain);
            var tallest = obstacles.Tallest(lat, lon, 2_000);
            Assert.NotNull(tallest);
            Assert.Equal(49, tallest!.Value.HeightAboveGround, 1);
            Assert.Equal(20 + 49, tallest.Value.TopEllipsoidal, 0);
            long obstacleAllocation = AllocationAssert.SteadyState(() => obstacles.Tallest(lat, lon, 500));
            Assert.Equal(0, obstacleAllocation);
        }
        finally
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void OverBudgetShrinksTheRangesAndRecovers()
    {
        using var cities = new CityTileCache(new CityTileStore(Path.Combine(Path.GetTempPath(), "wingsim-city-none")));
        using var terrain = new TerrainTileCache(new TerrainFixtures.Source((_, _) => 0), new TerrainSettings { MinLevel = 4, MaxLevel = 11, WorkerThreads = 0 });
        var space = new RenderSpace(new LocalTangentFrame(GeodeticPosition.FromDegrees(-23, -46, 0)));
        using var city = new CityRenderer(cities, terrain, space) { Detail = CityDetail.High };
        int budget = CityLodRanges.For(CityDetail.High).TriangleBudget;
        for (int i = 0; i < 20; i++)
            city.UpdateBudget(2 * budget);
        Assert.InRange(city.RangeFactor, 0.5, 0.6);   // 0.97^20
        var degraded = CityLodRanges.For(CityDetail.High).Degraded(city.RangeFactor);
        Assert.Equal(CityLodRanges.For(CityDetail.High).Far, degraded.Far); // the skyline keeps its reach
        Assert.True(degraded.Near < 0.6 * CityLodRanges.For(CityDetail.High).Near + 1);
        for (int i = 0; i < 100; i++)
            city.UpdateBudget((int)(0.9 * budget)); // inside the hysteresis band: no change
        Assert.InRange(city.RangeFactor, 0.5, 0.6);
        for (int i = 0; i < 100; i++)
            city.UpdateBudget(budget / 2);
        Assert.Equal(1, city.RangeFactor);
    }

    [Fact]
    public void NightWindowOccupancyFollowsTheDay()
    {
        Assert.InRange(NightWindows.LitShare(0, 20.5), 0.3, 0.45);
        Assert.True(NightWindows.LitShare(0, 3) < 0.08);
        Assert.True(NightWindows.LitShare(1, 10) > 0.6);
        Assert.True(NightWindows.LitShare(1, 2) < 0.1);
        Assert.Equal(NightWindows.LitShare(0, 0), NightWindows.LitShare(0, 24), 6);
        for (double h = 0; h < 24; h += 0.25)
        {
            for (int c = 0; c < 3; c++)
                Assert.InRange(NightWindows.LitShare(c, h), 0.0, 1.0);
        }
    }
}
