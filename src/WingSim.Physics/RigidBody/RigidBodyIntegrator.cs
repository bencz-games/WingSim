using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;

namespace WingSim.Physics.RigidBody;

/// <summary>
/// Supplies external loads for the rigid body. Evaluated several times per step (RK4 stages), so
/// implementations must be side-effect free except when <c>isFirstStage</c> is true, which is the stage
/// evaluated at the start-of-step state and may be used to record diagnostics.
/// </summary>
public interface IForceModel
{
    /// <summary>Returns aerodynamic, propulsive and contact loads (gravity excluded) about the CG in body axes.</summary>
    Wrench ComputeLoads(in RigidBodyState state, double time, bool isFirstStage);

    /// <summary>Angular momentum of internal spinning parts (rotors, fans) in body axes, for gyroscopic coupling.</summary>
    Vec3d InternalAngularMomentumBody { get; }
}

/// <summary>
/// Classic 4th order Runge-Kutta integration of the rigid body equations of motion written in the
/// rotating ECEF frame (Coriolis + centrifugal terms included, J2 gravity).
/// </summary>
public static class RigidBodyIntegrator
{
    private readonly record struct Derivative(Vec3d Velocity, Vec3d Acceleration, Quatd AttitudeRate, Vec3d AngularAcceleration);

    /// <summary>Advances the state by one fixed step with four load evaluations (gravity is added here, not by the force model).</summary>
    /// <param name="s0">State at the start of the step.</param>
    /// <param name="mass">Mass properties, constant over the step.</param>
    /// <param name="forces">Load model evaluated at each RK stage.</param>
    /// <param name="time">Simulation time at the start of the step, s.</param>
    /// <param name="dt">Step length, s.</param>
    /// <returns>The state at <c>time + dt</c>.</returns>
    public static RigidBodyState Step(in RigidBodyState s0, in MassProperties mass, IForceModel forces, double time, double dt)
    {
        var k1 = Evaluate(s0, mass, forces, time, true);
        var s1 = Advance(s0, k1, dt * 0.5);
        var k2 = Evaluate(s1, mass, forces, time + dt * 0.5, false);
        var s2 = Advance(s0, k2, dt * 0.5);
        var k3 = Evaluate(s2, mass, forces, time + dt * 0.5, false);
        var s3 = Advance(s0, k3, dt);
        var k4 = Evaluate(s3, mass, forces, time + dt, false);

        double w = dt / 6.0;
        return new RigidBodyState(
            s0.PositionEcef + (k1.Velocity + 2.0 * (k2.Velocity + k3.Velocity) + k4.Velocity) * w,
            s0.VelocityEcef + (k1.Acceleration + 2.0 * (k2.Acceleration + k3.Acceleration) + k4.Acceleration) * w,
            (s0.BodyToEcef + (k1.AttitudeRate + (k2.AttitudeRate + k3.AttitudeRate) * 2.0 + k4.AttitudeRate) * w).Normalized(),
            s0.AngularVelocityBody + (k1.AngularAcceleration + 2.0 * (k2.AngularAcceleration + k3.AngularAcceleration) + k4.AngularAcceleration) * w);
    }

    /// <summary>Total specific force (load factor vector times g) felt by the body, in body axes.</summary>
    public static Vec3d SpecificForceBody(in Wrench loads, in MassProperties mass) => loads.Force / mass.Mass;

    private static RigidBodyState Advance(in RigidBodyState s, in Derivative d, double h) => new(
        s.PositionEcef + d.Velocity * h,
        s.VelocityEcef + d.Acceleration * h,
        (s.BodyToEcef + d.AttitudeRate * h).Normalized(),
        s.AngularVelocityBody + d.AngularAcceleration * h);

    private static Derivative Evaluate(in RigidBodyState s, in MassProperties mass, IForceModel forces, double time, bool first)
    {
        var loads = forces.ComputeLoads(s, time, first);
        var omegaEarth = Wgs84.EarthRotationEcef;

        // Translational: a = F/m + g - 2Ω×v - Ω×(Ω×r)
        var forceEcef = s.BodyToEcef.Rotate(loads.Force);
        var accel = forceEcef / mass.Mass
                    + Wgs84.GravitationEcef(s.PositionEcef)
                    - 2.0 * Vec3d.Cross(omegaEarth, s.VelocityEcef)
                    - Vec3d.Cross(omegaEarth, Vec3d.Cross(omegaEarth, s.PositionEcef));

        // Rotational (Euler): I ω̇ = M - ω × (I ω + h_internal)
        var omega = s.AngularVelocityBody;
        var angularMomentum = mass.Inertia * omega + forces.InternalAngularMomentumBody;
        var angularAccel = mass.InverseInertia * (loads.Moment - Vec3d.Cross(omega, angularMomentum));

        // Attitude relative to ECEF evolves with the body rate relative to the Earth.
        var omegaRelative = omega - s.BodyToEcef.InverseRotate(omegaEarth);
        return new Derivative(s.VelocityEcef, accel, s.BodyToEcef.Derivative(omegaRelative), angularAccel);
    }
}
