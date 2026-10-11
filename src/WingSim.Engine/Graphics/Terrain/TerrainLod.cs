using WingSim.Core.Mathematics;
using WingSim.World.Terrain;

namespace WingSim.Engine.Graphics.Terrain;

/// <summary>
/// CDLOD level ranges (Strugar 2010, "Continuous Distance-Dependent Level of Detail") from a screen-space
/// geometric error: a level is used out to the distance where its sample spacing projects to
/// <see cref="PixelsPerCell"/> pixels at the screen centre. The same rule picks 38 m cells beside the runway
/// and 5 km cells at the 400 km horizon of FL400, and adapts to resolution and field of view.
/// <para>
/// Crack-free condition: a node of level D extends at most its diagonal (≈ 45 cells) beyond range[D], where
/// the coarser neighbour must not have started morphing yet (0.7 · range[D−1] = 1.4 · range[D]): this holds
/// while range[D] ≥ 112 cells, i.e. <see cref="PixelsPerCell"/> ≤ 7.7 at a 55° × 900-pixel view. Skirts hide
/// the rest (levels that differ by two while tiles stream).
/// </para>
/// </summary>
public sealed class TerrainLod
{
    /// <summary>Morph region of a level as fractions of its range: vertices blend to the parent between them.</summary>
    public const double MorphStart = 0.7, MorphEnd = 0.95;

    private readonly double[] _ranges = new double[TileId.MaxLevel + 2];

    /// <summary>Target size of one sample cell on screen, pixels (smaller = finer, more triangles).</summary>
    public double PixelsPerCell { get; set; } = 6;

    /// <summary>Range of each level (m), valid after <see cref="Update"/>.</summary>
    public double Range(int level) => _ranges[Math.Clamp(level, 0, _ranges.Length - 1)];

    /// <summary>Recomputes the ranges for a view (angle of one pixel at the screen centre, rad).</summary>
    public void Update(double pixelAngle)
    {
        double k = 1.0 / (PixelsPerCell * Math.Max(pixelAngle, 1e-6));
        for (int level = 0; level < _ranges.Length; level++)
            _ranges[level] = TileId.SpacingMetres(Math.Min(level, TileId.MaxLevel)) * k;
    }

    /// <summary>(morph start, 1 / (end − start)) of a level, for the vertex shader.</summary>
    public (float Start, float InvLength) MorphParameters(int level)
    {
        double range = Range(level);
        return ((float)(range * MorphStart), (float)(1.0 / (range * (MorphEnd - MorphStart))));
    }

    /// <summary>Morph factor of a vertex at <paramref name="distance"/> in a level-<paramref name="level"/> node (as the shader computes it).</summary>
    public double MorphFactor(int level, double distance)
    {
        var (start, inv) = MorphParameters(level);
        return Math.Clamp((distance - start) * inv, 0, 1);
    }
}

/// <summary>A sphere in camera-relative render space against the view frustum (planes point inwards).</summary>
public sealed class TerrainFrustum
{
    private readonly double[] _planes = new double[5 * 4];

    /// <summary>Extracts the left, right, bottom, top and near planes of a row-vector view-projection matrix (z ∈ [0, 1]).</summary>
    public void Set(System.Numerics.Matrix4x4 m)
    {
        // clip = (x, y, z, 1) · M: clip.x = dot(p, column 1), etc.
        Span<double> c0 = [m.M11, m.M21, m.M31, m.M41];
        Span<double> c1 = [m.M12, m.M22, m.M32, m.M42];
        Span<double> c2 = [m.M13, m.M23, m.M33, m.M43];
        Span<double> c3 = [m.M14, m.M24, m.M34, m.M44];
        for (int k = 0; k < 4; k++)
        {
            _planes[0 + k] = c3[k] + c0[k];
            _planes[4 + k] = c3[k] - c0[k];
            _planes[8 + k] = c3[k] + c1[k];
            _planes[12 + k] = c3[k] - c1[k];
            _planes[16 + k] = c2[k];
        }
        for (int p = 0; p < 5; p++)
        {
            double len = Math.Sqrt(_planes[p * 4] * _planes[p * 4] + _planes[p * 4 + 1] * _planes[p * 4 + 1] + _planes[p * 4 + 2] * _planes[p * 4 + 2]);
            for (int k = 0; k < 4; k++)
                _planes[p * 4 + k] /= len;
        }
    }

    /// <summary>True when the sphere lies entirely outside one plane.</summary>
    public bool Outside(Vec3d centre, double radius)
    {
        for (int p = 0; p < 5; p++)
        {
            double d = _planes[p * 4] * centre.X + _planes[p * 4 + 1] * centre.Y + _planes[p * 4 + 2] * centre.Z + _planes[p * 4 + 3];
            if (d < -radius)
                return true;
        }
        return false;
    }
}
