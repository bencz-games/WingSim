using WingSim.Core.Mathematics;
using WingSim.Core.Units;
using WingSim.FlightDynamics.Executive;
using WingSim.Physics.RigidBody;
using WingSim.Sdk.Variables;

namespace WingSim.FlightDynamics.Propulsion;

/// <summary>
/// A propeller on a shaft driven by an engine through the <see cref="PropellerShaft"/> bus interface: shaft
/// speed dynamics, the pitch-change mechanism (fixed pitch; constant speed with governor, beta range, reverse
/// and feathering) and the loads on the airframe.
/// <para>
/// Loads: thrust along the axis from the BEMT performance map (<see cref="PropellerPerformance"/>); the
/// in-plane normal force and the thrust-centre offset ("P-factor") from the in-plane velocity at the hub, i.e.
/// the asymmetric disc loading at angle of attack and sideslip; the shaft torque reaction on the airframe; the
/// gyroscopic coupling of the rotating parts through <see cref="AngularMomentumBody"/>; windmilling drag
/// (negative thrust) emerges from the same map. The slipstream is published to the lifting surfaces as an
/// <see cref="ISlipstreamSource"/>.
/// </para>
/// <para>
/// Shaft: (I_prop + I_engine,reflected)·dΩ/dt = Q_engine − Q_aero − Q_friction, integrated once per step
/// (sub-stepped for long steps). Governor: blade-angle rate = K·e + K_d·ė + K_i∫e on the rpm error in %, limited
/// by the actuator rate and the flight low-pitch stop (the flyweight / pilot-valve governor, cf. JSBSim
/// <c>FGPropeller::GetPowerRequired</c>, which uses the proportional term only).
/// </para>
/// Everything per step is allocation-free.
/// </summary>
public sealed class PropellerComponent : FlightComponent, ISlipstreamSource, IStartableEngine
{
    private readonly PropellerDefinition _def;
    private readonly PropellerPerformance _perf;
    private readonly Vec3d _position, _axis, _spin;
    private readonly double _radius, _area, _ratedOmega, _sense;
    private readonly bool _fixedPitch;
    private VariableBus _bus = null!;
    private VarHandle _inTorque, _inInertia, _inMode, _inRpmCmd, _inBetaCmd, _inHold;
    private VarHandle _outRpm, _outRpmPct, _outBeta, _outThrust, _outTorque, _outPower, _outEfficiency, _outFeathered, _outTipMach, _outReverse;

    private double _omega;          // rad/s
    private double _beta;           // deg at the reference station
    private double _integral;       // governor integral, %·s
    private double _lastErrorPct;
    private bool _haveLastError;
    private double _qDrive, _qAero, _thrust, _tipMach;
    private double _efficiency;
    private ActuatorDiscWake _wake;

    public PropellerComponent(PropellerDefinition def) : base(def.Name)
    {
        ArgumentNullException.ThrowIfNull(def);
        _def = def;
        if (def.Diameter <= 0 || def.RatedRpm <= 0)
            throw new Packages.PackageException($"propulsion.propeller '{def.Name}': diameter and ratedRpm are required.");
        _perf = PropellerPerformance.For(def);
        _position = Vec(def.Position);
        _axis = Vec(def.Direction).Normalized();
        _sense = def.Rotation switch
        {
            "clockwise" => 1.0,
            "counterclockwise" => -1.0,
            _ => throw new Packages.PackageException($"propulsion.propeller '{def.Name}': rotation must be 'clockwise' or 'counterclockwise'."),
        };
        _spin = _axis * _sense;
        _radius = def.Diameter / 2;
        _area = Math.PI * _radius * _radius;
        _ratedOmega = def.RatedRpm * Units.RpmToRadPerSec;
        _fixedPitch = def.Pitch.Control == "fixed";
        if (!_fixedPitch && def.Pitch.Control != "constantSpeed")
            throw new Packages.PackageException($"propulsion.propeller '{def.Name}': pitch.control must be 'constantSpeed' or 'fixed'.");
        _omega = _ratedOmega;
        _beta = _fixedPitch ? def.Pitch.Fixed : def.Pitch.LowPitchStop;
    }

    public PropellerDefinition Definition => _def;
    public PropellerPerformance Performance => _perf;

    /// <summary>Shaft speed, rpm.</summary>
    public double Rpm => _omega * Units.RadPerSecToRpm;

    /// <summary>Blade angle at the reference station, degrees.</summary>
    public double BladeAngle => _beta;

    /// <summary>Thrust at the last step (start-of-step air data), N.</summary>
    public double Thrust => _thrust;

    /// <summary>Aerodynamic torque absorbed at the last step, N·m (negative when windmilling).</summary>
    public double AeroTorque => _qAero;

    /// <summary>Torque the engine delivered to the shaft at the last step, N·m.</summary>
    public double DriveTorque => _qDrive;

    /// <summary>Propulsive efficiency T·V/(Q·Ω) at the last step (0 when not producing power).</summary>
    public double Efficiency => _efficiency;

    /// <summary>Helical tip Mach number at the last step.</summary>
    public double TipMach => _tipMach;

    /// <summary>Unit rotation vector (right-hand rule) in body axes.</summary>
    public Vec3d SpinAxis => _spin;

    /// <summary>The slipstream prepared for this step.</summary>
    public ActuatorDiscWake Wake => _wake;

    private double TotalInertia => _def.Inertia + Math.Max(0, _bus[_inInertia]);

    public override Vec3d AngularMomentumBody => _bus is null ? Vec3d.Zero : _spin * (TotalInertia * _omega);

    /// <summary>Sets the shaft speed and blade angle directly (initial conditions, tests).</summary>
    public void SetState(double rpm, double bladeAngle)
    {
        _omega = Math.Max(0, rpm) * Units.RpmToRadPerSec;
        _beta = Math.Clamp(bladeAngle, _def.Pitch.Reverse, _def.Pitch.Feather);
        _integral = 0;
        _haveLastError = false;
        if (_bus is not null)
            Publish();
    }

    /// <inheritdoc/>
    public override void Reset()
    {
        _omega = _ratedOmega;
        _beta = _fixedPitch ? _def.Pitch.Fixed : _def.Pitch.LowPitchStop;
        _integral = _lastErrorPct = 0;
        _haveLastError = false;
        _qDrive = _qAero = _thrust = _tipMach = _efficiency = 0;
        _wake = default;
    }

    /// <summary>Engines running: rated speed, blades on the low-pitch stop (or the fixed angle).</summary>
    public void StartRunning() => SetState(_def.RatedRpm, _fixedPitch ? _def.Pitch.Fixed : _def.Pitch.LowPitchStop);

    /// <summary>Cold and dark: stopped, blades at the start (ground) position.</summary>
    public void SetColdAndDark() => SetState(0, _fixedPitch ? _def.Pitch.Fixed : _def.Pitch.Start);

    public override void Bind(VariableBus bus)
    {
        _bus = bus;
        int n = _def.Index;
        // Engine side of the shaft interface (normally registered first by the engine, which owns them).
        _inTorque = bus.Register(PropellerShaft.ShaftTorque(n), "N·m");
        _inInertia = bus.Register(PropellerShaft.DriveInertia(n), "kg·m²");
        _inMode = bus.Register(PropellerShaft.Mode(n), "enum");
        _inRpmCmd = bus.Register(PropellerShaft.RpmCommand(n), "rpm", _def.RatedRpm);
        _inBetaCmd = bus.Register(PropellerShaft.BetaCommand(n), "deg", _beta);
        _inHold = bus.Register(PropellerShaft.HoldSteady(n), "bool");

        string p = $"engines.{n}.";
        _outRpm = bus.Register(PropellerShaft.Rpm(n), "rpm", Rpm, Name);
        _outTorque = bus.Register(PropellerShaft.AeroTorque(n), "N·m", 0, Name, "Aerodynamic torque absorbed by the propeller (negative: windmilling)");
        _outThrust = bus.Register(PropellerShaft.Thrust(n), "N", 0, Name);
        _outRpmPct = bus.Register(p + "prop_rpm_pct", "%", 100, Name);
        _outBeta = bus.Register(p + "blade_angle_deg", "deg", _beta, Name, "Blade angle at the reference station");
        _outPower = bus.Register(p + "prop_power_kw", "kW", 0, Name, "Shaft power absorbed by the propeller");
        _outEfficiency = bus.Register(p + "prop_efficiency", "ratio", 0, Name, "Propulsive efficiency T·V/P");
        _outFeathered = bus.Register(p + "prop_feathered", "bool", 0, Name, "Blades within 1° of the feather angle");
        _outReverse = bus.Register(p + "prop_reverse", "bool", 0, Name, "Blades below 0° (reverse range)");
        _outTipMach = bus.Register(p + "prop_tip_mach", "", 0, Name, "Helical tip Mach number");
    }

    public override void PreStep(StepContext env, in RigidBodyState state)
    {
        var air = env.Air;
        var hubVelocity = HubAirVelocity(env, state);
        double v = Vec3d.Dot(hubVelocity, _axis);
        _qDrive = _bus[_inTorque];
        var mode = (PropellerMode)(int)Math.Round(Math.Clamp(_bus[_inMode], 0, 2));
        double rpmCommand = Math.Max(0, _bus[_inRpmCmd]);

        if (_bus[_inHold] >= 0.5)
        {
            HoldSteady(mode, rpmCommand, v, air.Density, air.SpeedOfSound);
        }
        else
        {
            // Long steps (trim settling, placement) are split so the explicit shaft and governor dynamics stay stable.
            int sub = env.Dt > 0.02 ? (int)Math.Ceiling(env.Dt / 0.01) : 1;
            double dt = env.Dt / sub;
            for (int i = 0; i < sub; i++)
                Integrate(mode, rpmCommand, v, air.Density, air.SpeedOfSound, dt);
        }

        var c = Coefficients(v, air.SpeedOfSound, out double w2);
        _thrust = c.Thrust * air.Density * w2 * _area;
        _qAero = c.Torque * air.Density * w2 * _area * _radius;
        double power = _qAero * _omega;
        _efficiency = power > 1 && _thrust > 0 && v > 0 ? Math.Min(1, _thrust * v / power) : 0;
        _wake.Update(_position, _axis, _spin, _radius, hubVelocity, _thrust, _qAero, air.Density, _def.SlipstreamCore * _def.Diameter);
    }

    /// <summary>Governor/actuator and shaft speed over one (sub)step.</summary>
    private void Integrate(PropellerMode mode, double rpmCommand, double v, double density, double sound, double dt)
    {
        if (!_fixedPitch)
            UpdatePitch(mode, rpmCommand, dt);
        var c = Coefficients(v, sound, out double w2);
        double qAero = c.Torque * density * w2 * _area * _radius;
        double friction = _def.FrictionTorque * _omega / _ratedOmega;
        double accel = (_qDrive - qAero - friction) / TotalInertia;
        _omega = Math.Max(0, _omega + accel * dt);
    }

    private void UpdatePitch(PropellerMode mode, double rpmCommand, double dt)
    {
        var pitch = _def.Pitch;
        // The pitch-change pump is driven by the propeller: below ~10 % rpm only the electric feather pump
        // (auxiliary pump) moves the blades, at its own rate.
        bool mainPump = _omega > 0.1 * _ratedOmega;
        double rate = mainPump ? pitch.Rate : pitch.FeatherRate;
        double rpmPct = _omega / _ratedOmega * 100;
        double commandPct = rpmCommand / _def.RatedRpm * 100;
        double target;
        switch (mode)
        {
            case PropellerMode.Feather:
                _beta = MathUtil.MoveTowards(_beta, pitch.Feather, pitch.FeatherRate * dt);
                _integral = 0;
                _haveLastError = false;
                return;
            case PropellerMode.Beta:
            {
                target = Math.Clamp(_bus[_inBetaCmd], pitch.Reverse, pitch.Feather);
                // Overspeed governor stays active in beta: it can only take pitch, towards coarse.
                double over = rpmPct - (commandPct + _def.Governor.OverspeedMargin);
                if (over > 0)
                    target = Math.Max(target, _beta + _def.Governor.Gain * over * dt);
                _beta = MathUtil.MoveTowards(_beta, target, rate * dt);
                _integral = 0;
                _haveLastError = false;
                return;
            }
            default:
            {
                var g = _def.Governor;
                double error = rpmPct - commandPct;
                double errorRate = _haveLastError ? (error - _lastErrorPct) / dt : 0;
                _lastErrorPct = error;
                _haveLastError = true;
                double betaRate = g.Gain * error + g.RateGain * errorRate + g.IntegralGain * _integral;
                double limited = Math.Clamp(betaRate, -rate, rate);
                double next = _beta + limited * dt;
                double low = Math.Max(pitch.LowPitchStop, pitch.Reverse);
                if (_beta < low)
                {
                    // Out of beta (or unfeathering past the stop): the blades go back onto the low-pitch stop first.
                    _beta = MathUtil.MoveTowards(_beta, low, rate * dt);
                    return;
                }
                bool onStop = next <= low && limited < 0 || next >= pitch.Feather && limited > 0;
                if (!onStop && Math.Abs(betaRate - limited) < 1e-9)
                    _integral = Math.Clamp(_integral + error * dt, -50, 50); // no wind-up against a stop or the rate limit
                _beta = Math.Clamp(next, low, pitch.Feather);
                return;
            }
        }
    }

    /// <summary>Trim: the steady operating point for the current engine torque.</summary>
    private void HoldSteady(PropellerMode mode, double rpmCommand, double v, double density, double sound)
    {
        var pitch = _def.Pitch;
        _integral = 0;
        _haveLastError = false;
        if (_fixedPitch)
        {
            _beta = pitch.Fixed;
            _omega = ShaftSpeedForTorque(v, density, sound);
            return;
        }
        switch (mode)
        {
            case PropellerMode.Feather:
                _beta = pitch.Feather;
                _omega = ShaftSpeedForTorque(v, density, sound);
                break;
            case PropellerMode.Beta:
                _beta = Math.Clamp(_bus[_inBetaCmd], pitch.Reverse, pitch.Feather);
                _omega = rpmCommand * Units.RpmToRadPerSec;
                break;
            default:
            {
                _omega = rpmCommand * Units.RpmToRadPerSec;
                double w2 = AdvanceState(v, sound, out double psi, out double tipMach);
                double denominator = density * w2 * _area * _radius;
                double cq = denominator > 1e-9 ? (_qDrive - _def.FrictionTorque * _omega / _ratedOmega) / denominator : 0;
                _beta = _perf.BetaForTorque(psi, tipMach, cq, Math.Max(pitch.LowPitchStop, pitch.Reverse), pitch.Feather);
                break;
            }
        }
    }

    /// <summary>Shaft speed at which the aerodynamic torque balances the drive torque (fixed blade angle).</summary>
    private double ShaftSpeedForTorque(double v, double density, double sound)
    {
        double lo = 0, hi = 1.5 * _ratedOmega;
        double saved = _omega;
        for (int i = 0; i < 50; i++)
        {
            _omega = 0.5 * (lo + hi);
            var c = Coefficients(v, sound, out double w2);
            double net = _qDrive - c.Torque * density * w2 * _area * _radius - _def.FrictionTorque * _omega / _ratedOmega;
            if (net > 0) lo = _omega; else hi = _omega;
        }
        double result = 0.5 * (lo + hi);
        _omega = saved;
        return result < 1e-3 ? 0 : result;
    }

    private double AdvanceState(double v, double sound, out double psi, out double tipMach)
    {
        double tangential = 0.75 * _omega * _radius;
        psi = Math.Atan2(v, tangential);
        double tip = _omega * _radius;
        tipMach = Math.Sqrt(v * v + tip * tip) / Math.Max(sound, 1);
        return v * v + tangential * tangential;
    }

    private PropellerCoefficients Coefficients(double v, double sound, out double w2)
    {
        w2 = AdvanceState(v, sound, out double psi, out double tipMach);
        _tipMach = tipMach;
        return w2 < 1e-6 ? default : _perf.Evaluate(psi, _beta, tipMach);
    }

    private Vec3d HubAirVelocity(StepContext env, in RigidBodyState state)
    {
        var windEcef = env.NedToEcef.Rotate(env.WindNed);
        var airBody = state.BodyToEcef.InverseRotate(state.VelocityEcef - windEcef);
        return airBody + Vec3d.Cross(state.AngularVelocityRelativeToEarthBody, _position - env.Cg);
    }

    public override void AddLoads(in LoadContext ctx, ref Wrench loads, bool isFirstStage)
    {
        var air = ctx.Step.Air;
        var hub = ctx.AirVelocityAt(_position);
        double v = Vec3d.Dot(hub, _axis);
        var inPlane = hub - _axis * v;
        double w2 = AdvanceState(v, air.SpeedOfSound, out double psi, out double tipMach);
        var r = ctx.FromCg(_position);
        if (w2 > 1e-6)
        {
            var c = _perf.Evaluate(psi, _beta, tipMach);
            double rho = air.Density;
            double w = Math.Sqrt(w2);
            double thrust = c.Thrust * rho * w2 * _area;
            var force = _axis * thrust - inPlane * (c.InPlaneForce * rho * w * _area * _def.InPlaneFactor);
            loads.AddForceAtPoint(force, r);
            // Thrust centre moves towards the advancing blades, (v_p × ω̂) direction: moment = offset × thrust.
            var offsetMoment = Vec3d.Cross(Vec3d.Cross(inPlane, _spin), _axis) * (c.OffsetMoment * rho * w * _area * _radius * _def.InPlaneFactor);
            loads.Moment += offsetMoment;
        }
        // Reaction of the torque the engine applies to the shaft (it turns the airframe the other way).
        loads.Moment += _spin * -_qDrive;
    }

    public override void PostStep(StepContext env, in RigidBodyState state) => Publish();

    private void Publish()
    {
        double rpm = Rpm;
        _bus[_outRpm] = rpm;
        _bus[_outRpmPct] = rpm / _def.RatedRpm * 100;
        _bus[_outBeta] = _beta;
        _bus[_outThrust] = _thrust;
        _bus[_outTorque] = _qAero;
        _bus[_outPower] = _qAero * _omega / 1000;
        _bus[_outEfficiency] = _efficiency;
        _bus[_outFeathered] = _beta >= _def.Pitch.Feather - 1 ? 1 : 0;
        _bus[_outReverse] = _beta < 0 ? 1 : 0;
        _bus[_outTipMach] = _tipMach;
    }

    /// <inheritdoc/>
    public Vec3d SlipstreamVelocity(Vec3d datumPoint, double halfWidth) => _wake.VelocityAt(datumPoint, halfWidth) * _def.SlipstreamEfficiency;
}
