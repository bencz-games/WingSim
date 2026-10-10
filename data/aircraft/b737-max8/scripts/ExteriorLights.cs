using WingSim.Sdk.Scripting;

namespace B737Max8;

/// <summary>
/// Exterior light interlocks. The switches (lights.*) are the overhead panel; lights.json reads either a
/// switch directly or a lamp output computed here. The taxi light sits on the nose gear strut and is
/// powered only while the nose gear is down and locked (a strut-mounted switch on the real airplane), so it
/// goes dark as soon as the gear starts to retract after take-off even if the switch stays ON.
/// </summary>
public sealed class ExteriorLights : AircraftScript
{
    /// <summary>gear.position above which the gear counts as down and locked.</summary>
    private const double DownLocked = 0.999;

    private VarRef _taxiSwitch, _gearPosition, _taxiLamp;

    public override void OnLoad()
    {
        _taxiSwitch = Context.GetVar("lights.taxi");
        _gearPosition = Context.GetVar("gear.position");
        _taxiLamp = Context.DefineVar("lights.taxi.lamp", "ratio", 0, "Taxi lamp power: switch and nose gear down and locked");
    }

    public override void OnSimulate(double dt)
    {
        double power = Math.Clamp(_taxiSwitch.Value, 0, 1);
        _taxiLamp.Value = _gearPosition.Value >= DownLocked ? power : 0;
    }
}
