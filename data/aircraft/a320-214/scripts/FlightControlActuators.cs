using WingSim.Sdk.Scripting;

namespace A320;

/// <summary>
/// The A320's surfaces: turns the flight control law's commands (<c>fctl.cmd.*</c>, written by
/// <c>FlightControlLaw.cs</c> today and by the A3 fly-by-wire laws later) into surface positions through rate-limited
/// actuators, and runs the secondary controls: the speedbrake and the ground spoilers (SEC), the flaps and slats (SFCC).
/// Signs follow WingSim: trailing edge down positive, rudder trailing edge right, spoilers up, slats down (degrees).
/// <para>
/// Sources: travel and logic from the A320 FCOM descriptions (DSC-27-10 surfaces, DSC-27-40 speedbrake and ground
/// spoilers, DSC-27-50 flaps and slats) [verify against an operator FCOM]; flap and slat rates are those of the imported
/// FlightGear SFCC (30 s to FULL flaps, 20 s for the slats); actuator rates [est]. The hydraulic physics of the actuators
/// (rate from flow and pressure, blow-down, damping mode) is A3 §3.2; this script is its rate-limited placeholder.
/// </para>
/// </summary>
public sealed class FlightControlActuators : AircraftScript
{
    // Actuator rates, deg/s [est].
    private const double AileronRate = 60, ElevatorRate = 50, RudderRate = 50, SpoilerRate = 60, SpeedbrakeRate = 30;
    private const double ThsRate = 1.0;

    // Spoilers 1 (inboard) .. 5 (outboard): roll on 2–5, speedbrake on 2–4 (40° at full lever [est: FCOM gives the
    // panels' maximum, the per-panel speedbrake split is not public]), ground spoilers all five to 50°.
    private static readonly bool[] RollPanel = [false, true, true, true, true];
    private static readonly bool[] SpeedbrakePanel = [false, true, true, true, false];
    private const double SpeedbrakeMax = 40, GroundSpoilerMax = 50, RollSpoilerMax = 35;

    // Ground spoilers (FCOM DSC-27-10 "speedbrakes and ground spoilers", as the operators' training material quotes it):
    //  - landing, full extension: both main gears on the ground and, ARMED, both thrust levers at or below idle, or
    //    reverse selected on at least one engine (the other lever below MCT), armed or not;
    //  - landing, partial extension (phase lift dumping): one main gear on the ground with the same lever conditions;
    //  - rejected take-off: wheel speed above 72 kt and, ARMED, both levers at idle, or reverse selected on one engine
    //    (the other at idle), armed or not;
    //  - retraction: after a landing or a rejected take-off when the ground spoilers are disarmed (lever to RET, or the
    //    reverse that extended them stowed); at a touch and go when a thrust lever is advanced beyond 20° of TLA.
    // The landing case is the SEC's flight-to-ground transition: crews arm the ground spoilers at line-up with the levers
    // at idle and they stay retracted, so the landing logic needs a previous flight. "Flight" here: both main gears
    // extended for 3 s [est: rejects a strut topping out on a bump and a placement settling onto the gear]. Partial
    // extension 10° [est].
    private const double LeverArmed = -0.5, IdleThrottle = 0.05, BelowMct = 0.77;
    private const double TouchAndGoThrottle = 20.0 / 45.0; // 20° of TLA on the 0–45° lever (package.json cockpit.thrustLevers)
    private const double RtoSpeed = 72 * 1852.0 / 3600.0; // m/s, wheel speed
    private const double FlightConfirmSeconds = 3, PartialGroundSpoiler = 10, StoppedKt = 20;

    // SFCC (FCOM DSC-27-50): lever 0 / 1 / 2 / 3 / FULL → slats/flaps 0/0, 18/0 (CONF 1) or 18/10 (CONF 1+F), 22/15,
    // 22/20, 27/35 (CFM airplanes). Lever 1 gives 1+F when selected on the ground (take-off) and when coming down from
    // CONF 2 below 210 kt; 1+F flaps retract automatically above 210 kt (flap auto-retraction).
    private static readonly double[] SlatDeg = [0, 18, 22, 22, 27];
    private static readonly double[] FlapDeg = [0, 0, 15, 20, 35];
    private const double OnePlusFFlap = 10, OnePlusFMaxKt = 210;
    private const double FlapRate = 35.0 / 30.0, SlatRate = 27.0 / 20.0;

    private VarRef _cmdElevator, _cmdThs, _cmdAileronL, _cmdAileronR, _cmdRollL, _cmdRollR, _cmdRudder;
    private VarRef _flapLever, _speedbrakeLever, _cas, _wowL, _wowR, _wheelL, _wheelR;
    private VarRef _throttle1, _throttle2, _reverser1, _reverser2;
    private VarRef _ailL, _ailR, _elevL, _elevR, _rudder, _ths, _flapL, _flapR, _slatL, _slatR;
    private VarRef _speedbrakeDeg, _groundSpoilersOut, _conf;
    private readonly VarRef[] _spoilerL = new VarRef[5];
    private readonly VarRef[] _spoilerR = new VarRef[5];
    private int _lastLever = -1;
    private bool _onePlusF, _wasAirborne;
    private double _airborneTime;
    private GroundSpoilerState _groundSpoilers;
    private bool _extendedByReverse;

    private enum GroundSpoilerState { Retracted, Partial, Full }

    public override void OnLoad()
    {
        _cmdElevator = Context.GetVar("fctl.cmd.elevator_deg");
        _cmdThs = Context.GetVar("fctl.cmd.ths_deg");
        _cmdAileronL = Context.GetVar("fctl.cmd.aileron.L_deg");
        _cmdAileronR = Context.GetVar("fctl.cmd.aileron.R_deg");
        _cmdRollL = Context.GetVar("fctl.cmd.roll_spoiler.L_deg");
        _cmdRollR = Context.GetVar("fctl.cmd.roll_spoiler.R_deg");
        _cmdRudder = Context.GetVar("fctl.cmd.rudder_deg");
        _flapLever = Context.GetVar("controls.flaps.lever");
        _speedbrakeLever = Context.GetVar("controls.speedbrake.lever");
        _cas = Context.GetVar("airdata.ias_kt");
        _wowL = Context.GetVar("gear.main.L.wow");
        _wowR = Context.GetVar("gear.main.R.wow");
        _wheelL = Context.GetVar("gear.main.L.wheel_speed_mps");
        _wheelR = Context.GetVar("gear.main.R.wheel_speed_mps");
        _throttle1 = Context.GetVar("controls.throttle.1");
        _throttle2 = Context.GetVar("controls.throttle.2");
        _reverser1 = Context.GetVar("controls.reverser.1");
        _reverser2 = Context.GetVar("controls.reverser.2");

        _ailL = Context.DefineVar("surfaces.aileron.L.deg", "deg");
        _ailR = Context.DefineVar("surfaces.aileron.R.deg", "deg");
        _elevL = Context.DefineVar("surfaces.elevator.L.deg", "deg");
        _elevR = Context.DefineVar("surfaces.elevator.R.deg", "deg");
        _rudder = Context.DefineVar("surfaces.rudder.deg", "deg");
        _ths = Context.DefineVar("surfaces.stabilizer.deg", "deg", 0, "THS, trailing edge down positive (nose-down trim)");
        _flapL = Context.DefineVar("surfaces.flap.L.deg", "deg");
        _flapR = Context.DefineVar("surfaces.flap.R.deg", "deg");
        _slatL = Context.DefineVar("surfaces.slat.L.deg", "deg");
        _slatR = Context.DefineVar("surfaces.slat.R.deg", "deg");
        for (int i = 0; i < 5; i++)
        {
            _spoilerL[i] = Context.DefineVar($"surfaces.spoiler.L{i + 1}.deg", "deg");
            _spoilerR[i] = Context.DefineVar($"surfaces.spoiler.R{i + 1}.deg", "deg");
        }
        _speedbrakeDeg = Context.DefineVar("surfaces.speedbrake.deg", "deg", 0, "Speedbrake deflection of spoilers 2-4 (both wings, without the roll part)");
        _groundSpoilersOut = Context.DefineVar("fctl.ground_spoilers", "bool", 0, "Ground spoilers extended (SEC)");
        _conf = Context.DefineVar("fctl.conf", "enum", 0, "Slat/flap configuration: 0 clean, 1 CONF 1, 2 CONF 1+F, 3 CONF 2, 4 CONF 3, 5 FULL (target)");
    }

    public override void OnReset()
    {
        _onePlusF = _wasAirborne = _extendedByReverse = false;
        _airborneTime = 0;
        _groundSpoilers = GroundSpoilerState.Retracted;
        _lastLever = -1; // the lever position found after a placement counts as a new selection
        // The actuators where a new aircraft has them, but the flaps and slats: the start state (written before the
        // reset) sets them, and the 1+F logic above reads them.
        foreach (var v in new[] { _ailL, _ailR, _elevL, _elevR, _rudder, _ths, _speedbrakeDeg, _groundSpoilersOut, _conf })
            v.Reset();
        for (int i = 0; i < _spoilerL.Length; i++)
        {
            _spoilerL[i].Reset();
            _spoilerR[i].Reset();
        }
    }

    public override void OnSimulate(double dt)
    {
        bool onGround = _wowL.AsBool || _wowR.AsBool;
        double cas = Math.Max(_cas.Value, 0);

        // Primary surfaces.
        Drive(_elevL, _cmdElevator.Value, ElevatorRate, dt);
        Drive(_elevR, _cmdElevator.Value, ElevatorRate, dt);
        Drive(_ths, _cmdThs.Value, ThsRate, dt);
        Drive(_ailL, _cmdAileronL.Value, AileronRate, dt);
        Drive(_ailR, _cmdAileronR.Value, AileronRate, dt);
        Drive(_rudder, _cmdRudder.Value, RudderRate, dt);

        // Flaps and slats.
        int lever = (int)Math.Clamp(Math.Round(_flapLever.Value), 0, 4);
        if (lever == 1 && _lastLever != 1)
            _onePlusF = onGround || (_lastLever >= 2 && cas < OnePlusFMaxKt)
                        || (_lastLever < 0 && _flapL.Value > 5 && cas < OnePlusFMaxKt); // placed with 1+F already set
        if (lever != 1 || cas > OnePlusFMaxKt)
            _onePlusF = lever == 1 && _onePlusF && cas <= OnePlusFMaxKt;
        _lastLever = lever;
        double flapTarget = lever == 1 && _onePlusF ? OnePlusFFlap : FlapDeg[lever];
        Drive(_flapL, flapTarget, FlapRate, dt);
        Drive(_flapR, flapTarget, FlapRate, dt);
        Drive(_slatL, SlatDeg[lever], SlatRate, dt);
        Drive(_slatR, SlatDeg[lever], SlatRate, dt);
        _conf.Value = lever switch { 0 => 0, 1 => _onePlusF ? 2 : 1, _ => lever + 1 };

        // Ground spoilers.
        double t1 = _throttle1.Value, t2 = _throttle2.Value;
        bool bothIdle = t1 <= IdleThrottle && t2 <= IdleThrottle;
        bool rev1 = _reverser1.Value > 0.05, rev2 = _reverser2.Value > 0.05;
        bool reverse = (rev1 && (rev2 || t2 < BelowMct)) || (rev2 && t1 < BelowMct);
        bool spunUp = Math.Max(_wheelL.Value, _wheelR.Value) > RtoSpeed;
        bool mainGround = _wowL.AsBool && _wowR.AsBool;
        bool armed = _speedbrakeLever.Value < LeverArmed;
        _airborneTime = onGround ? 0 : _airborneTime + dt;
        if (_airborneTime >= FlightConfirmSeconds)
            _wasAirborne = true;
        var demand = GroundSpoilerState.Retracted;
        if (_wasAirborne && onGround && ((armed && bothIdle) || reverse))
            demand = mainGround ? GroundSpoilerState.Full : GroundSpoilerState.Partial;
        else if (!_wasAirborne && mainGround && spunUp && ((armed && bothIdle) || (reverse && BothIdleOrReverse(t1, t2, rev1, rev2))))
            demand = GroundSpoilerState.Full;
        if (demand > _groundSpoilers)
        {
            _groundSpoilers = demand;
            _extendedByReverse = !armed;
        }
        bool disarmed = _extendedByReverse ? !rev1 && !rev2 : !armed;
        if (_groundSpoilers != GroundSpoilerState.Retracted
            && (disarmed || (!rev1 && !rev2 && Math.Max(t1, t2) > TouchAndGoThrottle) || !onGround))
            _groundSpoilers = demand;
        if (onGround && cas < StoppedKt && !spunUp)
            _wasAirborne = false; // stopped: the next run is a take-off
        _groundSpoilersOut.AsBool = _groundSpoilers != GroundSpoilerState.Retracted;

        // Speedbrake (inhibited in CONF FULL) plus roll; the up-going wing's panels retract by the roll command.
        double speedbrake = lever == 4 ? 0 : Math.Clamp(_speedbrakeLever.Value, 0, 1) * SpeedbrakeMax;
        double rollL = _cmdRollL.Value, rollR = _cmdRollR.Value;
        for (int i = 0; i < 5; i++)
        {
            double sb = SpeedbrakePanel[i] && !onGround ? speedbrake : 0;
            double left = sb, right = sb;
            if (RollPanel[i])
            {
                left = Math.Clamp(sb + rollL - rollR, 0, Math.Max(sb, RollSpoilerMax));
                right = Math.Clamp(sb + rollR - rollL, 0, Math.Max(sb, RollSpoilerMax));
            }
            if (_groundSpoilers != GroundSpoilerState.Retracted)
                left = right = _groundSpoilers == GroundSpoilerState.Full ? GroundSpoilerMax : Math.Max(Math.Max(left, right), PartialGroundSpoiler);
            double rate = _groundSpoilers != GroundSpoilerState.Retracted || (sb > 0 && rollL == 0 && rollR == 0) ? SpeedbrakeRate : SpoilerRate;
            Drive(_spoilerL[i], left, rate, dt);
            Drive(_spoilerR[i], right, rate, dt);
        }
        _speedbrakeDeg.Value = Math.Min(_spoilerL[2].Value, _spoilerR[2].Value);
    }

    /// <summary>RTO with reverse: reverse on one engine, the other lever at idle (or in reverse too).</summary>
    private static bool BothIdleOrReverse(double t1, double t2, bool rev1, bool rev2) =>
        (rev1 || t1 <= IdleThrottle) && (rev2 || t2 <= IdleThrottle);

    private static void Drive(VarRef surface, double target, double rate, double dt)
    {
        double current = surface.Value;
        double step = rate * dt;
        surface.Value = Math.Abs(target - current) <= step ? target : current + Math.Sign(target - current) * step;
    }
}
