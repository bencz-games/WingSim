using WingSim.Core.Mathematics;

namespace WingSim.Engine.Graphics.Lighting;

/// <summary>
/// Octahedral mapping of the sphere onto a square (Engelhardt &amp; Dachsbacher 2008; Cigolle et al.
/// 2014), with render-space y as the pole: the upper hemisphere (sky) fills the inner diamond and the
/// lower hemisphere (ground) the four corner triangles, so the only filtering seams lie on the ground,
/// whose radiance is smooth. Chosen over a cubemap because MonoGame cannot render into individual mip
/// levels: the GGX-prefiltered levels live side by side in one 2D atlas instead. Mirrors
/// <c>OctEncode</c>/<c>OctDecode</c> in <c>Lighting.fxh</c>; uv (0,0) is the top-left texel.
/// </summary>
public static class Octahedral
{
    /// <summary>Unit direction → uv in [0, 1]².</summary>
    public static (double U, double V) Encode(Vec3d dir)
    {
        double l1 = Math.Abs(dir.X) + Math.Abs(dir.Y) + Math.Abs(dir.Z);
        double px = dir.X / l1, pz = dir.Z / l1;
        if (dir.Y < 0)
        {
            double ox = (1 - Math.Abs(pz)) * SignNotZero(px);
            double oz = (1 - Math.Abs(px)) * SignNotZero(pz);
            px = ox;
            pz = oz;
        }
        return (px * 0.5 + 0.5, pz * 0.5 + 0.5);
    }

    /// <summary>uv in [0, 1]² → unit direction.</summary>
    public static Vec3d Decode(double u, double v)
    {
        double px = u * 2 - 1, pz = v * 2 - 1;
        double y = 1 - Math.Abs(px) - Math.Abs(pz);
        if (y < 0)
        {
            double ox = (1 - Math.Abs(pz)) * SignNotZero(px);
            double oz = (1 - Math.Abs(px)) * SignNotZero(pz);
            px = ox;
            pz = oz;
        }
        return new Vec3d(px, y, pz).Normalized();
    }

    /// <summary>
    /// Solid angle (sr) of the texel of a <paramref name="size"/>² map holding unit direction <paramref name="dir"/>:
    /// 4·L1(dir)³ / size² (the octahedron face's area element du·dv / |s|³ with |s| = 1 / L1); exact, sums to 4π. The
    /// environment layer (AirportLights.fx, Environment) turns a light's illuminance into texel radiance with it.
    /// </summary>
    public static double TexelSolidAngle(Vec3d dir, int size)
    {
        var d = dir.Normalized();
        double l1 = Math.Abs(d.X) + Math.Abs(d.Y) + Math.Abs(d.Z);
        return 4 * l1 * l1 * l1 / ((double)size * size);
    }

    private static double SignNotZero(double x) => x >= 0 ? 1 : -1;
}
