using WingSim.Sdk.Scripting;

namespace E2D;

/// <summary>
/// E-2D landing gear: the nose gear retracts aft, each main leg swings forward 90° into its nacelle while the lower
/// strut twists 90° so the wheel lies flat (model hinge axes, tools/blender/e2d). Doors hang open while the gear is
/// down and close once it is up and locked. Transit time and angles [est].
/// </summary>
public sealed class LandingGear : AircraftScript
{
    private const double TransitTime = 7.0;       // s [est]
    private const double MainRetractAngle = 90;   // deg (model)
    private const double MainTwistAngle = 90;     // deg (model)
    private const double NoseRetractAngle = 95;   // deg (model)
    private const double DoorCloseTime = 1.5;     // s [est]

    private VarRef _lever, _position, _mainL, _mainR, _twistL, _twistR, _nose, _doors;

    public override void OnLoad()
    {
        _lever = Context.GetVar("controls.gear.lever");
        _position = Context.DefineVar("gear.position", "ratio", 1.0, "0 = up and locked, 1 = down and locked");
        _mainL = Context.DefineVar("gear.main.L.retract_deg", "deg");
        _mainR = Context.DefineVar("gear.main.R.retract_deg", "deg");
        _twistL = Context.DefineVar("gear.main.L.twist_deg", "deg", 0, "Main strut twist laying the wheel flat in the nacelle");
        _twistR = Context.DefineVar("gear.main.R.twist_deg", "deg");
        _nose = Context.DefineVar("gear.nose.retract_deg", "deg");
        _doors = Context.DefineVar("gear.doors.open", "ratio", 1.0, "Gear doors: 0 closed (gear up and locked) .. 1 open");
    }

    public override void OnSimulate(double dt)
    {
        double target = _lever.AsBool ? 1.0 : 0.0;
        double position = _position.Value;
        double doors = _doors.Value;
        bool needsTravel = Math.Abs(target - position) > 1e-6;
        double doorTarget = needsTravel || position > 1e-6 ? 1 : 0;
        doors += Math.Clamp(doorTarget - doors, -dt / DoorCloseTime, dt / DoorCloseTime);
        _doors.Value = doors;
        if (needsTravel && doors >= 1 - 1e-6)
            position += Math.Clamp(target - position, -dt / TransitTime, dt / TransitTime);
        _position.Value = position;

        double retracted = 0.5 - 0.5 * Math.Cos(Math.PI * (1.0 - position));
        _mainL.Value = _mainR.Value = retracted * MainRetractAngle;
        _twistL.Value = _twistR.Value = retracted * MainTwistAngle;
        _nose.Value = retracted * NoseRetractAngle;
    }
}
