using WingSim.Sdk.Scripting;

namespace B737Max8;

/// <summary>
/// 737 autobrake: selector RTO / OFF / 1 / 2 / 3 / MAX (<c>controls.autobrake</c> = −1, 0, 1, 2, 3, 4).
/// It only computes a metered brake pressure command (<c>brakes.autobrake.command</c>, fraction of full
/// pressure); the gear.strut components take the larger of it and the pedals, and anti-skid still limits
/// each wheel.
/// <list type="bullet">
/// <item><b>RTO</b>: armed on the ground; full pressure when the take-off is rejected above 90 kt with both
/// thrust levers at idle. Disarms silently after lift-off.</item>
/// <item><b>1, 2, 3, MAX</b>: arm in flight; apply after touchdown once the main wheels have spun up and the
/// thrust levers are at idle, then hold a deceleration (4, 5, 7.2 and 14 ft/s², MAX 12 ft/s² below 80 kt)
/// with a PI loop on the measured (IRS-like) ground deceleration, so reversers and spoilers reduce the
/// brake pressure instead of adding to the stop. The target is ramped in over ~1.5 s.</item>
/// <item>Disarm (AUTO BRAKE DISARM light): pedal braking, thrust lever advanced, speedbrake lever stowed after
/// a ground deployment, anti-skid inoperative. Selecting OFF clears the light.</item>
/// </list>
/// Levels and logic: 737NG/MAX FCOM descriptions collected in docs/research/04 §4.7 [verificar]; RTO
/// activation speed 90 kt (NG; some sources quote 85 kt).
/// </summary>
public sealed class AutoBrake : AircraftScript
{
    private const int Rto = -1, Off = 0, MaxLevel = 4;
    private const double FtToM = 0.3048, KtToMps = 1852.0 / 3600.0;

    // Deceleration targets per selector position (index = level), ft/s².
    private static readonly double[] TargetFtPerS2 = [0, 4.0, 5.0, 7.2, 14.0];
    private const double MaxLowSpeedFtPerS2 = 12.0, MaxLowSpeedBelowKt = 80;

    private const double RtoActivationKt = 90;
    private const double SpinUpKt = 60;            // main wheel speed that counts as "spun up"
    private const double IdleThrottle = 0.05;
    private const double PedalDisarm = 0.5;        // fraction of pedal travel [est]
    private const double OnsetTime = 1.5;          // s, deceleration target ramp
    private const double AirborneDisarmTime = 1.0; // s off the ground before RTO disarms (ignores a bounce)

    // Deceleration loop: feed-forward (≈ 6 m/s² at full pressure near MLW) plus PI on the error.
    private const double FeedForward = 1.0 / 6.0;  // command per m/s²
    private const double Kp = 0.12, Ki = 0.45;
    private const double DecelFilterTime = 0.15;   // s, IRS longitudinal acceleration smoothing

    private VarRef _selector, _wowL, _wowR, _wheelL, _wheelR, _groundSpeed;
    private VarRef _throttle1, _throttle2, _pedalL, _pedalR, _speedbrake, _antiskid;
    private VarRef _command, _armedOut, _activeOut, _disarmOut, _decelOut, _targetOut;

    private int _previousSelector;
    private bool _armed, _active, _disarmed, _speedbrakeDeployed, _hasSpeed;
    private double _previousSpeed, _decel, _integral, _onset, _airTime;

    public override void OnLoad()
    {
        _selector = Context.GetVar("controls.autobrake");
        _wowL = Context.GetVar("gear.main.L.wow");
        _wowR = Context.GetVar("gear.main.R.wow");
        _wheelL = Context.GetVar("gear.main.L.wheel_speed_mps");
        _wheelR = Context.GetVar("gear.main.R.wheel_speed_mps");
        _groundSpeed = Context.GetVar("gear.ground_speed_mps");
        _throttle1 = Context.GetVar("controls.throttle.1");
        _throttle2 = Context.GetVar("controls.throttle.2");
        _pedalL = Context.GetVar("controls.brakes.left");
        _pedalR = Context.GetVar("controls.brakes.right");
        _speedbrake = Context.GetVar("controls.speedbrake.lever");
        _antiskid = Context.DefineVar("systems.antiskid", "bool", 1, "Anti-skid operative");

        _command = Context.DefineVar("brakes.autobrake.command", "ratio", 0, "Autobrake metered pressure command, fraction of full pressure");
        _armedOut = Context.DefineVar("brakes.autobrake.armed", "bool");
        _activeOut = Context.DefineVar("brakes.autobrake.active", "bool");
        _disarmOut = Context.DefineVar("brakes.autobrake.disarm_light", "bool", 0, "AUTO BRAKE DISARM light");
        _decelOut = Context.DefineVar("brakes.autobrake.decel_mps2", "m/s²", 0, "Measured ground deceleration");
        _targetOut = Context.DefineVar("brakes.autobrake.target_mps2", "m/s²");
    }

    /// <summary>A new flight: nothing armed, no deceleration history, outputs at rest.</summary>
    public override void OnReset()
    {
        _previousSelector = 0;
        _armed = _active = _disarmed = _speedbrakeDeployed = _hasSpeed = false;
        _previousSpeed = _decel = _integral = _onset = _airTime = 0;
        _command.Reset();
        _armedOut.Reset();
        _activeOut.Reset();
        _disarmOut.Reset();
        _decelOut.Reset();
        _targetOut.Reset();
    }

    public override void OnSimulate(double dt)
    {
        int selector = (int)Math.Clamp(Math.Round(_selector.Value), Rto, MaxLevel);
        bool onGround = _wowL.AsBool || _wowR.AsBool;
        double speed = _groundSpeed.Value;
        bool idle = _throttle1.Value <= IdleThrottle && _throttle2.Value <= IdleThrottle;
        bool pedals = Math.Max(_pedalL.Value, _pedalR.Value) > PedalDisarm;

        // Measured deceleration (positive when slowing down).
        if (_hasSpeed)
        {
            double raw = (_previousSpeed - speed) / dt;
            _decel += (raw - _decel) * (1 - Math.Exp(-dt / DecelFilterTime));
        }
        _previousSpeed = speed;
        _hasSpeed = true;
        _airTime = onGround ? 0 : _airTime + dt;

        if (selector != _previousSelector)
        {
            // Moving the selector re-arms the logic and clears the DISARM light.
            _armed = _active = _disarmed = false;
            _integral = _onset = 0;
            _previousSelector = selector;
        }

        if (onGround && _speedbrake.Value > 1.0)
            _speedbrakeDeployed = true;
        if (!onGround)
            _speedbrakeDeployed = false;

        double command = 0, target = 0;
        if (selector == Rto)
        {
            if (!_disarmed && onGround)
                _armed = true;
            if (_airTime > AirborneDisarmTime)
                _armed = _active = false; // take-off continued: disarm without the light
            if (_armed && !_active && onGround && idle && speed > RtoActivationKt * KtToMps)
                _active = true;
            if (_active && (pedals || !idle || !_antiskid.AsBool))
                Disarm();
            if (_active)
                command = 1.0;
        }
        else if (selector > Off)
        {
            if (!_disarmed && !onGround)
                _armed = true;
            bool spunUp = Math.Max(_wheelL.Value, _wheelR.Value) > SpinUpKt * KtToMps;
            if (_armed && !_active && onGround && idle && spunUp)
            {
                _active = true;
                _onset = 0;
                _integral = 0;
            }
            if ((_armed || _active) && (pedals || (_active && !idle) || !_antiskid.AsBool
                                        || (_speedbrakeDeployed && _speedbrake.Value < 0.05)))
                Disarm();
            if (_active)
            {
                _onset = Math.Min(1, _onset + dt / OnsetTime);
                double level = selector == MaxLevel && speed < MaxLowSpeedBelowKt * KtToMps
                    ? MaxLowSpeedFtPerS2
                    : TargetFtPerS2[selector];
                target = level * FtToM * _onset;
                double error = target - _decel;
                double unclamped = FeedForward * target + Kp * error + _integral;
                // Anti-windup: integrate only while the command is not saturated in the error's direction.
                if (!(unclamped >= 1 && error > 0) && !(unclamped <= 0 && error < 0))
                    _integral = Math.Clamp(_integral + Ki * error * dt, -1, 1);
                command = Math.Clamp(FeedForward * target + Kp * error + _integral, 0, 1);
            }
        }
        else
        {
            _armed = _active = _disarmed = false;
        }

        _command.Value = command;
        _armedOut.AsBool = _armed;
        _activeOut.AsBool = _active;
        _disarmOut.AsBool = _disarmed;
        _decelOut.Value = _decel;
        _targetOut.Value = target;
    }

    private void Disarm()
    {
        _armed = _active = false;
        _disarmed = true;
        _integral = _onset = 0;
    }
}
