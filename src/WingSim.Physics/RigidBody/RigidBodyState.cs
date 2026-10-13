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
/// <param name="PositionEcef">Position of the centre of gravity in ECEF, m.</param>
/// <param name="VelocityEcef">Velocity of the CG relative to the Earth, in ECEF axes, m/s.</param>
/// <param name="BodyToEcef">Attitude: rotation from body axes (X forward, Y right, Z down) to ECEF.</param>
/// <param name="AngularVelocityBody">Inertial angular velocity in body axes, rad/s.</param>
public readonly record struct RigidBodyState(
    Vec3d PositionEcef,
    Vec3d VelocityEcef,
    Quatd BodyToEcef,
    Vec3d AngularVelocityBody)
{
    /// <summary>Latitude, longitude and ellipsoidal height of the CG (computed on each call).</summary>
    public GeodeticPosition Geodetic => Wgs84.EcefToGeodetic(PositionEcef);

    /// <summary>Angular velocity of the body relative to the Earth (what aerodynamics "feels").</summary>
    public Vec3d AngularVelocityRelativeToEarthBody =>
        AngularVelocityBody - BodyToEcef.InverseRotate(Wgs84.EarthRotationEcef);

    /// <summary>Velocity of the CG relative to the Earth, in body axes, m/s.</summary>
    public Vec3d VelocityBody => BodyToEcef.InverseRotate(VelocityEcef);

    /// <summary>Velocity of a point rigidly attached to the body (offset in body axes from the CG), in ECEF.</summary>
    /// <param name="offsetBody">Offset of the point from the CG, body axes, m.</param>
    /// <returns>Velocity relative to the Earth, ECEF axes, m/s.</returns>
    public Vec3d PointVelocityEcef(Vec3d offsetBody) =>
        VelocityEcef + BodyToEcef.Rotate(Vec3d.Cross(AngularVelocityRelativeToEarthBody, offsetBody));

    /// <summary>ECEF position of a point rigidly attached to the body.</summary>
    /// <param name="offsetBody">Offset of the point from the CG, body axes, m.</param>
    /// <returns>Position in ECEF, m.</returns>
    public Vec3d PointPositionEcef(Vec3d offsetBody) => PositionEcef + BodyToEcef.Rotate(offsetBody);

    /// <summary>Attitude relative to the local NED frame at the current position.</summary>
    /// <param name="geodetic">Geodetic position of the CG (pass <see cref="Geodetic"/> when already computed).</param>
    /// <returns>Rotation from body axes to local NED.</returns>
    public Quatd BodyToNed(in GeodeticPosition geodetic) =>
        Wgs84.NedToEcef(geodetic.Latitude, geodetic.Longitude).Conjugate() * BodyToEcef;

    /// <summary>
    /// Builds a state from a geodetic position, Euler angles relative to local NED and a ground-relative body
    /// velocity. The angular velocity passed is relative to the Earth; the Earth's rotation is added so the stored
    /// rate is inertial.
    /// </summary>
    /// <param name="position">Latitude, longitude and ellipsoidal height of the CG.</param>
    /// <param name="rollRad">Bank angle, rad.</param>
    /// <param name="pitchRad">Pitch angle, rad.</param>
    /// <param name="headingRad">True heading, rad.</param>
    /// <param name="velocityBody">Velocity relative to the Earth, body axes, m/s.</param>
    /// <param name="angularVelocityBody">Angular velocity relative to the Earth, body axes, rad/s.</param>
    /// <returns>The rigid-body state.</returns>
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
