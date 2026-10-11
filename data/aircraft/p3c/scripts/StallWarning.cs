using WingSim.Sdk.Scripting;

namespace P3C;

/// <summary>
/// Stall warning (stick shaker) from the angle of attack, with a flap-dependent onset a few degrees below the
/// stall (FAR 25.207-type margin: warning 5–10 % above the stall speed). The onset angles are the package's
/// measured level-flight minimum speeds (P3CFlightTests.StallSpeeds: onset 6–10 kt above them) [est]; inhibited on
/// the ground. With landing flaps the lift curve is flat near the stall, so its onset angle sits lowest.
/// </summary>
public sealed class StallWarning : AircraftScript
{
    private static readonly double[] FlapDeg = [0, 10, 18, 40];
    private static readonly double[] OnsetDeg = [12.5, 11.0, 9.0, 4.5];
    private const double Hysteresis = 0.4;

    private VarRef _alpha, _flap, _wowL, _wowR, _shaker, _margin;

    public override void OnLoad()
    {
        _alpha = Context.GetVar("airdata.alpha_deg");
        _flap = Context.GetVar("surfaces.flap.L.deg");
        _wowL = Context.GetVar("gear.main.L.wow");
        _wowR = Context.GetVar("gear.main.R.wow");
        _shaker = Context.DefineVar("warnings.stall", "bool", 0, "Stall warning (stick shaker)");
        _margin = Context.DefineVar("warnings.stall_margin_deg", "deg", 0, "Warning onset AoA minus current AoA");
    }

    public override void OnSimulate(double dt)
    {
        double margin = Onset(_flap.Value) - _alpha.Value;
        _margin.Value = margin;
        bool airborne = !_wowL.AsBool && !_wowR.AsBool;
        bool active = _shaker.AsBool ? margin < Hysteresis : margin < 0;
        _shaker.Value = airborne && active ? 1 : 0;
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
