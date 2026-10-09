using WingSim.Sdk.Scripting;

namespace B737Max8;

/// <summary>
/// PLACEHOLDER until the structure.beam component exists (docs/AEROELASTICITY.md).
/// First bending mode of a uniformly loaded cantilever, as a damped oscillator driven by the wing
/// lift load factor computed by the aerodynamics (aero.wing.lift_g), published as per-bone relative
/// rotations for the 11-bone wing chains. The 3D model shape is the 0 g (on ground) shape.
/// </summary>
public sealed class WingFlexPlaceholder : AircraftScript
{
    private const int Bones = 11;           // 10 beam segments + winglet
    private const double SemiSpan = 15.0;   // m, side of body to winglet root
    private const double TipPerG = 0.6;     // m of tip deflection per g of lift relative to the ground shape
    private const double ModeHz = 2.6;      // first wing bending mode (737-class estimate 2.4–2.9 Hz, fuel dependent)
    private const double Damping = 0.12;    // structural (~3 %) + aerodynamic damping in flight
    private const double LoadFilter = 0.3;  // s, the wing does not respond to strip-level load noise

    private VarRef _load, _aeroLoad, _kick, _ailL, _ailR;
    private readonly VarRef[] _bendL = new VarRef[Bones];
    private readonly VarRef[] _bendR = new VarRef[Bones];
    private readonly VarRef[] _twistL = new VarRef[Bones];
    private readonly VarRef[] _twistR = new VarRef[Bones];
    private readonly double[] _shape = new double[Bones];
    private double _q, _qDot, _filteredLoad;

    public override void OnLoad()
    {
        _load = Context.DefineVar("structure.wing.lift_load", "g", 0.0, "Extra lift load for testing, added to the aerodynamic one");
        _aeroLoad = Context.GetVar("aero.wing.lift_g");
        _kick = Context.DefineVar("structure.wing.excitation", "m/s", 0.0, "Impulse on the tip velocity (gusts, touchdown); consumed each step");
        _ailL = Context.GetVar("surfaces.aileron.L.deg");
        _ailR = Context.GetVar("surfaces.aileron.R.deg");
        for (int i = 0; i < Bones; i++)
        {
            string k = (i + 1).ToString("00", System.Globalization.CultureInfo.InvariantCulture);
            _bendL[i] = Context.DefineVar($"structure.wing.L.bend.{k}", "rad");
            _bendR[i] = Context.DefineVar($"structure.wing.R.bend.{k}", "rad");
            _twistL[i] = Context.DefineVar($"structure.wing.L.twist.{k}", "rad");
            _twistR[i] = Context.DefineVar($"structure.wing.R.twist.{k}", "rad");
        }

        // Slope of the uniform-load cantilever, θ(η) = θtip·η(3 − 3η + η²), with θtip = 4/3 · w_tip / L.
        // Each bone receives the slope *change* over its segment; the winglet stays rigid.
        double thetaTipPerMetre = 4.0 / 3.0 / SemiSpan;
        double previous = 0;
        for (int i = 0; i < Bones - 1; i++)
        {
            double eta = (i + 1) / (double)(Bones - 1);
            double theta = thetaTipPerMetre * eta * (3 - 3 * eta + eta * eta);
            _shape[i] = theta - previous;
            previous = theta;
        }
    }

    public override void OnSimulate(double dt)
    {
        // Modal coordinate q = tip deflection (m). q̈ + 2ζω q̇ + ω² q = ω² q_static
        double omega = 2 * Math.PI * ModeHz;
        _filteredLoad += (_aeroLoad.Value - _filteredLoad) * (1 - Math.Exp(-dt / LoadFilter));
        double target = TipPerG * (_filteredLoad + _load.Value);
        _qDot += _kick.Value;
        _kick.Value = 0;
        // Semi-implicit Euler is stable here because ω·dt ≪ 1 at 240 Hz.
        _qDot += (omega * omega * (target - _q) - 2 * Damping * omega * _qDot) * dt;
        _q += _qDot * dt;

        // Aileron loads twist the outer wing (down aileron = leading edge down): ~0.4° at the tip per 15°.
        double twistL = -_ailL.Value / 15.0 * 0.4 * Math.PI / 180 / 4;
        double twistR = -_ailR.Value / 15.0 * 0.4 * Math.PI / 180 / 4;
        for (int i = 0; i < Bones; i++)
        {
            double bend = _shape[i] * _q;
            _bendL[i].Value = bend;
            _bendR[i].Value = bend;
            bool outer = i >= 6 && i < Bones - 1;
            _twistL[i].Value = outer ? twistL : 0;
            _twistR[i].Value = outer ? twistR : 0;
        }
    }
}
