using System.Buffers.Binary;
using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;
using WingSim.Engine.Graphics.Terrain;
using WingSim.Physics.Contact;
using WingSim.World;
using WingSim.World.Airports;
using WingSim.World.Terrain;
using WingSim.World.Terrain.Sources;

namespace WingSim.Tests;

/// <summary>Synthetic terrain for the tests: tiles filled from an analytic height field.</summary>
internal static class TerrainFixtures
{
    /// <summary>Rolling hills (≈ 300 m relief, 5–20 km wavelengths) around 700 m.</summary>
    public static double Hills(double latDeg, double lonDeg) =>
        700 + 180 * Math.Sin(latDeg * 37.0) * Math.Cos(lonDeg * 29.0) + 90 * Math.Sin(latDeg * 113.0 + lonDeg * 71.0);

    public static TerrainTile Tile(TileId id, Func<double, double, double> height, Func<double, double, double>? water = null)
    {
        var heights = TerrainTile.RentArray();
        float[]? depth = water is null ? null : TerrainTile.RentArray();
        for (int j = -1; j <= TerrainGrid.Samples; j++)
        {
            for (int i = -1; i <= TerrainGrid.Samples; i++)
            {
                double lat = id.SampleLatitude(j), lon = id.SampleLongitude(i);
                heights[TerrainGrid.Index(i, j)] = (float)height(lat, lon);
                if (depth is not null)
                    depth[TerrainGrid.Index(i, j)] = (float)Math.Max(0, water!(lat, lon));
            }
        }
        return new TerrainTile(id, heights, depth, TerrainSources.Copernicus30 | TerrainSources.Geoid);
    }

    /// <summary>A tile source over an analytic field, with optional holes and a load counter.</summary>
    public sealed class Source(Func<double, double, double> height, int maxLevelWithData = TileId.MaxLevel) : ITerrainTileSource
    {
        public int Loads;
        public TerrainTile? Load(TileId id, CancellationToken cancellation)
        {
            Interlocked.Increment(ref Loads);
            return id.Level <= maxLevelWithData ? Tile(id, height) : null;
        }
    }
}

public class TileAddressingTests
{
    [Fact]
    public void LevelZeroIsTwoHemispheresAndLevelsHalveTheSpan()
    {
        Assert.Equal(2, TileId.Columns(0));
        Assert.Equal(1, TileId.Rows(0));
        Assert.Equal(180.0, TileId.SpanDegrees(0));
        Assert.Equal(4096, TileId.Columns(11));
        Assert.Equal(2048, TileId.Rows(11));
        // Level 11 samples at 1.24″ ≈ 38 m, the resolution of Copernicus GLO-30.
        Assert.Equal(1.2359619140625, TileId.SpacingDegrees(11) * 3600, 12);
        Assert.InRange(TileId.SpacingMetres(11), 38.0, 38.4);
    }

    [Theory]
    [InlineData(-23.434059, -46.482548)]
    [InlineData(89.9999, 179.9999)]
    [InlineData(-90, -180)]
    [InlineData(0, 0)]
    [InlineData(51.4775, -0.4614)]
    public void APointLiesInItsTileAndInEveryAncestor(double lat, double lon)
    {
        for (int level = 0; level <= 14; level++)
        {
            var id = TileId.FromDegrees(level, lat, lon);
            Assert.True(id.IsValid);
            Assert.True(id.Contains(lat, lon), $"{id} does not contain ({lat}, {lon})");
            if (level > 0)
            {
                Assert.Equal(TileId.FromDegrees(level - 1, lat, lon), id.Parent);
                Assert.Contains(id, new[] { id.Parent.Child(0, 0), id.Parent.Child(1, 0), id.Parent.Child(0, 1), id.Parent.Child(1, 1) });
            }
            var (c, r) = id.SampleCoordinates(lat, lon);
            Assert.InRange(c, 0, TerrainGrid.Cells);
            Assert.InRange(r, 0, TerrainGrid.Cells);
        }
    }

    [Fact]
    public void BoundsNeighboursAndSamplesAreConsistent()
    {
        var id = new TileId(11, 1519, 1290);
        Assert.Equal(id.West + id.Span, id.East, 12);
        Assert.Equal(id.North - id.Span, id.South, 12);
        Assert.Equal(id.North, id.SampleLatitude(0), 12);
        Assert.Equal(id.South, id.SampleLatitude(TerrainGrid.Cells), 12);
        Assert.Equal(id.East, id.SampleLongitude(TerrainGrid.Cells), 12);
        // The east edge of a tile is the west edge of its neighbour: shared samples.
        var east = id with { X = id.X + 1 };
        Assert.Equal(id.SampleLongitude(TerrainGrid.Cells), east.SampleLongitude(0), 12);
        // Children split the parent exactly.
        var child = id.Child(1, 1);
        Assert.Equal(id.CentreLongitude, child.West, 12);
        Assert.Equal(id.CentreLatitude, child.North, 12);
        Assert.Equal(new TileId(9, 1519 >> 2, 1290 >> 2), id.AncestorAt(9));
        Assert.Equal(3, child.QuadrantInParent);
        Assert.Equal(id, TileId.Parse(id.ToString()));
        Assert.Equal(TerrainGrid.Stride * TerrainGrid.Stride, TerrainGrid.SampleCount);
        Assert.Equal(0, TerrainGrid.Index(-1, -1));
    }

    [Fact]
    public void PatchLayoutIndexesNodesInMortonOrder()
    {
        for (int n = 0; n < TerrainPatchLayout.NodeCount; n++)
        {
            var (u, v) = TerrainPatchLayout.NodeCoordinates(n);
            Assert.Equal(n, TerrainPatchLayout.NodeIndex(u, v));
        }
        // The four children of a coarse node are consecutive (a quad subtree is one index range).
        Assert.Equal(4, TerrainPatchLayout.NodeIndex(2, 0));
        var indices = TerrainPatchLayout.BuildIndices();
        Assert.Equal(TerrainPatchLayout.IndexCount, indices.Length);
        Assert.All(indices, i => Assert.InRange(i, 0, TerrainPatchLayout.VertexCount - 1));
    }
}

public class TerrainTileFormatTests
{
    [Fact]
    public void TilesRoundTripWithinTheQuantisationStepWithTheirWaterLayer()
    {
        var id = new TileId(11, 1520, 1291);
        var tile = TerrainFixtures.Tile(id, TerrainFixtures.Hills, (lat, lon) => (lat + 23.5) * 3000);
        var file = TerrainTileCodec.Encode(tile);
        var decoded = TerrainTileCodec.Decode(file);
        Assert.Equal(id, decoded.Id);
        Assert.NotNull(decoded.WaterDepth);
        double step = TerrainTileCodec.HeightStep(11);
        for (int k = 0; k < TerrainGrid.SampleCount; k++)
        {
            Assert.InRange(Math.Abs(decoded.Heights[k] - tile.Heights[k]), 0, step * 0.5 + 1e-3);
            Assert.InRange(Math.Abs(decoded.WaterDepth![k] - tile.WaterDepth![k]), 0, TerrainTileCodec.WaterDepthStep * 0.5 + 1e-3);
        }
        // Hilly 38 m terrain stores in well under its 268 KB of floats.
        Assert.True(file.Length < 160_000, $"{file.Length} bytes");
    }

    [Fact]
    public void NeighboursDecodeIdenticalSharedEdges()
    {
        // Quantisation is on a per-level lattice, not per tile: the shared column is bit-identical.
        var a = new TileId(10, 760, 645);
        var b = a with { X = a.X + 1 };
        var ta = TerrainTileCodec.Decode(TerrainTileCodec.Encode(TerrainFixtures.Tile(a, (lat, lon) => TerrainFixtures.Hills(lat, lon) + (lon < a.CentreLongitude ? 900 : 0))));
        var tb = TerrainTileCodec.Decode(TerrainTileCodec.Encode(TerrainFixtures.Tile(b, TerrainFixtures.Hills)));
        for (int j = 0; j <= TerrainGrid.Cells; j++)
            Assert.Equal(ta.Height(TerrainGrid.Cells, j), tb.Height(0, j));
    }

    [Fact]
    public void ForeignOrNewerFilesAreRejected()
    {
        var file = TerrainTileCodec.Encode(TerrainFixtures.Tile(new TileId(4, 11, 10), (_, _) => 10));
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(4), 99);
        Assert.Throws<InvalidDataException>(() => TerrainTileCodec.Decode(file));
        Assert.Throws<InvalidDataException>(() => TerrainTileCodec.Decode(new byte[100]));
    }
}

public class GeoTiffReaderTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("wingsim-tiff").FullName;

    public void Dispose()
    {
        Directory.Delete(_dir, true);
        GC.SuppressFinalize(this);
    }

    [Fact]
    public void ReadsDeflateFloatingPointPredictorTilesWithPixelIsPoint()
    {
        const int w = 40, h = 24;
        var values = new float[w * h];
        for (int k = 0; k < values.Length; k++)
            values[k] = (float)(Math.Sin(k * 0.37) * 1234.5 - 17.25);
        string path = Path.Combine(_dir, "f.tif");
        TestGeoTiff.WriteFloatTiled(path, w, h, values, -47, -23, 1.0 / 3600, pixelIsPoint: true, predictor: true);
        var file = TiffFile.Open(new LocalFileRangeReader(path), CancellationToken.None);
        var raster = new GeoRaster(file, 0, new RasterBlockCache(1 << 20));
        Assert.True(file.PixelIsPoint);
        // PixelIsPoint: pixel (0, 0) is centred on the tiepoint, the tile's corner (Copernicus convention).
        Assert.Equal(-47.0, raster.FirstCentreLon, 12);
        Assert.Equal(-23.0, raster.FirstCentreLat, 12);
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
                Assert.Equal(values[y * w + x], raster.GetPixel(x, y, CancellationToken.None));
        }
    }

    [Fact]
    public void ReadsLzwHorizontalPredictorInt16StripsWithPixelIsArea()
    {
        const int w = 300, h = 7;
        var values = new short[w * h];
        for (int k = 0; k < values.Length; k++)
            values[k] = (short)((k * 7919) % 6000 - 3000);
        string path = Path.Combine(_dir, "i.tif");
        TestGeoTiff.WriteInt16Strips(path, w, h, values, -180, 90, 1.0 / 60, pixelIsPoint: false);
        var raster = new GeoRaster(TiffFile.Open(new LocalFileRangeReader(path), CancellationToken.None), 0, new RasterBlockCache(1 << 20));
        // PixelIsArea: the tiepoint is the corner, so the first centre is half a pixel inside (ETOPO convention).
        Assert.Equal(-180 + 0.5 / 60, raster.FirstCentreLon, 12);
        Assert.Equal(90 - 0.5 / 60, raster.FirstCentreLat, 12);
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
                Assert.Equal(values[y * w + x], raster.GetPixel(x, y, CancellationToken.None));
        }
    }

    [Fact]
    public void BilinearSamplingCrossesFileBoundaries()
    {
        // Two 1° "tiles" of a linear field: interpolation across the seam must stay exact.
        var grid = new LocalGeoGrid(1.0 / 8, 90.0);
        for (int t = 0; t < 2; t++)
        {
            const int n = 8;
            var v = new float[n * n];
            for (int y = 0; y < n; y++)
            {
                for (int x = 0; x < n; x++)
                    v[y * n + x] = (float)(100 * (t + x / 8.0) + 10 * (y / 8.0));
            }
            string path = Path.Combine(_dir, $"t{t}.tif");
            TestGeoTiff.WriteFloatTiled(path, n, n, v, t, 90 - 1.0 / 16 * 0, 1.0 / 8, pixelIsPoint: true, predictor: false, tileSize: 8);
            grid.Add(path);
        }
        double value = grid.Sample(90 - 3.3 / 8, 0.95, 0, out _, CancellationToken.None); // between the files
        Assert.Equal(100 * 0.95 + 10 * (3.3 / 8), value, 3);
    }
}

public class GeoidTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("wingsim-geoid").FullName;

    public void Dispose()
    {
        Directory.Delete(_dir, true);
        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// EGM2008 nodes from ETOPO 2022's 60″ geoid grid (NOAA, public domain; derived from NGA's EGM2008), the
    /// four around each point (row, column of the global grid; values NW, NE, SW, SE), extracted with
    /// <c>worldgen geoid-patch</c>, and the undulation GeographicLib's GeoidEval gives there (egm2008-1,
    /// cubic; geographiclib.sourceforge.io/cgi-bin/GeoidEval, 2026-10-10).
    /// </summary>
    private static readonly (double Lat, double Lon, int Row, int Col, float Nw, float Ne, float Sw, float Se, double Reference)[] Points =
    [
        (-23.4356, -46.4731, 6805, 8011, -3.1358125f, -3.1356966f, -3.160193f, -3.159f, -3.1518),         // São Paulo/Guarulhos
        (27.9881, 86.925, 3720, 16015, -28.442152f, -28.382574f, -28.609142f, -28.55464f, -28.4939),       // Everest
        (4.7, 78.8, 5117, 15527, -106.90261f, -106.89433f, -106.904755f, -106.89705f, -106.8991),          // Indian Ocean low
        (-4.0, 145.0, 5639, 19499, 75.458176f, 75.49384f, 75.3844f, 75.42363f, 75.4533),                   // New Guinea high
        (64.13, -21.94, 1551, 9483, 66.47875f, 66.48803f, 66.47352f, 66.48121f, 66.4750),                  // Reykjavík
        (40.6413, -73.7781, 2961, 6372, -32.837326f, -32.834846f, -32.90933f, -32.903538f, -32.8378),     // New York JFK
        (-33.9, 151.2, 7433, 19871, 22.279327f, 22.266325f, 22.218344f, 22.203667f, 22.2513),              // Sydney
        (51.47, -0.4543, 2311, 10772, 46.459873f, 46.44159f, 46.429405f, 46.41107f, 46.4451),              // London Heathrow
        (-32.653, -70.011, 7358, 6598, 34.48155f, 34.41605f, 34.33333f, 34.269703f, 34.3217),              // Aconcagua
        (0.0, 0.0, 5399, 10799, 17.22664f, 17.224089f, 17.225601f, 17.22324f, 17.2260),                    // Gulf of Guinea
    ];

    [Fact]
    public void UndulationMatchesGeographiclibEgm2008WithinThreeCentimetres()
    {
        // The 60″ lattice: PixelIsPoint centres at −179.99167° + col/60, 89.99167° − row/60.
        const double spacing = 1.0 / 60, firstLon = -180 + 0.5 / 60, firstLat = 90 - 0.5 / 60;
        var grid = new LocalGeoGrid(spacing, firstLat);
        foreach (var p in Points)
        {
            string path = Path.Combine(_dir, $"{p.Row}_{p.Col}.tif");
            TestGeoTiff.WriteFloatTiled(path, 2, 2, [p.Nw, p.Ne, p.Sw, p.Se], firstLon + p.Col * spacing, firstLat - p.Row * spacing, spacing,
                pixelIsPoint: true, predictor: true, tileSize: 16);
            grid.Add(path);
        }
        var geoid = new GridGeoid(grid);
        foreach (var p in Points)
        {
            double n = geoid.Undulation(p.Lat, p.Lon, CancellationToken.None);
            Assert.True(Math.Abs(n - p.Reference) < 0.03, $"({p.Lat}, {p.Lon}): N = {n:0.0000} m, GeoidEval {p.Reference} m");
        }
    }

    [Fact]
    public void EllipsoidalHeightIsOrthometricPlusUndulation()
    {
        // Copernicus/ETOPO heights are above EGM2008; WingSim's are above WGS-84: h = H + N. At Guarulhos the
        // geoid is 3.15 m below the ellipsoid, so the 745 m MSL runway is 741.9 m above the ellipsoid.
        var grid = new LocalGeoGrid(1.0 / 60, 90 - 0.5 / 60);
        var p = Points[0];
        string path = Path.Combine(_dir, "sbgr.tif");
        TestGeoTiff.WriteFloatTiled(path, 2, 2, [p.Nw, p.Ne, p.Sw, p.Se], -180 + 0.5 / 60 + p.Col / 60.0, 90 - 0.5 / 60 - p.Row / 60.0, 1.0 / 60,
            pixelIsPoint: true, predictor: true);
        grid.Add(path);
        double n = new GridGeoid(grid).Undulation(p.Lat, p.Lon, CancellationToken.None);
        Assert.Equal(745.0 - 3.15, 745.0 + n, 1);
    }
}

public class TerrainMeshConsistencyTests
{
    private static readonly TileId Child = new(11, 1519, 1290); // SBGR
    private static readonly TileId Parent = Child.Parent;

    /// <summary>Vertex (i, j) of a built mesh in ECEF, morphed by factor <paramref name="morph"/>.</summary>
    private static Vec3d Vertex(TerrainMeshData mesh, int index, double morph = 0)
    {
        var v = mesh.Vertices.AsSpan(index * TerrainMeshBuilder.VertexSize);
        var local = new Vec3d(
            BinaryPrimitives.ReadSingleLittleEndian(v) + morph * BinaryPrimitives.ReadSingleLittleEndian(v[12..]),
            BinaryPrimitives.ReadSingleLittleEndian(v[4..]) + morph * BinaryPrimitives.ReadSingleLittleEndian(v[16..]),
            BinaryPrimitives.ReadSingleLittleEndian(v[8..]) + morph * BinaryPrimitives.ReadSingleLittleEndian(v[20..]));
        return mesh.CentreEcef + mesh.EcefToLocal.Transposed() * local;
    }

    /// <summary>Where the vertical through (lat, lon) meets the drawn triangles of the cell, as an ellipsoidal height.</summary>
    private static double MeshHeight(TerrainMeshData mesh, int[] indices, double lat, double lon)
    {
        var (c, r) = Child.SampleCoordinates(lat, lon);
        int ci = (int)c, cj = (int)r;
        int node = TerrainPatchLayout.NodeIndex(ci / TerrainPatchLayout.NodeCells, cj / TerrainPatchLayout.NodeCells);
        int quadrant = (ci % TerrainPatchLayout.NodeCells) / TerrainPatchLayout.QuadrantCells + 2 * ((cj % TerrainPatchLayout.NodeCells) / TerrainPatchLayout.QuadrantCells);
        int start = TerrainPatchLayout.QuadrantStart(node, quadrant);
        double latRad = lat * MathUtil.DegToRad, lonRad = lon * MathUtil.DegToRad;
        var origin = Wgs84.GeodeticToEcef(new GeodeticPosition(latRad, lonRad, 0));
        var up = Wgs84.UpEcef(latRad, lonRad);
        for (int k = start; k < start + TerrainPatchLayout.QuadrantIndices; k += 3)
        {
            var a = Vertex(mesh, indices[k]);
            var b = Vertex(mesh, indices[k + 1]);
            var d = Vertex(mesh, indices[k + 2]);
            // Möller–Trumbore along the vertical.
            var e1 = b - a;
            var e2 = d - a;
            var pv = Vec3d.Cross(up, e2);
            double det = Vec3d.Dot(e1, pv);
            if (Math.Abs(det) < 1e-12)
                continue;
            var tv = origin - a;
            double u = Vec3d.Dot(tv, pv) / det;
            var qv = Vec3d.Cross(tv, e1);
            double w = Vec3d.Dot(up, qv) / det;
            if (u < -1e-9 || w < -1e-9 || u + w > 1 + 1e-9)
                continue;
            return Vec3d.Dot(e2, qv) / det;
        }
        throw new InvalidOperationException("No triangle under the point.");
    }

    [Fact]
    public void PhysicsHeightEqualsTheRenderedMesh()
    {
        var tile = TerrainFixtures.Tile(Child, TerrainFixtures.Hills);
        var parent = TerrainFixtures.Tile(Parent, TerrainFixtures.Hills);
        var mesh = TerrainMeshBuilder.Build(tile, parent);
        var indices = TerrainPatchLayout.BuildIndices();
        var random = new Random(7);
        double worst = 0;
        for (int k = 0; k < 400; k++)
        {
            double lat = Child.South + (0.001 + 0.998 * random.NextDouble()) * Child.Span;
            double lon = Child.West + (0.001 + 0.998 * random.NextDouble()) * Child.Span;
            double physics = tile.SampleSurface(lat, lon, out _, out _);
            double drawn = MeshHeight(mesh, indices, lat, lon);
            worst = Math.Max(worst, Math.Abs(physics - drawn));
        }
        // Float vertices relative to a 10 km tile: sub-centimetre.
        Assert.True(worst < 0.01, $"physics and mesh differ by {worst * 1000:0.0} mm");
    }

    [Fact]
    public void FullyMorphedVerticesLieOnTheParentSurface()
    {
        var tile = TerrainFixtures.Tile(Child, TerrainFixtures.Hills);
        var parent = TerrainFixtures.Tile(Parent, (lat, lon) => TerrainFixtures.Hills(lat, lon) + 25 * Math.Sin(lat * 400)); // parent ≠ child data
        var mesh = TerrainMeshBuilder.Build(tile, parent);
        double worst = 0;
        foreach (var (i, j) in new[] { (1, 1), (2, 1), (1, 2), (37, 101), (255, 3), (128, 255), (77, 78) })
        {
            var p = Wgs84.EcefToGeodetic(Vertex(mesh, TerrainPatchLayout.GridIndex(i, j), morph: 1));
            double expected = parent.SampleSurface(p.LatitudeDegrees, p.LongitudeDegrees, out _, out _);
            worst = Math.Max(worst, Math.Abs(p.Height - expected));
        }
        // At morph 1 a node is its parent: no pop when the selection switches level.
        Assert.True(worst < 0.01, $"morph target off the parent surface by {worst * 1000:0.0} mm");
    }

    [Fact]
    public void NodeBoundsContainEveryVertexAndFarSideNodesAreOccluded()
    {
        var mesh = TerrainMeshBuilder.Build(TerrainFixtures.Tile(Child, TerrainFixtures.Hills), TerrainFixtures.Tile(Parent, TerrainFixtures.Hills));
        for (int node = 0; node < TerrainPatchLayout.NodeCount; node++)
        {
            var (u, v) = TerrainPatchLayout.NodeCoordinates(node);
            var b = mesh.Nodes[node];
            for (int j = v * 32; j <= v * 32 + 32; j += 8)
            {
                for (int i = u * 32; i <= u * 32 + 32; i += 8)
                    Assert.True(Vec3d.Distance(Vertex(mesh, TerrainPatchLayout.GridIndex(i, j)), b.CentreEcef) <= b.Radius + 1e-3);
            }
        }
        var node0 = mesh.Nodes[0];
        var above = Wgs84.GeodeticToEcef(new GeodeticPosition(Child.CentreLatitude * MathUtil.DegToRad, Child.CentreLongitude * MathUtil.DegToRad, 3000));
        var antipode = -above;
        Assert.False(TerrainMeshBuilder.IsOccluded(node0.HorizonPoint, TerrainMeshBuilder.Scaled(above)));
        Assert.True(TerrainMeshBuilder.IsOccluded(node0.HorizonPoint, TerrainMeshBuilder.Scaled(antipode)));
    }

    [Fact]
    public void LodRangesKeepCdlodCrackFreeAtTheDefaultView()
    {
        var lod = new TerrainLod();
        lod.Update(Math.Atan(2 * Math.Tan(55 * Math.PI / 360) / 900)); // 55° over 900 px
        for (int level = 5; level <= 12; level++)
        {
            double diagonal = Math.Sqrt(2) * TerrainPatchLayout.NodeCells * TileId.SpacingMetres(level);
            Assert.True(lod.Range(level) + diagonal <= TerrainLod.MorphStart * lod.Range(level - 1),
                $"level {level}: range {lod.Range(level):0} m + node {diagonal:0} m reaches the coarser level's morph");
            Assert.Equal(0.0, lod.MorphFactor(level, TerrainLod.MorphStart * lod.Range(level) - 1));
            Assert.Equal(1.0, lod.MorphFactor(level, lod.Range(level)));
        }
        // From FL400 the 400 km horizon needs only level 4–5 cells (≈ 2.4–4.9 km).
        Assert.True(lod.Range(5) > 300_000);
    }
}

public class GlobalWorldTests
{
    private static readonly GeodeticPosition Reference = GeodeticPosition.FromDegrees(-23.434059, -46.482548, 0);
    private const double Field = 742;

    private static (AirportLayout Layout, LayoutAirportSurfaces Surfaces) Airport()
    {
        double heading = 74 * MathUtil.DegToRad;
        var runway = new Runway("07", Reference with { Height = Field }, heading, 3700, 45);
        var layout = AirportLayout.Synthesize(Reference, Field, runway);
        return (layout, new LayoutAirportSurfaces(layout));
    }

    private static Vec3d Ecef(double latDeg, double lonDeg, double height) =>
        Wgs84.GeodeticToEcef(GeodeticPosition.FromDegrees(latDeg, lonDeg, height));

    private static TerrainTileCache Cache(ITerrainTileSource source, int workers = 0, ITerrainFlattening? flattening = null) =>
        new(source, new TerrainSettings { MinLevel = 4, MaxLevel = 11, WorkerThreads = workers }, flattening);

    [Fact]
    public void FlatteningGradesTheAirportAndBlendsBackToTheRelief()
    {
        var (layout, surfaces) = Airport();
        var tile = TerrainFixtures.Tile(new TileId(11, 1519, 1290), TerrainFixtures.Hills);
        TerrainTileCache.ApplyFlattening(tile, surfaces);
        var frame = layout.Frame;
        double At(double east, double north)
        {
            var p = Wgs84.EcefToGeodetic(frame.LocalToEcef(new Vec3d(east, north, 0)));
            return tile.SampleSurface(p.LatitudeDegrees, p.LongitudeDegrees, out _, out _);
        }
        // On the runway centre line and beside it, inside the grounds: field elevation (up to the chord).
        double heading = 74 * MathUtil.DegToRad;
        for (double along = 0; along <= 3700; along += 370)
            Assert.Equal(Field, At(Math.Sin(heading) * along, Math.Cos(heading) * along), 1);
        // Far away (beyond grounds + blend): untouched.
        var far = Wgs84.EcefToGeodetic(frame.LocalToEcef(new Vec3d(0, -3500, 0)));
        Assert.Equal(TerrainFixtures.Hills(far.LatitudeDegrees, far.LongitudeDegrees),
            tile.SampleSurface(far.LatitudeDegrees, far.LongitudeDegrees, out _, out _), 0);
        Assert.True(surfaces.TryFlatten(far.Latitude, far.Longitude, 1234, out double unchanged) == false && unchanged == 1234);
    }

    [Fact]
    public void AirportSurfacesTakePrecedenceAndReportPavement()
    {
        var (layout, surfaces) = Airport();
        using var cache = Cache(new TerrainFixtures.Source(TerrainFixtures.Hills), flattening: surfaces);
        cache.PreloadBlocking(Reference.LatitudeDegrees, Reference.LongitudeDegrees, 11);
        var world = new GlobalWorld(cache, surfaces);
        double heading = 74 * MathUtil.DegToRad;
        var onRunway = Wgs84.EcefToGeodetic(layout.Frame.LocalToEcef(new Vec3d(Math.Sin(heading) * 500, Math.Cos(heading) * 500, 0)));
        var sample = world.Query(Wgs84.GeodeticToEcef(onRunway with { Height = Field + 2 }));
        Assert.Equal(SurfaceType.Asphalt, sample.Surface);
        Assert.Equal(Field, sample.GroundElevation, 6);
        Assert.Equal(2, sample.HeightAboveGround, 6);
        // Off the pavement, inside the grounds: graded grass at field elevation.
        var beside = Wgs84.EcefToGeodetic(layout.Frame.LocalToEcef(new Vec3d(Math.Sin(heading) * 500 + 80 * Math.Cos(heading), Math.Cos(heading) * 500 - 80 * Math.Sin(heading), 0)));
        var grass = world.Query(Wgs84.GeodeticToEcef(beside with { Height = Field + 2 }));
        Assert.Equal(SurfaceType.Grass, grass.Surface);
        Assert.Equal(Field, grass.GroundElevation, 1);
    }

    [Fact]
    public void QueriesFallBackToCoarserLevelsWhileFinerTilesStreamIn()
    {
        var source = new TerrainFixtures.Source(TerrainFixtures.Hills);
        using var cache = Cache(source, workers: 1);
        double lat = -23.2, lon = -46.7;
        // Nothing loaded: the ellipsoid, never a hole.
        var world = new GlobalWorld(cache);
        Assert.Equal(0, world.Query(Ecef(lat, lon, 1000)).GroundElevation);
        // Only the coarsest level: its (coarse) surface.
        var coarse = cache.LoadBlocking(TileId.FromDegrees(4, lat, lon))!;
        Assert.Equal(coarse.SampleSurface(lat, lon, out _, out _), world.Query(Ecef(lat, lon, 100)).GroundElevation, 9);
        // Near the ground the query asks for the next level; frame by frame the tiles arrive and refine it.
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (cache.Finest(lat, lon)!.Id.Level < 11 && DateTime.UtcNow < deadline)
        {
            cache.BeginFrame();
            world.Query(Ecef(lat, lon, 100));
            Thread.Sleep(5);
        }
        var finest = cache.Finest(lat, lon)!;
        Assert.Equal(11, finest.Id.Level);
        double h = world.Query(Ecef(lat, lon, 100)).GroundElevation;
        Assert.Equal(finest.SampleSurface(lat, lon, out _, out _), h, 9);
        Assert.Equal(TerrainFixtures.Hills(lat, lon), h, 0); // 38 m cells follow the hills to the metre
    }

    [Fact]
    public void MissingDataFallsBackAndTheCoarsestLevelIsNeverAHole()
    {
        // Data only up to level 7 (e.g. offline beyond the baked levels).
        var source = new TerrainFixtures.Source(TerrainFixtures.Hills, maxLevelWithData: 7);
        using var cache = Cache(source);
        cache.PreloadBlocking(-23.2, -46.7, 11);
        Assert.Equal(7, cache.Finest(-23.2, -46.7)!.Id.Level);
        Assert.True(cache.IsAbsent(TileId.FromDegrees(8, -23.2, -46.7)));
        // A coarsest tile with no data at all becomes a flat placeholder at the ellipsoid.
        using var empty = Cache(new TerrainFixtures.Source(TerrainFixtures.Hills, maxLevelWithData: -1));
        var placeholder = empty.LoadBlocking(TileId.FromDegrees(4, 10, 10))!;
        Assert.True(placeholder.IsPlaceholder);
        // (planar 4.9 km cells: the chord sags up to ~1 m below the ellipsoid, as drawn)
        Assert.InRange(new GlobalWorld(empty).Query(Ecef(10, 10, 50)).GroundElevation, -1.5, 0.01);
    }

    [Fact]
    public void MeshStreamingSettlesAndStopsUploading()
    {
        // The mesh streaming protocol (TerrainMeshCache without a device) under the conditions of the 1600×900
        // livelock: a working set of 3 MB meshes uploaded at 1 MB/frame, the tile cache's generation moved by an
        // airport load before and during streaming, every tile requested every frame, the worker given time to
        // build between frames. It must settle (all meshes resident, nothing queued or uploading) and then upload
        // nothing more. The bug re-queued a build every frame for a mesh still uploading and each new build restarted
        // its upload, so it never settled.
        using var tiles = Cache(new TerrainFixtures.Source(TerrainFixtures.Hills), workers: 2);
        var centre = TileId.FromDegrees(11, -23.43, -46.47);
        var wanted = new List<TileId>();
        for (int dx = -2; dx <= 2; dx++)
        {
            for (int dy = -2; dy <= 2; dy++)
                wanted.Add(new TileId(11, centre.X + dx, centre.Y + dy));
        }
        for (int level = tiles.MinLevel; level < 11; level++)
            wanted.Add(centre.AncestorAt(level));
        // As in the game: the start area preloaded, then the start airport's flattening reloads its tiles.
        foreach (var id in wanted)
            tiles.LoadBlocking(id);
        tiles.InvalidateRegion(-23.46, -46.50, -23.40, -46.44);
        Assert.Equal(1, tiles.Generation);
        using var meshes = new WingSim.Engine.Graphics.Terrain.TerrainMeshCache(tiles);
        int settledAt = -1;
        long uploaded = 0;
        for (int frame = 0; frame < 1000 && settledAt < 0; frame++)
        {
            tiles.BeginFrame();
            for (int i = 0; i < wanted.Count; i++)
                meshes.Request(wanted[i], wanted[i].Level * 10 + i);
            meshes.BeginFrame();
            uploaded += meshes.LastUploadBytes;
            if (frame == 40)
                tiles.InvalidateRegion(-23.46, -46.50, -23.40, -46.44); // and another while streaming
            if (frame > 40 && meshes.Idle && wanted.All(id => meshes.Get(id) is not null))
                settledAt = frame;
            WaitForBuilds(meshes); // the builds land between frames, as they do behind a long GPU frame
        }
        Assert.Equal(2, tiles.Generation);
        Assert.True(settledAt >= 0, $"not settled: {meshes.ResidentCount} meshes, {meshes.QueuedJobs} jobs queued");
        // No thrash: every mesh uploaded once, plus once more for each tile a region invalidation rebuilt (at most
        // twice here): the livelock uploaded 1 MB every frame for ever.
        long mesh = WingSim.Engine.Graphics.Terrain.TerrainMeshBuilder.VertexBytes;
        Assert.True(uploaded <= 3L * wanted.Count * mesh, $"{uploaded / (double)mesh:0.0} meshes' worth uploaded for {wanted.Count} meshes");
        for (int frame = 0; frame < 60; frame++)
        {
            tiles.BeginFrame();
            for (int i = 0; i < wanted.Count; i++)
                meshes.Request(wanted[i], i);
            meshes.BeginFrame();
            Assert.Equal(0, meshes.LastUploadBytes);
            WaitForBuilds(meshes);
        }
    }

    private static void WaitForBuilds(WingSim.Engine.Graphics.Terrain.TerrainMeshCache meshes)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (meshes.QueuedJobs > 0 && watch.ElapsedMilliseconds < 200)
            Thread.Sleep(1);
    }

    [Fact]
    public void RegionInvalidationOnlyStalesTheTilesItTouches()
    {
        using var cache = Cache(new TerrainFixtures.Source(TerrainFixtures.Hills));
        var near = TileId.FromDegrees(9, -23.43, -46.47);   // an airport's tile
        var far = TileId.FromDegrees(9, 47.26, 11.34);      // 9 000 km away
        cache.LoadBlocking(near);
        cache.LoadBlocking(far);
        int built = cache.Generation;
        Assert.True(cache.IsCurrent(near, built));

        cache.InvalidateRegion(-23.46, -46.50, -23.40, -46.44); // the airport loads: its flattening changes
        Assert.NotEqual(built, cache.Generation);
        Assert.False(cache.IsCurrent(near, built));            // rebuilt
        Assert.True(cache.IsCurrent(far, built));              // untouched: its mesh stays
        Assert.True(cache.IsCurrent(near, cache.Generation));

        cache.Invalidate();                                     // everything reloaded
        Assert.False(cache.IsCurrent(far, built));
    }

    [Fact]
    public void OceanIsWaterAtSeaLevel()
    {
        var id = new TileId(11, 1530, 1300);
        var source = new FixedSource(TerrainFixtures.Tile(id, (_, _) => -3.0, (lat, lon) => 20.0));
        using var cache = new TerrainTileCache(source, new TerrainSettings { MinLevel = 11, MaxLevel = 11, WorkerThreads = 0 });
        cache.LoadBlocking(id);
        var sample = new GlobalWorld(cache).Query(Ecef(id.CentreLatitude, id.CentreLongitude, 5));
        Assert.Equal(SurfaceType.Water, sample.Surface);
        Assert.Equal(-3.0, sample.GroundElevation, 3);
    }

    private sealed class FixedSource(TerrainTile tile) : ITerrainTileSource
    {
        public TerrainTile? Load(TileId id, CancellationToken cancellation) => id == tile.Id ? tile : null;
    }
}
