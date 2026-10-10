using WingSim.Sdk.Scripting;

namespace Kc135r;

/// <summary>
/// Flying refuelling boom. With the hoist up the boom is stowed (raised against the tail cone, 13.9° above the
/// horizontal on the model) and the telescope retracted. Released in flight, the boom is flown by the boom
/// operator through the ruddevators: the stick commands elevation and azimuth rates, which grow with the
/// dynamic pressure (aerodynamic control), and the telescope lever extends the inner tube. On the ground the
/// hoist cable keeps the boom at or above the horizontal. The contact envelope is published for the boom
/// operator's director lights / UI.
/// Limits and rates [est]: elevation 0–50° below the horizontal in flight (contact envelope 20–40°),
/// azimuth ±15°, telescope 0–5.8 m (the inner tube modelled in the source; the KC-135 telescope is ~18 ft).
/// </summary>
public sealed class BoomControl : AircraftScript
{
    private const double StowedElevation = -13.9;   // deg below horizontal (negative = above), model rest pose
    private const double MinElevation = 0, MaxElevation = 50, MaxAzimuth = 15, MaxExtension = 5.8;
    private const double HoistRate = 4;              // deg/s, stow / lower on the hoist cable
    private const double ElevationRate = 6, AzimuthRate = 6, TelescopeRate = 1.5; // deg/s, deg/s, m/s at full authority
    private const double AeroQRef = 4000;            // Pa: full ruddevator authority above ~ 160 KCAS
    private const double RuddevatorTravel = 25;

    private VarRef _hoist, _pitch, _roll, _telescope, _wowL, _qbar;
    private VarRef _elevation, _azimuth, _extension, _rvL, _rvR, _stowed, _envelope;

    public override void OnLoad()
    {
        _hoist = Context.GetVar("controls.boom.hoist");
        _pitch = Context.GetVar("controls.boom.pitch");
        _roll = Context.GetVar("controls.boom.roll");
        _telescope = Context.GetVar("controls.boom.telescope");
        _wowL = Context.GetVar("gear.main.L.wow");
        _qbar = Context.GetVar("airdata.qbar_pa");
        _elevation = Context.DefineVar("surfaces.boom.elevation_deg", "deg", StowedElevation, "Boom angle below the horizontal (fuselage axis)");
        _azimuth = Context.DefineVar("surfaces.boom.azimuth_deg", "deg", 0, "Boom azimuth, positive to the right");
        _extension = Context.DefineVar("surfaces.boom.extension_m", "m", 0, "Telescope extension");
        _rvL = Context.DefineVar("surfaces.boom.ruddevator.L.deg", "deg");
        _rvR = Context.DefineVar("surfaces.boom.ruddevator.R.deg", "deg");
        _stowed = Context.DefineVar("boom.stowed", "bool", 1, "Boom stowed and latched");
        _envelope = Context.DefineVar("boom.in_envelope", "bool", 0, "Boom inside the contact envelope (elevation 20–40°, azimuth ±10°, telescope 1–5 m)");
    }

    public override void OnSimulate(double dt)
    {
        double elevation = _elevation.Value, azimuth = _azimuth.Value, extension = _extension.Value;
        double pitch = Math.Clamp(_pitch.Value, -1, 1), roll = Math.Clamp(_roll.Value, -1, 1);
        bool onGround = _wowL.AsBool;
        double authority = Math.Clamp(Math.Max(0, _qbar.Value) / AeroQRef, 0, 1);

        if (_hoist.AsBool)
        {
            // Retract the telescope first, centre, then hoist the boom up into the stow latch.
            extension = Toward(extension, 0, TelescopeRate * dt);
            azimuth = Toward(azimuth, 0, AzimuthRate * dt);
            if (extension <= 0 && Math.Abs(azimuth) < 1e-9)
                elevation = Toward(elevation, StowedElevation, HoistRate * dt);
            pitch = roll = 0;
        }
        else if (onGround || authority <= 0.02)
        {
            // No aerodynamic control: the hoist cable lets the boom down to the horizontal and holds it there.
            elevation = Toward(elevation, MinElevation, HoistRate * dt);
            azimuth = Toward(azimuth, 0, AzimuthRate * dt);
            extension = Math.Clamp(extension + Math.Clamp(_telescope.Value, -1, 1) * TelescopeRate * dt, 0, MaxExtension);
            pitch = roll = 0;
        }
        else
        {
            // Lowered below the horizontal on the hoist, then flown with the ruddevators.
            if (elevation < MinElevation)
                elevation = Toward(elevation, MinElevation, HoistRate * dt);
            else
                elevation = Math.Clamp(elevation + pitch * ElevationRate * authority * dt, MinElevation, MaxElevation);
            azimuth = Math.Clamp(azimuth + roll * AzimuthRate * authority * dt, -MaxAzimuth, MaxAzimuth);
            extension = Math.Clamp(extension + Math.Clamp(_telescope.Value, -1, 1) * TelescopeRate * dt, 0, MaxExtension);
        }

        _elevation.Value = elevation;
        _azimuth.Value = azimuth;
        _extension.Value = extension;
        // Ruddevators (V tail of the boom): symmetric for elevation, differential for azimuth. Trailing edge up
        // pushes the tail of the boom down, i.e. lowers it.
        double sym = -pitch * RuddevatorTravel * 0.6, diff = roll * RuddevatorTravel * 0.6;
        _rvL.Value = Math.Clamp(sym + diff, -RuddevatorTravel, RuddevatorTravel);
        _rvR.Value = Math.Clamp(sym - diff, -RuddevatorTravel, RuddevatorTravel);
        _stowed.Value = elevation <= StowedElevation + 1e-6 && extension <= 0 ? 1 : 0;
        _envelope.Value = elevation is >= 20 and <= 40 && Math.Abs(azimuth) <= 10 && extension is >= 1 and <= 5 ? 1 : 0;
    }

    private static double Toward(double value, double target, double step) =>
        Math.Abs(target - value) <= step ? target : value + Math.Sign(target - value) * step;
}
