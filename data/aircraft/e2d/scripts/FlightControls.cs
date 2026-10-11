using WingSim.Sdk.Scripting;

namespace E2D;

/// <summary>
/// E-2D primary and secondary flight controls: hydraulically boosted ailerons, elevators and the three rudders
/// (outer fins and the right inner fin, driven together), tab trim, a yaw stability augmentation (the E-2C/D
/// "PASAS" is a directional-only augmentation, Williams, U. Tennessee thesis 2002) and the Fowler flaps with aileron
/// droop. Sign conventions follow the model: positive = trailing edge down (rudder: trailing edge right).
/// Flap positions UP / TAKEOFF / LAND = 0 / 20 / 30°, droop, travels, rates and gains are estimates.
/// </summary>
public sealed class FlightControls : AircraftScript
{
    private const double AileronUp = 20, AileronDown = 15, AileronRate = 60;        // [est]
    private const double ElevatorUp = 22, ElevatorDown = 15, ElevatorRate = 45;     // [est]
    private const double RudderTravel = 25, RudderRate = 45;                        // [est]
    private const double TrimMin = -10, TrimMax = 10, TabRatio = 1.5;               // [est]
    private const double YawDamperGain = 0.8, YawDamperAuthority = 4, YawDamperWashout = 3; // [est]

    private static readonly double[] FlapDetents = [0, 20, 30];
    private const double FlapRate = 2.0;            // deg/s [est]
    private const double DroopAtFullFlap = 10;      // aileron droop with the flaps [est]

    private VarRef _pitch, _roll, _yaw, _flapLever, _trim, _rudderTrim, _aileronTrim, _yawRate, _onGround;
    private VarRef _ailL, _ailR, _elevL, _elevR, _elevTab, _rudder, _flapL, _flapR, _yawDamperOn;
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
        _yawDamperOn = Context.DefineVar("controls.yaw_damper", "bool", 1, "Directional stability augmentation engaged");

        _ailL = Context.DefineVar("surfaces.aileron.L.deg", "deg");
        _ailR = Context.DefineVar("surfaces.aileron.R.deg", "deg");
        _elevL = Context.DefineVar("surfaces.elevator.L.deg", "deg");
        _elevR = Context.DefineVar("surfaces.elevator.R.deg", "deg");
        _elevTab = Context.DefineVar("surfaces.elevator_tab.deg", "deg", 0, "Elevator trim tabs (visual), trailing edge down");
        _rudder = Context.DefineVar("surfaces.rudder.deg", "deg");
        _flapL = Context.DefineVar("surfaces.flap.L.deg", "deg");
        _flapR = Context.DefineVar("surfaces.flap.R.deg", "deg");
    }

    public override void OnSimulate(double dt)
    {
        double pitch = Math.Clamp(_pitch.Value, -1, 1);
        double roll = Math.Clamp(_roll.Value, -1, 1);
        bool onGround = _onGround.AsBool;

        // Ailerons about the drooped, trimmed position.
        double droop = DroopAtFullFlap * Math.Clamp(_flapL.Value / FlapDetents[^1], 0, 1);
        double aileronTrim = Math.Clamp(_aileronTrim.Value, -5, 5);
        Drive(_ailL, Math.Clamp(droop + (roll >= 0 ? roll * AileronDown : roll * AileronUp) + aileronTrim, -AileronUp, AileronDown + DroopAtFullFlap), AileronRate, dt);
        Drive(_ailR, Math.Clamp(droop + (roll >= 0 ? -roll * AileronUp : -roll * AileronDown) - aileronTrim, -AileronUp, AileronDown + DroopAtFullFlap), AileronRate, dt);

        double trim = Math.Clamp(_trim.Value, TrimMin, TrimMax);
        double column = pitch >= 0 ? -pitch * ElevatorUp : -pitch * ElevatorDown;
        double elevator = Math.Clamp(column - trim, -ElevatorUp, ElevatorDown);
        Drive(_elevL, elevator, ElevatorRate, dt);
        Drive(_elevR, elevator, ElevatorRate, dt);
        _elevTab.Value = trim * TabRatio;

        double r = _yawRate.Value;
        _yawRateWashout += (r - _yawRateWashout) * (1 - Math.Exp(-dt / YawDamperWashout));
        double damper = _yawDamperOn.AsBool && !onGround
            ? Math.Clamp(-YawDamperGain * (r - _yawRateWashout), -YawDamperAuthority, YawDamperAuthority)
            : 0;
        double rudderTrim = Math.Clamp(_rudderTrim.Value, -10, 10);
        Drive(_rudder, Math.Clamp(Math.Clamp(_yaw.Value, -1, 1) * RudderTravel + rudderTrim + damper, -RudderTravel, RudderTravel), RudderRate, dt);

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
