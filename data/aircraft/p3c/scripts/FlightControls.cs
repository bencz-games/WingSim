using WingSim.Sdk.Scripting;

namespace P3C;

/// <summary>
/// P-3C primary and secondary flight controls: hydraulically boosted ailerons, elevators and rudder (boost
/// actuator rates), tab trim on all three axes, a light yaw damper and the Lockheed-Fowler flaps.
/// Sign conventions follow the model: positive = trailing edge down (rudder: trailing edge right).
/// <para>
/// Trim: with boosted surfaces the trim tabs set where the surface floats hands-off, so the trim is the trimmed
/// surface position (controls.stab_trim = elevator, degrees nose up). The tabs are animated opposite to it.
/// Flap positions 0 / 10 / 18 / 40° (UP / MANEUVER / TAKEOFF-APPROACH / LAND, indicator 0 / 39 / 78 / 100 %) and
/// their limit speeds are NATOPS values; surface travels, actuator rates and flap transit time are estimates.
/// </para>
/// </summary>
public sealed class FlightControls : AircraftScript
{
    private const double AileronUp = 20, AileronDown = 15, AileronRate = 50;        // [est]
    private const double ElevatorUp = 20, ElevatorDown = 15, ElevatorRate = 40;     // [est]
    private const double RudderTravel = 25, RudderRate = 40;                        // [est]
    private const double TrimMin = -10, TrimMax = 10, TabRatio = 1.5;               // [est] tab deflection per trimmed degree
    private const double YawDamperGain = 0.6, YawDamperAuthority = 3, YawDamperWashout = 3; // [est]

    private static readonly double[] FlapDetents = [0, 10, 18, 40];
    private const double FlapRate = 2.0;   // deg/s: UP → LAND in ≈20 s [est]

    private VarRef _pitch, _roll, _yaw, _flapLever, _trim, _rudderTrim, _aileronTrim, _yawRate, _onGround;
    private VarRef _ailL, _ailR, _elevL, _elevR, _elevTab, _rudder, _rudderTab, _flapL, _flapR, _yawDamperOn;
    private double _yawRateWashout;

    public override void OnLoad()
    {
        _pitch = Context.GetVar("controls.pitch");
        _roll = Context.GetVar("controls.roll");
        _yaw = Context.GetVar("controls.yaw");
        _flapLever = Context.GetVar("controls.flaps.lever");
        _trim = Context.GetVar("controls.stab_trim");
        _rudderTrim = Context.GetVar("controls.rudder_trim");
        _aileronTrim = Context.GetVar("controls.aileron_trim");
        _yawRate = Context.GetVar("motion.r_dps");
        _onGround = Context.GetVar("gear.main.L.wow");
        _yawDamperOn = Context.DefineVar("controls.yaw_damper", "bool", 1, "Yaw damper engaged");

        _ailL = Context.DefineVar("surfaces.aileron.L.deg", "deg");
        _ailR = Context.DefineVar("surfaces.aileron.R.deg", "deg");
        _elevL = Context.DefineVar("surfaces.elevator.L.deg", "deg");
        _elevR = Context.DefineVar("surfaces.elevator.R.deg", "deg");
        _elevTab = Context.DefineVar("surfaces.elevator_tab.deg", "deg", 0, "Elevator trim tabs (visual), trailing edge down");
        _rudder = Context.DefineVar("surfaces.rudder.deg", "deg");
        _rudderTab = Context.DefineVar("surfaces.rudder_tab.deg", "deg", 0, "Rudder trim tab (visual), trailing edge right");
        _flapL = Context.DefineVar("surfaces.flap.L.deg", "deg");
        _flapR = Context.DefineVar("surfaces.flap.R.deg", "deg");
    }

    public override void OnSimulate(double dt)
    {
        double pitch = Math.Clamp(_pitch.Value, -1, 1);
        double roll = Math.Clamp(_roll.Value, -1, 1);
        bool onGround = _onGround.AsBool;

        // Ailerons (right wheel: left aileron down) about the trimmed position.
        double aileronTrim = Math.Clamp(_aileronTrim.Value, -5, 5);
        Drive(_ailL, Math.Clamp((roll >= 0 ? roll * AileronDown : roll * AileronUp) + aileronTrim, -AileronUp, AileronDown), AileronRate, dt);
        Drive(_ailR, Math.Clamp((roll >= 0 ? -roll * AileronUp : -roll * AileronDown) - aileronTrim, -AileronUp, AileronDown), AileronRate, dt);

        // Elevator: column about the trimmed (hands-off) position; pull = trailing edge up (negative).
        double trim = Math.Clamp(_trim.Value, TrimMin, TrimMax);
        double column = pitch >= 0 ? -pitch * ElevatorUp : -pitch * ElevatorDown;
        double elevator = Math.Clamp(column - trim, -ElevatorUp, ElevatorDown);
        Drive(_elevL, elevator, ElevatorRate, dt);
        Drive(_elevR, elevator, ElevatorRate, dt);
        _elevTab.Value = trim * TabRatio;

        // Rudder with trim and a washed-out yaw damper.
        double r = _yawRate.Value;
        _yawRateWashout += (r - _yawRateWashout) * (1 - Math.Exp(-dt / YawDamperWashout));
        double damper = _yawDamperOn.AsBool && !onGround
            ? Math.Clamp(-YawDamperGain * (r - _yawRateWashout), -YawDamperAuthority, YawDamperAuthority)
            : 0;
        double rudderTrim = Math.Clamp(_rudderTrim.Value, -10, 10);
        Drive(_rudder, Math.Clamp(Math.Clamp(_yaw.Value, -1, 1) * RudderTravel + rudderTrim + damper, -RudderTravel, RudderTravel), RudderRate, dt);
        _rudderTab.Value = -rudderTrim * TabRatio;

        // Flaps: one electric drive, constant rate between the four positions.
        int detent = (int)Math.Clamp(Math.Round(_flapLever.Value), 0, FlapDetents.Length - 1);
        Drive(_flapL, FlapDetents[detent], FlapRate, dt);
        Drive(_flapR, FlapDetents[detent], FlapRate, dt);
    }

    private static void Drive(VarRef surface, double target, double rate, double dt)
    {
        double current = surface.Value;
        double step = rate * dt;
        surface.Value = Math.Abs(target - current) <= step ? target : current + Math.Sign(target - current) * step;
    }
}
