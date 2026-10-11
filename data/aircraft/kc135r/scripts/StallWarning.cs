using WingSim.Sdk.Scripting;

namespace Kc135r;

/// <summary>
/// Stall warning (stick shaker). Onset angle of attack per flap setting, set a few degrees below the stall
/// angles this package reaches (Kc135rTests.StallSpeed) so the warning starts 5–15 % above the stall speed
/// (FAR 25.207 margin; [est] onset angles). Inhibited on the ground.
/// </summary>
public sealed class StallWarning : AircraftScript
{
    private static readonly double[] FlapDeg = [0, 20, 30, 40, 50];
    private static readonly double[] OnsetDeg = [11.0, 9.0, 8.6, 8.2, 7.8];
    private const double Hysteresis = 0.4;

    private VarRef _alpha, _flap, _wowL, _wowR, _shaker, _margin;

    public override void OnLoad()
    {
        _alpha = Context.GetVar("airdata.alpha_deg");
        _flap = Context.GetVar("surfaces.flap.L.deg");
        _wowL = Context.GetVar("gear.main.L.wow");
        _wowR = Context.GetVar("gear.main.R.wow");
        _shaker = Context.DefineVar("warnings.stall", "bool", 0, "Stick shaker active");
        _margin = Context.DefineVar("warnings.stall_margin_deg", "deg", 0, "Shaker onset AoA minus current AoA");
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
