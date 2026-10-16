using WingSim.Core.Mathematics;
using WingSim.Core.Units;

namespace WingSim.FlightDynamics.Structures;

/// <summary>Static solution of one side for a given load case.</summary>
/// <param name="TipDeflection">Upward tip deflection relative to the jig (unloaded) shape, m.</param>
/// <param name="TipSlope">Bending slope at the tip, rad.</param>
/// <param name="TipTwist">Elastic twist at the tip, rad, leading edge up.</param>
/// <param name="RootMoment">Bending moment through the side of body, N·m, positive bending up.</param>
public readonly record struct BeamStaticResult(double TipDeflection, double TipSlope, double TipTwist, double RootMoment);

/// <summary>
/// One half of a <c>structure.beam</c> (left or right): finite-element model, retained modes integrated
/// with <see cref="ModalOscillator"/>, load assembly and outputs. Each side has its own model because
/// the fuel (and therefore the mass matrix and the modes) can differ between wings.
/// <para>
/// The beam is clamped to the fuselage, whose motion is the rigid body's: the deformation is measured in
/// body axes and the rigid-body accelerations enter as the inertial load <c>M·ĝ</c>, where
/// <c>ĝ</c> is the up-component of <c>−(f_cg + ω̇×r + ω×(ω×r))</c> (specific force at each point)
/// expressed in the beam's degrees of freedom (docs/research/04 §2.2–2.3, "cantilever + inertia").
/// Because that field is affine in position, the Hermite interpolation reproduces it exactly, so the
/// product with the consistent mass matrix gives the exact inertial loads of the distributed and point
/// masses, including the twisting moment of the offset engine.
/// </para>
/// </summary>
public sealed class BeamSide
{
    private readonly StructureBeamDefinition _def;
    private readonly BeamFiniteElementModel _model;
    private readonly int _elements, _dofs, _free, _modes;
    private readonly Vec3d[] _nodePosition;
    private readonly Vec3d _axis, _forward, _up;
    private readonly double _rootSpan, _tipSpan, _cosine;
    private readonly double[] _nodeChord, _elementChord, _liftShape;
    private readonly double[] _bayFraction;          // bays × elements: fraction of the bay's fuel on each element
    private readonly double[] _fuelPerLength, _caseFuelPerLength;
    private readonly double[] _pointArc, _pointForward;

    private readonly ModalOscillator[] _oscillators;
    private readonly double[] _phi, _chordCoupling, _generalisedForce;
    private readonly double[] _force, _field, _scratch, _u, _uDot, _reference;
    private readonly double[] _bend, _twist;

    private int[] _stripIndex = [];
    private double[] _stripArc = [], _stripArm = [];

    private double _configuredDt, _builtFuel, _builtMass, _limitModalNorm;
    private bool _initialised;

    internal BeamSide(StructureBeamDefinition def, bool left)
    {
        _def = def;
        IsLeft = left;
        _elements = def.BendingStiffness.Length;
        if (_elements < 1 || def.TorsionStiffness.Length != _elements || def.MassPerLength.Length != _elements
            || def.Chords.Length != _elements + 1)
            throw new Packages.PackageException(
                $"structure.beam '{def.Name}': bendingStiffness, torsionStiffness and massPerLength need one value per element and chords one per node.");

        var root = Mirror(Executive.FlightComponent.Vec(def.ElasticAxisRoot));
        var tip = Mirror(Executive.FlightComponent.Vec(def.ElasticAxisTip));
        _rootSpan = Math.Abs(root.Y);
        _tipSpan = Math.Abs(tip.Y);
        if (!(_tipSpan > _rootSpan))
            throw new Packages.PackageException($"structure.beam '{def.Name}': the elastic axis tip must be outboard of the root.");

        // Frame: axis outboard, forward perpendicular to it in the wing plane, up = wing normal.
        var rightRoot = Executive.FlightComponent.Vec(def.ElasticAxisRoot);
        var rightTip = Executive.FlightComponent.Vec(def.ElasticAxisTip);
        var axisR = (rightTip - rightRoot).Normalized();
        var forwardR = Vec3d.UnitX.RejectFrom(axisR).Normalized();
        var upR = Vec3d.Cross(axisR, forwardR).Normalized();
        _axis = Mirror(axisR);
        _forward = Mirror(forwardR);
        _up = Mirror(upR);
        double totalArc = (tip - root).Length;
        _cosine = (_tipSpan - _rootSpan) / totalArc;

        _dofs = (_elements + 1) * BeamFiniteElementModel.DofsPerNode;
        _free = _elements * BeamFiniteElementModel.DofsPerNode;
        _modes = Math.Clamp(def.Modes, 1, _free);

        _nodePosition = new Vec3d[_elements + 1];
        var nodeArc = new double[_elements + 1];
        for (int i = 0; i <= _elements; i++)
        {
            _nodePosition[i] = Vec3d.Lerp(root, tip, i / (double)_elements);
            nodeArc[i] = totalArc * i / _elements;
        }

        _nodeChord = def.Chords.ToArray();
        _elementChord = new double[_elements];
        for (int e = 0; e < _elements; e++)
            _elementChord[e] = 0.5 * (_nodeChord[e] + _nodeChord[e + 1]);
        _liftShape = SchrenkShape();

        // Point masses: foot of the perpendicular on the elastic axis, chordwise and vertical offsets.
        int points = def.PointMasses.Count;
        var beamPoints = new BeamPointMass[points];
        _pointArc = new double[points];
        _pointForward = new double[points];
        for (int p = 0; p < points; p++)
        {
            var pm = def.PointMasses[p];
            var d = Executive.FlightComponent.Vec(pm.Position) - rightRoot;
            _pointArc[p] = Vec3d.Dot(d, axisR);
            _pointForward[p] = Vec3d.Dot(d, forwardR);
            beamPoints[p] = new BeamPointMass(pm.Mass, _pointArc[p], _pointForward[p], -Vec3d.Dot(d, upR), pm.PitchInertia);
        }

        _model = new BeamFiniteElementModel(nodeArc, def.BendingStiffness, def.TorsionStiffness, def.MassPerLength,
            _elementChord, def.TorsionGyrationRatio, beamPoints);

        int bays = def.Fuel.Count;
        _bayFraction = new double[Math.Max(bays, 1) * _elements];
        for (int b = 0; b < bays; b++)
        {
            var dist = def.Fuel[b].Distribution;
            if (dist.Length != _elements)
                throw new Packages.PackageException($"structure.beam '{def.Name}': fuel distribution needs one value per element.");
            double total = 0;
            for (int e = 0; e < _elements; e++)
                total += Math.Max(0, dist[e]) * _model.ElementLength(e);
            for (int e = 0; e < _elements; e++)
                _bayFraction[b * _elements + e] = total > 0 ? Math.Max(0, dist[e]) * _model.ElementLength(e) / total : 0;
        }
        _fuelPerLength = new double[_elements];
        _caseFuelPerLength = new double[_elements];

        _oscillators = new ModalOscillator[_modes];
        _phi = new double[_modes * _free];
        _chordCoupling = new double[_modes * _modes];
        _generalisedForce = new double[_modes];
        _force = new double[_dofs];
        _field = new double[_dofs];
        _scratch = new double[_dofs];
        _u = new double[_dofs];
        _uDot = new double[_dofs];
        _reference = new double[_dofs];
        _bend = new double[_elements + 1];
        _twist = new double[_elements + 1];

        CaptureModes();
        _builtMass = _model.TotalMass;
    }

    public bool IsLeft { get; }

    public BeamFiniteElementModel Model => _model;

    /// <summary>Retained modes.</summary>
    public int ModeCount => _modes;

    public ReadOnlySpan<ModalOscillator> Modes => _oscillators;

    /// <summary>Fuel on this side at the last modal rebuild, kg.</summary>
    public double BuiltFuel => _builtFuel;

    /// <summary>Times the modes were recomputed because the fuel changed (diagnostics, tests).</summary>
    public int Rebuilds { get; private set; }

    /// <summary>Upward tip deflection relative to the jig (unloaded) shape, m.</summary>
    public double TipDeflection => _u[_elements * BeamFiniteElementModel.DofsPerNode];

    /// <summary>Upward tip deflection relative to the ground reference shape (the 3D model), m.</summary>
    public double TipDeflectionFromReference => TipDeflection - _reference[_elements * BeamFiniteElementModel.DofsPerNode];

    /// <summary>Bending slope at the tip in the ground reference shape, rad.</summary>
    public double ReferenceTipSlope => _reference[_elements * BeamFiniteElementModel.DofsPerNode + 1];

    /// <summary>Elastic tip twist relative to the jig, rad, leading edge up.</summary>
    public double TipTwist => _u[_elements * BeamFiniteElementModel.DofsPerNode + 2];

    /// <summary>Upward tip velocity, m/s.</summary>
    public double TipVelocity => _uDot[_elements * BeamFiniteElementModel.DofsPerNode];

    /// <summary>Root bending moment of the last step, N·m, positive bending up.</summary>
    public double RootMoment { get; private set; }

    /// <summary>True when the last step had to saturate or reset the modal state.</summary>
    public bool Fault { get; private set; }

    /// <summary>Bone bending rotations relative to the previous bone and to the ground shape, rad (elements + 1 bones).</summary>
    public ReadOnlySpan<double> BoneBend => _bend;

    /// <summary>Bone twist relative to the previous bone and to the ground shape, rad, leading edge up.</summary>
    public ReadOnlySpan<double> BoneTwist => _twist;

    /// <summary>Total modal energy ½Σ(q̇² + ω²q²), J (mass-normalised modes).</summary>
    public double ModalEnergy
    {
        get
        {
            double e = 0;
            foreach (var o in _oscillators)
                e += o.Energy;
            return e;
        }
    }

    /// <summary>
    /// Elastic state at a span station (|y|, m) relative to the jig: what the planned aerodynamic
    /// feedback needs (Δα = φ·cosΛ − θ·sinΛ, plunge −ẇ, normal rotation θ). Allocation-free.
    /// </summary>
    public void Sample(double spanCoordinate, out double deflection, out double slope, out double twist, out double deflectionRate)
    {
        double arc = ArcOf(spanCoordinate);
        _model.Sample(_u, arc, out deflection, out slope, out twist);
        _model.Sample(_uDot, arc, out deflectionRate, out _, out _);
    }

    /// <summary>Modal state, for tests and diagnostics: forces the modes to the given displacement/velocity.</summary>
    public void SetModalState(int mode, double displacement, double velocity)
    {
        _oscillators[mode].Displacement = displacement;
        _oscillators[mode].Velocity = velocity;
        _initialised = true;
        Reconstruct();
    }

    /// <summary>
    /// Static solution for a symmetric load case (lift spread with the Schrenk shape, inertia of a
    /// uniform load factor), with <paramref name="wingFuel"/> kg on this side. The current fuel state is
    /// restored afterwards. Not for the hot path (it re-assembles the mass matrix twice).
    /// </summary>
    public BeamStaticResult SolveStatic(double loadFactor, double sideLift, double wingFuel)
    {
        DistributeFuel(wingFuel, _caseFuelPerLength);
        _model.SetExtraMass(_caseFuelPerLength);
        _model.AssembleMass();
        var result = SolveStaticCurrentMass(loadFactor, sideLift);
        _model.SetExtraMass(_fuelPerLength);
        _model.AssembleMass();
        return result;
    }

    // ------------------------------------------------------------------------------------------
    // Setup (load time)
    // ------------------------------------------------------------------------------------------

    /// <summary>Maps the strips of an aero surface on this side to elastic-axis stations.</summary>
    internal void AttachStrips(ReadOnlySpan<double> spanCoordinates, ReadOnlySpan<bool> isLeft)
    {
        int count = 0;
        for (int i = 0; i < spanCoordinates.Length; i++)
        {
            if (isLeft[i] == IsLeft && spanCoordinates[i] > _rootSpan)
                count++;
        }
        _stripIndex = new int[count];
        _stripArc = new double[count];
        _stripArm = new double[count];
        int n = 0;
        for (int i = 0; i < spanCoordinates.Length; i++)
        {
            if (isLeft[i] != IsLeft || spanCoordinates[i] <= _rootSpan)
                continue; // inboard strips load the fuselage (rigid centre box) directly
            _stripIndex[n] = i;
            _stripArc[n] = ArcOf(spanCoordinates[i]);
            _stripArm[n] = _def.AerodynamicCentreOffset * ChordAt(spanCoordinates[i]) * _cosine;
            n++;
        }
    }

    internal bool HasStrips => _stripIndex.Length > 0;

    /// <summary>Sets the fuel (kg per bay), rebuilding the modes; projects the current state on the new basis.</summary>
    internal void SetFuel(ReadOnlySpan<double> bayFuel, double totalFuel)
    {
        Array.Clear(_fuelPerLength);
        for (int b = 0; b < _def.Fuel.Count; b++)
        {
            for (int e = 0; e < _elements; e++)
                _fuelPerLength[e] += bayFuel[b] * _bayFraction[b * _elements + e] / _model.ElementLength(e);
        }
        _model.SetExtraMass(_fuelPerLength);
        _model.AssembleMass();
        _model.SolveModes();
        CaptureModes();

        // q_new = Φ_newᵀ·M_new·u (and the same for q̇): continuous, no transient (docs/research/04 §1.5).
        if (_initialised)
        {
            _model.MultiplyMass(_u, _scratch);
            _model.MultiplyMass(_uDot, _field);
            for (int k = 0; k < _modes; k++)
            {
                _oscillators[k].Displacement = ModalDot(k, _scratch);
                _oscillators[k].Velocity = ModalDot(k, _field);
            }
        }
        _configuredDt = 0;
        _builtFuel = totalFuel;
        _builtMass = _model.TotalMass;
        Rebuilds++;
    }

    /// <summary>
    /// A new flight: the beam as its component's <c>Bind</c> left it, modes built for <paramref name="bayFuel"/> (the fuel
    /// the beam was bound with), the ground reference captured, no modal state, the oscillators unconfigured and the
    /// divergence guard cleared (the component recomputes it).
    /// </summary>
    internal void Reset(ReadOnlySpan<double> bayFuel, double totalFuel)
    {
        _initialised = false;
        Array.Clear(_oscillators);
        Array.Clear(_generalisedForce);
        Array.Clear(_force);
        Array.Clear(_field);
        Array.Clear(_scratch);
        Array.Clear(_u);
        Array.Clear(_uDot);
        Array.Clear(_bend);
        Array.Clear(_twist);
        _configuredDt = 0;
        _limitModalNorm = 0;
        RootMoment = 0;
        Fault = false;
        Rebuilds = 0;
        SetFuel(bayFuel, totalFuel);
        CaptureGroundReference();
    }

    /// <summary>True when the fuel moved by more than the rebuild threshold since the last rebuild.</summary>
    internal bool NeedsRebuild(double totalFuel) =>
        Math.Abs(totalFuel - _builtFuel) > _def.RebuildMassFraction * _builtMass;

    /// <summary>
    /// Ground reference shape (the 3D model pose): 1 g on the wing's own weight with the current fuel,
    /// plus the reference reactions of the point masses (main gear).
    /// </summary>
    internal void CaptureGroundReference()
    {
        Array.Clear(_force);
        for (int p = 0; p < _def.PointMasses.Count; p++)
        {
            double load = _def.PointMasses[p].ReferenceLoad;
            if (load != 0)
                _model.AddPointLoad(_force, _pointArc[p], load, _pointForward[p]);
        }
        AddInertia(new Vec3d(0, 0, -Units.StandardGravity), Vec3d.Zero, Vec3d.Zero, Vec3d.Zero);
        _model.SolveStatic(_force, _reference);
    }

    /// <summary>Root moment per g for a limit case, and the modal amplitude of that case (for the divergence guard).</summary>
    internal double LimitMomentPerG(double aircraftMass, double wingFuel)
    {
        DistributeFuel(wingFuel, _caseFuelPerLength);
        _model.SetExtraMass(_caseFuelPerLength);
        _model.AssembleMass();
        var r = SolveStaticCurrentMass(1.0, 0.5 * aircraftMass * Units.StandardGravity);
        _model.MultiplyMass(_scratch, _field); // _scratch holds the static displacement
        double norm = 0;
        for (int k = 0; k < _modes; k++)
        {
            double q = ModalDot(k, _field);
            norm += q * q;
        }
        _limitModalNorm = Math.Max(_limitModalNorm, Math.Sqrt(norm));
        _model.SetExtraMass(_fuelPerLength);
        _model.AssembleMass();
        return r.RootMoment;
    }

    /// <summary>Scales the divergence guard: the modal amplitude may not exceed <paramref name="factor"/> × the 1 g limit-case amplitude.</summary>
    internal void SetGuard(double factor) => _limitModalNorm *= factor;

    // ------------------------------------------------------------------------------------------
    // Per step (allocation-free)
    // ------------------------------------------------------------------------------------------

    /// <summary>One structural step (exact ZOH with the loads held over the step).</summary>
    /// <param name="env">Rigid-body inputs.</param>
    /// <param name="loadFactor">Aircraft normal load factor (−f_z/g at the CG), g.</param>
    /// <param name="angularAcceleration">Body angular acceleration, rad/s².</param>
    /// <param name="sideLift">Total normal force of the surface on this side, N (used without strips).</param>
    /// <param name="stripForces">Normal force of every strip of the coupled surface (empty without one).</param>
    /// <param name="extraLift">Additional lift on this side, N (test knob), spread like the wing lift.</param>
    /// <param name="pointLoads">Upward reaction per point mass, N.</param>
    /// <param name="tipImpulse">Velocity impulse at the tip, m/s (excitation knob).</param>
    internal void Step(in BeamEnvironment env, double loadFactor, Vec3d angularAcceleration, double sideLift,
        ReadOnlySpan<double> stripForces, double extraLift, ReadOnlySpan<double> pointLoads, double tipImpulse)
    {
        if (env.Dt != _configuredDt)
            ConfigureOscillators(env.Dt);

        // --- Loads (N, N·m) on every degree of freedom.
        Array.Clear(_force);
        double lift = extraLift + (stripForces.IsEmpty || !HasStrips ? sideLift : 0);
        AddShapedLift(lift);
        if (!stripForces.IsEmpty)
        {
            for (int s = 0; s < _stripIndex.Length; s++)
                _model.AddPointLoad(_force, _stripArc[s], stripForces[_stripIndex[s]], _stripArm[s]);
        }
        double dynamicPressure = 0.5 * env.AirDensity * env.TrueAirspeed * env.TrueAirspeed;
        if (_def.PitchingMoment != 0)
        {
            for (int e = 0; e < _elements; e++)
            {
                double c = _elementChord[e];
                _model.AddDistributedLoad(_force, e, 0, dynamicPressure * c * c * _def.PitchingMoment * _cosine);
            }
        }
        for (int p = 0; p < pointLoads.Length; p++)
        {
            if (pointLoads[p] != 0)
                _model.AddPointLoad(_force, _pointArc[p], pointLoads[p], _pointForward[p]);
        }
        var specificForce = new Vec3d(0, 0, -loadFactor * Units.StandardGravity);
        AddInertia(specificForce, env.AngularVelocityBody, angularAcceleration, env.Cg);

        // --- Generalised forces, aerodynamic plunge damping (explicit, from the start-of-step q̇).
        for (int k = 0; k < _modes; k++)
            _generalisedForce[k] = ModalDot(k, _force);
        double damping = 0.5 * env.AirDensity * env.TrueAirspeed * _def.AeroDampingLiftSlope;
        if (!_initialised)
        {
            // Start in static equilibrium with the first loads: no spurious "twang" when an aircraft is
            // spawned on the ground or in flight.
            for (int k = 0; k < _modes; k++)
            {
                double w = _oscillators[k].Omega;
                _oscillators[k].Displacement = _generalisedForce[k] / (w * w);
                _oscillators[k].Velocity = 0;
            }
            _initialised = true;
        }
        if (damping > 0)
        {
            for (int k = 0; k < _modes; k++)
            {
                double c = 0;
                for (int j = 0; j < _modes; j++)
                    c += _chordCoupling[k * _modes + j] * _oscillators[j].Velocity;
                _generalisedForce[k] -= damping * c;
            }
        }
        if (tipImpulse != 0)
        {
            double tipShape = _phi[_free - BeamFiniteElementModel.DofsPerNode];
            if (Math.Abs(tipShape) > 1e-12)
                _oscillators[0].Velocity += tipImpulse / tipShape;
        }

        for (int k = 0; k < _modes; k++)
            _oscillators[k].Step(_generalisedForce[k]);
        Guard();
        Reconstruct();
        RootMoment = _model.RootMoment(_u, _force);
        ComputeBones();
    }

    // ------------------------------------------------------------------------------------------
    // Internals
    // ------------------------------------------------------------------------------------------

    private Vec3d Mirror(Vec3d v) => IsLeft ? new Vec3d(v.X, -v.Y, v.Z) : v;

    private double ArcOf(double spanCoordinate) =>
        (spanCoordinate - _rootSpan) / (_tipSpan - _rootSpan) * _model.TotalArc;

    private double ChordAt(double spanCoordinate)
    {
        double t = (spanCoordinate - _rootSpan) / (_tipSpan - _rootSpan) * _elements;
        if (t <= 0)
            return _nodeChord[0];
        if (t >= _elements)
            return _nodeChord[_elements];
        int i = (int)t;
        return MathUtil.Lerp(_nodeChord[i], _nodeChord[i + 1], t - i);
    }

    private void DistributeFuel(double wingFuel, double[] perLength)
    {
        Array.Clear(perLength);
        int bays = _def.Fuel.Count;
        for (int b = 0; b < bays; b++)
        {
            double share = _def.Fuel[b].WingFuelShare ?? 1.0 / bays;
            for (int e = 0; e < _elements; e++)
                perLength[e] += wingFuel * share * _bayFraction[b * _elements + e] / _model.ElementLength(e);
        }
    }

    private BeamStaticResult SolveStaticCurrentMass(double loadFactor, double sideLift)
    {
        Array.Clear(_force);
        AddShapedLift(sideLift);
        AddInertia(new Vec3d(0, 0, -loadFactor * Units.StandardGravity), Vec3d.Zero, Vec3d.Zero, Vec3d.Zero);
        _model.SolveStatic(_force, _scratch);
        int tip = _elements * BeamFiniteElementModel.DofsPerNode;
        return new BeamStaticResult(_scratch[tip], _scratch[tip + 1], _scratch[tip + 2], _model.RootMoment(_scratch, _force));
    }

    /// <summary>
    /// Fraction of one side's lift carried by each element: Schrenk's approximation (mean of the
    /// planform chord and the elliptic chord of equal area) over the semi-span from the centre line
    /// (O. Schrenk, NACA TM 948, 1940). The chord inboard of the root is taken equal to the root chord.
    /// </summary>
    private double[] SchrenkShape()
    {
        const int samples = 2000;
        double tip = _tipSpan;
        double ChordOf(double y) => y <= _rootSpan ? _nodeChord[0] : ChordAt(y);
        double area = 0;
        for (int i = 0; i < samples; i++)
            area += ChordOf((i + 0.5) / samples * tip) * tip / samples;
        double ellipticRoot = 4 * area / (Math.PI * tip);
        double Load(double y) => 0.5 * (ChordOf(y) + ellipticRoot * Math.Sqrt(Math.Max(0, 1 - (y / tip) * (y / tip))));

        double total = 0;
        for (int i = 0; i < samples; i++)
            total += Load((i + 0.5) / samples * tip) * tip / samples;
        var shape = new double[_elements];
        double width = (_tipSpan - _rootSpan) / _elements;
        for (int e = 0; e < _elements; e++)
        {
            double y0 = _rootSpan + e * width;
            double s = 0;
            const int sub = 200;
            for (int i = 0; i < sub; i++)
                s += Load(y0 + (i + 0.5) / sub * width) * width / sub;
            shape[e] = s / total;
        }
        return shape;
    }

    private void AddShapedLift(double sideLift)
    {
        if (sideLift == 0)
            return;
        for (int e = 0; e < _elements; e++)
        {
            double perLength = sideLift * _liftShape[e] / _model.ElementLength(e);
            double arm = _def.AerodynamicCentreOffset * _elementChord[e] * _cosine;
            _model.AddDistributedLoad(_force, e, perLength, perLength * arm);
        }
    }

    /// <summary>Adds <c>M·ĝ</c>, ĝ = up-load per unit mass of the rigid-body motion in beam DOFs.</summary>
    private void AddInertia(Vec3d specificForceCg, Vec3d omega, Vec3d omegaDot, Vec3d cg)
    {
        double slopeTerm = -Vec3d.Dot(_up, Vec3d.Cross(omegaDot, _axis) + Vec3d.Cross(omega, Vec3d.Cross(omega, _axis)));
        double twistTerm = -Vec3d.Dot(_up, Vec3d.Cross(omegaDot, _forward) + Vec3d.Cross(omega, Vec3d.Cross(omega, _forward)));
        for (int i = 0; i <= _elements; i++)
        {
            var r = _nodePosition[i] - cg;
            var f = specificForceCg + Vec3d.Cross(omegaDot, r) + Vec3d.Cross(omega, Vec3d.Cross(omega, r));
            int b = i * BeamFiniteElementModel.DofsPerNode;
            _field[b] = -Vec3d.Dot(_up, f);
            _field[b + 1] = slopeTerm;
            _field[b + 2] = twistTerm;
        }
        _model.MultiplyMass(_field, _scratch);
        for (int i = 0; i < _dofs; i++)
            _force[i] += _scratch[i];
    }

    private double ModalDot(int k, ReadOnlySpan<double> full)
    {
        double s = 0;
        int o = BeamFiniteElementModel.DofsPerNode;
        int b = k * _free;
        for (int i = 0; i < _free; i++)
            s += _phi[b + i] * full[o + i];
        return s;
    }

    private void CaptureModes()
    {
        for (int k = 0; k < _modes; k++)
            _model.Mode(k).CopyTo(_phi.AsSpan(k * _free, _free));
        for (int i = 0; i < _modes; i++)
        {
            for (int j = 0; j < _modes; j++)
                _chordCoupling[i * _modes + j] = _model.ModalChordCoupling(i, j);
        }
    }

    private void ConfigureOscillators(double dt)
    {
        for (int k = 0; k < _modes; k++)
        {
            double q = _oscillators[k].Displacement, v = _oscillators[k].Velocity;
            _oscillators[k].Configure(_model.AngularFrequency(k), _def.StructuralDamping, dt);
            _oscillators[k].Displacement = q;
            _oscillators[k].Velocity = v;
        }
        _configuredDt = dt;
    }

    /// <summary>
    /// Divergence guard (docs/research/04 §2.4): strip theory cannot predict flutter, so a runaway is a
    /// modelling failure, not physics. Non-finite states are reset; amplitudes beyond the configured
    /// multiple of the limit-case response are saturated. Either sets <see cref="Fault"/>.
    /// </summary>
    private void Guard()
    {
        double norm = 0;
        for (int k = 0; k < _modes; k++)
            norm += _oscillators[k].Displacement * _oscillators[k].Displacement;
        norm = Math.Sqrt(norm);
        Fault = false;
        if (!double.IsFinite(norm))
        {
            for (int k = 0; k < _modes; k++)
            {
                _oscillators[k].Displacement = 0;
                _oscillators[k].Velocity = 0;
            }
            Fault = true;
        }
        else if (_limitModalNorm > 0 && norm > _limitModalNorm)
        {
            double scale = _limitModalNorm / norm;
            for (int k = 0; k < _modes; k++)
            {
                _oscillators[k].Displacement *= scale;
                _oscillators[k].Velocity *= scale;
            }
            Fault = true;
        }
    }

    private void Reconstruct()
    {
        int o = BeamFiniteElementModel.DofsPerNode;
        Array.Clear(_u);
        Array.Clear(_uDot);
        for (int k = 0; k < _modes; k++)
        {
            double q = _oscillators[k].Displacement, v = _oscillators[k].Velocity;
            int b = k * _free;
            for (int i = 0; i < _free; i++)
            {
                _u[o + i] += _phi[b + i] * q;
                _uDot[o + i] += _phi[b + i] * v;
            }
        }
    }

    /// <summary>
    /// Bone rotations relative to the ground shape. Bone k (1-based) runs from node k−1 to node k and is
    /// rotated by the chord angle of its element, so every node lands exactly on the beam deflection;
    /// vertices at a bone head follow that bone fully (linear skin weights between heads), so bone k
    /// carries the twist of node k−1. The last bone (winglet) follows the tip slope and twist.
    /// </summary>
    private void ComputeBones()
    {
        const int n = BeamFiniteElementModel.DofsPerNode;
        double previousChordAngle = 0, previousTwist = 0;
        for (int k = 1; k <= _elements; k++)
        {
            double w0 = _u[(k - 1) * n] - _reference[(k - 1) * n];
            double w1 = _u[k * n] - _reference[k * n];
            double chordAngle = Math.Atan2(w1 - w0, _model.ElementLength(k - 1));
            _bend[k - 1] = chordAngle - previousChordAngle;
            previousChordAngle = chordAngle;

            double twist = _u[(k - 1) * n + 2] - _reference[(k - 1) * n + 2];
            _twist[k - 1] = twist - previousTwist;
            previousTwist = twist;
        }
        int tip = _elements * n;
        _bend[_elements] = (_u[tip + 1] - _reference[tip + 1]) - previousChordAngle;
        _twist[_elements] = (_u[tip + 2] - _reference[tip + 2]) - previousTwist;
    }
}
