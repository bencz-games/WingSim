using WingSim.Sdk.Scripting;

namespace B737Max8;

/// <summary>
/// Take-off configuration warning (intermittent horn, 737NG/MAX FCOM 15.20): on the ground with a thrust
/// lever advanced for take-off while the trailing edge flaps are outside the take-off range (1–25), the
/// stabilizer trim is outside the take-off green band (around the trim computed for the CG, when entered), the speedbrake lever is not DOWN (ARMED counts) or the parking
/// brake is set. warnings.takeoff_config_reason: 1 flaps, 2 trim, 3 speedbrake, 4 parking brake.
/// </summary>
public sealed class TakeoffConfigWarning : AircraftScript
{
    private const double ThrustLeverTakeoff = 0.6;      // lever fraction that arms the warning [est]
    private const double FlapMin = 0.5, FlapMax = 25.5; // deg
    private const double TrimMin = 0.5, TrimMax = 8.5;  // units, green band envelope over the CG range without a CG entry [est]
    private const double GreenBandHalfWidth = 1.0;      // units either side of the computed take-off trim [est]

    private VarRef _thr1, _thr2, _flap, _trim, _speedbrake, _parking, _wowL, _wowR, _warning, _reason, _takeoffTrim;

    public override void OnLoad()
    {
        _thr1 = Context.GetVar("controls.throttle.1");
        _thr2 = Context.GetVar("controls.throttle.2");
        _flap = Context.GetVar("surfaces.flap.L.deg");
        _trim = Context.GetVar("controls.stab_trim");
        _takeoffTrim = Context.GetVar("fmc.takeoff.stab_trim");
        _speedbrake = Context.GetVar("controls.speedbrake.lever");
        _parking = Context.GetVar("controls.parking_brake");
        _wowL = Context.GetVar("gear.main.L.wow");
        _wowR = Context.GetVar("gear.main.R.wow");
        _warning = Context.DefineVar("warnings.takeoff_config", "bool", 0, "Take-off configuration warning horn");
        _reason = Context.DefineVar("warnings.takeoff_config_reason", "enum", 0, "1 flaps, 2 stab trim, 3 speedbrake, 4 parking brake");
    }

    public override void OnSimulate(double dt)
    {
        bool onGround = _wowL.AsBool || _wowR.AsBool;
        bool takeoffThrust = Math.Max(_thr1.Value, _thr2.Value) >= ThrustLeverTakeoff;
        int reason = 0;
        if (onGround && takeoffThrust)
        {
            if (_flap.Value < FlapMin || _flap.Value > FlapMax) reason = 1;
            else if (OutsideGreenBand(_trim.Value)) reason = 2;
            else if (Math.Abs(_speedbrake.Value) > 0.1) reason = 3; // not DOWN (ARMED included)
            else if (_parking.AsBool) reason = 4;
        }
        _reason.Value = reason;
        _warning.Value = reason != 0 ? 1 : 0;
    }

    /// <summary>
    /// Green band: ±1 unit around the take-off trim computed from the CG when the crew entered one (the 737 shows the
    /// band for the FMC's CG), else the envelope over the whole CG range.
    /// </summary>
    private bool OutsideGreenBand(double trim)
    {
        double target = _takeoffTrim.Value;
        if (target >= 0)
            return Math.Abs(trim - target) > GreenBandHalfWidth;
        return trim < TrimMin || trim > TrimMax;
    }
}
