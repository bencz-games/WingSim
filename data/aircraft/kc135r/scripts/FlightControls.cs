using WingSim.Sdk.Scripting;

namespace Kc135r;

/// <summary>
/// KC-135R primary and secondary flight controls. The ailerons and elevators are manual: the wheel and column
/// drive control tabs and the aerodynamic hinge moment moves the surface (707 family, NASA CR-4746 fig. 2.1),
/// so a surface follows its command with a lag that shrinks as the dynamic pressure grows and barely moves at
/// taxi speeds. The rudder is hydraulically powered (high pressure with the flaps down, low pressure flaps
/// up, which limits its travel at speed) with a manual tab reversion when rudder power is OFF. Roll is
/// augmented by the flight spoilers (≈ 60 % of the roll authority, KC-135 T.O. study notes); the outboard
/// (low-speed) ailerons are locked out with the flaps up. Adjustable stabilizer trim, yaw damper and the
/// KC-135R EFAS (engine failure assist: rudder against an outboard engine failure).
/// Sign conventions follow the model: positive = trailing edge down (rudder: trailing edge right).
/// Travel, rates and gains are estimates [est] for the 707/C-135 family unless noted.
/// </summary>
public sealed class FlightControls : AircraftScript
{
    // Primary surfaces: travel (deg) [est] and the tab-driven response.
    private const double InboardAileronTravel = 15, OutboardAileronUp = 20, OutboardAileronDown = 15;
    private const double ElevatorUp = 25, ElevatorDown = 15;
    private const double TabTauMin = 0.08, TabTauLowSpeed = 1.2, TabQRef = 1500; // s, s, Pa
    private const double TabRateLimit = 45;                                        // deg/s
    private const double OutboardLockoutFlapDeg = 10;                              // full travel from 10° flap [est]

    // Elevator feel (column force → column position): the tab-driven elevator needs more column force as q̄
    // grows; full force gives full travel up to ~140 KCAS (q̄ ≈ 3.3 kPa) [est].
    private const double FeelK0 = 0.3, FeelQRef = 3300;

    // Rudder: powered travel, pressure-limited above these speeds [est], manual reversion with power OFF.
    private const double RudderTravel = 25, RudderRate = 40, RudderMinTravel = 4;
    private const double RudderFullKtFlapsUp = 150, RudderFullKtFlapsDown = 200;
    private const double RudderManualQRef = 2500;
    private const double YawDamperGain = 0.8, YawDamperAuthority = 3, YawDamperWashout = 3;
    // EFAS: rudder against an outboard-engine N1 split above 10 % (KC-135R), [est] gain and authority.
    private const double EfasThresholdN1 = 10, EfasGain = 0.4, EfasAuthority = 10, EfasMaxKias = 230;

    // Spoilers, index 0 = outboard small panel, 1 = outboard large panel, 2 = inboard panel.
    private const double SpoilerFlightMax = 45, SpoilerGroundMax = 60, SpoilerFlightDetent = 30, SpoilerRate = 50;
    private const double RollSpoilerDeadband = 0.1;

    // Stabilizer: 0 units = +4° (leading edge up, nose down), 17 units = -13° (nose up) [est, 737-like travel].
    private const double StabAtZeroUnits = 4.0, StabDegPerUnit = 1.0, StabRate = 0.5;

    // Flaps: detents in degrees and actuator rate (≈ 1°/s, 0 → 50° in ~50 s) [est].
    private static readonly double[] FlapDetents = [0, 20, 30, 40, 50];
    private const double FlapRate = 1.0;

    private VarRef _pitch, _roll, _yaw, _flapLever, _speedbrake, _trim, _rudderPower;
    private VarRef _ailInL, _ailInR, _ailOutL, _ailOutR, _elevL, _elevR, _rudder, _stab, _flapL, _flapR;
    private VarRef _ias, _qbar, _yawRate, _yawDamperOn, _onGround, _columnFeel, _column;
    private VarRef _n1Left, _n1Right;
    private readonly VarRef[] _spoilerL = new VarRef[3];
    private readonly VarRef[] _spoilerR = new VarRef[3];
    private double _yawRateWashout;

    public override void OnLoad()
    {
        _pitch = Context.GetVar("controls.pitch");
        _roll = Context.GetVar("controls.roll");
        _yaw = Context.GetVar("controls.yaw");
        _flapLever = Context.GetVar("controls.flaps.lever");
        _speedbrake = Context.GetVar("controls.speedbrake.lever");
        _trim = Context.GetVar("controls.stab_trim");
        _rudderPower = Context.GetVar("controls.rudder_power");
        _columnFeel = Context.GetVar("controls.column_feel");
        _ias = Context.GetVar("airdata.ias_kt");
        _qbar = Context.GetVar("airdata.qbar_pa");
        _yawRate = Context.GetVar("motion.r_dps");
        _onGround = Context.GetVar("gear.main.L.wow");
        _n1Left = Context.GetVar("engines.1.n1_pct");
        _n1Right = Context.GetVar("engines.4.n1_pct");
        _yawDamperOn = Context.DefineVar("controls.yaw_damper", "bool", 1, "Yaw damper engaged");
        _column = Context.DefineVar("controls.column.pos", "ratio", 0, "Column position after the feel, -1 forward .. +1 aft");

        _ailInL = Context.DefineVar("surfaces.aileron.L.in.deg", "deg");
        _ailInR = Context.DefineVar("surfaces.aileron.R.in.deg", "deg");
        _ailOutL = Context.DefineVar("surfaces.aileron.L.out.deg", "deg");
        _ailOutR = Context.DefineVar("surfaces.aileron.R.out.deg", "deg");
        _elevL = Context.DefineVar("surfaces.elevator.L.deg", "deg");
        _elevR = Context.DefineVar("surfaces.elevator.R.deg", "deg");
        _rudder = Context.DefineVar("surfaces.rudder.deg", "deg");
        _stab = Context.DefineVar("surfaces.stabilizer.deg", "deg");
        _flapL = Context.DefineVar("surfaces.flap.L.deg", "deg");
        _flapR = Context.DefineVar("surfaces.flap.R.deg", "deg");
        for (int i = 0; i < 3; i++)
        {
            _spoilerL[i] = Context.DefineVar($"surfaces.spoiler.L{i + 1}.deg", "deg");
            _spoilerR[i] = Context.DefineVar($"surfaces.spoiler.R{i + 1}.deg", "deg");
        }
    }

    public override void OnSimulate(double dt)
    {
        double q = Math.Max(0, _qbar.Value);
        bool onGround = _onGround.AsBool;
        double flap = _flapL.Value;
        bool flapsUp = flap < 0.5;

        // Column: pilot force through the q̄-dependent feel of the tab-driven elevator.
        double pitch = Math.Clamp(_pitch.Value, -1, 1);
        if (_columnFeel.AsBool)
        {
            double gradient = FeelK0 + (1 - FeelK0) * q / FeelQRef;
            pitch = Math.Clamp(pitch / Math.Max(gradient, FeelK0), -1, 1);
        }
        _column.Value = pitch;
        double roll = Math.Clamp(_roll.Value, -1, 1);

        // Tab-driven surfaces: first-order response, slow at low dynamic pressure.
        double tau = TabTauMin + TabTauLowSpeed / (1 + q / TabQRef);
        double elevator = pitch >= 0 ? -pitch * ElevatorUp : -pitch * ElevatorDown;
        Tab(_elevL, elevator, tau, dt);
        Tab(_elevR, elevator, tau, dt);

        // Ailerons: right wheel = left aileron down, right aileron up. Outboard ailerons locked out flaps up.
        Tab(_ailInL, roll * InboardAileronTravel, tau, dt);
        Tab(_ailInR, -roll * InboardAileronTravel, tau, dt);
        double lockout = Math.Clamp(flap / OutboardLockoutFlapDeg, 0, 1);
        Tab(_ailOutL, lockout * (roll >= 0 ? roll * OutboardAileronDown : roll * OutboardAileronUp), tau, dt);
        Tab(_ailOutR, lockout * (roll >= 0 ? -roll * OutboardAileronUp : -roll * OutboardAileronDown), tau, dt);

        // Rudder: powered (pressure-limited at speed) or manual tab.
        double ias = Math.Max(_ias.Value, 1);
        double travel;
        if (_rudderPower.AsBool)
        {
            double fullKt = flapsUp && !onGround ? RudderFullKtFlapsUp : RudderFullKtFlapsDown;
            travel = Math.Max(RudderMinTravel, RudderTravel * Math.Min(1, (fullKt / ias) * (fullKt / ias)));
        }
        else
        {
            travel = Math.Max(RudderMinTravel, RudderTravel / (1 + q / RudderManualQRef));
        }
        double r = _yawRate.Value;
        _yawRateWashout += (r - _yawRateWashout) * (1 - Math.Exp(-dt / YawDamperWashout));
        double yawDamper = _yawDamperOn.AsBool && !onGround
            ? Math.Clamp(-YawDamperGain * (r - _yawRateWashout), -YawDamperAuthority, YawDamperAuthority)
            : 0;
        // EFAS: left engine stronger (right outboard failed) yaws the nose right → left rudder (negative).
        double split = _n1Left.Value - _n1Right.Value;
        double efas = !onGround && Math.Abs(split) > EfasThresholdN1 && ias < EfasMaxKias && _rudderPower.AsBool
            ? Math.Clamp(-EfasGain * (split - Math.Sign(split) * EfasThresholdN1), -EfasAuthority, EfasAuthority)
            : 0;
        Drive(_rudder, Math.Clamp(Math.Clamp(_yaw.Value, -1, 1) * travel + yawDamper + efas, -travel, travel),
            _rudderPower.AsBool ? RudderRate : TabRateLimit, dt);

        // Stabilizer trim (units → degrees, positive model rotation = trailing edge down = nose down).
        double stabTarget = StabAtZeroUnits - Math.Clamp(_trim.Value, 0, 17) * StabDegPerUnit;
        Drive(_stab, stabTarget, StabRate, dt);

        // Spoilers: lever 0 = retracted, 1 = flight detent, >1 = full (ground). Roll spoilers on the up-wing side.
        double lever = Math.Max(0, _speedbrake.Value);
        double max = onGround ? SpoilerGroundMax : SpoilerFlightMax;
        double speedbrake = lever <= 1.0
            ? lever * SpoilerFlightDetent
            : SpoilerFlightDetent + (max - SpoilerFlightDetent) * Math.Min(1, (lever - 1.0) / 0.2);
        double rollSpoiler = Math.Max(0, (Math.Abs(roll) - RollSpoilerDeadband) / (1 - RollSpoilerDeadband)) * SpoilerFlightMax;
        for (int i = 0; i < 3; i++)
        {
            double left = speedbrake + (roll < 0 ? rollSpoiler : 0);
            double right = speedbrake + (roll > 0 ? rollSpoiler : 0);
            Drive(_spoilerL[i], Math.Min(left, max), SpoilerRate, dt);
            Drive(_spoilerR[i], Math.Min(right, max), SpoilerRate, dt);
        }

        // Flaps.
        int detent = (int)Math.Clamp(Math.Round(_flapLever.Value), 0, FlapDetents.Length - 1);
        Drive(_flapL, FlapDetents[detent], FlapRate, dt);
        Drive(_flapR, FlapDetents[detent], FlapRate, dt);
    }

    private static void Tab(VarRef surface, double target, double tau, double dt)
    {
        double current = surface.Value;
        double step = (target - current) * Math.Min(1, dt / tau);
        double limit = TabRateLimit * dt;
        surface.Value = current + Math.Clamp(step, -limit, limit);
    }

    private static void Drive(VarRef surface, double target, double rate, double dt)
    {
        double current = surface.Value;
        double step = rate * dt;
        surface.Value = Math.Abs(target - current) <= step ? target : current + Math.Sign(target - current) * step;
    }
}
