using WingSim.Sdk.Scripting;

namespace P3C;

/// <summary>
/// Take-off configuration warning: on the ground with a power lever advanced for take-off while the flaps are not
/// at TAKEOFF/APPROACH (18°, 78 %; MANEUVER 10° is accepted for reduced-flap take-offs [est]), the elevator trim
/// is outside the take-off band, or the parking brake is set. warnings.takeoff_config_reason: 1 flaps, 2 trim,
/// 4 parking brake (the same codes as the other packages; 3 = speedbrake does not exist on the P-3).
/// </summary>
public sealed class TakeoffConfigWarning : AircraftScript
{
    private const double PowerLeverTakeoff = 0.6;      // fraction of the flight range [est]
    private const double FlapMin = 9.5, FlapMax = 19;  // deg
    private const double TrimMin = 0, TrimMax = 7;     // deg nose up [est]

    private readonly VarRef[] _levers = new VarRef[4];
    private VarRef _flap, _trim, _parking, _wowL, _wowR, _warning, _reason;

    public override void OnLoad()
    {
        for (int i = 0; i < 4; i++)
            _levers[i] = Context.GetVar($"controls.throttle.{i + 1}");
        _flap = Context.GetVar("surfaces.flap.L.deg");
        _trim = Context.GetVar("controls.stab_trim");
        _parking = Context.GetVar("controls.parking_brake");
        _wowL = Context.GetVar("gear.main.L.wow");
        _wowR = Context.GetVar("gear.main.R.wow");
        _warning = Context.DefineVar("warnings.takeoff_config", "bool", 0, "Take-off configuration warning horn");
        _reason = Context.DefineVar("warnings.takeoff_config_reason", "enum", 0, "1 flaps, 2 trim, 4 parking brake");
    }

    public override void OnSimulate(double dt)
    {
        bool onGround = _wowL.AsBool || _wowR.AsBool;
        double lever = 0;
        foreach (var l in _levers)
            lever = Math.Max(lever, l.Value);
        int reason = 0;
        if (onGround && lever >= PowerLeverTakeoff)
        {
            if (_flap.Value < FlapMin || _flap.Value > FlapMax) reason = 1;
            else if (_trim.Value < TrimMin || _trim.Value > TrimMax) reason = 2;
            else if (_parking.AsBool) reason = 4;
        }
        _reason.Value = reason;
        _warning.Value = reason != 0 ? 1 : 0;
    }
}
