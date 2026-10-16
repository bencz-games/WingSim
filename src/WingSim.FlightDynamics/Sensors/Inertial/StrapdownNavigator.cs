using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;

namespace WingSim.FlightDynamics.Sensors.Inertial;

/// <summary>
/// Strapdown inertial navigation in the inertial frame (Titterton &amp; Weston, "Strapdown Inertial Navigation
/// Technology", 2nd ed., 2004, §3.3): the attitude quaternion body → inertial advanced by the gyros' Δθ, the inertial
/// velocity by the accelerometers' Δv rotated at mid-step plus the J2 gravitation (trapezoidal, with a predicted end
/// position), the position by the trapezoidal velocity. Double precision, allocation-free.
/// <para>
/// Nothing about drift is tabulated: the Schuler oscillation (84.4 min), the position error growth of ≈ 1 NM/h of a
/// navigation-grade unit and the heading error of a gyrocompass alignment emerge from the sensor errors integrated
/// through the same Earth model the flight dynamics use. The vertical channel, unstable on its own, is damped by a
/// third-order baro-inertial loop (Titterton §4.4.4: h' = v_up − k₁e, v_up' = a_up − k₂e − δa, δa' = k₃e, e = h − h_baro,
/// a triple pole at −1/τ).
/// </para>
/// </summary>
public sealed class StrapdownNavigator
{
    private Quatd _bodyToInertial = Quatd.Identity;
    private Vec3d _position, _velocity;
    // The inertial frame is the one that coincided with ECEF when the solution started (any inertial frame serves): its
    // angle is the time since then, so the solution does not depend on the session clock's absolute value.
    private double _epoch, _time, _verticalBias;

    /// <summary>Simulation time of the solution, s.</summary>
    public double Time => _epoch + _time;

    /// <summary>Attitude body → inertial.</summary>
    public Quatd BodyToInertial => _bodyToInertial;

    /// <summary>Position of the unit, ECEF, m.</summary>
    public Vec3d PositionEcef => InertialMath.EcefToInertial(_time).InverseRotate(_position);

    /// <summary>Attitude body → ECEF.</summary>
    public Quatd BodyToEcef => InertialMath.EcefToInertial(_time).Conjugate() * _bodyToInertial;

    /// <summary>Velocity relative to the Earth, ECEF axes, m/s.</summary>
    public Vec3d VelocityEcef
    {
        get
        {
            var e = InertialMath.EcefToInertial(_time);
            var r = e.InverseRotate(_position);
            return e.InverseRotate(_velocity) - Vec3d.Cross(Wgs84.EarthRotationEcef, r);
        }
    }

    /// <summary>Vertical acceleration correction estimated by the baro-inertial loop, m/s².</summary>
    public double VerticalBias => _verticalBias;

    /// <summary>Starts the solution at a state (alignment or re-initialisation).</summary>
    /// <param name="time">Simulation time, s.</param>
    /// <param name="positionEcef">Position, ECEF, m.</param>
    /// <param name="velocityEcef">Velocity relative to the Earth, ECEF axes, m/s.</param>
    /// <param name="bodyToEcef">Attitude body → ECEF.</param>
    public void Initialise(double time, Vec3d positionEcef, Vec3d velocityEcef, Quatd bodyToEcef)
    {
        _epoch = time;
        _time = 0;
        var e = Quatd.Identity;
        _position = e.Rotate(positionEcef);
        _velocity = e.Rotate(velocityEcef + Vec3d.Cross(Wgs84.EarthRotationEcef, positionEcef));
        _bodyToInertial = (e * bodyToEcef).Normalized();
        _verticalBias = 0;
    }

    /// <summary>Gravitation in the inertial frame at an inertial position and time.</summary>
    private static Vec3d Gravitation(Vec3d positionInertial, double time)
    {
        var e = InertialMath.EcefToInertial(time);
        return e.Rotate(Wgs84.GravitationEcef(e.InverseRotate(positionInertial)));
    }

    /// <summary>Advances the solution by one IMU interval.</summary>
    /// <param name="deltaTheta">Measured attitude increment, body axes, rad.</param>
    /// <param name="deltaV">Measured specific-force velocity increment, body axes, m/s.</param>
    /// <param name="dt">Interval, s.</param>
    /// <param name="baroAltitude">Altitude of the barometric reference, m, or NaN (vertical channel undamped).</param>
    /// <param name="loopTimeConstant">Time constant of the baro-inertial loop, s.</param>
    public void Update(Vec3d deltaTheta, Vec3d deltaV, double dt, double baroAltitude, double loopTimeConstant)
    {
        var q0 = _bodyToInertial;
        var q1 = (q0 * InertialMath.FromRotationVector(deltaTheta)).Normalized();
        var dv = Quatd.Slerp(q0, q1, 0.5).Rotate(deltaV);
        var g0 = Gravitation(_position, _time);
        var predicted = _position + _velocity * dt + 0.5 * (dv + g0 * dt) * dt;
        var g1 = Gravitation(predicted, _time + dt);
        var v1 = _velocity + dv + 0.5 * (g0 + g1) * dt;
        var r1 = _position + 0.5 * (_velocity + v1) * dt;
        _time += dt;
        if (!double.IsNaN(baroAltitude))
        {
            var e = InertialMath.EcefToInertial(_time);
            var geo = Wgs84.EcefToGeodetic(e.InverseRotate(r1));
            var up = e.Rotate(Wgs84.UpEcef(geo.Latitude, geo.Longitude));
            double err = geo.Height - baroAltitude;
            double tau = Math.Max(loopTimeConstant, 1);
            double k1 = 3 / tau, k2 = 3 / (tau * tau), k3 = 1 / (tau * tau * tau);
            r1 -= up * (k1 * err * dt);
            v1 -= up * ((k2 * err + _verticalBias) * dt);
            _verticalBias += k3 * err * dt;
        }
        _bodyToInertial = q1;
        _velocity = v1;
        _position = r1;
    }
}
