using Microsoft.Xna.Framework;
using WingSim.Core.Mathematics;

namespace WingSim.Engine.Graphics;

/// <summary>
/// Conversions between the reference frames that meet in the renderer:
/// <list type="bullet">
/// <item>model (glTF): Y up, +Z forward, −X right wing;</item>
/// <item>body: X forward, Y right, Z down (simulation);</item>
/// <item>NED: north, east, down (attitude);</item>
/// <item>render: east, up, south (right-handed, Y up), camera-relative.</item>
/// </list>
/// MonoGame matrices are row-vector (<c>v' = v * M</c>), so each matrix row is the image of a basis vector.
/// </summary>
public static class Frames
{
    /// <summary>glTF model axes → body axes: body = (z, −x, −y).</summary>
    public static readonly Matrix ModelToBody = new(
        0, -1, 0, 0,
        0, 0, -1, 0,
        1, 0, 0, 0,
        0, 0, 0, 1);

    /// <summary>A body-axis vector expressed in glTF model axes (inverse of <see cref="ModelToBody"/>).</summary>
    public static Vector3 BodyToModel(double x, double y, double z) => new((float)-y, (float)-z, (float)x);

    /// <summary>NED vector → render axes (east, up, south).</summary>
    public static Vector3 NedToRender(Vec3d ned) => new((float)ned.Y, (float)-ned.Z, (float)-ned.X);

    /// <summary>Rotation taking body axes to render axes, given the attitude relative to NED.</summary>
    public static Matrix BodyToRender(Quatd bodyToNed)
    {
        var x = NedToRender(bodyToNed.Rotate(Vec3d.UnitX));
        var y = NedToRender(bodyToNed.Rotate(Vec3d.UnitY));
        var z = NedToRender(bodyToNed.Rotate(Vec3d.UnitZ));
        return new Matrix(
            x.X, x.Y, x.Z, 0,
            y.X, y.Y, y.Z, 0,
            z.X, z.Y, z.Z, 0,
            0, 0, 0, 1);
    }

    /// <summary>Unit vector towards a direction given by azimuth (from north, clockwise) and elevation.</summary>
    public static Vector3 RenderDirection(double azimuthRad, double elevationRad)
    {
        double c = Math.Cos(elevationRad);
        return NedToRender(new Vec3d(c * Math.Cos(azimuthRad), c * Math.Sin(azimuthRad), -Math.Sin(elevationRad)));
    }
}
