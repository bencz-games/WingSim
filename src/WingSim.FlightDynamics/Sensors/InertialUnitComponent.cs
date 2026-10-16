using WingSim.Core.AirData;
using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;
using WingSim.Core.Units;
using WingSim.FlightDynamics.Executive;
using WingSim.FlightDynamics.Sensors.Inertial;
using WingSim.Physics.RigidBody;
using WingSim.Sdk.Control;
using WingSim.Sdk.Scripting;
using WingSim.Sdk.Variables;

namespace WingSim.FlightDynamics.Sensors;

/// <summary>Operating mode of an inertial reference unit (the value of <c>iru.N.mode</c>).</summary>
public enum InertialMode
{
    /// <summary>Unpowered: no output.</summary>
    Off = 0,

    /// <summary>Gyrocompass alignment on the ground: the aircraft must not move.</summary>
    Align = 1,

    /// <summary>Navigation: attitude, heading, velocity, position.</summary>
    Nav = 2,

    /// <summary>Attitude reference only (navigation lost): attitude levelled by the accelerometers, heading free.</summary>
    Att = 3,

    /// <summary>Alignment impossible (latitude) or unit failed.</summary>
    Fault = 4,
}

/// <summary>
/// A strapdown inertial reference unit (<c>"type": "sensor.inertial_unit"</c>, research 14 A4 §4), the IR part of an
/// ADIRU or the IRS of a Boeing.
/// <list type="bullet">
/// <item>Measurement: the exact increments an ideal IMU at the unit's position feels over each step
/// (<see cref="InertialMath.TrueIncrements"/>: the inertial attitude change and the specific force with the lever arm,
/// as JSBSim's <c>FGAccelerometer</c>/<c>FGGyro</c> read <c>GetPQRi</c> and the body acceleration), corrupted by the
/// unit's navigation-grade errors (<see cref="InertialSensorErrors"/>).</item>
/// <item>Navigation: <see cref="StrapdownNavigator"/> at the physics rate, the vertical channel damped by the static
/// pressure (<c>staticPressureVar</c>). Drift, Schuler and the alignment errors emerge.</item>
/// <item>Alignment: with the selector at ALIGN or NAV the unit gyrocompasses for the package's time at that latitude;
/// motion beyond the limit restarts it, rocking (gusts, loading) slows it, above the maximum latitude it cannot align.
/// A placement (new flight, in-air start) finds the unit aligned at its present position, with the residual errors of a
/// real alignment at that attitude.</item>
/// <item>ATT mode: attitude by the gyros with a slow accelerometer levelling loop, heading frozen at entry and then
/// drifting with the gyros; no position or velocity.</item>
/// </list>
/// Outputs <c>iru.N.*</c> in SI (the IR script converts and transmits them as <c>ir.N.*</c>); failure
/// <c>failures.ir.N</c>: 1 = unit fault, 2 = gyro drift (1°/h).
/// </summary>
public sealed class InertialUnitComponent : SensorComponent
{
    private const double LevellingTimeConstant = 90;
    private readonly InertialUnitDefinition _def;
    private readonly Vec3d _position;
    private readonly StrapdownNavigator _nav = new();
    private readonly InertialSensorErrors _errors;
    private readonly LookupTable1D _alignTime;
    private VariableBus _bus = null!;
    private VarHandle _modeSelector, _staticPressure;
    private VarRef _failure;
    private VarHandle _mode, _alignRemaining, _alignFault, _valid, _lat, _lon, _alt, _vn, _ve, _vd, _roll, _pitch, _heading;
    private VarHandle _p, _q, _r, _nx, _ny, _nz;

    private InertialMode _modeState = InertialMode.Off;
    private bool _initialised, _aligned;
    private RigidBodyState _lastState;
    private double _alignElapsed, _alignNeeded, _rockRms;
    private Vec3d _alignForce, _alignRate, _alignStart;
    private int _alignSamples;
    private Quatd _attBodyToNed;
    private double _attLatitude;
    private Vec3d _rate, _force;

    /// <summary>Builds the unit.</summary>
    /// <param name="definition">The <c>sensor.inertial_unit</c> entry.</param>
    public InertialUnitComponent(InertialUnitDefinition definition) : base(definition.Name)
    {
        _def = definition;
        _position = Vec(definition.Position);
        _errors = new InertialSensorErrors(definition.Errors, definition.Seed * 0x9E37_79B9UL + (ulong)definition.Index);
        _alignTime = new LookupTable1D(definition.AlignTime.Select(p => p[0]).ToArray(), definition.AlignTime.Select(p => p[1]).ToArray());
    }

    /// <summary>The unit's sensor errors (tests and error studies).</summary>
    public InertialSensorErrors Errors => _errors;

    /// <summary>The navigation solution.</summary>
    public StrapdownNavigator Navigator => _nav;

    /// <summary>Current mode.</summary>
    public InertialMode Mode => _modeState;

    /// <summary>Attitude the unit indicates, body → NED at its own position (NAV and ATT).</summary>
    public Quatd IndicatedBodyToNed { get; private set; } = Quatd.Identity;

    /// <summary>Seconds of alignment still needed (0 when aligned or not aligning).</summary>
    public double AlignRemaining => _modeState == InertialMode.Align ? Math.Max(0, _alignNeeded - _alignElapsed) : 0;

    /// <inheritdoc />
    public override void Bind(VariableBus bus)
    {
        _bus = bus;
        int n = _def.Index;
        string o = Name;
        _modeSelector = _def.ModeVar.Length > 0
            ? bus.Register(_def.ModeVar, "", _def.ModeInitial, "package", "IR mode selector: 0 OFF, 1 ALIGN, 2 NAV, 3 ATT")
            : VarHandle.Invalid;
        _staticPressure = _def.StaticPressureVar.Length > 0 ? bus.Register(_def.StaticPressureVar, "Pa", 101325) : VarHandle.Invalid;
        _failure = RegisterFailure(bus, $"failures.ir.{n}", $"IR {n}: 1 unit fault, 2 gyro drift");
        string p = $"iru.{n}.";
        _mode = bus.Register(p + "mode", "", 0, o, "0 OFF, 1 ALIGN, 2 NAV, 3 ATT, 4 FAULT");
        _alignRemaining = bus.Register(p + "align_remaining_s", "s", 0, o);
        _alignFault = bus.Register(p + "align_fault", "bool", 0, o, "Alignment impossible or disturbed (latitude, motion)");
        _valid = bus.Register(p + "valid", "", 1, o, "SensorValidity of the navigation outputs: 0 normal, 1 NCD, 2 failure");
        _lat = bus.Register(p + "lat_deg", "deg", 0, o);
        _lon = bus.Register(p + "lon_deg", "deg", 0, o);
        _alt = bus.Register(p + "alt_m", "m", 0, o, "Baro-inertial altitude");
        _vn = bus.Register(p + "vn_mps", "m/s", 0, o);
        _ve = bus.Register(p + "ve_mps", "m/s", 0, o);
        _vd = bus.Register(p + "vd_mps", "m/s", 0, o);
        _roll = bus.Register(p + "roll_deg", "deg", 0, o);
        _pitch = bus.Register(p + "pitch_deg", "deg", 0, o);
        _heading = bus.Register(p + "heading_true_deg", "deg", 0, o);
        _p = bus.Register(p + "p_dps", "deg/s", 0, o, "Body roll rate (inertial)");
        _q = bus.Register(p + "q_dps", "deg/s", 0, o);
        _r = bus.Register(p + "r_dps", "deg/s", 0, o);
        _nx = bus.Register(p + "nx", "g", 0, o, "Specific force along body X at the unit");
        _ny = bus.Register(p + "ny", "g", 0, o);
        _nz = bus.Register(p + "nz", "g", 1, o, "Load factor (−Z specific force) at the unit");
    }

    /// <inheritdoc />
    public override void Repair() => _initialised = false;

    private int Selector => _modeSelector.IsValid ? (int)Math.Round(_bus[_modeSelector]) : 2;

    /// <summary>Barometric altitude for the vertical channel, m (ellipsoidal height scale), or NaN.</summary>
    private double BaroAltitude() =>
        _staticPressure.IsValid && _bus[_staticPressure] > 100
            ? StandardAirData.PressureAltitude(_bus[_staticPressure])
            : double.NaN;

    /// <summary>
    /// The alignment a stationary unit at this attitude would reach: the gyrocompass solution from the mean of what its
    /// biased sensors read at rest (gravity and the Earth's rate), noise averaged out.
    /// </summary>
    private Quatd StationaryAlignment(in RigidBodyState state, Vec3d lever)
    {
        var r = state.PointPositionEcef(lever);
        var gravity = Wgs84.GravitationEcef(r) - Vec3d.Cross(Wgs84.EarthRotationEcef, Vec3d.Cross(Wgs84.EarthRotationEcef, r));
        var dv = state.BodyToEcef.InverseRotate(-gravity);
        var dth = state.BodyToEcef.InverseRotate(Wgs84.EarthRotationEcef);
        bool noise = _errors.NoiseOff;
        _errors.NoiseOff = true;
        _errors.Apply(ref dth, ref dv, 1.0);
        _errors.NoiseOff = noise;
        return InertialMath.Gyrocompass(dv, dth);
    }

    /// <summary>Starts navigating from the true state with a stationary alignment's residual errors.</summary>
    private void InstantAlign(SensorFrame frame)
    {
        var s = frame.State;
        var lever = _position - frame.Cg;
        var r = s.PointPositionEcef(lever);
        var geo = Wgs84.EcefToGeodetic(r);
        var nedToEcef = Wgs84.NedToEcef(geo.Latitude, geo.Longitude);
        var aligned = StationaryAlignment(s, lever);
        _nav.Initialise(frame.Time, r, s.PointVelocityEcef(lever), (nedToEcef * aligned).Normalized());
        _aligned = true;
        _attBodyToNed = aligned;
        _attLatitude = geo.Latitude;
    }

    private void StartAlignment(SensorFrame frame)
    {
        _modeState = InertialMode.Align;
        _aligned = false;
        _alignElapsed = 0;
        _alignForce = _alignRate = Vec3d.Zero;
        _alignSamples = 0;
        _rockRms = 0;
        _alignStart = frame.State.PointPositionEcef(_position - frame.Cg);
        double lat = Math.Abs(frame.Geodetic.LatitudeDegrees);
        _alignNeeded = _alignTime.Evaluate(lat);
        _bus[_alignFault] = 0;
        if (lat > _def.MaxAlignLatitudeDeg)
        {
            _modeState = InertialMode.Fault;
            _bus[_alignFault] = 1;
        }
    }

    /// <inheritdoc />
    protected override void Measure(StepContext env, SensorFrame frame)
    {
        double dt = frame.Dt;
        int selector = Selector;
        bool failed = _failure.Value is >= 0.5 and < 1.5;
        _errors.FailureGyroBias = Math.Abs(_failure.Value - 2) < 0.5 ? new Vec3d(1, 1, 1) * (Math.PI / 180 / 3600) : Vec3d.Zero;

        // A placement, a reset or a teleport (the start state of this step is not where the last one ended) starts a
        // new flight: the unit is found as the start conditions say (aligned in NAV, or off).
        bool discontinuous = !_initialised || dt <= 0
            || (frame.PreviousState.PositionEcef - _lastState.PositionEcef).LengthSquared > 1e-6
            || (frame.PreviousState.VelocityEcef - _lastState.VelocityEcef).LengthSquared > 1e-6;
        _lastState = frame.State;
        if (discontinuous)
        {
            _initialised = true;
            _errors.ResetNoise();
            _modeState = selector switch
            {
                0 => InertialMode.Off,
                3 => InertialMode.Att,
                1 => InertialMode.Align,
                _ => InertialMode.Nav,
            };
            InstantAlign(frame);
            if (_modeState == InertialMode.Align)
                StartAlignment(frame);
            Publish(frame, failed);
            return;
        }

        var lever = _position - frame.Cg;
        InertialMath.TrueIncrements(frame.PreviousState, frame.State, frame.Time - dt, dt, lever, out var dth, out var dv);
        _errors.Apply(ref dth, ref dv, dt);
        _rate = dth / dt;
        _force = dv / dt;

        // The selector.
        if (selector == 0)
            _modeState = InertialMode.Off;
        else if (_modeState == InertialMode.Off)
            StartAlignment(frame);
        else if (selector == 3 && _modeState == InertialMode.Nav)
        {
            _modeState = InertialMode.Att;
            _attBodyToNed = IndicatedBodyToNed;
            _attLatitude = Wgs84.EcefToGeodetic(_nav.PositionEcef).Latitude;
        }
        else if (selector == 2 && _modeState == InertialMode.Align && _aligned)
            _modeState = InertialMode.Nav;

        switch (_modeState)
        {
            case InertialMode.Align:
                Align(frame, dt);
                break;
            case InertialMode.Nav:
                _nav.Update(dth, dv, dt, BaroAltitude(), _def.VerticalLoopTimeConstant);
                break;
            case InertialMode.Att:
                AttitudeOnly(dth, dv, dt);
                break;
        }
        Publish(frame, failed);
    }

    /// <summary>Gyrocompassing: average the sensors while the aircraft stays put, then solve the attitude.</summary>
    private void Align(SensorFrame frame, double dt)
    {
        var here = frame.State.PointPositionEcef(_position - frame.Cg);
        if ((here - _alignStart).Length > _def.AlignMotionLimitM)
        {
            StartAlignment(frame);
            _bus[_alignFault] = 1;
            return;
        }
        _alignForce += _force;
        _alignRate += _rate;
        _alignSamples++;
        // Rocking (gusts, loading, engines) disturbs the rate averages: the unit needs more data to reach its accuracy.
        var mean = _alignRate / _alignSamples;
        double dev = (_rate - mean).Length;
        _rockRms += (dev * dev - _rockRms) * Math.Min(1, dt / 10);
        double reference = 0.5 * MathUtil.DegToRad; // rocking rate that doubles the alignment time [est]
        _alignElapsed += dt / (1 + _rockRms / (reference * reference));
        if (_alignElapsed >= _alignNeeded && !_aligned)
        {
            var bodyToNed = InertialMath.Gyrocompass(_alignForce / _alignSamples, _alignRate / _alignSamples);
            var geo = Wgs84.EcefToGeodetic(here);
            _nav.Initialise(frame.Time, here, Vec3d.Zero, (Wgs84.NedToEcef(geo.Latitude, geo.Longitude) * bodyToNed).Normalized());
            _attBodyToNed = bodyToNed;
            _attLatitude = geo.Latitude;
            _aligned = true;
            if (Selector == 2)
                _modeState = InertialMode.Nav;
        }
    }

    /// <summary>ATT mode: gyro attitude with the Earth's rate at the last latitude and a slow accelerometer levelling.</summary>
    private void AttitudeOnly(Vec3d dth, Vec3d dv, double dt)
    {
        double c = Math.Cos(_attLatitude), s = Math.Sin(_attLatitude);
        var earthNed = new Vec3d(Wgs84.RotationRate * c, 0, -Wgs84.RotationRate * s);
        var q = _attBodyToNed;
        var corrected = dth - q.InverseRotate(earthNed) * dt;
        q = (q * InertialMath.FromRotationVector(corrected)).Normalized();
        // Levelling: in unaccelerated flight the specific force points up; rotate the frame (roll/pitch only) toward it.
        var f = q.Rotate(dv / dt);
        double g = f.Length;
        if (Math.Abs(g - 9.80665) < 0.05 * 9.80665 && _rate.Length < 1 * MathUtil.DegToRad)
        {
            var fHat = f / g;
            var tilt = Vec3d.Cross(fHat, new Vec3d(0, 0, -1));
            tilt = new Vec3d(tilt.X, tilt.Y, 0) * (dt / LevellingTimeConstant);
            q = (InertialMath.FromRotationVector(tilt) * q).Normalized();
        }
        _attBodyToNed = q;
    }

    private void Publish(SensorFrame frame, bool failed)
    {
        var mode = failed ? InertialMode.Fault : _modeState;
        _bus[_mode] = (double)mode;
        _bus[_alignRemaining] = AlignRemaining;
        bool nav = mode == InertialMode.Nav, att = mode == InertialMode.Att;
        _bus[_valid] = failed ? (double)SensorValidity.FailureWarning
            : nav || att ? (double)SensorValidity.Normal : (double)SensorValidity.NoComputedData;
        if (nav)
        {
            var r = _nav.PositionEcef;
            var geo = Wgs84.EcefToGeodetic(r);
            var nedToEcef = Wgs84.NedToEcef(geo.Latitude, geo.Longitude);
            var v = nedToEcef.InverseRotate(_nav.VelocityEcef);
            IndicatedBodyToNed = nedToEcef.Conjugate() * _nav.BodyToEcef;
            _bus[_lat] = geo.LatitudeDegrees;
            _bus[_lon] = geo.LongitudeDegrees;
            _bus[_alt] = geo.Height;
            _bus[_vn] = v.X;
            _bus[_ve] = v.Y;
            _bus[_vd] = v.Z;
        }
        else if (att)
        {
            IndicatedBodyToNed = _attBodyToNed;
        }
        if (nav || att)
        {
            var (roll, pitch, yaw) = IndicatedBodyToNed.ToEuler();
            _bus[_roll] = roll * MathUtil.RadToDeg;
            _bus[_pitch] = pitch * MathUtil.RadToDeg;
            _bus[_heading] = MathUtil.Wrap2Pi(yaw) * MathUtil.RadToDeg;
            _bus[_p] = _rate.X * MathUtil.RadToDeg;
            _bus[_q] = _rate.Y * MathUtil.RadToDeg;
            _bus[_r] = _rate.Z * MathUtil.RadToDeg;
            _bus[_nx] = _force.X / Units.StandardGravity;
            _bus[_ny] = _force.Y / Units.StandardGravity;
            _bus[_nz] = -_force.Z / Units.StandardGravity;
        }
    }
}
