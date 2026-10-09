using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;

namespace WingSim.Physics.RigidBody;

/// <summary>
/// Full 6-DOF state of a rigid body on a rotating WGS-84 Earth.
/// <list type="bullet">
/// <item><see cref="PositionEcef"/>: position of the centre of gravity in ECEF (m).</item>
/// <item><see cref="VelocityEcef"/>: velocity relative to the Earth, expressed in ECEF axes (m/s).</item>
/// <item><see cref="BodyToEcef"/>: attitude. Body axes are X forward, Y right wing, Z down.</item>
/// <item><see cref="AngularVelocityBody"/>: inertial angular velocity expressed in body axes (rad/s).</item>
/// </list>
/// </summary>
public readonly record struct RigidBodyState(
    Vec3d PositionEcef,
    Vec3d VelocityEcef,
    Quatd BodyToEcef,
    Vec3d AngularVelocityBody)
{
    public GeodeticPosition Geodetic => Wgs84.EcefToGeodetic(PositionEcef);

    /// <summary>Angular velocity of the body relative to the Earth (what aerodynamics "feels").</summary>
    public Vec3d AngularVelocityRelativeToEarthBody =>
        AngularVelocityBody - BodyToEcef.InverseRotate(Wgs84.EarthRotationEcef);

    public Vec3d VelocityBody => BodyToEcef.InverseRotate(VelocityEcef);

    /// <summary>Velocity of a point rigidly attached to the body (offset in body axes from the CG), in ECEF.</summary>
    public Vec3d PointVelocityEcef(Vec3d offsetBody) =>
        VelocityEcef + BodyToEcef.Rotate(Vec3d.Cross(AngularVelocityRelativeToEarthBody, offsetBody));

    public Vec3d PointPositionEcef(Vec3d offsetBody) => PositionEcef + BodyToEcef.Rotate(offsetBody);

    /// <summary>Attitude relative to the local NED frame at the current position.</summary>
    public Quatd BodyToNed(in GeodeticPosition geodetic) =>
        Wgs84.NedToEcef(geodetic.Latitude, geodetic.Longitude).Conjugate() * BodyToEcef;

    public static RigidBodyState FromGeodetic(in GeodeticPosition position, double rollRad, double pitchRad,
        double headingRad, Vec3d velocityBody, Vec3d angularVelocityBody = default)
    {
        var nedToEcef = Wgs84.NedToEcef(position.Latitude, position.Longitude);
        var bodyToEcef = (nedToEcef * Quatd.FromEuler(rollRad, pitchRad, headingRad)).Normalized();
        return new RigidBodyState(
            Wgs84.GeodeticToEcef(position),
            bodyToEcef.Rotate(velocityBody),
            bodyToEcef,
            angularVelocityBody + bodyToEcef.InverseRotate(Wgs84.EarthRotationEcef));
    }
}
