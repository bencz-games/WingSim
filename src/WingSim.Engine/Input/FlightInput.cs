using Microsoft.Xna.Framework.Input;
using WingSim.Sdk.Variables;
using WingSim.Simulation;

namespace WingSim.Engine.Input;

/// <summary>
/// Maps keyboard and joystick to the standard cockpit control variables. Keyboard axes ramp and
/// self-centre like a spring-loaded stick; a connected joystick (axis 0 roll, 1 pitch, 2 throttle,
/// 3 rudder) takes precedence for the axes it provides. What differs per type (number of thrust levers,
/// flap detents, trim travel) comes from the package's <see cref="CockpitLayout"/>; controls a package
/// lacks (tiller, speedbrake, reversers…) are skipped.
/// TODO: load bindings and response curves from data/input/*.json.
/// </summary>
public sealed class FlightInput
{
    private readonly VariableBus _bus;
    private readonly CockpitLayout _cockpit;
    private readonly VarHandle[] _throttles, _reversers; // only the levers the package has
    private readonly VarHandle _pitch, _roll, _yaw, _tiller, _flaps, _gear, _speedbrake;
    private readonly VarHandle _brakeL, _brakeR, _parking, _trim;
    private readonly VarHandle _nav, _strobe, _beacon, _landingL, _landingR, _turnoffL, _turnoffR, _taxi, _logo, _wing;
    private readonly VarHandle[] _allLights;
    private KeyboardState _prev;
    private double _kPitch, _kRoll, _kYaw, _kTiller;
    private float[] _lastAxes = [];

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

    public static string Help =>
        "Arrows pitch/roll  Z/X rudder  [ ] tiller  PgUp/PgDn or +/- thrust  F1/Backspace/Shift+PgDn idle  F4/Shift+PgUp TOGA  F2 reverse (hold)\n" +
        "Flaps: 1/2 or F6/F7 one detent, F5 up, F8 full  G gear  B or / speedbrake  . brakes (releases parking)  Ctrl+. parking  Home/End trim  C camera  P pause  H HUD  R reset\n" +
        "Lights: L landing  Shift+L all exterior  Ctrl+L airport  N nav  Shift+N strobe  K beacon  J taxi  U runway turnoff  O logo  I wing   Ctrl+A next aircraft";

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

    public bool Pressed(KeyboardState k, Keys key) => k.IsKeyDown(key) && _prev.IsKeyUp(key);

    public void Update(KeyboardState k, double dt)
    {
        // Keyboard is a crude input device: limited authority and a slow ramp, so holding a key gives a
        // controlled manoeuvre instead of a full-deflection bang (joysticks get the full range). Pitch builds
        // up slowest: a 737 is flown with a few degrees of elevator, and half travel held for 2–3 s takes it
        // from 180 kt to the stall (tap for small corrections, hold for a firm pull).
        _kPitch = Ramp(_kPitch, 0.5 * Axis(k, Keys.Up, Keys.Down), dt, rise: 0.25);   // Down arrow = pull (nose up)
        _kRoll = Ramp(_kRoll, 0.6 * Axis(k, Keys.Left, Keys.Right), dt, rise: 0.8);
        _kYaw = Ramp(_kYaw, 0.6 * Axis(k, Keys.Z, Keys.X), dt, rise: 0.8);
        _kTiller = Ramp(_kTiller, Axis(k, Keys.OemOpenBrackets, Keys.OemCloseBrackets), dt, rise: 0.8);

        double pitch = _kPitch, roll = _kRoll, yaw = _kYaw;
        double? throttle = null;
        var joy = Joystick.GetState(0);
        if (joy.IsConnected && joy.Axes.Length >= 2)
        {
            // A device's throttle axis only takes over once it is actually moved, so a resting
            // gamepad trigger or an unrelated controller can never pin the thrust levers.
            bool Moved(int axis) => axis < joy.Axes.Length && axis < _lastAxes.Length && Math.Abs(joy.Axes[axis] - _lastAxes[axis]) > 300;
            if (Math.Abs(_kRoll) < 1e-3) roll = Expo(Deadzone(joy.Axes[0] / 32768.0));
            if (Math.Abs(_kPitch) < 1e-3) pitch = -Expo(Deadzone(joy.Axes[1] / 32768.0));
            if (joy.Axes.Length >= 3 && Moved(2)) throttle = (1 - joy.Axes[2] / 32768.0) * 0.5;
            if (joy.Axes.Length >= 4 && Math.Abs(_kYaw) < 1e-3) yaw = Deadzone(joy.Axes[3] / 32768.0);
            if (_lastAxes.Length != joy.Axes.Length) _lastAxes = new float[joy.Axes.Length];
            for (int i = 0; i < joy.Axes.Length; i++) _lastAxes[i] = joy.Axes[i];
        }
        _bus[_pitch] = pitch;
        _bus[_roll] = roll;
        _bus[_yaw] = yaw;
        Set(_tiller, _kTiller);

        // Thrust levers: all of them move together (the first one is the reference).
        double thr = _throttles.Length > 0 ? _bus[_throttles[0]] : 0;
        if (k.IsKeyDown(Keys.PageUp)) thr += 0.35 * dt;
        if (k.IsKeyDown(Keys.PageDown)) thr -= 0.35 * dt;
        // Laptop keyboards often turn F1–F12 into media keys, so every F-key action has a plain-key twin:
        // idle = F1 / Shift+PgDn / Backspace, TOGA = F4 / Shift+PgUp, +/- (main or numpad) move the levers.
        bool shift = k.IsKeyDown(Keys.LeftShift) || k.IsKeyDown(Keys.RightShift);
        if (k.IsKeyDown(Keys.OemPlus) || k.IsKeyDown(Keys.Add)) thr += 0.35 * dt;
        if (k.IsKeyDown(Keys.OemMinus) || k.IsKeyDown(Keys.Subtract)) thr -= 0.35 * dt;
        if (Pressed(k, Keys.F1) || Pressed(k, Keys.Back) || (shift && Pressed(k, Keys.PageDown))) thr = 0;
        if (Pressed(k, Keys.F4) || (shift && Pressed(k, Keys.PageUp))) thr = 0.97;
        if (throttle is { } t) thr = t;
        thr = Math.Clamp(thr, 0, 1);
        foreach (var lever in _throttles)
            _bus[lever] = thr;
        double reverse = k.IsKeyDown(Keys.F2) ? 1 : 0;
        foreach (var lever in _reversers)
            _bus[lever] = reverse;

        if (_flaps.IsValid)
        {
            // One detent at a time over the package's detents. F6/F7 (MSFS) or 1/2 (X-Plane; laptops often
            // map F6/F7 to media keys); F5 up, F8 the last detent.
            if (Pressed(k, Keys.F5)) _bus[_flaps] = 0;
            if (Pressed(k, Keys.F6) || Pressed(k, Keys.D1)) _bus[_flaps] = _cockpit.StepFlapLever(_bus[_flaps], -1);
            if (Pressed(k, Keys.F7) || Pressed(k, Keys.D2)) _bus[_flaps] = _cockpit.StepFlapLever(_bus[_flaps], +1);
            if (Pressed(k, Keys.F8)) _bus[_flaps] = _cockpit.FlapLeverMax;
        }
        if (_gear.IsValid && Pressed(k, Keys.G)) _bus[_gear] = _bus[_gear] >= 0.5 ? 0 : 1;
        // Speedbrake: B on every layout (MonoGame does not expose the ABNT2 "/" key), or "/" on US layouts.
        // Cycles DOWN → FLIGHT DETENT → UP (ground) → DOWN.
        if (_speedbrake.IsValid && (Pressed(k, Keys.B) || Pressed(k, Keys.OemQuestion)))
            _bus[_speedbrake] = _bus[_speedbrake] switch { < 0.5 => 1.0, < 1.1 => 1.2, _ => 0.0 };

        bool ctrl = k.IsKeyDown(Keys.LeftControl) || k.IsKeyDown(Keys.RightControl);
        if (_parking.IsValid && ctrl && Pressed(k, Keys.OemPeriod)) _bus[_parking] = _bus[_parking] >= 0.5 ? 0 : 1;
        double brakes = !ctrl && k.IsKeyDown(Keys.OemPeriod) ? 1 : 0;
        if (brakes > 0)
            Set(_parking, false); // stepping on the brakes releases the parking brake (as in the real cockpit)
        Set(_brakeL, brakes);
        Set(_brakeR, brakes);

        if (_trim.IsValid)
        {
            // Main electric trim switches, at the package's trim rate and stopped at its trim travel.
            double trim = _bus[_trim];
            if (k.IsKeyDown(Keys.Home)) trim -= _cockpit.TrimRate * dt; // nose down
            if (k.IsKeyDown(Keys.End)) trim += _cockpit.TrimRate * dt;  // nose up
            _bus[_trim] = Math.Clamp(trim, _cockpit.TrimMin, _cockpit.TrimMax);
        }

        UpdateLights(k, shift);
    }

    /// <summary>Exterior light switches: each key toggles its group (both sides together).</summary>
    private void UpdateLights(KeyboardState k, bool shift)
    {
        bool ctrl = k.IsKeyDown(Keys.LeftControl) || k.IsKeyDown(Keys.RightControl);
        if (!ctrl && Pressed(k, Keys.L)) // Ctrl+L is the airport lighting override (game)
        {
            if (shift)
            {
                // All exterior lights: off if any is on, otherwise everything on.
                bool anyOn = false;
                foreach (var h in _allLights)
                    anyOn |= h.IsValid && _bus[h] >= 0.5;
                foreach (var h in _allLights)
                    Set(h, !anyOn);
            }
            else
            {
                Toggle(_landingL, _landingR);
            }
        }
        if (Pressed(k, Keys.N))
        {
            if (shift)
                Toggle(_strobe, VarHandle.Invalid);
            else
                Toggle(_nav, VarHandle.Invalid);
        }
        if (Pressed(k, Keys.K)) Toggle(_beacon, VarHandle.Invalid);
        if (Pressed(k, Keys.J)) Toggle(_taxi, VarHandle.Invalid);
        if (Pressed(k, Keys.U)) Toggle(_turnoffL, _turnoffR);
        if (Pressed(k, Keys.O)) Toggle(_logo, VarHandle.Invalid);
        if (Pressed(k, Keys.I)) Toggle(_wing, VarHandle.Invalid);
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

    public void EndFrame(KeyboardState k) => _prev = k;

    private static double Axis(KeyboardState k, Keys negative, Keys positive) =>
        (k.IsKeyDown(positive) ? 1.0 : 0.0) - (k.IsKeyDown(negative) ? 1.0 : 0.0);

    /// <summary>Keyboard "stick": moves towards the held direction at 2.5/s and springs back at 4/s.</summary>
    private static double Ramp(double current, double target, double dt, double rise)
    {
        // Moving towards a larger deflection uses the rise rate; centring (or reversing) is quick.
        double rate = Math.Abs(target) > Math.Abs(current) && Math.Sign(target) != -Math.Sign(current) ? rise : 2.5;
        double step = rate * dt;
        return Math.Abs(target - current) <= step ? target : current + Math.Sign(target - current) * step;
    }

    private static double Deadzone(double v) => Math.Abs(v) < 0.04 ? 0 : (v - Math.Sign(v) * 0.04) / 0.96;

    /// <summary>
    /// Stick response curve: fine control near centre, full travel at the stops (x·(1−e) + x³·e, e = 0.5).
    /// Desktop sticks have ~5 cm of throw against ~30 cm of a real control column.
    /// </summary>
    private static double Expo(double v) => v * (1 - StickExpo) + v * v * v * StickExpo;

    private const double StickExpo = 0.5;
}
