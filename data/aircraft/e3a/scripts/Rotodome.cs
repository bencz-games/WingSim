using WingSim.Sdk.Scripting;

namespace E3a;

/// <summary>
/// Rotodome drive. The AN/APY-1/2 radar rotodome turns at 6 rpm in operation and at 0.25 rpm in the
/// maintenance ("idling") mode that keeps its bearings lubricated in flight when the radar is not in use
/// (USAF E-3 fact sheet: rotodome 30 ft × 6 ft, 6 rpm). controls.rotodome.mode: 0 = stopped, 1 = maintenance,
/// 2 = operational. The hydraulic drive ramps between speeds in a few seconds [est]. The rotodome turns
/// clockwise seen from above [est]; systems.rotodome.rpm is positive in that sense and the azimuth wraps at 360°.
/// </summary>
public sealed class Rotodome : AircraftScript
{
    private const double OperationalRpm = 6.0, MaintenanceRpm = 0.25;
    private const double SpinUpRate = 1.0; // rpm/s [est]

    private VarRef _mode, _rpm, _azimuth;

    public override void OnLoad()
    {
        _mode = Context.GetVar("controls.rotodome.mode");
        _rpm = Context.DefineVar("systems.rotodome.rpm", "rpm", 0, "Rotodome speed, clockwise seen from above");
        _azimuth = Context.DefineVar("systems.rotodome.azimuth_deg", "deg", 0, "Rotodome azimuth (antenna boresight), clockwise from the nose");
    }

    public override void OnSimulate(double dt)
    {
        int mode = (int)Math.Clamp(Math.Round(_mode.Value), 0, 2);
        double target = mode switch { 2 => OperationalRpm, 1 => MaintenanceRpm, _ => 0 };
        double rpm = _rpm.Value;
        rpm += Math.Clamp(target - rpm, -SpinUpRate * dt, SpinUpRate * dt);
        _rpm.Value = rpm;
        double azimuth = _azimuth.Value + rpm * 6.0 * dt; // rpm × 360°/60 s
        _azimuth.Value = azimuth - 360.0 * Math.Floor(azimuth / 360.0);
    }
}
