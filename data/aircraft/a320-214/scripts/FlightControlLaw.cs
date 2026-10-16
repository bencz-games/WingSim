using WingSim.Sdk.Scripting;

namespace A320;

/// <summary>
/// TEMPORARY flight control law: a direct law (stick → surface), so the A320 flies from the keyboard and a joystick
/// until the fly-by-wire laws of research 14 A3 (C* normal law, alternate, direct with its CG/configuration gains, the
/// protections, ELAC/SEC/FAC reconfiguration) replace this script.
/// <para>
/// The interface A3 replaces is the <c>fctl.cmd.*</c> family (surface commands in degrees, WingSim signs: trailing edge
/// down positive, rudder trailing edge right positive, spoilers up positive, THS trailing edge down positive) and
/// <c>fctl.law</c>; <c>scripts/FlightControlActuators.cs</c> turns the commands into surface positions (rate limits,
/// speedbrake, ground spoilers, flaps and slats) and stays when the laws change. The law reads only the pilot's
/// controls and, for the FAC functions (rudder travel limiter, yaw damper), the air data; A3's laws read the ADIRU
/// sensors instead (A3 §2.6).
/// </para>
/// What this law does (FCOM DSC-27-20 "direct law" as the shape, gains [est]):
/// <list type="bullet">
/// <item>Pitch: elevator ∝ sidestick, 30° up / 17° down at full stick [FCOM DSC-27-10 travel]. On the ground above
/// 75 kt of ground speed the gain is reduced to 20° up / 15° down at full stick: the ground mode's "reduced gain" at
/// take-off speeds (FCOM DSC-27-20 ground mode; the values and the threshold are FlightGear's A320, Systems/a320-fcs.xml
/// "elevator-output-scale" [verificar no FCOM]), so 2/3 back stick at VR is ≈ 13° of elevator, the input the FCTM's
/// 3°/s rotation refers to (research 14 FECHA 1.8). The THS follows the pitch trim wheel (<c>controls.stab_trim</c>,
/// nose-up degrees), the manual trim of the direct law.</item>
/// <item>Roll: ailerons ±25° ∝ stick, with the 5° droop of the flaps-extended configurations; roll spoilers 2–5 rise on the
/// down-going wing beyond a 10 % dead band, up to 35° [FCOM DSC-27-10].</item>
/// <item>Yaw: pedals and rudder trim (±20°) through the FAC rudder travel limiter (±25° up to 160 kt, ±3.4° at 380 kt
/// [FCOM DSC-27-20]; 1/V²-like shape between [est]), plus the FAC yaw damper (washed-out yaw-rate feedback, ±5° [est]).</item>
/// </list>
/// </summary>
public sealed class FlightControlLaw : AircraftScript
{
    private const double ElevatorUp = 30, ElevatorDown = 17;
    // Ground mode at take-off speeds: reduced gain (FlightGear a320-fcs.xml: −20°/+15° at ≥ 75 kt ground speed).
    private const double GroundElevatorUp = 20, GroundElevatorDown = 15, GroundReducedGainKt = 75;
    private const double AileronTravel = 25, AileronDroop = 5;
    private const double RollSpoilerMax = 35, RollSpoilerDeadband = 0.1;
    private const double RudderTravel = 25, RudderTrimTravel = 20;
    private const double ThsNoseUpMax = 13.5, ThsNoseDownMax = 4;

    // FAC rudder travel limit (deg) versus CAS (kt): FCOM end points, shape [est].
    private static readonly double[] RtlKt = [160, 200, 250, 300, 350, 380];
    private static readonly double[] RtlDeg = [25, 17, 10.5, 6.5, 4.3, 3.4];

    // FAC yaw damper [est]: gain (deg rudder per deg/s of yaw rate), authority, washout (lets steady turns through).
    private const double YawDamperGain = 1.0, YawDamperAuthority = 5, YawDamperWashout = 3;

    private VarRef _pitch, _roll, _yaw, _trim, _rudderTrim, _pedals, _yawDamperOn;
    private VarRef _cas, _groundSpeed, _yawRate, _wowL, _wowR, _flap;
    private VarRef _law, _cmdElevator, _cmdThs, _cmdAileronL, _cmdAileronR, _cmdRollSpoilerL, _cmdRollSpoilerR, _cmdRudder, _rtl;
    private double _yawRateWashout;

    public override void OnLoad()
    {
        _pitch = Context.GetVar("controls.pitch");
        _roll = Context.GetVar("controls.roll");
        _yaw = Context.GetVar("controls.yaw");
        _trim = Context.GetVar("controls.stab_trim");
        _rudderTrim = Context.GetVar("controls.rudder_trim");
        _yawDamperOn = Context.GetVar("controls.yaw_damper");
        _cas = Context.GetVar("airdata.ias_kt");
        _groundSpeed = Context.GetVar("motion.groundspeed_kt");
        _yawRate = Context.GetVar("motion.r_dps");
        _wowL = Context.GetVar("gear.main.L.wow");
        _wowR = Context.GetVar("gear.main.R.wow");
        _flap = Context.GetVar("surfaces.flap.L.deg");

        _pedals = Context.DefineVar("controls.pedals.pos", "ratio", 0, "Rudder pedal position after the rudder trim (drives the nose-wheel pedal steering), -1..+1");
        _law = Context.DefineVar("fctl.law", "enum", 2, "Active pitch law: 0 normal, 1 alternate, 2 direct, 3 mechanical backup (the temporary direct law: always 2)");
        _cmdElevator = Context.DefineVar("fctl.cmd.elevator_deg", "deg", 0, "Elevator command (both sides), trailing edge down positive");
        _cmdThs = Context.DefineVar("fctl.cmd.ths_deg", "deg", 0, "THS command, trailing edge down positive (nose-down trim)");
        _cmdAileronL = Context.DefineVar("fctl.cmd.aileron.L_deg", "deg", 0, "Left aileron command, trailing edge down positive");
        _cmdAileronR = Context.DefineVar("fctl.cmd.aileron.R_deg", "deg", 0, "Right aileron command, trailing edge down positive");
        _cmdRollSpoilerL = Context.DefineVar("fctl.cmd.roll_spoiler.L_deg", "deg", 0, "Roll command of the left spoilers 2-5, up positive");
        _cmdRollSpoilerR = Context.DefineVar("fctl.cmd.roll_spoiler.R_deg", "deg", 0, "Roll command of the right spoilers 2-5, up positive");
        _cmdRudder = Context.DefineVar("fctl.cmd.rudder_deg", "deg", 0, "Rudder command incl. trim and yaw damper, trailing edge right positive");
        _rtl = Context.DefineVar("fctl.rudder_travel_limit_deg", "deg", RudderTravel, "FAC rudder travel limit at the current CAS");
    }

    public override void OnReset()
    {
        _yawRateWashout = 0;
        foreach (var v in new[] { _pedals, _cmdElevator, _cmdThs, _cmdAileronL, _cmdAileronR, _cmdRollSpoilerL, _cmdRollSpoilerR, _cmdRudder, _rtl })
            v.Reset();
    }

    public override void OnSimulate(double dt)
    {
        double pitch = Math.Clamp(_pitch.Value, -1, 1);
        double roll = Math.Clamp(_roll.Value, -1, 1);
        bool onGround = _wowL.AsBool || _wowR.AsBool;
        bool flapsOut = _flap.Value > 0.5;

        // Pitch: pull (+) = trailing edge up (−); the ground mode's reduced gain at take-off speeds.
        bool reducedGain = onGround && _groundSpeed.Value >= GroundReducedGainKt;
        double up = reducedGain ? GroundElevatorUp : ElevatorUp, down = reducedGain ? GroundElevatorDown : ElevatorDown;
        _cmdElevator.Value = pitch >= 0 ? -pitch * up : -pitch * down;
        // THS: the trim wheel is in nose-up degrees; the surface convention is trailing edge down positive.
        _cmdThs.Value = -Math.Clamp(_trim.Value, -ThsNoseDownMax, ThsNoseUpMax);

        // Roll: right stick = left aileron down, right aileron up; both droop with the flaps out.
        double droop = flapsOut ? AileronDroop : 0;
        _cmdAileronL.Value = Math.Clamp(droop + roll * AileronTravel, -AileronTravel, AileronTravel);
        _cmdAileronR.Value = Math.Clamp(droop - roll * AileronTravel, -AileronTravel, AileronTravel);
        double spoiler = Math.Max(0, (Math.Abs(roll) - RollSpoilerDeadband) / (1 - RollSpoilerDeadband)) * RollSpoilerMax;
        _cmdRollSpoilerL.Value = roll < 0 ? spoiler : 0;
        _cmdRollSpoilerR.Value = roll > 0 ? spoiler : 0;

        // Yaw: pedals + trim, limited by the FAC travel limiter; the yaw damper acts in series inside the limit.
        double cas = Math.Max(_cas.Value, 0);
        double limit = Interpolate(RtlKt, RtlDeg, cas);
        _rtl.Value = limit;
        double pedals = Math.Clamp(Math.Clamp(_yaw.Value, -1, 1) + Math.Clamp(_rudderTrim.Value, -RudderTrimTravel, RudderTrimTravel) / RudderTravel, -1, 1);
        _pedals.Value = pedals;
        double r = _yawRate.Value;
        _yawRateWashout += (r - _yawRateWashout) * (1 - Math.Exp(-dt / YawDamperWashout));
        double yawDamper = _yawDamperOn.AsBool && !onGround
            ? Math.Clamp(-YawDamperGain * (r - _yawRateWashout), -YawDamperAuthority, YawDamperAuthority)
            : 0;
        _cmdRudder.Value = Math.Clamp(pedals * RudderTravel + yawDamper, -limit, limit);
    }

    private static double Interpolate(double[] x, double[] y, double v)
    {
        if (v <= x[0])
            return y[0];
        for (int i = 1; i < x.Length; i++)
        {
            if (v <= x[i])
                return y[i - 1] + (y[i] - y[i - 1]) * (v - x[i - 1]) / (x[i] - x[i - 1]);
        }
        return y[^1];
    }
}
