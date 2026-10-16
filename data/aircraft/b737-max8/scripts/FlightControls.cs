using WingSim.Sdk.Scripting;

namespace B737Max8;

/// <summary>
/// 737 MAX 8 primary and secondary flight controls: maps cockpit controls to surface positions through
/// hydraulic actuator rate limits, roll spoilers, speedbrakes, the stabilizer trim, the rudder pressure
/// limiter, the yaw damper and the flap/slat schedule.
/// Sign conventions follow the model: positive = trailing edge down (rudder: trailing edge right).
/// Values: 737NG/MAX FCOM/AMM data collected in docs/research/02-dados-737-max8.md.
/// </summary>
public sealed class FlightControls : AircraftScript
{
    // Primary surfaces: travel (deg) and actuator rates (deg/s).
    private const double AileronUp = 20, AileronDown = 15, AileronRate = 60;
    private const double ElevatorUp = 22, ElevatorDown = 15, ElevatorRate = 50;
    private const double RudderTravel = 26, RudderRate = 50;

    // Spoilers, panel index 0 = outermost (#1/#12) … 5 = innermost (#6/#7).
    // #1 and #6 are ground spoilers; #2–#5 are flight spoilers (roll + speedbrake).
    private static readonly double[] FlightDetentDeg = [0, 24.5, 24.5, 19.5, 19.5, 0]; // speedbrake FLIGHT DETENT
    private static readonly double[] FlightMaxDeg = [0, 38, 38, 33, 33, 0];            // in flight, lever UP / full roll
    private static readonly double[] GroundMaxDeg = [60, 38, 38, 33, 33, 52];          // on the ground, lever UP
    private const double SpoilerRate = 60;

    // Automatic speedbrake (737NG/MAX FCOM 9.10, "Speed brake lever ARMED"/RTO): the lever has an ARMED detent
    // (−1). Armed: on landing with both thrust levers at idle and the main gear on the ground (or the main wheels
    // spun up past 60 kt), the actuator drives the lever to UP. Down (take-off): a rejected take-off above 60 kt
    // wheel speed with both thrust levers at idle and a reverse thrust lever raised deploys it too. Advancing a
    // thrust lever after an automatic deployment stows the lever.
    private const double LeverArmed = -1, LeverUp = 1.2;
    private const double AutoSpeedbrakeWheelSpeed = 60 * 1852.0 / 3600.0; // m/s
    private const double IdleThrottle = 0.05, AdvancedThrottle = 0.2;
    private const double RollSpoilerDeadband = 0.1;  // fraction of wheel travel before roll spoilers rise

    // Stabilizer: 0 units = +4.2° leading edge up (nose down), 17 units = −12.9° (nose up), ≈1°/unit.
    // Positive model rotation = trailing edge down = leading edge up.
    private const double StabAtZeroUnits = 4.2, StabDegPerUnit = 17.1 / 17.0;
    private const double StabRateFlapsUp = 0.2, StabRateFlapsDown = 0.4; // deg/s (main electric trim)

    // Elevator feel (column force → column position). The pilot applies a force; the feel computer makes the
    // force per column travel grow with dynamic pressure, so a given force gives roughly the same load
    // factor at any speed. controls.pitch = pilot force, ±1 ≈ ±75 lbf (FAR 25.143 two-hand temporary force).
    // Column per unit force = 1 / (K0 + K1·q̄): full force gives full travel up to ~150 KCAS (q̄ ≈ 3.65 kPa).
    // The Elevator Feel Shift module raises the feel pressure while the stick shaker runs (737NG/MAX FCOM
    // 9.20), so a constant pull backs the airplane off the stall instead of driving it through.
    private const double FeelK0 = 0.3, FeelQRef = 3650, FeelEfsFactor = 2.0, FeelEfsTime = 0.3;

    // Column dynamics: column + cable + feel-unit mass against the feel (centring) spring and the feel-unit damper.
    // A released column returns to neutral in ≈ 0.5–0.7 s, not in one step [est: ωn ≈ 8 rad/s, ζ ≈ 0.8].
    private const double ColumnOmega = 8.0, ColumnDamping = 0.8;

    // Pitch-trim equivalence for the input aids: elevator degrees that one degree of stabilizer replaces
    // (1/τ, τ ≈ 0.5 for a 30 % chord elevator [est, thin-airfoil τ ≈ 0.66 less viscous losses]).
    private const double ElevatorPerStabDeg = 2.0;

    // Rudder pressure limiter (blow-down ∝ 1/q above these speeds) and yaw damper.
    private const double RudderFullAuthorityKtFlapsUp = 120, RudderFullAuthorityKtFlapsDown = 170;
    private const double RudderMinTravel = 4;
    private const double YawDamperGain = 0.8;           // deg rudder per deg/s yaw rate

    // Rudder trim: the trim actuator repositions the feel/centring unit, so rudder AND pedals (hence the pedal
    // nose-wheel steering) move with it; ≈ 1° of rudder per indicator unit, ±16 units [est].
    private const double RudderTrimDegPerUnit = 1.0;
    private const double YawDamperAuthorityFlapsUp = 2, YawDamperAuthorityFlapsDown = 3;
    private const double YawDamperWashout = 3;          // s, lets steady turns through

    // Flaps: detents and transit time of each segment (0→1, 1→2, 2→5, …, 30→40), ≈37 s in total.
    private static readonly double[] FlapDetents = [0, 1, 2, 5, 10, 15, 25, 30, 40];
    private static readonly double[] FlapSegmentTime = [8, 3, 4, 4, 3, 5, 3, 7];
    private const double SlatRate = 25.0;               // leading edge devices, %/s

    private VarRef _pitch, _roll, _yaw, _flapLever, _speedbrake, _trim, _rudderTrim, _pedals;
    private VarRef _ailL, _ailR, _elevL, _elevR, _rudder, _stab;
    private VarRef _ias, _yawRate, _yawDamperOn, _onGround;
    private VarRef _qbar, _columnFeel, _shaker, _column;
    private double _efs = 1;
    private double _columnVel;
    private VarRef _trimForce;
    private VarRef _flapL, _flapR, _slatL, _slatR, _kruegerL, _kruegerR;
    private VarRef _throttle1, _throttle2, _reverser1, _reverser2, _wowR, _wheelL, _wheelR;
    private VarRef _speedbrakeDeg, _speedbrakeBuffet;
    private bool _autoDeployed;
    private readonly VarRef[] _spoilerL = new VarRef[6];
    private readonly VarRef[] _spoilerR = new VarRef[6];
    private double _yawRateWashout;

    public override void OnLoad()
    {
        _pitch = Context.GetVar("controls.pitch");
        _roll = Context.GetVar("controls.roll");
        _yaw = Context.GetVar("controls.yaw");
        _rudderTrim = Context.GetVar("controls.rudder_trim");
        _pedals = Context.GetVar("controls.pedals.pos");
        _flapLever = Context.GetVar("controls.flaps.lever");
        _speedbrake = Context.GetVar("controls.speedbrake.lever");
        _trim = Context.GetVar("controls.stab_trim");
        _ias = Context.GetVar("airdata.ias_kt");
        _yawRate = Context.GetVar("motion.r_dps");
        _onGround = Context.GetVar("gear.main.L.wow");
        _wowR = Context.GetVar("gear.main.R.wow");
        _wheelL = Context.GetVar("gear.main.L.wheel_speed_mps");
        _wheelR = Context.GetVar("gear.main.R.wheel_speed_mps");
        _throttle1 = Context.GetVar("controls.throttle.1");
        _throttle2 = Context.GetVar("controls.throttle.2");
        _reverser1 = Context.GetVar("controls.reverser.1");
        _reverser2 = Context.GetVar("controls.reverser.2");
        _speedbrakeDeg = Context.DefineVar("surfaces.speedbrake.deg", "deg", 0, "Flight spoiler deflection from the speedbrake (panel 2/11), deg");
        _speedbrakeBuffet = Context.DefineVar("aero.speedbrake.buffet", "ratio", 0,
            "Airframe buffet from the spoiler wake, 0..1 (FCOM: 'buffet with speedbrakes extended'; cueing, camera, sound)");
        _yawDamperOn = Context.DefineVar("controls.yaw_damper", "bool", 1, "Yaw damper engaged");
        _qbar = Context.GetVar("airdata.qbar_pa");
        _columnFeel = Context.GetVar("controls.column_feel");
        _shaker = Context.DefineVar("warnings.stall", "bool", 0, "Stick shaker active");
        _column = Context.DefineVar("controls.column.pos", "ratio", 0, "Column position after the feel system, -1 forward .. +1 aft");
        _trimForce = Context.DefineVar("controls.trim_force_per_unit", "ratio", 0,
            "Column force (controls.pitch units) one unit of stabilizer trim replaces at the current feel (input aids)");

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

    /// <summary>
    /// A new flight: the feel unit, the column, the yaw damper washout and the surfaces as on a new aircraft, but the
    /// flaps, slats and Kruegers, which the start state (written before the reset) sets.
    /// </summary>
    public override void OnReset()
    {
        _efs = 1;
        _columnVel = 0;
        _autoDeployed = false;
        _yawRateWashout = 0;
        foreach (var v in new[] { _speedbrakeDeg, _speedbrakeBuffet, _shaker, _column, _trimForce, _ailL, _ailR, _elevL, _elevR, _rudder, _stab })
            v.Reset();
        for (int i = 0; i < 6; i++)
        {
            _spoilerL[i].Reset();
            _spoilerR[i].Reset();
        }
    }

    public override void OnSimulate(double dt)
    {
        double pitch = Math.Clamp(_pitch.Value, -1, 1);
        if (_columnFeel.AsBool)
        {
            double efsTarget = _shaker.AsBool ? FeelEfsFactor : 1;
            _efs += (efsTarget - _efs) * Math.Min(1, dt / FeelEfsTime);
            double gradient = (FeelK0 + (1 - FeelK0) * Math.Max(0, _qbar.Value) / FeelQRef) * _efs;
            double target = Math.Clamp(pitch / Math.Max(gradient, FeelK0), -1, 1);
            // Column mass-spring-damper towards the position the pilot's force holds (semi-implicit Euler).
            double accel = ColumnOmega * ColumnOmega * (target - _column.Value) - 2 * ColumnDamping * ColumnOmega * _columnVel;
            _columnVel += accel * dt;
            pitch = Math.Clamp(_column.Value + _columnVel * dt, -1, 1);
            // Force one trim unit replaces: stabilizer degrees per unit → equivalent elevator → column → force.
            double elevatorPerColumn = _column.Value >= 0 ? ElevatorUp : ElevatorDown;
            _trimForce.Value = StabDegPerUnit * ElevatorPerStabDeg / elevatorPerColumn * Math.Max(gradient, FeelK0);
        }
        else
        {
            _columnVel = 0;
        }
        _column.Value = pitch;
        double roll = Math.Clamp(_roll.Value, -1, 1);
        bool onGround = _onGround.AsBool;
        bool flapsUp = _flapL.Value < 0.5;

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
        double fullKt = flapsUp && !onGround ? RudderFullAuthorityKtFlapsUp : RudderFullAuthorityKtFlapsDown;
        double travel = Math.Max(RudderMinTravel, RudderTravel * Math.Min(1, (fullKt / ias) * (fullKt / ias)));
        double r = _yawRate.Value;
        _yawRateWashout += (r - _yawRateWashout) * (1 - Math.Exp(-dt / YawDamperWashout));
        double ydAuthority = flapsUp ? YawDamperAuthorityFlapsUp : YawDamperAuthorityFlapsDown;
        double yawDamper = _yawDamperOn.AsBool && !onGround
            ? Math.Clamp(-YawDamperGain * (r - _yawRateWashout), -ydAuthority, ydAuthority)
            : 0;
        // The yaw damper acts in series with the pedals, but the surface never exceeds the limiter travel.
        // The trim moves the pedals' neutral: pedal position = pilot's pedal input + trim (as a fraction of the
        // low-speed rudder travel), which also steers the nose wheel through the pedal linkage.
        double pedals = Math.Clamp(Math.Clamp(_yaw.Value, -1, 1) + _rudderTrim.Value * RudderTrimDegPerUnit / RudderTravel, -1, 1);
        _pedals.Value = pedals;
        Drive(_rudder, Math.Clamp(pedals * travel + yawDamper, -travel, travel), RudderRate, dt);

        // Stabilizer trim (the trim wheel position is controls.stab_trim, in units).
        double stabTarget = StabAtZeroUnits - Math.Clamp(_trim.Value, 0, 17) * StabDegPerUnit;
        Drive(_stab, stabTarget, flapsUp ? StabRateFlapsUp : StabRateFlapsDown, dt);

        AutoSpeedbrake();

        // Spoilers: speedbrake lever −1 = ARMED (stowed), 0 = down, 1 = FLIGHT DETENT, >1 = UP.
        double lever = Math.Max(0, _speedbrake.Value);
        double rollSpoiler = Math.Max(0, (Math.Abs(roll) - RollSpoilerDeadband) / (1 - RollSpoilerDeadband));
        for (int i = 0; i < 6; i++)
        {
            bool flightPanel = FlightMaxDeg[i] > 0;
            double max = onGround ? GroundMaxDeg[i] : FlightMaxDeg[i];
            double speedbrake = lever <= 1.0
                ? lever * FlightDetentDeg[i]
                : FlightDetentDeg[i] + (max - FlightDetentDeg[i]) * Math.Min(1, (lever - 1.0) / 0.2);
            if (!flightPanel && !onGround)
                speedbrake = 0; // ground spoilers stay down in flight
            double rollPart = flightPanel ? rollSpoiler * FlightMaxDeg[i] : 0;
            double left = speedbrake + (roll < 0 ? rollPart : 0);
            double right = speedbrake + (roll > 0 ? rollPart : 0);
            Drive(_spoilerL[i], Math.Min(left, max), SpoilerRate, dt);
            Drive(_spoilerR[i], Math.Min(right, max), SpoilerRate, dt);
        }
        // Speedbrake deflection (panel 2, both sides minus the roll part) and the buffet of the spoiler wake on the tail:
        // grows with deflection and dynamic pressure [est: light at FLIGHT DETENT, moderate with UP at 300 kt].
        double sb = Math.Min(_spoilerL[1].Value, _spoilerR[1].Value);
        _speedbrakeDeg.Value = sb;
        _speedbrakeBuffet.Value = onGround ? 0 : Math.Clamp(sb / 38.0 * Math.Max(0, _qbar.Value) / 25000.0, 0, 1);

        // Flaps: the actuators run at a different angular speed in each segment.
        int detent = (int)Math.Clamp(Math.Round(_flapLever.Value), 0, FlapDetents.Length - 1);
        double flapTarget = FlapDetents[detent];
        double rate = FlapRateAt(_flapL.Value, flapTarget);
        Drive(_flapL, flapTarget, rate, dt);
        Drive(_flapR, flapTarget, rate, dt);

        double slat = detent == 0 ? 0 : detent <= 3 ? 50 : 100; // flaps 1-5: EXTEND, 10-40: FULL EXTEND
        Drive(_slatL, slat, SlatRate, dt);
        Drive(_slatR, slat, SlatRate, dt);
        Drive(_kruegerL, detent == 0 ? 0 : 100, SlatRate * 2, dt);
        Drive(_kruegerR, detent == 0 ? 0 : 100, SlatRate * 2, dt);
    }

    /// <summary>The automatic speedbrake moves the lever itself (landing with ARMED, rejected take-off with DOWN).</summary>
    private void AutoSpeedbrake()
    {
        bool idle = _throttle1.Value <= IdleThrottle && _throttle2.Value <= IdleThrottle;
        bool mainGround = _onGround.AsBool || _wowR.AsBool;
        bool spunUp = Math.Max(_wheelL.Value, _wheelR.Value) > AutoSpeedbrakeWheelSpeed;
        double lever = _speedbrake.Value;
        if (lever < -0.5 && idle && (mainGround || spunUp))
        {
            _speedbrake.Value = LeverUp;
            _autoDeployed = true;
        }
        else if (Math.Abs(lever) < 0.05 && idle && mainGround && spunUp && (_reverser1.Value > 0.5 || _reverser2.Value > 0.5))
        {
            _speedbrake.Value = LeverUp; // RTO
            _autoDeployed = true;
        }
        else if (_autoDeployed && Math.Max(_throttle1.Value, _throttle2.Value) > AdvancedThrottle)
        {
            _speedbrake.Value = 0;
            _autoDeployed = false;
        }
        if (_speedbrake.Value < 1.0)
            _autoDeployed = false;
    }

    /// <summary>Angular rate (deg/s) of the flap segment the flaps are currently travelling through.</summary>
    private static double FlapRateAt(double current, double target)
    {
        bool extending = target > current;
        for (int k = 0; k < FlapSegmentTime.Length; k++)
        {
            double a = FlapDetents[k], b = FlapDetents[k + 1];
            bool inside = extending ? current >= a && current < b : current > a && current <= b;
            if (inside)
                return (b - a) / FlapSegmentTime[k];
        }
        return 1.0;
    }

    private static void Drive(VarRef surface, double target, double rate, double dt)
    {
        double current = surface.Value;
        double step = rate * dt;
        surface.Value = Math.Abs(target - current) <= step ? target : current + Math.Sign(target - current) * step;
    }
}
