using WingSim.Sdk.Scripting;

namespace B737Max8;

/// <summary>
/// 737 MAX 8 primary and secondary flight controls: maps cockpit controls to surface positions through
/// hydraulic actuator rate limits, roll spoilers, speedbrakes and the flap/slat schedule.
/// Sign conventions follow the model: positive = trailing edge down (rudder: trailing edge right).
/// </summary>
public sealed class FlightControls : AircraftScript
{
    // Surface travel (deg) and actuator rates (deg/s). Approximate published 737NG/MAX values.
    private const double AileronUp = 20, AileronDown = 15, AileronRate = 60;
    private const double ElevatorUp = 22, ElevatorDown = 15, ElevatorRate = 50;
    private const double RudderTravel = 26, RudderRate = 50;
    private const double FlightSpoilerMax = 38, GroundSpoilerMax = 60, SpoilerRate = 60;
    private const double FlightDetentSpoiler = 33;   // flight spoilers with the speedbrake in FLIGHT DETENT
    private const double RollSpoilerDeadband = 0.1;  // fraction of wheel travel before roll spoilers rise
    private const double FlapRate = 2.0;             // trailing edge flaps, deg/s
    private const double SlatRate = 25.0;            // leading edge devices, %/s
    private const double StabRate = 0.5;             // stabilizer, deg/s
    private const double RudderFullAuthorityKt = 135; // rudder pressure limiter: full travel below this IAS
    private const double RudderMinTravel = 4;         // deg, high-speed blow-down limit
    private const double YawDamperGain = 0.8;         // deg rudder per deg/s yaw rate
    private const double YawDamperAuthority = 3;      // deg
    private const double YawDamperWashout = 3;        // s, lets steady turns through

    private static readonly double[] FlapDetents = [0, 1, 2, 5, 10, 15, 25, 30, 40];

    private VarRef _pitch, _roll, _yaw, _flapLever, _speedbrake, _trim;
    private VarRef _ailL, _ailR, _elevL, _elevR, _rudder, _stab;
    private VarRef _ias, _yawRate, _yawDamperOn, _onGround;
    private double _yawRateWashout;
    private VarRef _flapL, _flapR, _slatL, _slatR, _kruegerL, _kruegerR;
    private readonly VarRef[] _spoilerL = new VarRef[6];
    private readonly VarRef[] _spoilerR = new VarRef[6];

    public override void OnLoad()
    {
        _pitch = Context.GetVar("controls.pitch");
        _roll = Context.GetVar("controls.roll");
        _yaw = Context.GetVar("controls.yaw");
        _flapLever = Context.GetVar("controls.flaps.lever");
        _speedbrake = Context.GetVar("controls.speedbrake.lever");
        _trim = Context.GetVar("controls.stab_trim");
        _ias = Context.GetVar("airdata.ias_kt");
        _yawRate = Context.GetVar("motion.r_dps");
        _onGround = Context.GetVar("gear.main.L.wow");
        _yawDamperOn = Context.DefineVar("controls.yaw_damper", "bool", 1, "Yaw damper engaged");

        _ailL = Context.DefineVar("surfaces.aileron.L.deg", "deg");
        _ailR = Context.DefineVar("surfaces.aileron.R.deg", "deg");
        _elevL = Context.DefineVar("surfaces.elevator.L.deg", "deg");
        _elevR = Context.DefineVar("surfaces.elevator.R.deg", "deg");
        _rudder = Context.DefineVar("surfaces.rudder.deg", "deg");
        _stab = Context.DefineVar("surfaces.stabilizer.deg", "deg");
        _flapL = Context.DefineVar("surfaces.flap.L.deg", "deg");
        _flapR = Context.DefineVar("surfaces.flap.R.deg", "deg");
        _slatL = Context.DefineVar("surfaces.slat.L.pct", "%");
        _slatR = Context.DefineVar("surfaces.slat.R.pct", "%");
        _kruegerL = Context.DefineVar("surfaces.krueger.L.pct", "%");
        _kruegerR = Context.DefineVar("surfaces.krueger.R.pct", "%");
        for (int i = 0; i < 6; i++)
        {
            _spoilerL[i] = Context.DefineVar($"surfaces.spoiler.L{i + 1}.deg", "deg");
            _spoilerR[i] = Context.DefineVar($"surfaces.spoiler.R{i + 1}.deg", "deg");
        }
    }

    public override void OnSimulate(double dt)
    {
        double pitch = Math.Clamp(_pitch.Value, -1, 1);
        double roll = Math.Clamp(_roll.Value, -1, 1);

        // Ailerons: right wheel = left aileron down, right aileron up.
        Drive(_ailL, roll >= 0 ? roll * AileronDown : roll * AileronUp, AileronRate, dt);
        Drive(_ailR, roll >= 0 ? -roll * AileronUp : -roll * AileronDown, AileronRate, dt);

        // Elevators: pull = trailing edge up (negative).
        double elevator = pitch >= 0 ? -pitch * ElevatorUp : -pitch * ElevatorDown;
        Drive(_elevL, elevator, ElevatorRate, dt);
        Drive(_elevR, elevator, ElevatorRate, dt);
        // Rudder: pedal travel shrinks with airspeed (pressure limiter / blow-down) and the yaw damper adds
        // a small washed-out correction against Dutch roll.
        double ias = Math.Max(_ias.Value, 1);
        double travel = Math.Max(RudderMinTravel, RudderTravel * Math.Min(1, (RudderFullAuthorityKt / ias) * (RudderFullAuthorityKt / ias)));
        double r = _yawRate.Value;
        _yawRateWashout += (r - _yawRateWashout) * (1 - Math.Exp(-dt / YawDamperWashout));
        double yawDamper = _yawDamperOn.AsBool && !_onGround.AsBool
            ? Math.Clamp(-YawDamperGain * (r - _yawRateWashout), -YawDamperAuthority, YawDamperAuthority)
            : 0;
        Drive(_rudder, Math.Clamp(_yaw.Value, -1, 1) * travel + yawDamper, RudderRate, dt);

        // Stabilizer trim: more units = more nose up = trailing edge up.
        Drive(_stab, -(Math.Clamp(_trim.Value, 0, 17) - 4.0) * 0.8, StabRate, dt);

        // Spoilers: panels 1-4 are flight spoilers (roll + speedbrake), 5-6 ground spoilers.
        double lever = Math.Max(0, _speedbrake.Value);
        double flightSb = Math.Min(lever, 1.0) * FlightDetentSpoiler + (lever > 1.0 ? FlightSpoilerMax - FlightDetentSpoiler : 0);
        double rollSpoiler = Math.Max(0, (Math.Abs(roll) - RollSpoilerDeadband) / (1 - RollSpoilerDeadband)) * FlightSpoilerMax;
        for (int i = 0; i < 6; i++)
        {
            bool flight = i < 4;
            double ground = lever > 1.0 ? GroundSpoilerMax : 0;
            double left = flight ? flightSb + (roll < 0 ? rollSpoiler : 0) : ground;
            double right = flight ? flightSb + (roll > 0 ? rollSpoiler : 0) : ground;
            double max = flight ? FlightSpoilerMax : GroundSpoilerMax;
            Drive(_spoilerL[i], Math.Min(left, max), SpoilerRate, dt);
            Drive(_spoilerR[i], Math.Min(right, max), SpoilerRate, dt);
        }

        // Flaps and leading edge devices follow the lever schedule.
        int detent = (int)Math.Clamp(Math.Round(_flapLever.Value), 0, FlapDetents.Length - 1);
        double flap = FlapDetents[detent];
        Drive(_flapL, flap, FlapRate, dt);
        Drive(_flapR, flap, FlapRate, dt);
        double slat = detent == 0 ? 0 : detent <= 3 ? 50 : 100; // flaps 1-5: EXTEND, 10-40: FULL EXTEND
        Drive(_slatL, slat, SlatRate, dt);
        Drive(_slatR, slat, SlatRate, dt);
        Drive(_kruegerL, detent == 0 ? 0 : 100, SlatRate * 2, dt);
        Drive(_kruegerR, detent == 0 ? 0 : 100, SlatRate * 2, dt);
    }

    private static void Drive(VarRef surface, double target, double rate, double dt)
    {
        double current = surface.Value;
        double step = rate * dt;
        surface.Value = Math.Abs(target - current) <= step ? target : current + Math.Sign(target - current) * step;
    }
}
