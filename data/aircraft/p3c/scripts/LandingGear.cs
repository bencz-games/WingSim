using WingSim.Sdk.Scripting;

namespace P3C;

/// <summary>
/// P-3C landing gear sequencing: the nose gear retracts forward into the fuselage, the main legs forward into the
/// inboard nacelles (model hinge axes). The nacelle and nose doors hang open while the gear is down (as on the
/// aircraft) and close only when it is up and locked. Retraction limit 190 KIAS, extension 300 KIAS [NATOPS] are
/// left to the crew; transit time and angles [est].
/// </summary>
public sealed class LandingGear : AircraftScript
{
    private const double TransitTime = 8.0;       // s [est]
    private const double MainRetractAngle = 95;   // deg (model)
    private const double NoseRetractAngle = 100;  // deg (model)
    private const double DoorCloseTime = 2.0;     // s [est]

    private VarRef _lever, _position, _mainL, _mainR, _nose, _doors;

    public override void OnLoad()
    {
        _lever = Context.GetVar("controls.gear.lever");
        _position = Context.DefineVar("gear.position", "ratio", 1.0, "0 = up and locked, 1 = down and locked");
        _mainL = Context.DefineVar("gear.main.L.retract_deg", "deg");
        _mainR = Context.DefineVar("gear.main.R.retract_deg", "deg");
        _nose = Context.DefineVar("gear.nose.retract_deg", "deg");
        _doors = Context.DefineVar("gear.doors.open", "ratio", 1.0, "Gear doors: 0 closed (gear up and locked) .. 1 open");
    }

    public override void OnSimulate(double dt)
    {
        double target = _lever.AsBool ? 1.0 : 0.0;
        double position = _position.Value;
        double doors = _doors.Value;
        bool needsTravel = Math.Abs(target - position) > 1e-6;

        // Doors open before the gear moves and close once it is up and locked.
        double doorTarget = needsTravel || position > 1e-6 ? 1 : 0;
        doors += Math.Clamp(doorTarget - doors, -dt / DoorCloseTime, dt / DoorCloseTime);
        _doors.Value = doors;

        if (needsTravel && doors >= 1 - 1e-6)
            position += Math.Clamp(target - position, -dt / TransitTime, dt / TransitTime);
        _position.Value = position;

        double retracted = 0.5 - 0.5 * Math.Cos(Math.PI * (1.0 - position));
        _mainL.Value = retracted * MainRetractAngle;
        _mainR.Value = retracted * MainRetractAngle;
        _nose.Value = retracted * NoseRetractAngle;
    }
}
