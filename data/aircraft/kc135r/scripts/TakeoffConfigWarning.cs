using WingSim.Sdk.Scripting;

namespace Kc135r;

/// <summary>
/// Take-off configuration warning horn: on the ground with any throttle advanced for take-off while the flaps
/// are not at a take-off setting (20° or 30°), the stabilizer trim is outside the take-off range, the spoilers
/// are not retracted or the parking brake is set. warnings.takeoff_config_reason: 1 flaps, 2 trim,
/// 3 spoilers, 4 parking brake. Thresholds [est].
/// </summary>
public sealed class TakeoffConfigWarning : AircraftScript
{
    private const double ThrustLeverTakeoff = 0.6;
    private const double FlapMin = 19.5, FlapMax = 30.5;   // take-off flaps 20 (normal) or 30 (short field)
    private const double TrimMin = 4.5, TrimMax = 9.5;     // units, take-off band over the CG range [est, from the trims this package needs]

    private readonly VarRef[] _throttles = new VarRef[4];
    private VarRef _flap, _trim, _speedbrake, _parking, _wowL, _wowR, _warning, _reason;

    public override void OnLoad()
    {
        for (int i = 0; i < 4; i++)
            _throttles[i] = Context.GetVar($"controls.throttle.{i + 1}");
        _flap = Context.GetVar("surfaces.flap.L.deg");
        _trim = Context.GetVar("controls.stab_trim");
        _speedbrake = Context.GetVar("controls.speedbrake.lever");
        _parking = Context.GetVar("controls.parking_brake");
        _wowL = Context.GetVar("gear.main.L.wow");
        _wowR = Context.GetVar("gear.main.R.wow");
        _warning = Context.DefineVar("warnings.takeoff_config", "bool", 0, "Take-off configuration warning horn");
        _reason = Context.DefineVar("warnings.takeoff_config_reason", "enum", 0, "1 flaps, 2 stab trim, 3 spoilers, 4 parking brake");
    }

    public override void OnSimulate(double dt)
    {
        bool onGround = _wowL.AsBool || _wowR.AsBool;
        double lever = 0;
        for (int i = 0; i < 4; i++)
            lever = Math.Max(lever, _throttles[i].Value);
        int reason = 0;
        if (onGround && lever >= ThrustLeverTakeoff)
        {
            if (_flap.Value < FlapMin || _flap.Value > FlapMax) reason = 1;
            else if (_trim.Value < TrimMin || _trim.Value > TrimMax) reason = 2;
            else if (_speedbrake.Value > 0.1) reason = 3;
            else if (_parking.AsBool) reason = 4;
        }
        _reason.Value = reason;
        _warning.Value = reason != 0 ? 1 : 0;
    }
}
