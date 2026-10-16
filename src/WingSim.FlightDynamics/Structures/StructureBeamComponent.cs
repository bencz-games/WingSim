using System.Globalization;
using WingSim.Core.Mathematics;
using WingSim.FlightDynamics.Aerodynamics;
using WingSim.FlightDynamics.Executive;
using WingSim.Packages;
using WingSim.Physics.RigidBody;
using WingSim.Sdk.Variables;

namespace WingSim.FlightDynamics.Structures;

/// <summary>
/// <c>structure.beam</c>: flexible wing as a modal finite-element beam per side (docs/AEROELASTICITY.md,
/// docs/research/04 §1–2). Replaces the old first-mode placeholder script: bending and twist now come
/// from the actual loads — strip normal forces of the coupled <c>aero.surface</c>, inertia of the
/// structure, fuel, engine and gear under the aircraft's load factor and angular motion, and the main
/// gear reaction — through a 10-element Euler–Bernoulli + torsion model reduced to its lowest modes.
/// <para><b>Variables</b> (prefix <c>P</c> = <see cref="StructureBeamDefinition.Variables"/>, side = L/R):
/// <c>P.side.bend.NN</c> / <c>P.side.twist.NN</c> bone rotations (rad, relative to the previous bone
/// and to the ground shape of the 3D model; twist is the raw rotation about the bone's local Y axis,
/// which is leading edge up on the right chain and leading edge down on the left one because the rig's
/// bone frames are mirrored), <c>P.side.tip_deflection_m</c> (relative to the jig, i.e. unloaded,
/// shape), <c>P.side.tip_deflection_ground_m</c> (relative to the 3D model), <c>P.side.tip_twist_deg</c>,
/// <c>P.side.root_moment_nm</c>, <c>P.side.root_moment_ratio</c> (vs the limit envelope),
/// <c>P.side.mode1_hz</c>, <c>P.fault</c>, the latched <c>damage.overstress</c> (limit exceeded) and
/// <c>damage.&lt;name&gt;.ultimate</c>; inputs <c>P.lift_load</c> (extra lift in g, test knob) and
/// <c>P.excitation</c> (tip velocity impulse, m/s, consumed each step).</para>
/// <para><b>Coupling with the rigid body (one-step lag, documented choice).</b> The beam is a body-fixed
/// overlay: it adds no loads to the rigid body (P0 "cantilever + inertia", docs/research/04 §2.3). It is
/// advanced in <see cref="PostStep"/> with loads held constant over the step (zero-order hold): strip
/// normal forces from this step's first RK stage, the gear reaction of this step, and the load factor
/// <c>motion.load_factor</c> published at the end of the previous step (one step = 4.2 ms late, ≈4° of
/// phase at 2.5 Hz). Angular acceleration is the finite difference of the body rate over the step.</para>
/// <para><b>Load source.</b> With <see cref="ResolveLoadSource"/> (or <see cref="AttachLoadSource"/>) the
/// beam reads the strip normal forces of the surface directly (allocation-free spans). Integration needs
/// one line in the <c>FlightDynamicsModel</c> constructor, next to <c>ResolveDownwashSource</c>:
/// <code>foreach (var beam in _components.OfType&lt;StructureBeamComponent&gt;()) beam.ResolveLoadSource(_components);</code>
/// Until then it falls back on the per-side lift the surface publishes (<c>aero.&lt;surface&gt;.L|R.lift_n</c>),
/// spread over the span with Schrenk's distribution — right in magnitude and asymmetry, approximate in
/// spanwise shape.</para>
/// <para><b>Planned aerodynamic feedback (aero workstream, P1; <see cref="StructureBeamDefinition.AeroFeedback"/>
/// must stay false until then).</b> Proposed contract implemented by <c>AeroSurfaceComponent</c>:
/// <code>
/// public interface IElasticSurface
/// {
///     ReadOnlySpan&lt;double&gt; StripSpanCoordinates { get; }  // exists
///     ReadOnlySpan&lt;bool&gt; StripIsLeft { get; }             // exists
///     ReadOnlySpan&lt;double&gt; StripNormalForces { get; }     // exists (first RK stage)
///     ReadOnlySpan&lt;double&gt; StripPitchMoments { get; }     // new: q·S·c·Cm about c/4 (replaces PitchingMoment)
///     Span&lt;double&gt; ElasticIncidence { get; }              // new, rad, written by the beam in PreStep
///     Span&lt;double&gt; ElasticPlungeVelocity { get; }         // new, m/s along the strip's up axis
///     Span&lt;double&gt; ElasticSlope { get; }                  // new, rad, rotation of up/span about the chord
/// }
/// </code>
/// The beam fills the spans from <see cref="BeamSide.Sample"/> (jig-relative): incidence
/// <c>Δα = φ·cosΛ − θ·sinΛ</c> (sweep turns bending into wash-out), plunge velocity <c>ẇ</c> and slope
/// <c>θ</c>; the strips add <c>Δα</c> to their incidence, <c>−ẇ·up</c> to their local velocity and rotate
/// <c>up</c>/<c>span</c> by <c>θ</c>. Only integrated structural states are fed back (no algebraic loop).
/// When it is switched on, the beam's own quasi-steady plunge damping
/// (<see cref="StructureBeamDefinition.AeroDampingLiftSlope"/>) must be set to 0 (the strips then produce
/// it), and the package incidences need the jig-twist compensation of docs/research/04 §2.5.</para>
/// </summary>
public sealed class StructureBeamComponent : FlightComponent
{
    private readonly StructureBeamDefinition _def;
    private readonly BeamSide[] _sides;
    private readonly int _bones, _bays, _points;
    private readonly double[] _bayFuel, _pointLoads;
    private AeroSurfaceComponent? _surface;
    private VariableBus _bus = null!;

    private VarHandle _loadFactor, _liftLoad, _excitation, _fault, _overstress, _ultimate;
    private VarHandle[] _sideLift = [], _fuel = [], _pointLoad = [];
    private VarHandle[] _bend = [], _twist = [];
    private VarHandle[] _tip = [], _tipGround = [], _tipTwist = [], _rootMoment = [], _ratio = [], _mode1 = [];

    private Vec3d _previousOmega;
    private double[] _bindFuel = [], _bindTotal = [];
    private bool _hasPreviousOmega;

    public StructureBeamComponent(StructureBeamDefinition def) : base(def.Name)
    {
        _def = def;
        if (def.AeroFeedback)
            throw new PackageException($"structure.beam '{def.Name}': aeroFeedback is not available yet (planned with the aero workstream).");
        if (def.Variables.Length == 0)
            throw new PackageException($"structure.beam '{def.Name}': \"variables\" (output prefix) is required.");
        _sides = def.Mirror ? [new BeamSide(def, left: true), new BeamSide(def, left: false)] : [new BeamSide(def, left: false)];
        _bones = def.BendingStiffness.Length + 1;
        _bays = def.Fuel.Count;
        _points = def.PointMasses.Count;
        _bayFuel = new double[Math.Max(_bays, 1)];
        _pointLoads = new double[_points];
    }

    public StructureBeamDefinition Definition => _def;

    /// <summary>Left then right (right only when not mirrored).</summary>
    public IReadOnlyList<BeamSide> Sides => _sides;

    public BeamSide Right => _sides[^1];
    public BeamSide Left => _sides[0];

    /// <summary>Positive limit root bending moment (envelope maximum at the limit load factor), N·m.</summary>
    public double PositiveLimitMoment { get; private set; }

    /// <summary>Negative limit root bending moment (at the negative limit load factor), N·m (&lt; 0).</summary>
    public double NegativeLimitMoment { get; private set; }

    /// <summary>Name of the limit case that sets <see cref="PositiveLimitMoment"/>.</summary>
    public string CriticalCase { get; private set; } = "";

    /// <summary>The coupled surface, when resolved.</summary>
    public AeroSurfaceComponent? LoadSource => _surface;

    /// <summary>Finds the coupled <c>aero.surface</c> among the aircraft's components (call once after construction).</summary>
    public void ResolveLoadSource(IEnumerable<FlightComponent> components)
    {
        ArgumentNullException.ThrowIfNull(components);
        if (_def.Surface.Length == 0)
            return;
        var surface = components.OfType<AeroSurfaceComponent>().FirstOrDefault(c => c.Name == _def.Surface)
            ?? throw new PackageException($"structure.beam '{Name}': aero.surface '{_def.Surface}' not found.");
        AttachLoadSource(surface);
    }

    /// <summary>Reads strip normal forces from <paramref name="surface"/> instead of the per-side lift variables.</summary>
    public void AttachLoadSource(AeroSurfaceComponent surface)
    {
        ArgumentNullException.ThrowIfNull(surface);
        _surface = surface;
        foreach (var side in _sides)
            side.AttachStrips(surface.StripSpanCoordinates, surface.StripIsLeft);
    }

    public override void Repair()
    {
        _bus[_overstress] = 0;
        _bus[_ultimate] = 0;
    }

    /// <summary>
    /// Back to the per-side lift variables spread over the Schrenk shape: the reference loading for
    /// structural tests and packages without strip aerodynamics.
    /// </summary>
    public void DetachLoadSource() => _surface = null;

    public override void Bind(VariableBus bus)
    {
        _bus = bus;
        string p = _def.Variables;
        _loadFactor = bus.Register("motion.load_factor", "g", 1.0);
        _liftLoad = bus.Register(p + ".lift_load", "g", 0.0, Name, "Extra lift load for testing, added to the aerodynamic one");
        _excitation = bus.Register(p + ".excitation", "m/s", 0.0, Name, "Impulse on the tip velocity (gusts, touchdown); consumed each step");
        _fault = bus.Register(p + ".fault", "bool", 0.0, Name, "Modal state saturated or reset by the divergence guard");
        _overstress = bus.Register("damage.overstress", "bool", 0.0, Name, "Root bending moment exceeded the limit envelope");
        _ultimate = bus.Register($"damage.{Name}.ultimate", "bool", 0.0, Name, "Root bending moment exceeded the ultimate load");

        int n = _sides.Length;
        _sideLift = new VarHandle[n];
        _fuel = new VarHandle[n * Math.Max(_bays, 1)];
        _pointLoad = new VarHandle[n * _points];
        _bend = new VarHandle[n * _bones];
        _twist = new VarHandle[n * _bones];
        _tip = new VarHandle[n];
        _tipGround = new VarHandle[n];
        _tipTwist = new VarHandle[n];
        _rootMoment = new VarHandle[n];
        _ratio = new VarHandle[n];
        _mode1 = new VarHandle[n];
        for (int s = 0; s < n; s++)
        {
            string side = _sides[s].IsLeft ? "L" : "R";
            _sideLift[s] = _def.Surface.Length > 0 ? bus.Register($"aero.{_def.Surface}.{side}.lift_n", "N") : VarHandle.Invalid;
            for (int b = 0; b < _bays; b++)
            {
                string tank = _sides[s].IsLeft ? _def.Fuel[b].Left : _def.Fuel[b].Right;
                _fuel[s * _bays + b] = bus.Register($"fuel.{tank}.kg", "kg");
            }
            for (int i = 0; i < _points; i++)
            {
                string? v = _def.PointMasses[i].LoadVar;
                _pointLoad[s * _points + i] = string.IsNullOrEmpty(v)
                    ? VarHandle.Invalid
                    : bus.Register(v.Replace("{side}", side, StringComparison.Ordinal), "N");
            }
            for (int k = 0; k < _bones; k++)
            {
                string nn = (k + 1).ToString("00", CultureInfo.InvariantCulture);
                _bend[s * _bones + k] = bus.Register($"{p}.{side}.bend.{nn}", "rad", 0.0, Name);
                _twist[s * _bones + k] = bus.Register($"{p}.{side}.twist.{nn}", "rad", 0.0, Name);
            }
            _tip[s] = bus.Register($"{p}.{side}.tip_deflection_m", "m", 0.0, Name, "Tip deflection relative to the jig (unloaded) shape");
            _tipGround[s] = bus.Register($"{p}.{side}.tip_deflection_ground_m", "m", 0.0, Name, "Tip deflection relative to the 3D model (ground) shape");
            _tipTwist[s] = bus.Register($"{p}.{side}.tip_twist_deg", "deg", 0.0, Name, "Elastic tip twist, leading edge up");
            _rootMoment[s] = bus.Register($"{p}.{side}.root_moment_nm", "N·m", 0.0, Name, "Bending moment at the side of body, positive up");
            _ratio[s] = bus.Register($"{p}.{side}.root_moment_ratio", "ratio", 0.0, Name, "Root moment / limit moment (1 = limit load)");
            _mode1[s] = bus.Register($"{p}.{side}.mode1_hz", "Hz", 0.0, Name, "First natural frequency (cantilever)");
        }

        // Initial fuel (the mass model registers its tanks first, so the bus holds their initial load).
        _bindFuel = new double[n * Math.Max(_bays, 1)];
        _bindTotal = new double[n];
        for (int s = 0; s < n; s++)
        {
            ReadFuel(s, out double total).CopyTo(_bindFuel.AsSpan(s * Math.Max(_bays, 1)));
            _bindTotal[s] = total;
            _sides[s].SetFuel(_bindFuel.AsSpan(s * Math.Max(_bays, 1), _bays), total);
        }
        foreach (var side in _sides)
            side.CaptureGroundReference();
        ComputeEnvelope();
    }

    /// <summary>
    /// A new flight: each side's beam rebuilt for the fuel it was bound with (a new aircraft's modal basis, which the next
    /// step rebuilds for the fuel on board exactly as a new aircraft's first step does), no modal state, the envelope and
    /// the divergence guard recomputed, no previous body rate.
    /// </summary>
    public override void Reset()
    {
        for (int s = 0; s < _sides.Length; s++)
            _sides[s].Reset(_bindFuel.AsSpan(s * Math.Max(_bays, 1), _bays), _bindTotal[s]);
        ComputeEnvelope();
        _previousOmega = Vec3d.Zero;
        _hasPreviousOmega = false;
    }

    public override void AddLoads(in LoadContext ctx, ref Wrench loads, bool isFirstStage)
    {
        // Body-fixed overlay: no loads on the rigid body in P0 (see the class remarks).
    }

    public override void PostStep(StepContext env, in RigidBodyState state)
    {
        ArgumentNullException.ThrowIfNull(env);
        Advance(new BeamEnvironment(env.Dt, env.Air.Density, env.TrueAirspeed, env.Mass, env.Cg, state.AngularVelocityBody));
    }

    /// <summary>
    /// One structural step: reads the bus inputs, advances both sides and publishes the outputs. Called
    /// by <see cref="PostStep"/>; public so that the beam can be driven without a full flight model.
    /// </summary>
    public void Advance(in BeamEnvironment env)
    {
        var omega = env.AngularVelocityBody;
        var omegaDot = _hasPreviousOmega && env.Dt > 0 ? (omega - _previousOmega) / env.Dt : Vec3d.Zero;
        _previousOmega = omega;
        _hasPreviousOmega = true;

        double loadFactor = _bus[_loadFactor];
        double extraLift = 0.5 * _bus[_liftLoad] * env.AircraftMass * Core.Units.Units.StandardGravity;
        double impulse = _bus[_excitation];
        _bus[_excitation] = 0;
        var strips = _surface is null ? ReadOnlySpan<double>.Empty : _surface.StripNormalForces;

        bool fault = false;
        for (int s = 0; s < _sides.Length; s++)
        {
            var side = _sides[s];
            var bayFuel = ReadFuel(s, out double totalFuel);
            if (side.NeedsRebuild(totalFuel))
                side.SetFuel(bayFuel, totalFuel);
            for (int i = 0; i < _points; i++)
            {
                var h = _pointLoad[s * _points + i];
                _pointLoads[i] = h.IsValid ? _bus[h] : 0;
            }
            double sideLift = _sideLift[s].IsValid ? _bus[_sideLift[s]] : 0;
            side.Step(env, loadFactor, omegaDot, sideLift, strips, extraLift, _pointLoads, impulse);
            fault |= side.Fault;
            Publish(s);
        }
        _bus[_fault] = fault ? 1 : 0;
    }

    private ReadOnlySpan<double> ReadFuel(int side, out double total)
    {
        total = 0;
        for (int b = 0; b < _bays; b++)
        {
            double f = Math.Max(0, _bus[_fuel[side * _bays + b]]);
            _bayFuel[b] = f;
            total += f;
        }
        return _bayFuel.AsSpan(0, _bays);
    }

    private void Publish(int s)
    {
        var side = _sides[s];
        double twistSign = side.IsLeft ? -1 : 1; // rig: local Y of the left chain points the other way round
        var bend = side.BoneBend;
        var twist = side.BoneTwist;
        for (int k = 0; k < _bones; k++)
        {
            _bus[_bend[s * _bones + k]] = bend[k];
            _bus[_twist[s * _bones + k]] = twistSign * twist[k];
        }
        double m = side.RootMoment;
        double ratio = m >= 0
            ? (PositiveLimitMoment > 0 ? m / PositiveLimitMoment : 0)
            : (NegativeLimitMoment < 0 ? m / NegativeLimitMoment : 0);
        _bus[_tip[s]] = side.TipDeflection;
        _bus[_tipGround[s]] = side.TipDeflectionFromReference;
        _bus[_tipTwist[s]] = side.TipTwist * MathUtil.RadToDeg;
        _bus[_rootMoment[s]] = m;
        _bus[_ratio[s]] = ratio;
        _bus[_mode1[s]] = side.Model.Frequency(0);
        if (ratio > 1)
            _bus[_overstress] = 1;
        if (ratio > _def.UltimateFactor)
            _bus[_ultimate] = 1;
    }

    /// <summary>
    /// Limit root moments: for each limit case, the 1 g root moment (Schrenk lift = half the weight per
    /// side minus the relief of structure, fuel, engine and gear) scaled by the limit load factors; the
    /// envelope is the most severe case (docs/research/04 §5.2; 14 CFR 25.337).
    /// </summary>
    private void ComputeEnvelope()
    {
        double worst = 0;
        foreach (var c in _def.LimitCases)
        {
            double perG = 0;
            foreach (var side in _sides)
                perG = Math.Max(perG, side.LimitMomentPerG(c.Mass, c.WingFuel));
            if (perG > worst)
            {
                worst = perG;
                CriticalCase = c.Name;
            }
        }
        PositiveLimitMoment = _def.LimitLoadFactor * worst;
        NegativeLimitMoment = _def.NegativeLimitLoadFactor * worst;
        foreach (var side in _sides)
            side.SetGuard(5.0 * Math.Max(Math.Abs(_def.LimitLoadFactor), 1.0));
    }
}
