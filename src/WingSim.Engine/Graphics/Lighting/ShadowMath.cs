using WingSim.Core.Mathematics;

namespace WingSim.Engine.Graphics.Lighting;

/// <summary>
/// CPU geometry of the sun's cascaded shadow maps, in double precision and free of GPU types so it can
/// be unit-tested. Cascades are orthographic boxes along the light; each is fitted with a bounding
/// sphere (rotation invariant, so the projected size never changes as the camera turns) and its centre
/// is snapped to whole shadow texels in a world-anchored light basis, so static shadows do not crawl
/// when the camera moves (Valient, "Stable Rendering of Cascaded Shadow Maps", ShaderX6, 2008).
/// </summary>
public static class ShadowMath
{
    /// <summary>
    /// "Practical" split scheme (Zhang et al., "Parallel-Split Shadow Maps", 2006): a blend of the
    /// logarithmic split (uniform texel density in screen space) and the uniform split, weighted by
    /// <paramref name="lambda"/> (1 = logarithmic). Writes <c>count + 1</c> distances, from
    /// <paramref name="near"/> to <paramref name="far"/>.
    /// </summary>
    public static void PracticalSplits(double near, double far, int count, double lambda, Span<double> splits)
    {
        if (count < 1 || splits.Length < count + 1)
            throw new ArgumentException("Need count + 1 split slots.", nameof(splits));
        if (near <= 0 || far <= near)
            throw new ArgumentOutOfRangeException(nameof(far), "Requires 0 < near < far.");
        for (int i = 0; i <= count; i++)
        {
            double t = i / (double)count;
            double log = near * Math.Pow(far / near, t);
            double uniform = near + (far - near) * t;
            splits[i] = lambda * log + (1 - lambda) * uniform;
        }
        splits[0] = near;
        splits[count] = far;
    }

    /// <summary>
    /// Smallest sphere enclosing the slice [<paramref name="near"/>, <paramref name="far"/>] of a symmetric
    /// perspective frustum with half-angle tangents <paramref name="tanX"/>, <paramref name="tanY"/>.
    /// Returns the distance of its centre along the view axis and its radius. The centre lies where
    /// the near and far corners are equidistant, or on the far cap when the slice is wide.
    /// </summary>
    public static (double Center, double Radius) FrustumSliceSphere(double tanX, double tanY, double near, double far)
    {
        double k2 = tanX * tanX + tanY * tanY;
        double c = 0.5 * (far + near) * (1 + k2);
        if (c >= far)
            return (far, far * Math.Sqrt(k2));
        double dz = far - c;
        return (c, Math.Sqrt(dz * dz + far * far * k2));
    }

    /// <summary>
    /// Orthonormal light basis (right, up) perpendicular to the unit light direction
    /// <paramref name="towardsLight"/> (render space, y up). Depends only on the light, never on the
    /// camera, which is what makes texel snapping possible.
    /// </summary>
    public static (Vec3d Right, Vec3d Up) LightBasis(Vec3d towardsLight)
    {
        var right = Vec3d.Cross(Vec3d.UnitY, towardsLight);
        right = right.LengthSquared < 1e-8 ? Vec3d.UnitX : right.Normalized();
        var up = Vec3d.Cross(towardsLight, right);
        return (right, up);
    }

    /// <summary>
    /// Moves <paramref name="center"/> (world position, double) to the nearest whole multiple of
    /// <paramref name="texel"/> along the light basis axes, keeping its component along the light.
    /// </summary>
    public static Vec3d SnapToTexel(Vec3d center, Vec3d right, Vec3d up, double texel)
    {
        double x = Vec3d.Dot(center, right);
        double y = Vec3d.Dot(center, up);
        double dx = Math.Round(x / texel) * texel - x;
        double dy = Math.Round(y / texel) * texel - y;
        return center + right * dx + up * dy;
    }

    /// <summary>
    /// Rows mapping a camera-relative position p to shadow-map coordinates for an orthographic box around
    /// the sphere (<paramref name="center"/>, <paramref name="radius"/>) whose near plane lies
    /// <paramref name="back"/> metres towards the light: u = U·p + U0, v = V·p + V0 (texture convention,
    /// v down), depth = Z·p + Z0 in 0..1 over <paramref name="range"/> metres. Must agree with the
    /// rasteriser's LookAt(centre + light·back → centre, up) × Orthographic(2r, 2r, 0, range).
    /// </summary>
    public static LightSpaceRows LightRows(Vec3d center, double radius, double back, double range, Vec3d towardsLight, Vec3d right, Vec3d up)
    {
        double s = 1 / (2 * radius), r = 1 / range;
        var eye = center + towardsLight * back;
        return new LightSpaceRows(
            right * s, 0.5 - Vec3d.Dot(center, right) * s,
            up * -s, 0.5 + Vec3d.Dot(center, up) * s,
            towardsLight * -r, Vec3d.Dot(eye, towardsLight) * r);
    }

    /// <summary>
    /// Width of the penumbra cast by a sun of angular radius <paramref name="sunAngularRadius"/> (rad)
    /// on a receiver <paramref name="occluderDistance"/> metres behind the occluder (along the light).
    /// </summary>
    public static double PenumbraWidth(double occluderDistance, double sunAngularRadius) =>
        2 * occluderDistance * Math.Tan(sunAngularRadius);
}

/// <summary>Affine rows of a shadow-map lookup (see <see cref="ShadowMath.LightRows"/>).</summary>
public readonly record struct LightSpaceRows(Vec3d U, double U0, Vec3d V, double V0, Vec3d Z, double Z0)
{
    public (double U, double V, double Depth) Map(Vec3d p) =>
        (Vec3d.Dot(U, p) + U0, Vec3d.Dot(V, p) + V0, Vec3d.Dot(Z, p) + Z0);
}
