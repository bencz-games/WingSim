using WingSim.Sdk.Scripting;

namespace B737Max8;

/// <summary>
/// Stick shaker. The stall management computers compare the AoA vanes with a flap-dependent onset set a
/// few degrees below the stall (FAR 25.207: warning with enough margin to prevent an inadvertent stall).
/// The onset angles are the package's measured stall angles (B737FlightTests.StallSpeed: clean 15.6°,
/// flaps 5 16.5°, flaps 30 15.6°, flaps 40 15.2°) minus ~4.8° [est], which puts the onset 5–8 % above the stall speed; inhibited on the ground
/// (the SMYD's air/ground logic) and while the vanes' angle of attack is invalid at low airspeed (<c>airdata.alpha_valid</c> [est]).
/// </summary>
public sealed class StallWarning : AircraftScript
{
    // Flap surface angle (deg) → shaker onset AoA (deg). Interpolated linearly.
    private static readonly double[] FlapDeg = [0, 1, 5, 15, 30, 40];
    private static readonly double[] OnsetDeg = [10.8, 11.4, 11.7, 11.4, 10.8, 10.4];
    private const double Hysteresis = 0.4;

    private VarRef _alpha, _alphaValid, _flap, _wowL, _wowR, _shaker, _margin;

    public override void OnLoad()
    {
        _alpha = Context.GetVar("airdata.alpha_deg");
        _alphaValid = Context.GetVar("airdata.alpha_valid");
        _flap = Context.GetVar("surfaces.flap.L.deg");
        _wowL = Context.GetVar("gear.main.L.wow");
        _wowR = Context.GetVar("gear.main.R.wow");
        _shaker = Context.DefineVar("warnings.stall", "bool", 0, "Stick shaker active");
        _margin = Context.DefineVar("warnings.stall_margin_deg", "deg", 0, "Shaker onset AoA minus current AoA");
    }

    /// <summary>A new flight: the shaker (whose hysteresis reads its own state) off.</summary>
    public override void OnReset()
    {
        _shaker.Reset();
        _margin.Reset();
    }

    public override void OnSimulate(double dt)
    {
        double onset = Onset(_flap.Value);
        double margin = onset - _alpha.Value;
        _margin.Value = margin;
        bool airborne = !_wowL.AsBool && !_wowR.AsBool;
        bool active = _shaker.AsBool ? margin < Hysteresis : margin < 0;
        _shaker.Value = airborne && _alphaValid.AsBool && active ? 1 : 0;
    }

    private static double Onset(double flap)
    {
        if (flap <= FlapDeg[0])
            return OnsetDeg[0];
        for (int i = 1; i < FlapDeg.Length; i++)
        {
            if (flap <= FlapDeg[i])
                return OnsetDeg[i - 1] + (OnsetDeg[i] - OnsetDeg[i - 1]) * (flap - FlapDeg[i - 1]) / (FlapDeg[i] - FlapDeg[i - 1]);
        }
        return OnsetDeg[^1];
    }
}
