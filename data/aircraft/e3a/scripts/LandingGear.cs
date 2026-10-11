using WingSim.Sdk.Scripting;

namespace E3a;

/// <summary>
/// Landing gear sequencing: lever → doors open → gear travels → doors close. The main gear swings inboard into
/// the wing root and body, the nose gear forward into its bay (707-320B). Strut compression, wheel rotation and weight on
/// wheels come from the gear.strut physics components. Times and angles [est] (707/C-135 class gear,
/// angles checked against the model bays with tools/blender/e3a/preview_pose.py).
/// </summary>
public sealed class LandingGear : AircraftScript
{
    private const double TransitTime = 9.0;     // s, full travel [est]
    private const double MainRetractAngle = 90; // deg, main gear swings inboard
    private const double NoseRetractAngle = 100;// deg, nose gear swings forward
    private const double DoorOpen = 85;         // deg
    private const double DoorRate = 60;         // deg/s

    private VarRef _lever, _position, _mainL, _mainR, _nose, _noseDoor, _mainDoor;

    public override void OnLoad()
    {
        _lever = Context.GetVar("controls.gear.lever");
        _position = Context.DefineVar("gear.position", "ratio", 1.0, "0 = up and locked, 1 = down and locked");
        _mainL = Context.DefineVar("gear.main.L.retract_deg", "deg");
        _mainR = Context.DefineVar("gear.main.R.retract_deg", "deg");
        _nose = Context.DefineVar("gear.nose.retract_deg", "deg");
        _noseDoor = Context.DefineVar("gear.nose.door_deg", "deg");
        _mainDoor = Context.DefineVar("gear.main.door_deg", "deg");
    }

    public override void OnSimulate(double dt)
    {
        double target = _lever.AsBool ? 1.0 : 0.0;
        double position = _position.Value;
        bool needsTravel = Math.Abs(target - position) > 1e-6;

        // Doors open before the gear moves and close once it is locked.
        double doorTarget = needsTravel ? DoorOpen : 0;
        double door = _noseDoor.Value;
        door += Math.Clamp(doorTarget - door, -DoorRate * dt, DoorRate * dt);
        _noseDoor.Value = door;
        _mainDoor.Value = door;

        if (needsTravel && door >= DoorOpen - 1e-6)
            position += Math.Clamp(target - position, -dt / TransitTime, dt / TransitTime);
        _position.Value = position;

        double retracted = 0.5 - 0.5 * Math.Cos(Math.PI * (1.0 - position));
        _mainL.Value = retracted * MainRetractAngle;
        _mainR.Value = retracted * MainRetractAngle;
        _nose.Value = retracted * NoseRetractAngle;
    }
}
