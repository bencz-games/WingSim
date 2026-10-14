using WingSim.Sdk.Scripting;

namespace A320;

/// <summary>
/// A320 autobrake (FCOM DSC-32-30): AUTO/BRK LO / MED / MAX (<c>controls.autobrake</c> = 1, 2, 3; 0 OFF). It computes a
/// metered pressure command (<c>brakes.autobrake.command</c>, fraction of full pressure); the gear struts take the larger
/// of it and the pedals, and the anti-skid still limits each wheel.
/// <list type="bullet">
/// <item>Activation: the ground spoiler extension command (<c>fctl.ground_spoilers</c>, the SEC's).</item>
/// <item>LO: 1.7 m/s² after a 4 s delay; MED: 3.0 m/s² after 2 s; MAX: full pressure at once (the rejected take-off
/// setting; on a landing the A320 FCOM forbids MAX, it would be ≈ 6 m/s² by anti-skid).</item>
/// <item>Disarm: pedal braking beyond ≈ 50 % [est], a thrust lever advanced, the ground spoilers retracted, OFF.</item>
/// </list>
/// The deceleration loop is the 737 package's (feed-forward plus PI on the measured ground deceleration).
/// </summary>
public sealed class AutoBrake : AircraftScript
{
    private const int Off = 0, Lo = 1, Med = 2, Max = 3;
    private static readonly double[] TargetMps2 = [0, 1.7, 3.0, 0];
    private static readonly double[] Delay = [0, 4.0, 2.0, 0];
    private const double PedalDisarm = 0.5, AdvancedThrottle = 0.2, OnsetTime = 1.0;
    private const double FeedForward = 1.0 / 6.0, Kp = 0.12, Ki = 0.45, DecelFilterTime = 0.15;

    private VarRef _selector, _spoilers, _groundSpeed, _pedalL, _pedalR, _throttle1, _throttle2;
    private VarRef _command, _activeOut, _decelOut;
    private int _previousSelector;
    private bool _active, _disarmed, _hasSpeed;
    private double _previousSpeed, _decel, _integral, _onset, _delay;

    public override void OnLoad()
    {
        _selector = Context.GetVar("controls.autobrake");
        _spoilers = Context.GetVar("fctl.ground_spoilers");
        _groundSpeed = Context.GetVar("gear.ground_speed_mps");
        _pedalL = Context.GetVar("controls.brakes.left");
        _pedalR = Context.GetVar("controls.brakes.right");
        _throttle1 = Context.GetVar("controls.throttle.1");
        _throttle2 = Context.GetVar("controls.throttle.2");
        _command = Context.DefineVar("brakes.autobrake.command", "ratio", 0, "Autobrake metered pressure command, fraction of full pressure");
        _activeOut = Context.DefineVar("brakes.autobrake.active", "bool", 0, "DECEL light: the autobrake is braking");
        _decelOut = Context.DefineVar("brakes.autobrake.decel_mps2", "m/s²", 0, "Measured ground deceleration");
    }

    public override void OnReset()
    {
        _active = _disarmed = _hasSpeed = false;
        _integral = _onset = _delay = _decel = 0;
    }

    public override void OnSimulate(double dt)
    {
        int selector = (int)Math.Clamp(Math.Round(_selector.Value), Off, Max);
        double speed = _groundSpeed.Value;
        if (_hasSpeed)
            _decel += ((_previousSpeed - speed) / dt - _decel) * (1 - Math.Exp(-dt / DecelFilterTime));
        _previousSpeed = speed;
        _hasSpeed = true;
        if (selector != _previousSelector)
        {
            _active = _disarmed = false;
            _previousSelector = selector;
        }

        double command = 0;
        if (selector != Off && !_disarmed)
        {
            if (!_active && _spoilers.AsBool)
            {
                _active = true;
                _delay = _onset = _integral = 0;
            }
            bool pedals = Math.Max(_pedalL.Value, _pedalR.Value) > PedalDisarm;
            bool advanced = Math.Max(_throttle1.Value, _throttle2.Value) > AdvancedThrottle;
            if (_active && (pedals || advanced || !_spoilers.AsBool))
            {
                _active = false;
                _disarmed = true;
            }
            if (_active)
            {
                _delay += dt;
                if (selector == Max)
                {
                    command = 1;
                }
                else if (_delay >= Delay[selector])
                {
                    _onset = Math.Min(1, _onset + dt / OnsetTime);
                    double target = TargetMps2[selector] * _onset;
                    double error = target - _decel;
                    double unclamped = FeedForward * target + Kp * error + _integral;
                    if (!(unclamped >= 1 && error > 0) && !(unclamped <= 0 && error < 0))
                        _integral = Math.Clamp(_integral + Ki * error * dt, -1, 1);
                    command = Math.Clamp(FeedForward * target + Kp * error + _integral, 0, 1);
                }
            }
        }
        else
        {
            _active = false;
        }
        _command.Value = command;
        _activeOut.AsBool = _active;
        _decelOut.Value = _decel;
    }
}
