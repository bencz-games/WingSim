using WingSim.Sdk.Scripting;

namespace E2D;

/// <summary>
/// Take-off configuration warning: on the ground with a power lever advanced for take-off while the flaps are not at
/// TAKEOFF (20°), the elevator trim is outside the take-off band, the parking brake is set, the wings are not spread
/// and locked or the arresting hook is down. warnings.takeoff_config_reason: 1 flaps, 2 trim, 4 parking brake,
/// 5 wings folded, 6 hook down [thresholds est].
/// </summary>
public sealed class TakeoffConfigWarning : AircraftScript
{
    private const double PowerLeverTakeoff = 0.6;
    private const double FlapMin = 15, FlapMax = 25;
    private const double TrimMin = -3, TrimMax = 6;

    private VarRef _thr1, _thr2, _flap, _trim, _parking, _spread, _hook, _wowL, _wowR, _warning, _reason;

    public override void OnLoad()
    {
        _thr1 = Context.GetVar("controls.throttle.1");
        _thr2 = Context.GetVar("controls.throttle.2");
        _flap = Context.GetVar("surfaces.flap.L.deg");
        _trim = Context.GetVar("controls.stab_trim");
        _parking = Context.GetVar("controls.parking_brake");
        _spread = Context.GetVar("surfaces.wing_fold.locked_spread");
        _hook = Context.GetVar("gear.tailhook.deg");
        _wowL = Context.GetVar("gear.main.L.wow");
        _wowR = Context.GetVar("gear.main.R.wow");
        _warning = Context.DefineVar("warnings.takeoff_config", "bool", 0, "Take-off configuration warning");
        _reason = Context.DefineVar("warnings.takeoff_config_reason", "enum", 0, "1 flaps, 2 trim, 4 parking brake, 5 wings folded, 6 hook down");
    }

    public override void OnSimulate(double dt)
    {
        bool onGround = _wowL.AsBool || _wowR.AsBool;
        int reason = 0;
        if (onGround && Math.Max(_thr1.Value, _thr2.Value) >= PowerLeverTakeoff)
        {
            if (!_spread.AsBool) reason = 5;
            else if (_flap.Value < FlapMin || _flap.Value > FlapMax) reason = 1;
            else if (_trim.Value < TrimMin || _trim.Value > TrimMax) reason = 2;
            else if (_parking.AsBool) reason = 4;
            else if (_hook.Value > 1) reason = 6;
        }
        _reason.Value = reason;
        _warning.Value = reason != 0 ? 1 : 0;
    }
}
