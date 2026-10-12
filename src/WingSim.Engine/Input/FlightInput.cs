using WingSim.Engine.Input.Bindings;
using WingSim.Sdk.Variables;
using WingSim.Simulation;

namespace WingSim.Engine.Input;

/// <summary>
/// Maps the bound keys, buttons and joystick axes (<see cref="InputFrame"/>, user-editable in Settings →
/// Controls) to the standard cockpit control variables. Keyboard axes ramp and self-centre like a
/// spring-loaded stick; a bound joystick axis takes precedence for the control it drives, with its own
/// deadzone, expo and inversion. What differs per type (number of thrust levers, flap detents, trim travel)
/// comes from the package's <see cref="CockpitLayout"/>; controls a package lacks (tiller, speedbrake,
/// reversers…) are skipped. Allocation free.
/// </summary>
public sealed class FlightInput
{
    /// <summary>Raw axis travel in one frame that hands the thrust levers to the joystick (≈1 % of travel).</summary>
    private const double ThrottleTakeover = 0.009;

    private readonly VariableBus _bus;
    private readonly CockpitLayout _cockpit;
    private readonly VarHandle[] _throttles, _reversers; // only the levers the package has
    private readonly VarHandle _pitch, _roll, _yaw, _tiller, _flaps, _gear, _speedbrake;
    private readonly VarHandle _brakeL, _brakeR, _parking, _trim, _rudderTrim;
    private readonly VarHandle _nav, _strobe, _beacon, _landingL, _landingR, _turnoffL, _turnoffR, _taxi, _logo, _wing;
    private readonly VarHandle[] _allLights;
    private double _kPitch, _kRoll, _kYaw, _kTiller;
    private bool _throttleAxisActive;

    public FlightInput(VariableBus bus, CockpitLayout cockpit)
    {
        ArgumentNullException.ThrowIfNull(bus);
        ArgumentNullException.ThrowIfNull(cockpit);
        _bus = bus;
        _cockpit = cockpit;
        _pitch = bus.Resolve("controls.pitch");
        _roll = bus.Resolve("controls.roll");
        _yaw = bus.Resolve("controls.yaw");
        _tiller = Optional(bus, "controls.tiller");
        _throttles = Levers(bus, "controls.throttle.{n}", cockpit.Engines);
        _reversers = Levers(bus, "controls.reverser.{n}", cockpit.Engines);
        _flaps = Optional(bus, "controls.flaps.lever");
        _gear = Optional(bus, "controls.gear.lever");
        _speedbrake = cockpit.HasSpeedbrake ? Optional(bus, "controls.speedbrake.lever") : VarHandle.Invalid;
        _brakeL = Optional(bus, "controls.brakes.left");
        _brakeR = Optional(bus, "controls.brakes.right");
        _parking = Optional(bus, "controls.parking_brake");
        _trim = Optional(bus, "controls.stab_trim");
        _rudderTrim = cockpit.RudderTrimRange > 0 ? Optional(bus, "controls.rudder_trim") : VarHandle.Invalid;

        // Exterior light switches are optional: a package without e.g. turnoff lights simply lacks them.
        _nav = Optional(bus, ExteriorLightSwitches.Nav);
        _strobe = Optional(bus, ExteriorLightSwitches.Strobe);
        _beacon = Optional(bus, ExteriorLightSwitches.Beacon);
        _landingL = Optional(bus, ExteriorLightSwitches.LandingL);
        _landingR = Optional(bus, ExteriorLightSwitches.LandingR);
        _turnoffL = Optional(bus, ExteriorLightSwitches.TurnoffL);
        _turnoffR = Optional(bus, ExteriorLightSwitches.TurnoffR);
        _taxi = Optional(bus, ExteriorLightSwitches.Taxi);
        _logo = Optional(bus, ExteriorLightSwitches.Logo);
        _wing = Optional(bus, ExteriorLightSwitches.Wing);
        _allLights = [_nav, _strobe, _beacon, _landingL, _landingR, _turnoffL, _turnoffR, _taxi, _logo, _wing];
    }

    /// <summary>The lever variables 1..<paramref name="engines"/> that exist on the bus.</summary>
    private static VarHandle[] Levers(VariableBus bus, string template, int engines)
    {
        var levers = new List<VarHandle>(engines);
        for (int n = 1; n <= engines; n++)
        {
            if (bus.TryResolve(CockpitLayout.EngineVariable(template, n), out var h))
                levers.Add(h);
        }
        return [.. levers];
    }

    public void Update(InputFrame f, double dt)
    {
        ArgumentNullException.ThrowIfNull(f);
        // Keyboard is a crude input device: a slow ramp, so holding a key gives a controlled manoeuvre instead
        // of a full-deflection bang. Pitch is the pilot's column force through the feel system (≈75 lbf at 1):
        // it builds up at a quarter of the two-hand force per second, so a tap is a small correction, 2 s a firm
        // one-hand pull (≈+1 g at 250 kt) and 4 s the full two-hand pull that takes a 737 to the buffet at any
        // speed. (It used to stop at half force: a held key could not tighten a 45° turn beyond ~1.9 g.)
        _kPitch = Ramp(_kPitch, Axis(f, InputAction.PitchDown, InputAction.PitchUp), dt, rise: 0.25);
        _kRoll = Ramp(_kRoll, 0.6 * Axis(f, InputAction.RollLeft, InputAction.RollRight), dt, rise: 0.8);
        _kYaw = Ramp(_kYaw, 0.6 * Axis(f, InputAction.YawLeft, InputAction.YawRight), dt, rise: 0.8);
        _kTiller = Ramp(_kTiller, Axis(f, InputAction.TillerLeft, InputAction.TillerRight), dt, rise: 0.8);

        // A bound joystick axis drives its control unless the keyboard is deflecting it right now.
        _bus[_pitch] = Math.Abs(_kPitch) < 1e-3 && f.Axis(FlightAxis.Pitch) is { } jp ? jp : _kPitch;
        _bus[_roll] = Math.Abs(_kRoll) < 1e-3 && f.Axis(FlightAxis.Roll) is { } jr ? jr : _kRoll;
        _bus[_yaw] = Math.Abs(_kYaw) < 1e-3 && f.Axis(FlightAxis.Yaw) is { } jy ? jy : _kYaw;
        Set(_tiller, Math.Abs(_kTiller) < 1e-3 && f.Axis(FlightAxis.Tiller) is { } jt ? jt : _kTiller);

        // Thrust levers: all of them move together (the first one is the reference).
        double thr = _throttles.Length > 0 ? _bus[_throttles[0]] : 0;
        bool keys = false;
        if (f.Down(InputAction.ThrottleIncrease)) { thr += 0.35 * dt; keys = true; }
        if (f.Down(InputAction.ThrottleDecrease)) { thr -= 0.35 * dt; keys = true; }
        if (f.Pressed(InputAction.ThrottleIdle)) { thr = 0; keys = true; }
        if (f.Pressed(InputAction.ThrottleToga)) { thr = 0.97; keys = true; }
        // A throttle axis only takes over once it is actually moved, so a resting gamepad trigger or an
        // unrelated controller can never pin the thrust levers; the keyboard takes them back.
        if (keys)
            _throttleAxisActive = false;
        else if (f.AxisMoved(FlightAxis.Throttle, ThrottleTakeover))
            _throttleAxisActive = true;
        if (_throttleAxisActive && f.Axis(FlightAxis.Throttle) is { } t)
            thr = t;
        thr = Math.Clamp(thr, 0, 1);
        foreach (var lever in _throttles)
            _bus[lever] = thr;
        double reverse = f.Down(InputAction.Reverse) ? 1 : 0;
        foreach (var lever in _reversers)
            _bus[lever] = reverse;

        if (_flaps.IsValid)
        {
            // One detent at a time over the package's detents.
            if (f.Pressed(InputAction.FlapsUp)) _bus[_flaps] = 0;
            if (f.Pressed(InputAction.FlapsRetractStep)) _bus[_flaps] = _cockpit.StepFlapLever(_bus[_flaps], -1);
            if (f.Pressed(InputAction.FlapsExtendStep)) _bus[_flaps] = _cockpit.StepFlapLever(_bus[_flaps], +1);
            if (f.Pressed(InputAction.FlapsFull)) _bus[_flaps] = _cockpit.FlapLeverMax;
        }
        if (_gear.IsValid && f.Pressed(InputAction.GearToggle)) _bus[_gear] = _bus[_gear] >= 0.5 ? 0 : 1;
        // Speedbrake cycles DOWN/ARMED → FLIGHT DETENT → UP (ground) → DOWN; ARM toggles ARMED ⇄ DOWN (the
        // package's systems then raise the lever to UP on touchdown).
        if (_speedbrake.IsValid && f.Pressed(InputAction.Speedbrake))
            _bus[_speedbrake] = _bus[_speedbrake] switch { < 0.5 => 1.0, < 1.1 => 1.2, _ => 0.0 };
        if (_speedbrake.IsValid && _cockpit.HasSpeedbrakeArm && f.Pressed(InputAction.SpeedbrakeArm))
            _bus[_speedbrake] = _bus[_speedbrake] < -0.5 ? 0.0 : -1.0;

        if (_parking.IsValid && f.Pressed(InputAction.ParkingBrake)) _bus[_parking] = _bus[_parking] >= 0.5 ? 0 : 1;
        double left = f.Down(InputAction.Brakes) ? 1 : 0, right = left;
        if (f.Axis(FlightAxis.BrakeLeft) is { } bl) left = Math.Max(left, bl);
        if (f.Axis(FlightAxis.BrakeRight) is { } br) right = Math.Max(right, br);
        if (left > 0.5 || right > 0.5)
            Set(_parking, false); // stepping on the brakes releases the parking brake (as in the real cockpit)
        Set(_brakeL, left);
        Set(_brakeR, right);

        if (_trim.IsValid)
        {
            // Main electric trim switches, at the package's trim rate and stopped at its trim travel.
            double trim = _bus[_trim];
            if (f.Down(InputAction.TrimNoseDown)) trim -= _cockpit.TrimRate * dt;
            if (f.Down(InputAction.TrimNoseUp)) trim += _cockpit.TrimRate * dt;
            _bus[_trim] = Math.Clamp(trim, _cockpit.TrimMin, _cockpit.TrimMax);
        }
        if (_rudderTrim.IsValid)
        {
            // Rudder trim knob: holds a rudder (and pedal) offset, so a crosswind or an engine out can be flown
            // with centred keys — the spring-loaded keyboard rudder cannot hold a small deflection.
            double rudderTrim = _bus[_rudderTrim];
            if (f.Down(InputAction.RudderTrimLeft)) rudderTrim -= _cockpit.RudderTrimRate * dt;
            if (f.Down(InputAction.RudderTrimRight)) rudderTrim += _cockpit.RudderTrimRate * dt;
            if (f.Pressed(InputAction.RudderTrimCentre)) rudderTrim = 0;
            _bus[_rudderTrim] = Math.Clamp(rudderTrim, -_cockpit.RudderTrimRange, _cockpit.RudderTrimRange);
        }

        UpdateLights(f);
    }

    /// <summary>Exterior light switches: each binding toggles its group (both sides together).</summary>
    private void UpdateLights(InputFrame f)
    {
        if (f.Pressed(InputAction.AllExteriorLights))
        {
            // All exterior lights: off if any is on, otherwise everything on.
            bool anyOn = false;
            foreach (var h in _allLights)
                anyOn |= h.IsValid && _bus[h] >= 0.5;
            foreach (var h in _allLights)
                Set(h, !anyOn);
        }
        if (f.Pressed(InputAction.LandingLights)) Toggle(_landingL, _landingR);
        if (f.Pressed(InputAction.NavLights)) Toggle(_nav, VarHandle.Invalid);
        if (f.Pressed(InputAction.StrobeLights)) Toggle(_strobe, VarHandle.Invalid);
        if (f.Pressed(InputAction.BeaconLight)) Toggle(_beacon, VarHandle.Invalid);
        if (f.Pressed(InputAction.TaxiLight)) Toggle(_taxi, VarHandle.Invalid);
        if (f.Pressed(InputAction.TurnoffLights)) Toggle(_turnoffL, _turnoffR);
        if (f.Pressed(InputAction.LogoLights)) Toggle(_logo, VarHandle.Invalid);
        if (f.Pressed(InputAction.WingLights)) Toggle(_wing, VarHandle.Invalid);
    }

    /// <summary>Toggles a switch pair as one: if either is on, both go off.</summary>
    private void Toggle(VarHandle a, VarHandle b)
    {
        bool on = (a.IsValid && _bus[a] >= 0.5) || (b.IsValid && _bus[b] >= 0.5);
        Set(a, !on);
        Set(b, !on);
    }

    private void Set(VarHandle h, bool on) => Set(h, on ? 1.0 : 0.0);

    private void Set(VarHandle h, double value)
    {
        if (h.IsValid)
            _bus[h] = value;
    }

    private static VarHandle Optional(VariableBus bus, string name) => bus.TryResolve(name, out var h) ? h : VarHandle.Invalid;

    private static double Axis(InputFrame f, InputAction negative, InputAction positive) =>
        (f.Down(positive) ? 1.0 : 0.0) - (f.Down(negative) ? 1.0 : 0.0);

    /// <summary>Keyboard "stick": moves towards the held direction at the rise rate and springs back at 2.5/s.</summary>
    private static double Ramp(double current, double target, double dt, double rise)
    {
        // Moving towards a larger deflection uses the rise rate; centring (or reversing) is quick.
        double rate = Math.Abs(target) > Math.Abs(current) && Math.Sign(target) != -Math.Sign(current) ? rise : 2.5;
        double step = rate * dt;
        return Math.Abs(target - current) <= step ? target : current + Math.Sign(target - current) * step;
    }
}
