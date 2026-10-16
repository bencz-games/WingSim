using WingSim.Sdk.Scripting;

namespace B737Max8;

/// <summary>
/// Landing gear sequencing: lever → doors open → gear travels → doors close. Each leg publishes its own extension for its
/// strut (<c>gear.nose.position</c>, <c>gear.main.L|R.position</c>: the struts' <c>positionVar</c>); <c>gear.position</c> is the
/// least extended leg (0 up and locked, 1 down and locked).
/// Strut compression, wheel rotation and weight-on-wheels come from the gear.strut physics components.
/// <para>
/// Failures (research 14 A1 §3.3, <c>failures.gear.&lt;leg&gt;.jam_up</c>): a leg whose uplock does not release stays up and
/// locked (a leg already down stays down until it is retracted, then cannot come down again). The 737's alternate
/// (manual) extension releases the same uplocks, so it does not help.
/// </para>
/// </summary>
public sealed class LandingGear : AircraftScript
{
    private const double TransitTime = 7.0;     // s, full travel
    private const double MainRetractAngle = 90; // deg, main gear swings inboard
    private const double NoseRetractAngle = 105;// deg, nose gear swings forward
    private const double NoseDoorOpen = 85;     // deg
    private const double DoorRate = 120;        // deg/s

    private VarRef _lever, _position, _mainL, _mainR, _nose, _noseDoor;
    private VarRef _legNose, _legL, _legR, _jamNose, _jamL, _jamR;
    private double _published = 1;

    public override void OnLoad()
    {
        _lever = Context.GetVar("controls.gear.lever");
        _position = Context.DefineVar("gear.position", "ratio", 1.0, "0 = up and locked, 1 = down and locked (the least extended leg)");
        _legNose = Context.DefineVar("gear.nose.position", "ratio", 1.0, "Nose gear extension, 0 up .. 1 down and locked");
        _legL = Context.DefineVar("gear.main.L.position", "ratio", 1.0, "Left main gear extension, 0 up .. 1 down and locked");
        _legR = Context.DefineVar("gear.main.R.position", "ratio", 1.0, "Right main gear extension, 0 up .. 1 down and locked");
        _jamNose = Context.DefineVar("failures.gear.nose.jam_up", "bool", 0, "Failure: the nose gear uplock does not release (the leg stays up)");
        _jamL = Context.DefineVar("failures.gear.main.L.jam_up", "bool", 0, "Failure: the left main gear uplock does not release (the leg stays up)");
        _jamR = Context.DefineVar("failures.gear.main.R.jam_up", "bool", 0, "Failure: the right main gear uplock does not release (the leg stays up)");
        _mainL = Context.DefineVar("gear.main.L.retract_deg", "deg");
        _mainR = Context.DefineVar("gear.main.R.retract_deg", "deg");
        _nose = Context.DefineVar("gear.nose.retract_deg", "deg");
        _noseDoor = Context.DefineVar("gear.nose.door_deg", "deg");
    }

    /// <summary>A new flight: gear down and locked, doors closed, as on a new aircraft.</summary>
    public override void OnReset()
    {
        _published = 1;
        foreach (var v in new[] { _position, _legNose, _legL, _legR, _jamNose, _jamL, _jamR, _mainL, _mainR, _nose, _noseDoor })
            v.Reset();
    }

    public override void OnSimulate(double dt)
    {
        // Set from outside (a placement): every leg there at once.
        if (Math.Abs(_position.Value - _published) > 1e-9)
            _legNose.Value = _legL.Value = _legR.Value = Math.Clamp(_position.Value, 0, 1);
        double target = _lever.AsBool ? 1.0 : 0.0;
        bool needsTravel = Needs(_legNose, _jamNose, target) || Needs(_legL, _jamL, target) || Needs(_legR, _jamR, target);

        // Doors must be open before the gear moves; they close once it is locked.
        double doorTarget = needsTravel ? NoseDoorOpen : 0;
        double door = _noseDoor.Value;
        door += Math.Clamp(doorTarget - door, -DoorRate * dt, DoorRate * dt);
        _noseDoor.Value = door;

        if (door >= NoseDoorOpen - 1e-6)
        {
            Move(_legNose, _jamNose, target, dt);
            Move(_legL, _jamL, target, dt);
            Move(_legR, _jamR, target, dt);
        }
        _published = Math.Min(_legNose.Value, Math.Min(_legL.Value, _legR.Value));
        _position.Value = _published;

        // Smooth (cosine) motion profile: hydraulic actuators decelerate into the locks.
        _mainL.Value = Retracted(_legL.Value) * MainRetractAngle;
        _mainR.Value = Retracted(_legR.Value) * MainRetractAngle;
        _nose.Value = Retracted(_legNose.Value) * NoseRetractAngle;
    }

    private static double Retracted(double position) => 0.5 - 0.5 * Math.Cos(Math.PI * (1.0 - position));

    /// <summary>The leg still has to travel (an up-locked leg with a jammed uplock does not).</summary>
    private static bool Needs(VarRef leg, VarRef jam, double target) =>
        leg.Value != target && !(jam.AsBool && leg.Value <= 0);

    private static void Move(VarRef leg, VarRef jam, double target, double dt)
    {
        if (jam.AsBool && leg.Value <= 0)
            return; // held by its uplock
        double step = dt / TransitTime;
        leg.Value = Math.Abs(target - leg.Value) <= step ? target : leg.Value + Math.Sign(target - leg.Value) * step;
    }
}
