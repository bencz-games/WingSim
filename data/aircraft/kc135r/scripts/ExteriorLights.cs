using WingSim.Sdk.Scripting;

namespace Kc135r;

/// <summary>
/// Exterior light interlocks. The taxi light sits on the nose gear strut and is powered only while the nose
/// gear is down and locked, so it goes dark as soon as the gear starts to retract even with the switch ON.
/// </summary>
public sealed class ExteriorLights : AircraftScript
{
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
