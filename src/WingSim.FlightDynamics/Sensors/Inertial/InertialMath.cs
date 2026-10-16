using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;
using WingSim.Physics.RigidBody;

namespace WingSim.FlightDynamics.Sensors.Inertial;

/// <summary>
/// Frames and increments of strapdown inertial navigation. The inertial frame (ECI) coincides with ECEF at simulation
/// time 0 and the Earth turns about Z at <see cref="Wgs84.RotationRate"/>: r_i = R_z(Ω·t)·r_e.
/// </summary>
public static class InertialMath
{
    /// <summary>Rotation ECEF → inertial at time <paramref name="time"/>.</summary>
    /// <param name="time">Simulation time, s.</param>
    /// <returns>q_e→i.</returns>
    public static Quatd EcefToInertial(double time)
    {
        double half = 0.5 * Wgs84.RotationRate * time;
        return new Quatd(Math.Cos(half), 0, 0, Math.Sin(half));
    }

    /// <summary>Quaternion of a rotation vector (axis × angle), exact.</summary>
    /// <param name="v">Rotation vector, rad.</param>
    /// <returns>The rotation.</returns>
    public static Quatd FromRotationVector(Vec3d v)
    {
        double a = v.Length;
        if (a < 1e-12)
            return new Quatd(1, 0.5 * v.X, 0.5 * v.Y, 0.5 * v.Z).Normalized();
        double s = Math.Sin(0.5 * a) / a;
        return new Quatd(Math.Cos(0.5 * a), v.X * s, v.Y * s, v.Z * s);
    }

    /// <summary>Rotation vector of a quaternion (shortest rotation), rad.</summary>
    /// <param name="q">The rotation.</param>
    /// <returns>Axis × angle.</returns>
    public static Vec3d ToRotationVector(Quatd q)
    {
        if (q.W < 0)
            q = q * -1.0;
        var v = q.Vector;
        double s = v.Length;
        if (s < 1e-12)
            return v * 2.0;
        double angle = 2 * Math.Atan2(s, q.W);
        return v * (angle / s);
    }

    /// <summary>
    /// The exact increments an ideal strapdown IMU at a point of the airframe measures over one step: the attitude
    /// change relative to inertial space (the coning-compensated rotation vector Δθ, body axes of the step start) and
    /// the specific-force velocity change Δv = Δv_inertial − ∫g dt rotated into body axes at mid-step (sculling to
    /// second order). Computed from the two rigid-body states, so a perfect navigator fed with them reproduces the
    /// trajectory (the "inverse strapdown" truth generator of navigation simulations).
    /// </summary>
    /// <param name="s0">State at the start of the step.</param>
    /// <param name="s1">State at the end of the step.</param>
    /// <param name="t0">Time at the start of the step, s.</param>
    /// <param name="dt">Step, s.</param>
    /// <param name="leverArm">IMU position relative to the CG, body axes, m.</param>
    /// <param name="deltaTheta">Δθ, body axes, rad.</param>
    /// <param name="deltaV">Δv (specific force × time), body axes, m/s.</param>
    public static void TrueIncrements(in RigidBodyState s0, in RigidBodyState s1, double t0, double dt, Vec3d leverArm,
        out Vec3d deltaTheta, out Vec3d deltaV)
    {
        var e0 = EcefToInertial(t0);
        var e1 = EcefToInertial(t0 + dt);
        var q0 = e0 * s0.BodyToEcef;
        var q1 = e1 * s1.BodyToEcef;
        deltaTheta = ToRotationVector(q0.Conjugate() * q1);
        var r0 = s0.PointPositionEcef(leverArm);
        var r1 = s1.PointPositionEcef(leverArm);
        var v0 = e0.Rotate(s0.PointVelocityEcef(leverArm) + Vec3d.Cross(Wgs84.EarthRotationEcef, r0));
        var v1 = e1.Rotate(s1.PointVelocityEcef(leverArm) + Vec3d.Cross(Wgs84.EarthRotationEcef, r1));
        var g = 0.5 * (e0.Rotate(Wgs84.GravitationEcef(r0)) + e1.Rotate(Wgs84.GravitationEcef(r1)));
        var dvInertial = v1 - v0 - g * dt;
        var mid = Quatd.Slerp(q0, q1, 0.5);
        deltaV = mid.InverseRotate(dvInertial);
    }

    /// <summary>
    /// Gyrocompass alignment (TRIAD on the two vectors a stationary unit senses): "up" from the mean specific force,
    /// east from Ω × up, north = up × east. The heading error that follows is ε_east/(Ω·cos φ) and the level errors
    /// b_accel/g: they emerge from the measured means, nothing is tabulated.
    /// </summary>
    /// <param name="meanSpecificForce">Mean measured specific force, body axes (points up at rest), m/s².</param>
    /// <param name="meanRate">Mean measured inertial rate, body axes (the Earth's rate at rest), rad/s.</param>
    /// <returns>Attitude body → NED.</returns>
    public static Quatd Gyrocompass(Vec3d meanSpecificForce, Vec3d meanRate)
    {
        var up = meanSpecificForce.Normalized();
        var east = Vec3d.Cross(meanRate, up).Normalized();
        var north = Vec3d.Cross(up, east);
        // Rows of C_b→n are the NED axes expressed in body axes.
        var bodyToNed = Mat3d.FromRows(north, east, -up);
        return Quatd.FromMatrix(bodyToNed).Normalized();
    }
}
