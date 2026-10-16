using WingSim.Core.Mathematics;
using WingSim.Core.Units;
using WingSim.Environment.Atmosphere;
using WingSim.FlightDynamics.Executive;
using WingSim.Physics.RigidBody;
using WingSim.Sdk.Variables;

namespace WingSim.FlightDynamics.Auxiliary;

/// <summary>
/// Publishes the standard flight variables after each step (the JSBSim <c>FGAuxiliary</c> outputs): <c>airdata.*</c>
/// (TAS, CAS, EAS, Mach, α, β, α̇, β̇, altitudes, VS, OAT, q̄, the static and pitot total pressures), <c>attitude.*</c>, <c>motion.*</c> (track, ground
/// speed, flight-path angle, nx/ny/nz at the CG and at the pilot's eye, body rates) and <c>position.*</c>. Every
/// instrument, script and UI can rely on these names whatever the aircraft.
/// </summary>
public sealed class AirDataPublisher
{
    private VariableBus _bus = null!;
    private VarHandle _tas, _ias, _mach, _alpha, _beta, _altFt, _altMsl, _agl, _vs, _oat, _qbar;
    private VarHandle _pitch, _roll, _heading, _track, _gs, _nz, _p, _q, _r, _lat, _lon, _baro, _groundSpeed;
    private VarHandle _eas, _gamma, _alphaDot, _betaDot, _nx, _ny, _pilotNx, _pilotNy, _pilotNz, _alphaValid;
    private VarHandle _staticPressure, _totalPressure;

    // Derived-rate state: α and β of the previous step, body rate at the start of this step.
    private double _previousAlpha, _previousBeta;
    private bool _previousAirDataValid;
    private Vec3d _rateAtStepStart;

    /// <summary>
    /// Calibrated airspeed below which the measured angle of attack is invalid, kt. A vane needs airflow to align, and the
    /// air data computers flag the AoA as not computed at low speed: on the Airbus fly-by-wire family, when the CAS of
    /// all three ADRs is below 60 kt their angle-of-attack values are invalid and the stall warning is inhibited (BEA,
    /// final report on the accident to the A330-203 F-GZCP, AF447, July 2012: the stall warning logic). Default 60 kt,
    /// the Airbus threshold; [est] for other types, whose vanes have the same physics.
    /// </summary>
    public double AlphaValidMinimumCasKt { get; set; } = 60;

    /// <summary>A new flight: no previous step for the α̇/β̇ derivatives.</summary>
    public void Reset()
    {
        _previousAlpha = _previousBeta = 0;
        _previousAirDataValid = false;
        _rateAtStepStart = Vec3d.Zero;
    }

    /// <summary>Registers the standard outputs and the altimeter setting input.</summary>
    public void Bind(VariableBus bus)
    {
        _bus = bus;
        const string o = "airdata";
        _tas = bus.Register("airdata.tas_mps", "m/s", 0, o);
        _ias = bus.Register("airdata.ias_kt", "kt", 0, o);
        _mach = bus.Register("airdata.mach", "", 0, o);
        _alpha = bus.Register("airdata.alpha_deg", "deg", 0, o);
        _beta = bus.Register("airdata.beta_deg", "deg", 0, o);
        _alphaValid = bus.Register("airdata.alpha_valid", "bool", 0, o,
            "The measured angle of attack is valid (CAS above the air data computers' threshold); α itself is the true value");
        _altFt = bus.Register("airdata.altitude_ft", "ft", 0, o, "Indicated altitude for the altimeter setting");
        _altMsl = bus.Register("airdata.altitude_msl_m", "m", 0, o, "True altitude");
        _agl = bus.Register("airdata.height_agl_m", "m", 0, o);
        _vs = bus.Register("airdata.vs_fpm", "ft/min", 0, o);
        _oat = bus.Register("airdata.oat_c", "°C", 15, o);
        _qbar = bus.Register("airdata.qbar_pa", "Pa", 0, o);
        _staticPressure = bus.Register("airdata.static_pressure_pa", "Pa", 101325, o, "Free-stream static pressure (what a perfect static port senses)");
        _totalPressure = bus.Register("airdata.total_pressure_pa", "Pa", 101325, o,
            "Pitot total pressure: static + isentropic impact pressure, subsonic (what a perfect pitot probe senses)");
        _baro = bus.Register("controls.altimeter_hpa", "hPa", 1013.25, "package", "Altimeter setting");
        _pitch = bus.Register("attitude.pitch_deg", "deg", 0, o);
        _roll = bus.Register("attitude.roll_deg", "deg", 0, o);
        _heading = bus.Register("attitude.heading_deg", "deg", 0, o, "True heading");
        _track = bus.Register("motion.track_deg", "deg", 0, o);
        _gs = bus.Register("motion.groundspeed_kt", "kt", 0, o);
        _groundSpeed = bus.Register("gear.ground_speed_mps", "m/s", 0, o);
        _nz = bus.Register("motion.load_factor", "g", 1, o);
        _p = bus.Register("motion.p_dps", "deg/s", 0, o);
        _q = bus.Register("motion.q_dps", "deg/s", 0, o);
        _r = bus.Register("motion.r_dps", "deg/s", 0, o);
        _lat = bus.Register("position.lat_deg", "deg", 0, o);
        _lon = bus.Register("position.lon_deg", "deg", 0, o);
        _eas = bus.Register("airdata.eas_kt", "kt", 0, o, "Equivalent airspeed");
        _gamma = bus.Register("motion.flight_path_deg", "deg", 0, o, "Flight-path angle relative to the ground, + climbing");
        _alphaDot = bus.Register("airdata.alpha_dot_dps", "deg/s", 0, o, "Rate of change of the angle of attack");
        _betaDot = bus.Register("airdata.beta_dot_dps", "deg/s", 0, o, "Rate of change of the sideslip angle");
        _nx = bus.Register("motion.nx", "g", 0, o, "Specific force along body X at the CG (+ forward)");
        _ny = bus.Register("motion.ny", "g", 0, o, "Specific force along body Y at the CG (+ right)");
        _pilotNx = bus.Register("motion.pilot.nx", "g", 0, o, "Specific force along body X at the pilot's eye (+ forward)");
        _pilotNy = bus.Register("motion.pilot.ny", "g", 0, o, "Specific force along body Y at the pilot's eye (+ right)");
        _pilotNz = bus.Register("motion.pilot.load_factor", "g", 1, o, "Load factor (−Z specific force) at the pilot's eye");
    }

    /// <summary>Remembers the body rate at the start of the step (for ω̇ at the pilot's eye).</summary>
    public void BeginStep(in RigidBodyState state) => _rateAtStepStart = state.AngularVelocityBody;

    /// <summary>Publishes the flight variables for the state at the end of a step and returns the air data.</summary>
    /// <param name="state">State after the step.</param>
    /// <param name="step">The step's environment (atmosphere, wind, NED frame, height above ground).</param>
    /// <param name="specificForceBody">Specific force at the CG from the first RK stage, body axes, m/s².</param>
    /// <param name="cg">Centre of gravity, datum coordinates.</param>
    /// <param name="pilotEye">Pilot's eye point, datum coordinates, or null.</param>
    /// <param name="dt">Step length, s (0 for a publication without time advance).</param>
    /// <returns>The air data of the published state.</returns>
    public AirData Publish(in RigidBodyState state, StepContext step, Vec3d specificForceBody, Vec3d cg, Vec3d? pilotEye, double dt)
    {
        var air = step.Air;
        var windEcef = step.NedToEcef.Rotate(step.WindNed);
        var vAir = state.BodyToEcef.InverseRotate(state.VelocityEcef - windEcef);
        var airData = AirData.Compute(air, vAir, vAir.Length);
        double tas = airData.TrueAirspeed;
        double mach = airData.Mach;

        var bodyToNed = step.NedToEcef.Conjugate() * state.BodyToEcef;
        var (roll, pitch, yaw) = bodyToNed.ToEuler();
        var vNed = step.NedToEcef.InverseRotate(state.VelocityEcef);
        double gs = Math.Sqrt(vNed.X * vNed.X + vNed.Y * vNed.Y);
        var omega = state.AngularVelocityRelativeToEarthBody;
        var geo = state.Geodetic;

        _bus[_tas] = tas;
        _bus[_ias] = airData.CalibratedAirspeed * Units.MpsToKnots;
        _bus[_mach] = mach;
        _bus[_alpha] = airData.Alpha * MathUtil.RadToDeg;
        _bus[_beta] = airData.Beta * MathUtil.RadToDeg;
        _bus[_alphaValid] = airData.CalibratedAirspeed * Units.MpsToKnots >= AlphaValidMinimumCasKt ? 1 : 0;
        _bus[_altMsl] = geo.Height - step.GeoidUndulation; // orthometric, with N of the step start (it moves < 1 mm per step)
        _bus[_altFt] = AtmosphereModel.IndicatedAltitude(air.Pressure, _bus[_baro] * 100) * Units.MetersToFeet;
        _bus[_agl] = step.HeightAboveGround;
        _bus[_vs] = -vNed.Z * Units.MpsToFeetPerMinute;
        _bus[_oat] = air.Temperature - Units.CelsiusToKelvinOffset;
        _bus[_qbar] = airData.DynamicPressure;
        _bus[_staticPressure] = air.Pressure;
        _bus[_totalPressure] = air.Pressure + AirDataRelations.ImpactPressure(air.Pressure, mach);
        _bus[_pitch] = pitch * MathUtil.RadToDeg;
        _bus[_roll] = roll * MathUtil.RadToDeg;
        _bus[_heading] = MathUtil.Wrap2Pi(yaw) * MathUtil.RadToDeg;
        _bus[_track] = gs > 0.5 ? MathUtil.Wrap2Pi(Math.Atan2(vNed.Y, vNed.X)) * MathUtil.RadToDeg : _bus[_heading];
        _bus[_gs] = gs * Units.MpsToKnots;
        _bus[_groundSpeed] = Vec3d.Dot(state.VelocityBody, Vec3d.UnitX);
        _bus[_nz] = -specificForceBody.Z / Units.StandardGravity;
        _bus[_p] = omega.X * MathUtil.RadToDeg;
        _bus[_q] = omega.Y * MathUtil.RadToDeg;
        _bus[_r] = omega.Z * MathUtil.RadToDeg;
        _bus[_lat] = geo.LatitudeDegrees;
        _bus[_lon] = geo.LongitudeDegrees;
        PublishDerived(state, airData, vNed, gs, specificForceBody, cg, pilotEye, dt);
        return airData;
    }

    /// <summary>
    /// EAS, flight-path angle, α̇/β̇ (backward difference over the step), specific force along X and Y at the CG, and the
    /// specific force at the pilot's eye (<c>f_pilot = f_cg + ω̇ × r + ω × (ω × r)</c>, inertial rates, ω̇ over the step).
    /// </summary>
    private void PublishDerived(in RigidBodyState state, in AirData airData, Vec3d vNed, double groundSpeed,
        Vec3d specificForceBody, Vec3d cg, Vec3d? pilotEye, double dt)
    {
        _bus[_eas] = airData.EquivalentAirspeed * Units.MpsToKnots;
        _bus[_gamma] = groundSpeed > 0.1 || Math.Abs(vNed.Z) > 0.1 ? Math.Atan2(-vNed.Z, groundSpeed) * MathUtil.RadToDeg : 0;
        bool rates = dt > 0 && _previousAirDataValid;
        _bus[_alphaDot] = rates ? (airData.Alpha - _previousAlpha) / dt * MathUtil.RadToDeg : 0;
        _bus[_betaDot] = rates ? (airData.Beta - _previousBeta) / dt * MathUtil.RadToDeg : 0;
        _previousAlpha = airData.Alpha;
        _previousBeta = airData.Beta;
        _previousAirDataValid = dt > 0;

        var f = specificForceBody;
        _bus[_nx] = f.X / Units.StandardGravity;
        _bus[_ny] = f.Y / Units.StandardGravity;
        if (pilotEye is { } eye)
        {
            var r = eye - cg;
            var omega = state.AngularVelocityBody;
            var omegaDot = dt > 0 ? (omega - _rateAtStepStart) / dt : Vec3d.Zero;
            var pilot = f + Vec3d.Cross(omegaDot, r) + Vec3d.Cross(omega, Vec3d.Cross(omega, r));
            _bus[_pilotNx] = pilot.X / Units.StandardGravity;
            _bus[_pilotNy] = pilot.Y / Units.StandardGravity;
            _bus[_pilotNz] = -pilot.Z / Units.StandardGravity;
        }
        else
        {
            _bus[_pilotNx] = _bus[_nx];
            _bus[_pilotNy] = _bus[_ny];
            _bus[_pilotNz] = _bus[_nz];
        }
    }
}
