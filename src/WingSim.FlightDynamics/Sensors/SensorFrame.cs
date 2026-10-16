using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;
using WingSim.Environment.Atmosphere;
using WingSim.FlightDynamics.Executive;
using WingSim.Physics.RigidBody;

namespace WingSim.FlightDynamics.Sensors;

/// <summary>
/// The true state every sensor measures, at the end of a step: computed once by <see cref="FlightDynamicsModel.EndStep"/>
/// before the components' <c>PostStep</c> (only when the aircraft has sensors), so the probes, vanes, inertial units and
/// receivers read one consistent truth instead of each recomputing the geodetic position and the air velocity.
/// </summary>
public sealed class SensorFrame
{
    /// <summary>State after the step.</summary>
    public RigidBodyState State { get; private set; }

    /// <summary>State before the step (the start state of the step just integrated).</summary>
    public RigidBodyState PreviousState { get; private set; }

    /// <summary>Simulated time at the end of the step, s.</summary>
    public double Time { get; private set; }

    /// <summary>Step length, s (0 for a publication without time advance).</summary>
    public double Dt { get; private set; }

    /// <summary>Geodetic position of the CG (ellipsoidal height).</summary>
    public GeodeticPosition Geodetic { get; private set; }

    /// <summary>Height of the CG above mean sea level, m.</summary>
    public double AltitudeMsl { get; private set; }

    /// <summary>Rotation NED → ECEF at the CG.</summary>
    public Quatd NedToEcef { get; private set; }

    /// <summary>Attitude: rotation body → NED.</summary>
    public Quatd BodyToNed { get; private set; }

    /// <summary>Velocity of the CG relative to the air mass, body axes, m/s.</summary>
    public Vec3d AirVelocityBody { get; private set; }

    /// <summary>Angular rate relative to the Earth, body axes, rad/s.</summary>
    public Vec3d AngularRateBody { get; private set; }

    /// <summary>Angular acceleration (inertial rates) over the step, body axes, rad/s².</summary>
    public Vec3d AngularAccelerationBody { get; private set; }

    /// <summary>Specific force at the CG (first RK stage of the step), body axes, m/s².</summary>
    public Vec3d SpecificForceBody { get; private set; }

    /// <summary>Freestream static pressure at the CG, Pa (the step's atmosphere, carried to the end-of-step height).</summary>
    public double StaticPressure { get; private set; }

    /// <summary>Freestream static temperature, K.</summary>
    public double StaticTemperature { get; private set; }

    /// <summary>Air density, kg/m³.</summary>
    public double Density { get; private set; }

    /// <summary>Dynamic viscosity of the air, Pa·s.</summary>
    public double Viscosity { get; private set; }

    /// <summary>Speed of sound, m/s.</summary>
    public double SpeedOfSound { get; private set; }

    /// <summary>True airspeed, m/s.</summary>
    public double TrueAirspeed { get; private set; }

    /// <summary>Freestream Mach number.</summary>
    public double Mach { get; private set; }

    /// <summary>Freestream impact pressure q_c = p_t − p (isentropic below Mach 1, Rayleigh above), Pa.</summary>
    public double ImpactPressure { get; private set; }

    /// <summary>Dynamic pressure q̄ = ½ρV², Pa.</summary>
    public double DynamicPressure { get; private set; }

    /// <summary>Angle of attack at the CG, rad.</summary>
    public double Alpha { get; private set; }

    /// <summary>Sideslip angle at the CG, rad.</summary>
    public double Beta { get; private set; }

    /// <summary>The atmosphere of the step (at the CG, start of step).</summary>
    public AtmosphereSample Air { get; private set; }

    /// <summary>Centre of gravity, datum coordinates.</summary>
    public Vec3d Cg { get; private set; }

    /// <summary>
    /// Date of the flight as a decimal year (the magnetic field drifts ≈ 0.1°/year): set by the simulation from the
    /// session's date; 2026.5 by default.
    /// </summary>
    public double DecimalYear { get; set; } = 2026.5;

    /// <summary>A new flight: the frame as a just-created one holds it (no step measured yet); the date is kept.</summary>
    public void Reset()
    {
        PreviousState = State = default;
        Time = Dt = AltitudeMsl = 0;
        Geodetic = default;
        NedToEcef = BodyToNed = default;
        AirVelocityBody = AngularRateBody = AngularAccelerationBody = SpecificForceBody = Cg = Vec3d.Zero;
        StaticPressure = StaticTemperature = Density = Viscosity = SpeedOfSound = TrueAirspeed = Mach = ImpactPressure = 0;
        DynamicPressure = Alpha = Beta = 0;
        Air = default;
    }

    /// <summary>Fills the frame for the state at the end of a step.</summary>
    /// <param name="previous">State at the start of the step.</param>
    /// <param name="state">State at the end of the step.</param>
    /// <param name="step">The step's environment.</param>
    /// <param name="specificForceBody">Specific force at the CG, body axes, m/s².</param>
    /// <param name="time">Time at the end of the step, s.</param>
    /// <param name="dt">Step length, s.</param>
    public void Update(in RigidBodyState previous, in RigidBodyState state, StepContext step, Vec3d specificForceBody, double time, double dt)
    {
        PreviousState = previous;
        State = state;
        Time = time;
        Dt = dt;
        Cg = step.Cg;
        var geo = state.Geodetic;
        Geodetic = geo;
        AltitudeMsl = geo.Height - step.GeoidUndulation;
        NedToEcef = Wgs84.NedToEcef(geo.Latitude, geo.Longitude);
        BodyToNed = NedToEcef.Conjugate() * state.BodyToEcef;
        var air = step.Air;
        Air = air;
        // The step's atmosphere was sampled at the start-of-step height: carry the pressure hydrostatically to the end.
        double dz = AltitudeMsl - step.AltitudeMsl;
        StaticPressure = air.Pressure * Math.Exp(-9.80665 * dz / (StandardAtmosphere.GasConstant * air.Temperature));
        StaticTemperature = air.Temperature;
        Density = air.Density;
        Viscosity = air.DynamicViscosity;
        SpeedOfSound = air.SpeedOfSound;
        var windEcef = step.NedToEcef.Rotate(step.WindNed);
        var vAir = state.BodyToEcef.InverseRotate(state.VelocityEcef - windEcef);
        AirVelocityBody = vAir;
        double tas = vAir.Length;
        TrueAirspeed = tas;
        Mach = tas / SpeedOfSound;
        ImpactPressure = Core.AirData.StandardAirData.ImpactPressure(Mach, StaticPressure);
        DynamicPressure = 0.5 * Density * tas * tas;
        Alpha = tas > 1 ? Math.Atan2(vAir.Z, vAir.X) : 0;
        Beta = tas > 1 ? Math.Asin(Math.Clamp(vAir.Y / tas, -1, 1)) : 0;
        AngularRateBody = state.AngularVelocityRelativeToEarthBody;
        AngularAccelerationBody = dt > 0 ? (state.AngularVelocityBody - previous.AngularVelocityBody) / dt : Vec3d.Zero;
        SpecificForceBody = specificForceBody;
    }

    /// <summary>Velocity relative to the air of a point fixed to the airframe (datum coordinates), body axes, m/s.</summary>
    /// <param name="datumPosition">The point, datum coordinates, m.</param>
    /// <returns>Local air velocity (rigid-body kinematics, no flow-field perturbation), m/s.</returns>
    public Vec3d AirVelocityAt(Vec3d datumPosition) => AirVelocityBody + Vec3d.Cross(AngularRateBody, datumPosition - Cg);

    /// <summary>
    /// Specific force at a point fixed to the airframe (datum coordinates), body axes, m/s²:
    /// f = f_cg + ω̇ × r + ω × (ω × r) (JSBSim <c>FGAccelerometer::Run</c>).
    /// </summary>
    /// <param name="datumPosition">The point, datum coordinates, m.</param>
    /// <returns>Specific force at the point, m/s².</returns>
    public Vec3d SpecificForceAt(Vec3d datumPosition)
    {
        var r = datumPosition - Cg;
        var w = State.AngularVelocityBody;
        return SpecificForceBody + Vec3d.Cross(AngularAccelerationBody, r) + Vec3d.Cross(w, Vec3d.Cross(w, r));
    }

    /// <summary>
    /// Freestream static pressure at the height of a point fixed to the airframe, Pa: the CG's pressure carried
    /// hydrostatically over the point's height above the CG (a static port 2 m below the CG reads ≈ 24 Pa more).
    /// </summary>
    /// <param name="datumPosition">The point, datum coordinates, m.</param>
    /// <returns>Pressure, Pa.</returns>
    public double StaticPressureAt(Vec3d datumPosition)
    {
        double down = BodyToNed.Rotate(datumPosition - Cg).Z;
        return StaticPressure * Math.Exp(9.80665 * down / (StandardAtmosphere.GasConstant * StaticTemperature));
    }
}
