using System.Collections.Concurrent;
using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;

namespace WingSim.World.Terrain;

/// <summary>Which data a tile was built from (bit mask, stored in the tile header).</summary>
[Flags]
public enum TerrainSources
{
    None = 0,
    /// <summary>ETOPO 2022 60 arc-second global relief (NOAA, public domain).</summary>
    Etopo60 = 1,
    /// <summary>ETOPO 2022 15 arc-second relief tiles.</summary>
    Etopo15 = 2,
    /// <summary>Copernicus DEM GLO-90 (3″).</summary>
    Copernicus90 = 4,
    /// <summary>Copernicus DEM GLO-30 (1″).</summary>
    Copernicus30 = 8,
    /// <summary>EGM2008 geoid applied (heights are WGS-84 ellipsoidal).</summary>
    Geoid = 16,
    /// <summary>No data: a flat placeholder at the ellipsoid, so the world never has a hole.</summary>
    Placeholder = 1 << 30,
}

/// <summary>
/// One decoded terrain tile: WGS-84 ellipsoidal heights of the surface (land, or the sea surface over the
/// ocean) on the <see cref="TerrainGrid"/> sample grid, and the water depth below that surface (bathymetry,
/// 0 on land) when the tile touches the ocean.
/// <para>
/// The tile is shared by the physics (<see cref="SampleSurface"/>) and the renderer (meshes are built from
/// <see cref="Heights"/>): both see the same planar triangles, split along the north-west → south-east
/// diagonal of every cell, so collision matches what is drawn. Arrays are pooled; the cache and the jobs
/// that read a tile hold references (<see cref="TryAcquire"/>/<see cref="Release"/>) so an evicted tile's
/// arrays are recycled only once nobody reads them.
/// </para>
/// </summary>
public sealed class TerrainTile
{
    private static readonly ConcurrentBag<float[]> Pool = [];
    private const int MaxPooled = 256;
    private int _references = 1;

    /// <param name="id">Tile address.</param>
    /// <param name="heights">Ellipsoidal heights (m), <see cref="TerrainGrid.SampleCount"/> values; ownership passes to the tile.</param>
    /// <param name="waterDepth">Water depth (m) per sample, or null when the tile has no water; ownership passes to the tile.</param>
    /// <param name="sources">Data the tile was built from.</param>
    public TerrainTile(TileId id, float[] heights, float[]? waterDepth, TerrainSources sources)
    {
        ArgumentNullException.ThrowIfNull(heights);
        if (heights.Length < TerrainGrid.SampleCount || waterDepth is { Length: < TerrainGrid.SampleCount })
            throw new ArgumentException("Tile arrays must hold TerrainGrid.SampleCount samples.");
        Id = id;
        Heights = heights;
        WaterDepth = waterDepth;
        Sources = sources;
        UpdateRange();
    }

    public TileId Id { get; }

    /// <summary>Ellipsoidal heights, m (row-major, see <see cref="TerrainGrid.Index"/>).</summary>
    public float[] Heights { get; }

    /// <summary>Water depth below the surface, m (0 on land); null when the tile has no water at all.</summary>
    public float[]? WaterDepth { get; }

    public TerrainSources Sources { get; }

    /// <summary>True for the flat stand-in used when no data exists for the tile.</summary>
    public bool IsPlaceholder => (Sources & TerrainSources.Placeholder) != 0;

    /// <summary>Lowest and highest height of the tile's own samples (border excluded), m.</summary>
    public float MinHeight { get; private set; }
    public float MaxHeight { get; private set; }

    /// <summary>Height of sample (column <paramref name="i"/>, row <paramref name="j"/>), m.</summary>
    public float Height(int i, int j) => Heights[TerrainGrid.Index(i, j)];

    /// <summary>A zeroed array of <see cref="TerrainGrid.SampleCount"/> floats from the shared pool.</summary>
    public static float[] RentArray()
    {
        if (Pool.TryTake(out var array))
        {
            Array.Clear(array);
            return array;
        }
        return new float[TerrainGrid.SampleCount];
    }

    /// <summary>Returns an array obtained from <see cref="RentArray"/> that is no longer referenced.</summary>
    public static void ReturnArray(float[]? array)
    {
        if (array is { Length: TerrainGrid.SampleCount } && Pool.Count < MaxPooled)
            Pool.Add(array);
    }

    /// <summary>A flat tile at height 0 (the ellipsoid), for places without data.</summary>
    public static TerrainTile CreatePlaceholder(TileId id) => new(id, RentArray(), null, TerrainSources.Placeholder);

    /// <summary>Takes a reference for a reader on another thread; false when the tile has already been released.</summary>
    public bool TryAcquire()
    {
        while (true)
        {
            int n = Volatile.Read(ref _references);
            if (n <= 0)
                return false;
            if (Interlocked.CompareExchange(ref _references, n + 1, n) == n)
                return true;
        }
    }

    /// <summary>Drops a reference; the last one returns the arrays to the pool.</summary>
    public void Release()
    {
        if (Interlocked.Decrement(ref _references) == 0)
        {
            ReturnArray(Heights);
            ReturnArray(WaterDepth);
        }
    }

    /// <summary>Recomputes <see cref="MinHeight"/>/<see cref="MaxHeight"/> after the heights were changed (flattening).</summary>
    public void UpdateRange()
    {
        float min = float.MaxValue, max = float.MinValue;
        for (int j = 0; j < TerrainGrid.Samples; j++)
        {
            int row = TerrainGrid.Index(0, j);
            for (int i = 0; i < TerrainGrid.Samples; i++)
            {
                float h = Heights[row + i];
                if (h < min) min = h;
                if (h > max) max = h;
            }
        }
        MinHeight = min;
        MaxHeight = max;
    }

    /// <summary>ECEF position of sample (i, j) on the surface.</summary>
    public Vec3d SampleEcef(int i, int j) =>
        Wgs84.GeodeticToEcef(new GeodeticPosition(Id.SampleLatitude(j) * MathUtil.DegToRad, Id.SampleLongitude(i) * MathUtil.DegToRad, Height(i, j)));

    /// <summary>
    /// The surface at a point inside the tile: ellipsoidal height where the local vertical meets the mesh
    /// triangle (exactly the rendered plane, curvature included), that triangle's upward ECEF normal and
    /// the interpolated water depth. The triangle is chosen in sample space with the same diagonal as the
    /// render mesh (north-west → south-east).
    /// </summary>
    public double SampleSurface(double latitudeDeg, double longitudeDeg, out Vec3d normalEcef, out double waterDepth)
    {
        var (c, r) = Id.SampleCoordinates(latitudeDeg, longitudeDeg);
        int ci = Math.Clamp((int)Math.Floor(c), 0, TerrainGrid.Cells - 1);
        int cj = Math.Clamp((int)Math.Floor(r), 0, TerrainGrid.Cells - 1);
        double u = Math.Clamp(c - ci, 0, 1), v = Math.Clamp(r - cj, 0, 1);

        // Triangle (A, B, C) and the barycentric weights of the point in sample space.
        int ai = ci, aj = cj, bi, bj, ki, kj;
        double wa, wb, wc;
        if (u >= v)
        {
            bi = ci + 1; bj = cj; ki = ci + 1; kj = cj + 1;   // (0,0) (1,0) (1,1)
            wa = 1 - u; wb = u - v; wc = v;
        }
        else
        {
            bi = ci + 1; bj = cj + 1; ki = ci; kj = cj + 1;   // (0,0) (1,1) (0,1)
            wa = 1 - v; wb = u; wc = v - u;
        }

        waterDepth = 0;
        if (WaterDepth is { } depth)
            waterDepth = wa * depth[TerrainGrid.Index(ai, aj)] + wb * depth[TerrainGrid.Index(bi, bj)] + wc * depth[TerrainGrid.Index(ki, kj)];

        double lat = latitudeDeg * MathUtil.DegToRad, lon = longitudeDeg * MathUtil.DegToRad;
        var up = Wgs84.UpEcef(lat, lon);
        var pa = SampleEcef(ai, aj);
        var pb = SampleEcef(bi, bj);
        var pc = SampleEcef(ki, kj);
        var n = Vec3d.Cross(pb - pa, pc - pa);
        double len = n.Length;
        double interpolated = wa * Height(ai, aj) + wb * Height(bi, bj) + wc * Height(ki, kj);
        if (len < 1e-9)
        {
            // Degenerate triangle (the pole row): fall back to sample-space interpolation.
            normalEcef = up;
            return interpolated;
        }
        n /= len;
        double nUp = Vec3d.Dot(n, up);
        if (nUp < 0)
        {
            n = -n;
            nUp = -nUp;
        }
        normalEcef = n;
        if (nUp < 1e-6)
            return interpolated;
        // ECEF(lat, lon, h) = ECEF(lat, lon, 0) + h·up exactly, so the vertical line meets the plane at:
        var basePoint = Wgs84.GeodeticToEcef(new GeodeticPosition(lat, lon, 0));
        return Vec3d.Dot(n, pa - basePoint) / nUp;
    }
}
