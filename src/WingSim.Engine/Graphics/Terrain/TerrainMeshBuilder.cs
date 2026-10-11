using System.Buffers.Binary;
using System.Collections.Concurrent;
using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;
using WingSim.World.Terrain;

namespace WingSim.Engine.Graphics.Terrain;

/// <summary>Bounds of one render node, for LOD selection and culling (ECEF, double).</summary>
/// <param name="CentreEcef">Bounding sphere centre.</param>
/// <param name="Radius">Bounding sphere radius, m (fine and morphed positions).</param>
/// <param name="HorizonPoint">Horizon-culling point in the scaled space of the occluding ellipsoid (Cesium's method): when it is below the horizon, the whole node is.</param>
public readonly record struct TerrainNodeBounds(Vec3d CentreEcef, double Radius, Vec3d HorizonPoint);

/// <summary>A tile's mesh ready for upload: interleaved <see cref="TerrainMeshBuilder.VertexSize"/>-byte vertices and the node bounds.</summary>
public sealed class TerrainMeshData
{
    internal TerrainMeshData(byte[] vertices) => Vertices = vertices;

    public TileId Id { get; internal set; }

    /// <summary>Vertex bytes (pooled; <see cref="TerrainPatchLayout.VertexCount"/> × <see cref="TerrainMeshBuilder.VertexSize"/>).</summary>
    public byte[] Vertices { get; }

    /// <summary>Origin of the tile frame: the tile centre on the ellipsoid.</summary>
    public Vec3d CentreEcef { get; internal set; }

    /// <summary>ECEF → tile frame (rows: east, up, south): positions are stored in this frame relative to the centre.</summary>
    public Mat3d EcefToLocal { get; internal set; }

    /// <summary>Node bounds, Morton order (<see cref="TerrainPatchLayout.NodeIndex"/>).</summary>
    public TerrainNodeBounds[] Nodes { get; } = new TerrainNodeBounds[TerrainPatchLayout.NodeCount];

    /// <summary>True when the mesh morphs towards its parent (false at the coarsest level).</summary>
    public bool HasParent { get; internal set; }

    /// <summary>Cache invalidation count the tile data came from (flattening changes).</summary>
    public int Generation { get; internal set; }
}

/// <summary>
/// Turns a <see cref="TerrainTile"/> into a GPU mesh on a worker thread (no MonoGame types; pure numerics).
/// <para>
/// Precision: every position is computed in double ECEF and stored as float relative to the tile centre in
/// the tile's own east-up-south frame, so a 10 km level-11 tile keeps sub-millimetre vertices anywhere on
/// the planet; the per-frame tile → camera transform is built in double (see <see cref="GlobeTerrainRenderer"/>).
/// </para>
/// <para>
/// Morphing (CDLOD): each vertex also stores where it lies on its parent tile's surface. Even vertices sit on
/// parent samples; odd ones on the midpoint of the parent edge or of the parent cell's north-west → south-east
/// diagonal, i.e. exactly on the parent's triangles. At morph factor 1 a node is geometrically identical to
/// its parent, so switching level never pops and a fully morphed edge meets the coarser neighbour exactly.
/// Normals and water depth morph the same way.
/// </para>
/// Vertex layout (40 bytes): position float3, morph delta float3, normals short4n (fine x, z; coarse x, z
/// in the tile frame, y ≥ 0 implied), water depth half2 (fine, coarse), tile uv short2n.
/// </summary>
public static class TerrainMeshBuilder
{
    public const int VertexSize = 40;
    public const int VertexBytes = TerrainPatchLayout.VertexCount * VertexSize;

    /// <summary>Semi-axes of the horizon-culling ellipsoid: WGS-84 shrunk by 1 km (Dead Sea, geoid lows), so it never hides real ground.</summary>
    public const double OccluderA = Wgs84.SemiMajorAxis - 1000, OccluderB = Wgs84.SemiMinorAxis - 1000;

    private const int S = TerrainGrid.Stride;
    private static readonly ConcurrentBag<byte[]> Pool = [];

    [ThreadStatic] private static double[]? t_local;
    [ThreadStatic] private static double[]? t_parent;

    /// <summary>Skirt depth of a level: one sample spacing, at least 20 m (hides cracks between levels while tiles stream).</summary>
    public static double SkirtDepth(int level) => Math.Max(20.0, TileId.SpacingMetres(level));

    public static void Return(TerrainMeshData mesh)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        if (Pool.Count < 32)
            Pool.Add(mesh.Vertices);
    }

    /// <summary>Builds the mesh of <paramref name="tile"/>, morphing towards <paramref name="parent"/> (null at the coarsest level).</summary>
    public static TerrainMeshData Build(TerrainTile tile, TerrainTile? parent, int generation = 0)
    {
        ArgumentNullException.ThrowIfNull(tile);
        if (!Pool.TryTake(out var bytes))
            bytes = new byte[VertexBytes];
        var mesh = new TerrainMeshData(bytes) { Id = tile.Id, HasParent = parent is not null, Generation = generation };
        var id = tile.Id;
        double cLat = id.CentreLatitude * MathUtil.DegToRad, cLon = id.CentreLongitude * MathUtil.DegToRad;
        var centre = Wgs84.GeodeticToEcef(new GeodeticPosition(cLat, cLon, 0));
        double sLat = Math.Sin(cLat), cosLat = Math.Cos(cLat), sLon = Math.Sin(cLon), cosLon = Math.Cos(cLon);
        var east = new Vec3d(-sLon, cosLon, 0);
        var up = new Vec3d(cosLat * cosLon, cosLat * sLon, sLat);
        var south = new Vec3d(sLat * cosLon, sLat * sLon, -cosLat);
        var toLocal = Mat3d.FromRows(east, up, south);
        mesh.CentreEcef = centre;
        mesh.EcefToLocal = toLocal;

        // Local positions of every sample, border included (normals need the neighbours).
        var local = t_local ??= new double[S * S * 3];
        FillLocal(id, tile.Heights, centre, toLocal, local);

        // Parent positions on the 131² parent samples this tile covers (plus a ring for normals).
        var parentLocal = t_parent ??= new double[S * S * 3];
        int pi0 = 0, pj0 = 0;
        if (parent is not null)
        {
            pi0 = (id.X & 1) * (TerrainGrid.Cells / 2);
            pj0 = (id.Y & 1) * (TerrainGrid.Cells / 2);
            FillLocal(parent.Id, parent.Heights, centre, toLocal, parentLocal);
        }

        // The Earth's centre in the tile frame: the vertical at the poles, where tangents vanish.
        var earthCentre = toLocal * (Vec3d.Zero - centre);
        var span = bytes.AsSpan();
        float[]? water = tile.WaterDepth, parentWater = parent?.WaterDepth;
        for (int j = 0; j <= TerrainGrid.Cells; j++)
        {
            for (int i = 0; i <= TerrainGrid.Cells; i++)
            {
                int k = (j + 1) * S + i + 1;
                double px = local[k * 3], py = local[k * 3 + 1], pz = local[k * 3 + 2];
                var nFine = Normal(local, i, j, earthCentre);
                double wFine = water is null ? 0 : water[k];
                double mx = 0, my = 0, mz = 0, wCoarse = wFine;
                var nCoarse = nFine;
                if (parent is not null)
                {
                    // Parent sample coordinates of this vertex: (pi0 + i/2, pj0 + j/2).
                    int a0 = pi0 + (i >> 1), b0 = pj0 + (j >> 1);
                    int a1 = a0 + (i & 1), b1 = b0 + (j & 1); // odd → next parent sample (edge midpoint or diagonal)
                    int ka = (b0 + 1) * S + a0 + 1, kb = (b1 + 1) * S + a1 + 1;
                    mx = 0.5 * (parentLocal[ka * 3] + parentLocal[kb * 3]) - px;
                    my = 0.5 * (parentLocal[ka * 3 + 1] + parentLocal[kb * 3 + 1]) - py;
                    mz = 0.5 * (parentLocal[ka * 3 + 2] + parentLocal[kb * 3 + 2]) - pz;
                    nCoarse = (Normal(parentLocal, a0, b0, earthCentre) + Normal(parentLocal, a1, b1, earthCentre)).Normalized();
                    wCoarse = parentWater is null ? 0 : 0.5 * (parentWater[ka] + parentWater[kb]);
                }
                WriteVertex(span, TerrainPatchLayout.GridIndex(i, j), px, py, pz, mx, my, mz, nFine, nCoarse, wFine, wCoarse, i, j);
            }
        }

        WriteSkirts(span, SkirtDepth(id.Level));
        ComputeBounds(mesh, local, parent is not null ? parentLocal : null, pi0, pj0);
        return mesh;
    }

    /// <summary>Tile-frame positions of all samples of <paramref name="id"/> (border included) relative to <paramref name="centre"/>.</summary>
    private static void FillLocal(TileId id, float[] heights, Vec3d centre, Mat3d toLocal, double[] output)
    {
        const double a = Wgs84.SemiMajorAxis, e2 = Wgs84.EccentricitySquared;
        Span<double> sinLon = stackalloc double[S], cosLon = stackalloc double[S];
        for (int i = 0; i < S; i++)
        {
            double lon = id.SampleLongitude(i - 1) * MathUtil.DegToRad;
            sinLon[i] = Math.Sin(lon);
            cosLon[i] = Math.Cos(lon);
        }
        for (int j = 0; j < S; j++)
        {
            double lat = Math.Clamp(id.SampleLatitude(j - 1), -90, 90) * MathUtil.DegToRad;
            double sl = Math.Sin(lat), cl = Math.Cos(lat);
            double n = a / Math.Sqrt(1 - e2 * sl * sl);
            for (int i = 0; i < S; i++)
            {
                int k = j * S + i;
                double h = heights[k];
                double x = (n + h) * cl * cosLon[i] - centre.X;
                double y = (n + h) * cl * sinLon[i] - centre.Y;
                double z = (n * (1 - e2) + h) * sl - centre.Z;
                output[k * 3] = toLocal.M11 * x + toLocal.M12 * y + toLocal.M13 * z;
                output[k * 3 + 1] = toLocal.M21 * x + toLocal.M22 * y + toLocal.M23 * z;
                output[k * 3 + 2] = toLocal.M31 * x + toLocal.M32 * y + toLocal.M33 * z;
            }
        }
    }

    /// <summary>Unit normal at sample (i, j) from central differences (cross of the south and east tangents).</summary>
    private static Vec3d Normal(double[] p, int i, int j, Vec3d earthCentre)
    {
        int ke = ((j + 1) * S + i + 2) * 3, kw = ((j + 1) * S + i) * 3;
        int ks = ((j + 2) * S + i + 1) * 3, kn = (j * S + i + 1) * 3;
        var tEast = new Vec3d(p[ke] - p[kw], p[ke + 1] - p[kw + 1], p[ke + 2] - p[kw + 2]);
        var tSouth = new Vec3d(p[ks] - p[kn], p[ks + 1] - p[kn + 1], p[ks + 2] - p[kn + 2]);
        var n = Vec3d.Cross(tSouth, tEast);
        double len = n.Length;
        if (len < 1e-9)
        {
            // Pole row (all longitudes meet): the vertical there.
            int k = ((j + 1) * S + i + 1) * 3;
            return (new Vec3d(p[k], p[k + 1], p[k + 2]) - earthCentre).Normalized();
        }
        return n / len;
    }

    private static void WriteVertex(Span<byte> span, int index, double px, double py, double pz, double mx, double my, double mz,
        Vec3d nFine, Vec3d nCoarse, double wFine, double wCoarse, int i, int j)
    {
        var v = span.Slice(index * VertexSize, VertexSize);
        BinaryPrimitives.WriteSingleLittleEndian(v, (float)px);
        BinaryPrimitives.WriteSingleLittleEndian(v[4..], (float)py);
        BinaryPrimitives.WriteSingleLittleEndian(v[8..], (float)pz);
        BinaryPrimitives.WriteSingleLittleEndian(v[12..], (float)mx);
        BinaryPrimitives.WriteSingleLittleEndian(v[16..], (float)my);
        BinaryPrimitives.WriteSingleLittleEndian(v[20..], (float)mz);
        BinaryPrimitives.WriteInt16LittleEndian(v[24..], Snorm(nFine.X));
        BinaryPrimitives.WriteInt16LittleEndian(v[26..], Snorm(nFine.Z));
        BinaryPrimitives.WriteInt16LittleEndian(v[28..], Snorm(nCoarse.X));
        BinaryPrimitives.WriteInt16LittleEndian(v[30..], Snorm(nCoarse.Z));
        BinaryPrimitives.WriteHalfLittleEndian(v[32..], (Half)Math.Min(wFine, 60000));
        BinaryPrimitives.WriteHalfLittleEndian(v[34..], (Half)Math.Min(wCoarse, 60000));
        BinaryPrimitives.WriteInt16LittleEndian(v[36..], (short)Math.Round(i * 32767.0 / TerrainGrid.Cells));
        BinaryPrimitives.WriteInt16LittleEndian(v[38..], (short)Math.Round(j * 32767.0 / TerrainGrid.Cells));
    }

    private static short Snorm(double x) => (short)Math.Round(Math.Clamp(x, -1, 1) * 32767);

    /// <summary>Skirt vertices: copies of each node's edge vertices dropped by <paramref name="depth"/> along the tile's up axis.</summary>
    private static void WriteSkirts(Span<byte> span, double depth)
    {
        float drop = (float)depth;
        for (int node = 0; node < TerrainPatchLayout.NodeCount; node++)
        {
            var (u, v) = TerrainPatchLayout.NodeCoordinates(node);
            for (int edge = 0; edge < 4; edge++)
            {
                for (int s = 0; s < TerrainPatchLayout.EdgeVertices; s++)
                {
                    int i = edge switch { 0 or 1 => u * TerrainPatchLayout.NodeCells + s, 2 => u * TerrainPatchLayout.NodeCells, _ => (u + 1) * TerrainPatchLayout.NodeCells };
                    int j = edge switch { 0 => v * TerrainPatchLayout.NodeCells, 1 => (v + 1) * TerrainPatchLayout.NodeCells, _ => v * TerrainPatchLayout.NodeCells + s };
                    var source = span.Slice(TerrainPatchLayout.GridIndex(i, j) * VertexSize, VertexSize);
                    var target = span.Slice((TerrainPatchLayout.SkirtBase(node, edge) + s) * VertexSize, VertexSize);
                    source.CopyTo(target);
                    float y = BinaryPrimitives.ReadSingleLittleEndian(target[4..]);
                    BinaryPrimitives.WriteSingleLittleEndian(target[4..], y - drop);
                }
            }
        }
    }

    private static void ComputeBounds(TerrainMeshData mesh, double[] local, double[]? parentLocal, int pi0, int pj0)
    {
        var fromLocal = mesh.EcefToLocal.Transposed();
        for (int node = 0; node < TerrainPatchLayout.NodeCount; node++)
        {
            var (u, v) = TerrainPatchLayout.NodeCoordinates(node);
            int i0 = u * TerrainPatchLayout.NodeCells, j0 = v * TerrainPatchLayout.NodeCells;
            double minX = double.MaxValue, minY = double.MaxValue, minZ = double.MaxValue;
            double maxX = double.MinValue, maxY = double.MinValue, maxZ = double.MinValue;
            void Include(double x, double y, double z)
            {
                minX = Math.Min(minX, x); maxX = Math.Max(maxX, x);
                minY = Math.Min(minY, y); maxY = Math.Max(maxY, y);
                minZ = Math.Min(minZ, z); maxZ = Math.Max(maxZ, z);
            }
            for (int j = j0; j <= j0 + TerrainPatchLayout.NodeCells; j++)
            {
                for (int i = i0; i <= i0 + TerrainPatchLayout.NodeCells; i++)
                {
                    int k = ((j + 1) * S + i + 1) * 3;
                    Include(local[k], local[k + 1], local[k + 2]);
                }
            }
            if (parentLocal is not null)
            {
                for (int b = 0; b <= TerrainPatchLayout.NodeCells / 2; b++)
                {
                    for (int a = 0; a <= TerrainPatchLayout.NodeCells / 2; a++)
                    {
                        int k = ((pj0 + j0 / 2 + b + 1) * S + pi0 + i0 / 2 + a + 1) * 3;
                        Include(parentLocal[k], parentLocal[k + 1], parentLocal[k + 2]);
                    }
                }
            }
            var centreLocal = new Vec3d((minX + maxX) * 0.5, (minY + maxY) * 0.5, (minZ + maxZ) * 0.5);
            double radius = 0.5 * Math.Sqrt((maxX - minX) * (maxX - minX) + (maxY - minY) * (maxY - minY) + (maxZ - minZ) * (maxZ - minZ));
            var centreEcef = mesh.CentreEcef + fromLocal * centreLocal;

            // Horizon-culling point along the centre's direction in scaled space: the largest magnitude any
            // point needs (Cesium, EllipsoidalOccluder.computeHorizonCullingPoint), over the box's corners
            // and the middle of its top face (the box holds every vertex; nodes are small next to the Earth).
            var direction = Scaled(centreEcef).Normalized();
            double magnitude = HorizonMagnitude(Scaled(mesh.CentreEcef + fromLocal * new Vec3d(centreLocal.X, maxY, centreLocal.Z)), direction);
            for (int corner = 0; corner < 8; corner++)
            {
                var p = new Vec3d((corner & 1) == 0 ? minX : maxX, (corner & 2) == 0 ? minY : maxY, (corner & 4) == 0 ? minZ : maxZ);
                magnitude = Math.Max(magnitude, HorizonMagnitude(Scaled(mesh.CentreEcef + fromLocal * p), direction));
            }
            mesh.Nodes[node] = new TerrainNodeBounds(centreEcef, radius, double.IsFinite(magnitude) && magnitude > 0 ? direction * magnitude : Vec3d.Zero);
        }
    }

    /// <summary>ECEF → scaled space of the occluding ellipsoid (the ellipsoid becomes the unit sphere).</summary>
    public static Vec3d Scaled(Vec3d ecef) => new(ecef.X / OccluderA, ecef.Y / OccluderA, ecef.Z / OccluderB);

    /// <summary>Magnitude along <paramref name="direction"/> (scaled space) that a horizon-culling point needs to cover <paramref name="scaledPosition"/>.</summary>
    public static double HorizonMagnitude(Vec3d scaledPosition, Vec3d direction)
    {
        double magnitudeSquared = Math.Max(1.0, scaledPosition.LengthSquared);
        double magnitude = Math.Sqrt(magnitudeSquared);
        var dir = scaledPosition.Normalized();
        double cosAlpha = Vec3d.Dot(dir, direction);
        double sinAlpha = Vec3d.Cross(dir, direction).Length;
        double cosBeta = 1.0 / magnitude;
        double sinBeta = Math.Sqrt(magnitudeSquared - 1.0) * cosBeta;
        double denominator = cosAlpha * cosBeta - sinAlpha * sinBeta;
        return denominator <= 1e-12 ? double.PositiveInfinity : 1.0 / denominator;
    }

    /// <summary>
    /// True when a horizon-culling point (scaled space) is hidden behind the occluding ellipsoid as seen from
    /// <paramref name="cameraScaled"/> (Cesium, EllipsoidalOccluder.isScaledSpacePointVisible, negated).
    /// </summary>
    public static bool IsOccluded(Vec3d horizonPoint, Vec3d cameraScaled)
    {
        if (horizonPoint == Vec3d.Zero)
            return false;
        double vhMagnitudeSquared = cameraScaled.LengthSquared - 1.0;
        if (vhMagnitudeSquared < 0)
            return false; // camera inside the occluder (below the shrunk ellipsoid): never cull
        var vt = horizonPoint - cameraScaled;
        double vtDotVc = -Vec3d.Dot(vt, cameraScaled);
        return vtDotVc > vhMagnitudeSquared && vtDotVc * vtDotVc / vt.LengthSquared > vhMagnitudeSquared;
    }
}
