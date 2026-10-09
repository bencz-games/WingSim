using Microsoft.Xna.Framework;
using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;

namespace WingSim.Engine.Graphics;

/// <summary>
/// The render world: an East-Up-South frame anchored on the Earth. Simulation positions (ECEF, double)
/// map into it in double precision; the camera-relative float conversion happens in <see cref="RenderContext"/>.
/// The anchor can be moved (re-anchoring) when flying far away, without touching the simulation.
/// </summary>
public sealed class RenderSpace(LocalTangentFrame anchor)
{
    public LocalTangentFrame Anchor { get; private set; } = anchor;

    public void Reanchor(LocalTangentFrame anchor) => Anchor = anchor;

    public Vec3d ToRender(Vec3d ecef)
    {
        var e = Anchor.EcefToLocal(ecef);
        return new Vec3d(e.X, e.Z, -e.Y);
    }

    public Vector3 DirectionToRender(Vec3d ecefDirection)
    {
        var e = Anchor.EcefToEnu * ecefDirection;
        return new Vector3((float)e.X, (float)e.Z, (float)-e.Y);
    }

    /// <summary>Rotation matrix taking body axes to render axes (row-vector convention).</summary>
    public Matrix BodyToRender(Quatd bodyToEcef)
    {
        var x = DirectionToRender(bodyToEcef.Rotate(Vec3d.UnitX));
        var y = DirectionToRender(bodyToEcef.Rotate(Vec3d.UnitY));
        var z = DirectionToRender(bodyToEcef.Rotate(Vec3d.UnitZ));
        return new Matrix(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, 0, 0, 0, 1);
    }
}

/// <summary>Where an aircraft is this frame, already interpolated and expressed in render space.</summary>
public readonly record struct AircraftPose(Vec3d CgRender, Matrix BodyToRender, Vec3d CgDatum)
{
    /// <summary>Render position of a point given in datum (model reference) coordinates.</summary>
    public Vec3d PointRender(Vec3d datumPoint)
    {
        var d = datumPoint - CgDatum;
        var offset = Vector3.TransformNormal(new Vector3((float)d.X, (float)d.Y, (float)d.Z), BodyToRender);
        return CgRender + new Vec3d(offset.X, offset.Y, offset.Z);
    }

    public Vector3 Forward => Vector3.TransformNormal(Vector3.UnitX, BodyToRender);
    public Vector3 Up => -Vector3.TransformNormal(Vector3.UnitZ, BodyToRender);
}
