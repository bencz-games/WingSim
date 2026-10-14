using WingSim.Sdk.Scripting;

namespace A320;

/// <summary>
/// Landing gear sequencing (lever → gear travel), publishing each leg's position for its strut (<c>positionVar</c>) and
/// the model's gear and door animations. Travel times are the A320 gear system's as the imported FlightGear systems
/// model them (systems/a320-fcs.json, "Nose Gear" / "Left Main Gear" channels): extension ≈ 12 s nose and 16 s main,
/// retraction ≈ 10.5 s nose and 9 s main, on the green hydraulic system. The hydraulic dependency (and the gravity
/// extension) returns with the A320 hydraulic system of research 14 A3; until then the gear always has pressure.
/// <c>gear.position</c> (0 up and locked, 1 down and locked: the least extended leg) is the overall indication; writing
/// it from outside (a placement) puts every leg there at once.
/// </summary>
public sealed class LandingGear : AircraftScript
{
    private const double NoseExtend = 12, NoseRetract = 10.5, MainExtend = 16, MainRetract = 9;

    private VarRef _lever, _overall, _nose, _mainL, _mainR;
    private double _published = 1;

    public override void OnLoad()
    {
        _lever = Context.GetVar("controls.gear.lever");
        _overall = Context.DefineVar("gear.position", "ratio", 1, "Landing gear: 0 up and locked .. 1 down and locked (the least extended leg)");
        _nose = Context.DefineVar("gear.nose.position", "ratio", 1, "Nose gear extension, 0 up .. 1 down and locked");
        _mainL = Context.DefineVar("gear.main.L.position", "ratio", 1, "Left main gear extension, 0 up .. 1 down and locked");
        _mainR = Context.DefineVar("gear.main.R.position", "ratio", 1, "Right main gear extension, 0 up .. 1 down and locked");
    }

    public override void OnSimulate(double dt)
    {
        if (Math.Abs(_overall.Value - _published) > 1e-9)
            _nose.Value = _mainL.Value = _mainR.Value = Math.Clamp(_overall.Value, 0, 1); // set from outside (placement)
        bool down = _lever.AsBool;
        Move(_nose, down, down ? NoseExtend : NoseRetract, dt);
        Move(_mainL, down, down ? MainExtend : MainRetract, dt);
        Move(_mainR, down, down ? MainExtend : MainRetract, dt);
        _published = Math.Min(_nose.Value, Math.Min(_mainL.Value, _mainR.Value));
        _overall.Value = _published;
    }

    private static void Move(VarRef leg, bool down, double time, double dt)
    {
        double target = down ? 1 : 0;
        double step = dt / time;
        double now = leg.Value;
        leg.Value = Math.Abs(target - now) <= step ? target : now + Math.Sign(target - now) * step;
    }
}
