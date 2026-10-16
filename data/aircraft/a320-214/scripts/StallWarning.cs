using WingSim.Sdk.Scripting;

namespace A320;

/// <summary>
/// Aural stall warning ("STALL STALL", cricket) of the A320 outside the normal law (FCOM DSC-22_30 / DSC-27-20: in
/// alternate and direct law the FWC warns at an angle of attack that depends on the configuration). With the temporary
/// direct law this is the airplane's stall warning. Onset angles [cal]: the measured stall angles per configuration
/// (A320FlightTests.StallSpeedsPerConf) minus a margin that puts the warning 5–8 % above VS1g (CS 25.207: a warning
/// with enough margin to prevent an inadvertent stall). Inhibited on the ground and when the ADRs' angle of attack is
/// invalid (CAS below 60 kt, <c>airdata.alpha_valid</c>: the stall warning logic described in the BEA's AF447 report).
/// </summary>
public sealed class StallWarning : AircraftScript
{
    // Flap surface angle (deg) → warning onset AoA (deg), with the slats: clean, CONF 1 (slats only) is handled by the
    // slat column below. Recalibrated in research 14 FECHA 1.8 after the high-lift lift curves moved the stall angles
    // (16.5–17.5° from 18–18.5°): the flown stalls warn 5.6–8.0 % above the stall speed in every CONF.
    private static readonly double[] FlapDeg = [0, 10, 15, 20, 35];
    private static readonly double[] OnsetSlatsOutDeg = [15.0, 12.5, 12.1, 12.1, 12.7];
    private const double OnsetCleanDeg = 10.2;
    private const double Hysteresis = 0.4;

    private VarRef _alpha, _alphaValid, _flap, _slat, _wowL, _wowR, _warning, _margin;

    public override void OnLoad()
    {
        _alpha = Context.GetVar("airdata.alpha_deg");
        _alphaValid = Context.GetVar("airdata.alpha_valid");
        _flap = Context.GetVar("surfaces.flap.L.deg");
        _slat = Context.GetVar("surfaces.slat.L.deg");
        _wowL = Context.GetVar("gear.main.L.wow");
        _wowR = Context.GetVar("gear.main.R.wow");
        _warning = Context.DefineVar("warnings.stall", "bool", 0, "Aural stall warning (alternate/direct law)");
        _margin = Context.DefineVar("warnings.stall_margin_deg", "deg", 0, "Warning onset AoA minus current AoA");
    }

    /// <summary>A new flight: the warning (whose hysteresis reads its own state) off.</summary>
    public override void OnReset()
    {
        _warning.Reset();
        _margin.Reset();
    }

    public override void OnSimulate(double dt)
    {
        double slats = Math.Clamp(_slat.Value / 18.0, 0, 1);
        double onset = OnsetCleanDeg + (Interpolate(FlapDeg, OnsetSlatsOutDeg, _flap.Value) - OnsetCleanDeg) * slats;
        double margin = onset - _alpha.Value;
        _margin.Value = margin;
        bool airborne = !_wowL.AsBool && !_wowR.AsBool;
        bool active = _warning.AsBool ? margin < Hysteresis : margin < 0;
        _warning.Value = airborne && _alphaValid.AsBool && active ? 1 : 0;
    }

    private static double Interpolate(double[] x, double[] y, double v)
    {
        if (v <= x[0])
            return y[0];
        for (int i = 1; i < x.Length; i++)
        {
            if (v <= x[i])
                return y[i - 1] + (y[i] - y[i - 1]) * (v - x[i - 1]) / (x[i] - x[i - 1]);
        }
        return y[^1];
    }
}
