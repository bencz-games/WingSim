using WingSim.Sdk.Scripting;

namespace B737Max8;

/// <summary>
/// Landing gear sequencing: lever → doors open → gear travels → doors close.
/// Strut compression, wheel rotation and weight-on-wheels come from the gear.strut physics components.
/// </summary>
public sealed class LandingGear : AircraftScript
{
    private const double TransitTime = 7.0;     // s, full travel
    private const double MainRetractAngle = 90; // deg, main gear swings inboard
    private const double NoseRetractAngle = 105;// deg, nose gear swings forward
    private const double NoseDoorOpen = 85;     // deg
    private const double DoorRate = 120;        // deg/s

    private VarRef _lever, _position, _mainL, _mainR, _nose, _noseDoor;

    public override void OnLoad()
    {
        _lever = Context.GetVar("controls.gear.lever");
        _position = Context.DefineVar("gear.position", "ratio", 1.0, "0 = up and locked, 1 = down and locked");
        _mainL = Context.DefineVar("gear.main.L.retract_deg", "deg");
        _mainR = Context.DefineVar("gear.main.R.retract_deg", "deg");
        _nose = Context.DefineVar("gear.nose.retract_deg", "deg");
        _noseDoor = Context.DefineVar("gear.nose.door_deg", "deg");
    }

    /// <summary>A new flight: gear down and locked, doors closed, as on a new aircraft.</summary>
    public override void OnReset()
    {
        _position.Reset();
        _mainL.Reset();
        _mainR.Reset();
        _nose.Reset();
        _noseDoor.Reset();
    }

    public override void OnSimulate(double dt)
    {
        double target = _lever.AsBool ? 1.0 : 0.0;
        double position = _position.Value;
        bool needsTravel = Math.Abs(target - position) > 1e-6;

        // Doors must be open before the gear moves; they close once it is locked.
        double doorTarget = needsTravel ? NoseDoorOpen : 0;
        double door = _noseDoor.Value;
        door += Math.Clamp(doorTarget - door, -DoorRate * dt, DoorRate * dt);
        _noseDoor.Value = door;

        if (needsTravel && door >= NoseDoorOpen - 1e-6)
            position += Math.Clamp(target - position, -dt / TransitTime, dt / TransitTime);
        _position.Value = position;

        // Smooth (cosine) motion profile: hydraulic actuators decelerate into the locks.
        double retracted = 0.5 - 0.5 * Math.Cos(Math.PI * (1.0 - position));
        _mainL.Value = retracted * MainRetractAngle;
        _mainR.Value = retracted * MainRetractAngle;
        _nose.Value = retracted * NoseRetractAngle;
    }
}
