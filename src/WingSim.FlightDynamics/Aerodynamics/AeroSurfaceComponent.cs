using WingSim.Core.Mathematics;
using WingSim.FlightDynamics.Executive;
using WingSim.Physics.RigidBody;
using WingSim.Sdk.Variables;

namespace WingSim.FlightDynamics.Aerodynamics;

public sealed class AeroSurfaceDefinition
{
    public string Type { get; set; } = "";
    public string Name { get; set; } = "";

    /// <summary>Also generate the left-hand (y &lt; 0) copy. Device variables may contain <c>{side}</c>.</summary>
    public bool Mirror { get; set; }

    /// <summary>"horizontal" (span coordinate = |y|) or "vertical" (span coordinate = height, −z).</summary>
    public string Orientation { get; set; } = "horizontal";

    public AirfoilDefinition Airfoil { get; set; } = new();

    /// <summary>Root to tip; leading-edge points of the right-hand side.</summary>
    public List<SectionDefinition> Sections { get; set; } = [];

    /// <summary>Target strip width along the span, m.</summary>
    public double StripLength { get; set; } = 0.8;

    public double OswaldEfficiency { get; set; } = 0.85;

    /// <summary>Overrides the geometric aspect ratio (e.g. a fin end-plated by the fuselage and stabiliser).</summary>
    public double? AspectRatio { get; set; }

    /// <summary>
    /// Ratio of the dynamic pressure this surface sees to the free-stream one, η. Tails sit in the wing
    /// and fuselage wake/boundary layer: DATCOM and Roskam use η_t ≈ 0.85–0.95 (doc 01 §2.3.1, P0-2).
    /// </summary>
    public double DynamicPressureRatio { get; set; } = 1.0;

    /// <summary>
    /// Static aeroelastic loss of the whole surface's lift (fuselage bending and surface twist under its
    /// own load): elastic/rigid ratio η_e = 1/(1 + K·q̄), given as the ratio at a reference dynamic
    /// pressure. Transport tails lose ~10–20 % at high q̄ (doc 01 §2.3.1 item 5; Bisplinghoff/Roskam VI).
    /// </summary>
    public ElasticEffectivenessDefinition? ElasticEffectiveness { get; set; }

    /// <summary>
    /// Lifting-line correction of antisymmetric loading on mirrored surfaces (roll rate, ailerons,
    /// sideslip): the n = 2 spanwise mode sees twice the induced angle of the symmetric one, which a
    /// strip model with one global finite slope misses (doc 01 §2.3.5).
    /// </summary>
    public bool AntisymmetricCorrection { get; set; } = true;

    /// <summary>
    /// Fuselage the surface is attached to, for the sideslip cross-flow around it. On a low wing the flow
    /// round the body pushes the windward root down and the leeward root up, cancelling part of the
    /// geometric dihedral effect (DATCOM 5.2.2.1: ΔClβ = +1.2·√A·(z_w/b)·(2d/b), doc 01 §2.3.4).
    /// </summary>
    public BodyCrossflowDefinition? Body { get; set; }

    /// <summary>
    /// Half-width of the fuselage the wing strips run through. The lift those covered strips carry is
    /// only the body carry-over K_B(W), the exposed panels gain the body up-wash K_W(B) (slender-body
    /// factors of Pitts, Nielsen &amp; Kaattari, NACA TR-1307, doc 01 §3.6). The total lift slope is kept
    /// (gross-wing method); only its spanwise share moves outboard — which is what the wing structure
    /// and its root bending moment see.
    /// </summary>
    public double? BodyHalfWidth { get; set; }

    public List<DeviceDefinition> Devices { get; set; } = [];
    public DownwashDefinition? Downwash { get; set; }
}

public sealed class BodyCrossflowDefinition
{
    /// <summary>Height (body z, datum) of the fuselage axis, m.</summary>
    public double AxisZ { get; set; }

    /// <summary>Equivalent circular radius of the fuselage at the surface, m.</summary>
    public double Radius { get; set; }
}

public sealed class ElasticEffectivenessDefinition
{
    /// <summary>Reference dynamic pressure, Pa.</summary>
    public double DynamicPressure { get; set; } = 10000;

    /// <summary>Elastic-to-rigid lift ratio at the reference dynamic pressure.</summary>
    public double Ratio { get; set; } = 1.0;
}

public sealed class SectionDefinition
{
    public double[] Le { get; set; } = [0, 0, 0];
    public double Chord { get; set; }

    /// <summary>Incidence (twist) relative to the body X axis, degrees, positive leading edge up.</summary>
    public double Incidence { get; set; }
}

public sealed class DeviceDefinition
{
    /// <summary>flap | plain | spoiler | slat | incidence</summary>
    public string Kind { get; set; } = "plain";

    /// <summary>Span range covered (|y| for horizontal surfaces, height −z for vertical ones), m.</summary>
    public double From { get; set; }
    public double To { get; set; }

    public string Var { get; set; } = "";
    public double Scale { get; set; } = 1.0;

    public double ChordFraction { get; set; } = 0.25;

    /// <summary>
    /// Multiplier on the device's aerodynamic increment (flap/control lift, spoiler lift loss). Used for
    /// effects a strip model cannot see, such as partial-span tip losses of an outboard aileron.
    /// </summary>
    public double Effectiveness { get; set; } = 1.0;

    /// <summary>
    /// Static aeroelastic loss of this control's effectiveness with dynamic pressure (e.g. an outboard
    /// aileron twisting a swept wing nose-down), same form as the surface-level ratio.
    /// </summary>
    public ElasticEffectivenessDefinition? ElasticEffectiveness { get; set; }

    /// <summary>Actuation/aerodynamic response time constant, s. Spoilers take ~0.1–0.3 s to "bite" (doc 01 P0-4).</summary>
    public double? TimeConstant { get; set; }

    /// <summary>Fowler flaps: chord growth c'/c − 1 at full aft travel.</summary>
    public double FowlerExtension { get; set; }

    /// <summary>Without a schedule, Fowler travel grows linearly up to this deflection (degrees).</summary>
    public double MaxDeflection { get; set; } = 40;

    /// <summary>
    /// Fraction of the Fowler travel as a function of flap deflection: [[deg, fraction], …].
    /// Real flaps move mostly aft in the first detents and mostly rotate in the last ones.
    /// </summary>
    public List<double[]>? FowlerSchedule { get; set; }

    /// <summary>
    /// Aerodynamic deflection (deg) of the main flap element versus the commanded position (flap lever
    /// units): [[units, deg], …]. Lets a multi-element flap whose indicator is in "units" be represented by
    /// the single equivalent deflection the strip model needs (doc 01 P1-8). On a leading-edge device it maps the
    /// published value (e.g. the slat angle in degrees) to the effective deployment 0..1 instead of <see cref="Scale"/>:
    /// a slat's first position gives most of its CLmax gain, the landing position little more.
    /// </summary>
    public List<double[]>? DeflectionSchedule { get; set; }

    /// <summary>Leading-edge devices: CLmax increment at full deployment (variable 0..100 %).</summary>
    public double ClMax { get; set; } = 0.6;

    /// <summary>
    /// Trailing-edge flaps: share of the flap's lift increment (at constant α) that also raises the section's maximum
    /// lift, ΔCLmax/ΔCL. 0.6 (the default) moves the stall to a lower α, as on a wing without leading-edge devices
    /// (DATCOM 6.1.4.3, slotted flaps 0.5–0.7). Behind slats the stall angle barely moves with the flaps (A320: α max
    /// 15.0° with slats alone, 14.5° at flaps 15, FBW α-max tables), i.e. ≈ 0.9–1.0 for the physical deflection. With an
    /// equivalent-deflection <see cref="DeflectionSchedule"/> the two are calibrated together against VS1g and the approach
    /// attitude (A320: 0.45 on deflections of 3.5–12°).
    /// </summary>
    public double ClMaxRatio { get; set; } = 0.6;

    /// <summary>
    /// <see cref="ClMaxRatio"/> as a function of the device's position on the bus (degrees): [[deg, ratio], …]. For a flap
    /// whose lift at constant α comes from its physical deflection, the share of that lift the maximum lift keeps changes
    /// with the deflection (DATCOM 6.1.4.3: behind slats the stall angle barely moves at the first detents and drops at the
    /// landing ones), so each configuration's VS1g sets its own ratio. Replaces <see cref="ClMaxRatio"/> when given.
    /// </summary>
    public List<double[]>? ClMaxRatioSchedule { get; set; }

    /// <summary>
    /// Section profile-drag increment of the device versus its position on the bus (the published or commanded value:
    /// flap or slat degrees): [[position, Δcd], …], free-stream based on the strip's (unextended) chord. Replaces the
    /// built-in trailing-edge estimate (0.9·(c_f/c)^1.38·sin²δ of the equivalent deflection, Young/Torenbeek) and gives a
    /// leading-edge device its own drag (the estimate has none): with an equivalent-deflection
    /// <see cref="DeflectionSchedule"/> the estimate sees a few degrees where the real flap is at 10–35°, so the drag of
    /// each configuration is calibrated on its own (A320: the take-off charts and second-segment climb of the AC).
    /// </summary>
    public List<double[]>? ProfileDrag { get; set; }
}

public sealed class DownwashDefinition
{
    /// <summary>Surface whose lift produces the downwash (e.g. "wing").</summary>
    public string Source { get; set; } = "";

    /// <summary>Multiplier on the classic ε = 2·CL/(π·AR).</summary>
    public double Factor { get; set; } = 1.0;

    /// <summary>
    /// Aspect ratio of the wake. Defaults to the source's geometric aspect ratio: winglets reduce the
    /// induced drag but the trailing vortex sheet the tail sits in is set by the geometric span (doc 01 §2.3.1).
    /// </summary>
    public double? AspectRatio { get; set; }

    /// <summary>
    /// Share of the ground-image upwash (flat-wake horseshoe model) that reaches the tail. A rolled-up wake
    /// whose vortices drift outward near the ground gives less than the flat-sheet value (ESDU 72023 trend).
    /// </summary>
    public double GroundImageFactor { get; set; } = 1.0;
}

/// <summary>
/// Lifting surface computed by strip theory. Each strip sees its own local airflow (rigid-body rotation,
/// downwash), so damping, dihedral effect, adverse yaw, asymmetric stall and spins emerge from geometry.
/// Simple sweep theory: only the velocity component normal to the swept span axis generates lift; the
/// finite-wing slope is normalised so the whole surface reproduces the DATCOM swept-wing lift slope.
/// Each strip carries a Goman–Khrabrov separation state, so stall and reattachment have hysteresis.
/// </summary>
public sealed class AeroSurfaceComponent : FlightComponent
{
    private const double DefaultSpoilerTimeConstant = 0.15;

    private readonly AeroSurfaceDefinition _def;

    // Strip geometry (structure of arrays).
    private Vec3d[] _pos = [];        // quarter-chord point, datum
    private Vec3d[] _chord = [];      // unit chord direction normal to the span (forward)
    private Vec3d[] _up = [];         // unit normal, positive-lift side
    private Vec3d[] _span = [];       // chord × up (both sides consistent)
    private double[] _area = [];      // normal-plane area c·cosΛ·length (true surface area)
    private double[] _chordLength = []; // normal-plane chord c·cosΛ
    private double[] _streamChord = []; // streamwise chord (time scales, Schrenk)
    private double[] _incidence = [], _sweepCos = [], _hingeRatio = [], _liftDist = [], _spanCoord = [];
    private bool[] _left = [];
    private int _half;

    // Device bindings per strip (indices into _devices, -1 = none).
    private int[] _teDevice = [], _spoiler = [], _leDevice = [], _incDevice = [];
    private readonly List<(DeviceDefinition Def, VarHandle Left, VarHandle Right)> _devices = [];
    private LookupTable1D?[] _fowlerSchedules = [], _deflectionSchedules = [], _clMaxRatioSchedules = [];
    private double[] _deviceLeft = [], _deviceRight = [], _deviceLag = [], _deviceEffectiveness = [];
    // The devices' bus positions (published units), lagged like the values above: the abscissa of their profile drag.
    private double[] _positionLeft = [], _positionRight = [];
    private LookupTable1D?[] _profileDrag = [];
    private LookupTable1D? _clMaxMach;

    private double _areaTotal, _spanTotal, _aspectRatio, _geometricAspectRatio, _tanSqHalfChordSweep, _sweepSlopeFactor;
    private double _finiteSlope, _inducedFactor;
    private Vec3d _centroid;
    private VariableBus _bus = null!;

    // Propeller slipstreams over the strips (empty for an unpropelled or jet aircraft).
    private Propulsion.ISlipstreamSource[] _slipstream = [];

    // Downwash.
    private AeroSurfaceComponent? _downwashSource;
    private double _epsilon, _epsilonTarget, _downwashLag;

    // Separation (Goman–Khrabrov) per strip, driven by the angle of attack recorded at the first stage.
    private double[] _sep = [], _sepTarget = [], _alphaRec = [], _alphaPrev = [], _alphaStall = [], _alphaStallNeg = [];
    private bool _alphaRecorded, _alphaPrevValid;

    // Per-evaluation scratch (two-pass loads; never allocated in the loop).
    private double[] _sCl = [], _sCd = [], _sCm = [], _sQa = [];
    private bool[] _sValid = [], _sStalled = [];
    private Vec3d[] _sR = [], _sVp = [];

    // Outputs (recorded at the first RK stage).
    private double _lift, _liftLeft, _liftRight, _cl, _stalledFraction, _separationMean, _qFree;
    private VarHandle _outLift, _outCl, _outStall, _outLiftG, _outLiftLeft, _outLiftRight, _outSeparation, _outBuffet;
    private double[] _stripNormalForce = [];

    public AeroSurfaceComponent(AeroSurfaceDefinition def) : base(def.Name)
    {
        _def = def;
        BuildStrips();
        if (def.Airfoil.ClMaxMach is { Count: >= 2 } cm)
            _clMaxMach = new LookupTable1D(cm.Select(k => k[0]).ToArray(), cm.Select(k => k[1]).ToArray());
    }

    public double Area => _areaTotal;
    public double Span => _spanTotal;
    public double AspectRatioValue => _aspectRatio;

    /// <summary>Span²/area of the strips themselves (no winglet or end-plate allowance).</summary>
    public double GeometricAspectRatio => _geometricAspectRatio;

    public Vec3d Centroid => _centroid;

    /// <summary>Last lift coefficient based on this surface's area (used by downstream surfaces).</summary>
    public double LiftCoefficient => _cl;

    /// <summary>Area-weighted separation state, 0 attached … 1 fully separated.</summary>
    public double Separation => _separationMean;

    /// <summary>Downwash angle currently applied to this surface, rad.</summary>
    public double Downwash => _epsilon;

    /// <summary>Normal force of each strip at the last first-stage evaluation (structure input).</summary>
    public ReadOnlySpan<double> StripNormalForces => _stripNormalForce;
    public ReadOnlySpan<double> StripSpanCoordinates => _spanCoord;
    public ReadOnlySpan<bool> StripIsLeft => _left;

    /// <summary>
    /// Snaps every lagged aerodynamic state (downwash transport lag, separation, spoiler response) onto
    /// its current target, i.e. the quasi-steady solution at the last evaluated flow. Used by trim
    /// solvers and derivative extraction, never by the time loop. Call after <c>BeginStep</c>; repeat
    /// together with a load evaluation until converged (the targets depend on the loads).
    /// </summary>
    public void SettleLaggedStates()
    {
        _epsilon = _epsilonTarget;
        for (int i = 0; i < _devices.Count; i++)
        {
            ReadDeviceTargets(i, out double left, out double right);
            _deviceLeft[i] = left;
            _deviceRight[i] = right;
            ReadDevicePositions(i, out _positionLeft[i], out _positionRight[i]);
        }
        if (!_alphaRecorded)
            return;
        double h = _def.Airfoil.ReattachmentHysteresis * MathUtil.DegToRad;
        double width = _def.Airfoil.StallWidth * MathUtil.DegToRad;
        for (int s = 0; s < _sep.Length; s++)
        {
            for (int k = 0; k < 8; k++)
                _sep[s] = AirfoilModel.StaticSeparation(_alphaRec[s], _alphaStall[s] - h * _sep[s], _alphaStallNeg[s] + h * _sep[s], width);
            _sepTarget[s] = _sep[s];
            _alphaPrev[s] = _alphaRec[s];
        }
        _alphaPrevValid = true;
    }

    /// <inheritdoc/>
    public override void Reset()
    {
        Array.Clear(_deviceLeft);
        Array.Clear(_deviceRight);
        Array.Clear(_positionLeft);
        Array.Clear(_positionRight);
        _epsilon = _epsilonTarget = _downwashLag = 0;
        Array.Clear(_sep);
        Array.Clear(_sepTarget);
        Array.Clear(_alphaRec);
        Array.Clear(_alphaPrev);
        Array.Clear(_alphaStall);
        Array.Clear(_alphaStallNeg);
        Array.Clear(_stripNormalForce);
        _alphaRecorded = _alphaPrevValid = false;
        _lift = _liftLeft = _liftRight = _cl = _stalledFraction = _separationMean = _qFree = 0;
        _finiteSlope = AirfoilModel.SweptWingSlope(_def.Airfoil.LiftSlope, _aspectRatio, _tanSqHalfChordSweep) / _sweepSlopeFactor;
        _inducedFactor = 0;
    }

    internal void ResolveDownwashSource(IEnumerable<FlightComponent> components)
    {
        // Wakes that blow over the strips (propeller slipstreams); resolved with the downwash source.
        _slipstream = components.OfType<Propulsion.ISlipstreamSource>().ToArray();
        if (_def.Downwash is null)
            return;
        _downwashSource = components.OfType<AeroSurfaceComponent>().FirstOrDefault(c => c.Name == _def.Downwash.Source)
            ?? throw new Packages.PackageException($"aero.surface '{Name}': downwash source '{_def.Downwash.Source}' not found.");
    }

    public override void Bind(VariableBus bus)
    {
        _bus = bus;
        foreach (var d in _def.Devices)
        {
            // A leading-edge device reads its variable as a deployment percentage after its scale (a package may publish
            // slat angles in degrees and scale them, the A320's 27° = 100 %): its producer declares the unit.
            VarHandle Resolve(string side) => bus.Register(d.Var.Replace("{side}", side, StringComparison.Ordinal),
                d.Kind is "slat" ? "" : "deg");
            _devices.Add((d, _def.Mirror ? Resolve("L") : VarHandle.Invalid, Resolve("R")));
        }
        _deviceLeft = new double[_devices.Count];
        _deviceRight = new double[_devices.Count];
        _positionLeft = new double[_devices.Count];
        _positionRight = new double[_devices.Count];
        _profileDrag = _devices.Select(d => d.Def.ProfileDrag is { Count: >= 2 } pd
            ? new LookupTable1D(pd.Select(k => k[0]).ToArray(), pd.Select(k => k[1]).ToArray())
            : null).ToArray();
        _deviceEffectiveness = _devices.Select(d => d.Def.Effectiveness).ToArray();
        _deviceLag = _devices.Select(d => d.Def.TimeConstant ?? (d.Def.Kind == "spoiler" ? DefaultSpoilerTimeConstant : 0)).ToArray();
        _fowlerSchedules = _devices.Select(d => d.Def.FowlerSchedule is { Count: >= 2 } fs
            ? new LookupTable1D(fs.Select(k => k[0]).ToArray(), fs.Select(k => k[1]).ToArray())
            : null).ToArray();
        _deflectionSchedules = _devices.Select(d => d.Def.DeflectionSchedule is { Count: >= 2 } ds
            ? new LookupTable1D(ds.Select(k => k[0]).ToArray(), ds.Select(k => k[1]).ToArray())
            : null).ToArray();
        _clMaxRatioSchedules = _devices.Select(d => d.Def.ClMaxRatioSchedule is { Count: >= 2 } cs
            ? new LookupTable1D(cs.Select(k => k[0]).ToArray(), cs.Select(k => k[1]).ToArray())
            : null).ToArray();
        AssignDevices();
        _outLift = bus.Register($"aero.{Name}.lift_n", "N", 0, Name);
        _outCl = bus.Register($"aero.{Name}.cl", "", 0, Name);
        _outStall = bus.Register($"aero.{Name}.stalled", "ratio", 0, Name, "Fraction of strips with separated flow");
        _outSeparation = bus.Register($"aero.{Name}.separation", "ratio", 0, Name, "Area-weighted flow separation (0 attached, 1 separated)");
        _outBuffet = bus.Register($"aero.{Name}.buffet", "ratio", 0, Name, "Buffet intensity from separated flow (cueing, sound, shaker)");
        _outLiftG = bus.Register($"aero.{Name}.lift_g", "g", 0, Name, "Lift as a load factor");
        if (_def.Mirror)
        {
            _outLiftLeft = bus.Register($"aero.{Name}.L.lift_n", "N", 0, Name);
            _outLiftRight = bus.Register($"aero.{Name}.R.lift_n", "N", 0, Name);
        }
    }

    private void ReadDeviceTargets(int i, out double left, out double right)
    {
        var (d, l, r) = _devices[i];
        if (d.Kind == "slat" && _deflectionSchedules[i] is { } deployment)
        {
            right = deployment.Evaluate(_bus[r]);
            left = l.IsValid ? deployment.Evaluate(_bus[l]) : right;
            return;
        }
        double scale = d.Kind == "slat" ? d.Scale / 100.0 : d.Scale * MathUtil.DegToRad;
        right = _bus[r] * scale;
        left = l.IsValid ? _bus[l] * scale : right;
    }

    /// <summary>The device's position on the bus (its published unit: flap or slat degrees, lever units), both sides.</summary>
    private void ReadDevicePositions(int i, out double left, out double right)
    {
        var (_, l, r) = _devices[i];
        right = _bus[r];
        left = l.IsValid ? _bus[l] : right;
    }

    public override void PreStep(StepContext env, in RigidBodyState state)
    {
        double dt = env.Dt;
        for (int i = 0; i < _devices.Count; i++)
        {
            ReadDeviceTargets(i, out double left, out double right);
            _deviceRight[i] = MathUtil.FirstOrderLag(_deviceRight[i], right, _deviceLag[i], dt);
            _deviceLeft[i] = MathUtil.FirstOrderLag(_deviceLeft[i], left, _deviceLag[i], dt);
            if (_profileDrag[i] is not null)
            {
                ReadDevicePositions(i, out double positionLeft, out double positionRight);
                _positionRight[i] = MathUtil.FirstOrderLag(_positionRight[i], positionRight, _deviceLag[i], dt);
                _positionLeft[i] = MathUtil.FirstOrderLag(_positionLeft[i], positionLeft, _deviceLag[i], dt);
            }
        }

        // Ground effect (Wieselsberger/McCormick): reduces induced drag and raises the lift slope.
        double h = HeightOfCentroid(env, state);
        double phi = 1.0;
        if (_def.Orientation == "horizontal" && h > 0 && h < 3 * _spanTotal)
        {
            double x = 16 * h / _spanTotal;
            phi = x * x / (1 + x * x);
        }
        double arEffective = Math.Min(_aspectRatio / Math.Max(phi, 0.25), 4 * _aspectRatio);
        _finiteSlope = AirfoilModel.SweptWingSlope(_def.Airfoil.LiftSlope, arEffective, _tanSqHalfChordSweep) / _sweepSlopeFactor;
        _inducedFactor = phi / (Math.PI * _def.OswaldEfficiency * _aspectRatio);

        // Downwash with transport lag (the source of the classic Cmα̇ damping); near the ground the image
        // of the wing's vortex system induces upwash at the tail (nose-down ground-effect pitching moment).
        if (_downwashSource is not null)
        {
            var dw = _def.Downwash!;
            double speed = Math.Max(env.TrueAirspeed, 1.0);
            double distance = Math.Abs(_downwashSource.Centroid.X - _centroid.X);
            double wakeAr = dw.AspectRatio ?? _downwashSource.GeometricAspectRatio;
            double ground = GroundDownwashRatio(env, state, _downwashSource, distance);
            _epsilonTarget = dw.Factor * 2 * _downwashSource.LiftCoefficient / (Math.PI * wakeAr) * ground;
            _downwashLag = distance / speed;
            _epsilon = MathUtil.FirstOrderLag(_epsilon, _epsilonTarget, _downwashLag, dt);
        }

        // Separation state (Goman–Khrabrov): τ₁·ḟ + f = f₀(α − τ₂·α̇), with the stall angle lowered by the
        // reattachment hysteresis while the strip is separated.
        if (_alphaRecorded)
        {
            var foil = _def.Airfoil;
            double v = Math.Max(env.TrueAirspeed, 5.0);
            double hyst = foil.ReattachmentHysteresis * MathUtil.DegToRad;
            double width = foil.StallWidth * MathUtil.DegToRad;
            for (int s = 0; s < _sep.Length; s++)
            {
                double transit = _streamChord[s] / v;
                double alphaDot = _alphaPrevValid && dt > 0 ? Math.Clamp((_alphaRec[s] - _alphaPrev[s]) / dt, -3, 3) : 0; // dt = 0: trim/derivative probes
                double alphaEff = _alphaRec[s] - foil.SeparationDelay * transit * alphaDot;
                double target = AirfoilModel.StaticSeparation(alphaEff, _alphaStall[s] - hyst * _sep[s], _alphaStallNeg[s] + hyst * _sep[s], width);
                _sepTarget[s] = target;
                _sep[s] = MathUtil.FirstOrderLag(_sep[s], target, Math.Clamp(foil.SeparationLag * transit, Math.Min(dt, 3.0), 3.0), dt);
                _alphaPrev[s] = _alphaRec[s];
            }
            _alphaPrevValid = true;
        }
    }

    public override void AddLoads(in LoadContext ctx, ref Wrench loads, bool isFirstStage)
    {
        var air = ctx.Step.Air;
        double rho = air.Density;
        double invSound = 1.0 / air.SpeedOfSound;
        double freeSpeed = ctx.AirVelocityBody.Length;
        double qFree = 0.5 * rho * freeSpeed * freeSpeed;
        double mach = freeSpeed * invSound;
        double clMaxFactor = _clMaxMach?.Evaluate(mach) ?? 1.0;
        double eta = _def.DynamicPressureRatio;
        if (_def.ElasticEffectiveness is { } elastic && elastic.Ratio < 1)
            eta /= 1 + (1 / elastic.Ratio - 1) * qFree / elastic.DynamicPressure;
        for (int d = 0; d < _devices.Count; d++)
        {
            var def = _devices[d].Def;
            _deviceEffectiveness[d] = def.ElasticEffectiveness is { Ratio: < 1 } de
                ? def.Effectiveness / (1 + (1 / de.Ratio - 1) * qFree / de.DynamicPressure)
                : def.Effectiveness;
        }

        // Pass 1: section coefficients of every strip.
        for (int i = 0; i < _pos.Length; i++)
        {
            var r = ctx.FromCg(_pos[i]);
            var v = ctx.AirVelocityBody + Vec3d.Cross(ctx.AngularRateBody, r);
            if (_epsilon != 0)
                v += _up[i] * (freeSpeed * _epsilon);
            if (_def.Body is { } body)
                v -= BodySidewash(body, _pos[i], v.Y);
            // Slipstream: the strip moves faster relative to the air of a propeller wake (and against its swirl).
            for (int k = 0; k < _slipstream.Length; k++)
                v += _slipstream[k].SlipstreamVelocity(_pos[i], 0.5 * _area[i] / _chordLength[i]);

            var span = _span[i];
            var vp = v - span * Vec3d.Dot(v, span);
            double vp2 = vp.LengthSquared;
            _sR[i] = r;
            _sVp[i] = vp;
            _sValid[i] = vp2 >= 1e-4;
            if (!_sValid[i])
                continue;

            var dev = DevicesFor(i);
            double incidence = _incidence[i] + (_incDevice[i] >= 0 ? DeviceValue(_incDevice[i], i) : 0);
            double alpha = Math.Atan2(-Vec3d.Dot(vp, _up[i]), Vec3d.Dot(vp, _chord[i])) + incidence;

            var c = AirfoilModel.Evaluate(_def.Airfoil, alpha, mach, _finiteSlope, _liftDist[i], _sweepCos[i], _inducedFactor,
                clMaxFactor, _sep[i], dev);
            _sCl[i] = c.Cl;
            _sCd[i] = c.Cd;
            _sCm[i] = c.Cm;
            _sStalled[i] = c.Stalled;
            _sQa[i] = 0.5 * rho * vp2 * _area[i] * eta;

            if (isFirstStage)
            {
                _alphaRec[i] = alpha;
                _alphaStall[i] = c.AlphaStall;
                _alphaStallNeg[i] = c.AlphaStallNegative;
            }
        }
        if (isFirstStage)
            _alphaRecorded = true;

        // Pass 2: lifting-line reduction of the antisymmetric part of the loading (mode n = 2 of an
        // elliptic wing: a₂/a₁ = (1 + a₀/πA)/(1 + 2a₀/πA), Prandtl lifting-line theory).
        if (_def.Mirror && _def.AntisymmetricCorrection)
        {
            double k = _def.Airfoil.LiftSlope / (Math.PI * _aspectRatio);
            double keep = (1 + k) / (1 + 2 * k);
            for (int i = 0; i < _half; i++)
            {
                int m = i + _half;
                if (!_sValid[i] || !_sValid[m])
                    continue;
                // Antisymmetric part of the section loading (per unit free-stream pressure).
                double li = _sCl[i] * _sQa[i], lm = _sCl[m] * _sQa[m];
                double anti = 0.5 * (li - lm) * (1 - keep);
                _sCl[i] -= anti / _sQa[i];
                _sCl[m] += anti / _sQa[m];
            }
        }

        double liftL = 0, liftR = 0, normalSum = 0, sepSum = 0, areaSum = 0;
        int stalled = 0;
        var force = Vec3d.Zero;
        var moment = Vec3d.Zero;
        for (int i = 0; i < _pos.Length; i++)
        {
            if (!_sValid[i])
                continue;
            var vp = _sVp[i];
            double vpLen = vp.Length;
            var span = _span[i];
            double qa = _sQa[i];
            var liftDir = Vec3d.Cross(span, vp) / vpLen;
            var dragDir = vp * (-1.0 / vpLen);
            var f = liftDir * (qa * _sCl[i]) + dragDir * (qa * _sCd[i]);

            force += f;
            moment += Vec3d.Cross(_sR[i], f) + span * (qa * _chordLength[i] * _sCm[i]);

            if (isFirstStage)
            {
                double normal = Vec3d.Dot(f, _up[i]);
                _stripNormalForce[i] = normal;
                normalSum += normal;
                if (_left[i]) liftL += normal; else liftR += normal;
                if (_sStalled[i]) stalled++;
                sepSum += _sep[i] * _area[i];
                areaSum += _area[i];
            }
        }

        loads.Force += force;
        loads.Moment += moment;

        if (isFirstStage)
        {
            _lift = normalSum;
            _liftLeft = liftL;
            _liftRight = liftR;
            _cl = qFree > 1.0 ? normalSum / (qFree * _areaTotal * eta) : 0;
            _stalledFraction = _pos.Length > 0 ? stalled / (double)_pos.Length : 0;
            _separationMean = areaSum > 0 ? sepSum / areaSum : 0;
            _qFree = qFree;
        }
    }

    /// <summary>
    /// Buffet intensity, 0..1 (1 = heavy buffet), felt by the crew: the separated flow's unsteady normal force is
    /// ∝ q·S (Mabey, "Beyond the buffet boundary", Aeronautical Journal 77, 1973, and "Some aspects of aircraft dynamic
    /// loads due to flow separation", Prog. Aerospace Sci. 26, 1989: Δn_rms = C_B·q·S/W with the buffet coefficient C_B of
    /// the separated flow), so the airframe's acceleration scales with q·S/W, not with the
    /// separated area alone. <paramref name="separation"/>: the separated share of the surface (felt from 2 %, full from
    /// ≈ 22 %); <paramref name="loadRatio"/>: q·S/W. Normalised so that a 1 g stall at C_L ≈ 1.5 (q·S/W = 1/1.5, a jet
    /// transport's clean stall) is heavy buffet [est]; flapped stalls, at higher C_L and lower q·S/W, buffet less, a
    /// high-speed pull (n &gt; 1) more. Below ≈ 2 % of heavy buffet (the threshold of perception [est]) it is 0: a parked
    /// aircraft in a tailwind (α ≈ 180°, fully "separated" at q ≈ 10 Pa) does not buffet.
    /// </summary>
    public static double BuffetIntensity(double separation, double loadRatio)
    {
        const double clReference = 1.5, perception = 0.02;
        double raw = MathUtil.Clamp01((separation - 0.02) / 0.2) * MathUtil.Clamp01(clReference * Math.Max(loadRatio, 0));
        return MathUtil.Clamp01((raw - perception) / (1 - perception));
    }

    public override void PostStep(StepContext env, in RigidBodyState state)
    {
        _bus[_outLift] = _lift;
        _bus[_outCl] = _cl;
        _bus[_outStall] = _stalledFraction;
        _bus[_outSeparation] = _separationMean;
        _bus[_outBuffet] = BuffetIntensity(_separationMean, _qFree * _areaTotal / (env.Mass * Core.Units.Units.StandardGravity));
        _bus[_outLiftG] = _lift / (env.Mass * Core.Units.Units.StandardGravity);
        if (_def.Mirror)
        {
            _bus[_outLiftLeft] = _liftLeft;
            _bus[_outLiftRight] = _liftRight;
        }
    }

    private double DeviceValue(int device, int strip) => _left[strip] ? _deviceLeft[device] : _deviceRight[device];

    private double DevicePosition(int device, int strip) => _left[strip] ? _positionLeft[device] : _positionRight[device];

    private DeviceState DevicesFor(int i)
    {
        var s = new DeviceState { FlapChordFraction = 0.25, FlapEffectiveness = 1, SpoilerEffectiveness = 1, FlapClMaxRatio = 0.6 };
        if (_teDevice[i] >= 0)
        {
            var d = _devices[_teDevice[i]].Def;
            double delta = DeviceValue(_teDevice[i], i);
            s.Flap = _deflectionSchedules[_teDevice[i]] is { } deflection
                ? deflection.Evaluate(delta * MathUtil.RadToDeg) * MathUtil.DegToRad
                : delta;
            s.FlapChordFraction = d.ChordFraction;
            s.FlapClMaxRatio = _clMaxRatioSchedules[_teDevice[i]] is { } ratio ? ratio.Evaluate(delta * MathUtil.RadToDeg) : d.ClMaxRatio;
            if (_profileDrag[_teDevice[i]] is { } drag)
            {
                s.HasFlapProfileDrag = true;
                s.FlapProfileDrag = drag.Evaluate(DevicePosition(_teDevice[i], i));
            }
            // A trailing-edge control works through its hinge line: ΔCL ∝ τ·δ·cosΛ_HL (DATCOM 6.1.4.1), while
            // the strip applies its quarter-chord sweep; correct by the ratio.
            s.FlapEffectiveness = _deviceEffectiveness[_teDevice[i]] * _hingeRatio[i];
            s.PlainFlap = d.Kind == "plain";
            if (d.FowlerExtension > 0)
            {
                double fraction = _fowlerSchedules[_teDevice[i]] is { } table
                    ? table.Evaluate(delta * MathUtil.RadToDeg)
                    : Math.Clamp(delta / (d.MaxDeflection * MathUtil.DegToRad), 0, 1);
                s.FowlerExtension = d.FowlerExtension * fraction;
            }
        }
        if (_spoiler[i] >= 0)
        {
            s.Spoiler = DeviceValue(_spoiler[i], i);
            s.SpoilerEffectiveness = _deviceEffectiveness[_spoiler[i]];
        }
        if (_leDevice[i] >= 0)
        {
            s.LeadingEdge = Math.Clamp(DeviceValue(_leDevice[i], i), 0, 1);
            s.LeadingEdgeClMax = _devices[_leDevice[i]].Def.ClMax;
            if (_profileDrag[_leDevice[i]] is { } drag)
                s.LeadingEdgeProfileDrag = drag.Evaluate(DevicePosition(_leDevice[i], i));
        }
        return s;
    }

    /// <summary>
    /// Perturbation air velocity (body y/z) at <paramref name="p"/> from the sideslip cross-flow around a
    /// circular fuselage: a 2D doublet, (u − iv) = −Ū·R²/ζ² with ζ the position relative to the body axis.
    /// Only the lateral cross-flow is used — the α up-wash is already part of the gross-wing lift slope.
    /// </summary>
    private static Vec3d BodySidewash(BodyCrossflowDefinition body, Vec3d p, double bodyVelocityY)
    {
        double y = p.Y, z = p.Z - body.AxisZ;
        double r2 = y * y + z * z;
        double rr = body.Radius * body.Radius;
        if (r2 < rr * 1.0201)
            return Vec3d.Zero; // inside the fuselage: the carry-through structure sees no cross-flow
        double uy = -bodyVelocityY; // air relative to the body
        // 1/ζ² = conj(ζ²)/|ζ²|², ζ² = (y² − z²) + i·2yz.
        double re = y * y - z * z, im = 2 * y * z, mag = re * re + im * im;
        double pr = -uy * rr * re / mag, pi = uy * rr * im / mag; // p = −U·R²/ζ²
        return new Vec3d(0, pr, -pi);
    }

    private double HeightOfCentroid(StepContext env, in RigidBodyState state) => HeightOf(_centroid, env, state);

    private static double HeightOf(Vec3d datumPoint, StepContext env, in RigidBodyState state)
    {
        var offsetEcef = state.BodyToEcef.Rotate(datumPoint - env.Cg);
        var offsetNed = env.NedToEcef.InverseRotate(offsetEcef);
        return env.HeightAboveGround - offsetNed.Z;
    }

    /// <summary>
    /// Ratio of the downwash at this surface with the ground present to the free-air value. The source
    /// wing is a horseshoe vortex of semi-span πb/8 (elliptic loading); the ground is modelled by its
    /// mirror image with opposite circulation, whose upwash at the tail cancels part of the downwash
    /// (doc 01 §2.3.9; ESDU 72023 uses the same image construction).
    /// </summary>
    private double GroundDownwashRatio(StepContext env, in RigidBodyState state, AeroSurfaceComponent source, double distance)
    {
        double hw = HeightOf(source.Centroid, env, state);
        double ht = HeightOf(_centroid, env, state);
        if (hw <= 0 || hw > 3 * source.Span)
            return 1.0;
        double s = Math.PI * source.Span / 8;
        var tail = new Vec3d(distance, 0, ht - hw); // x aft, z up, origin at the bound vortex
        double free = HorseshoeUpwash(tail, s, 0);
        double withImage = free - (_def.Downwash?.GroundImageFactor ?? 1.0) * HorseshoeUpwash(tail, s, -2 * hw);
        return Math.Abs(free) > 1e-9 ? Math.Clamp(withImage / free, 0, 1) : 1.0;
    }

    /// <summary>Vertical (z-up) velocity per unit circulation induced at <paramref name="p"/> by a horseshoe vortex in the plane z = <paramref name="z0"/>.</summary>
    private static double HorseshoeUpwash(Vec3d p, double s, double z0)
    {
        const double far = 5000;
        var a = new Vec3d(far, -s, z0);
        var b = new Vec3d(0, -s, z0);
        var c = new Vec3d(0, s, z0);
        var d = new Vec3d(far, s, z0);
        return (Segment(p, a, b) + Segment(p, b, c) + Segment(p, c, d)).Z;
    }

    /// <summary>Biot–Savart velocity of a straight vortex segment a→b of unit circulation at p.</summary>
    private static Vec3d Segment(Vec3d p, Vec3d a, Vec3d b)
    {
        var r1 = p - a;
        var r2 = p - b;
        var cross = Vec3d.Cross(r1, r2);
        double c2 = cross.LengthSquared;
        if (c2 < 1e-12)
            return Vec3d.Zero;
        var r0 = b - a;
        double k = Vec3d.Dot(r0, r1 / r1.Length - r2 / r2.Length) / (4 * Math.PI * c2);
        return cross * k;
    }

    // ------------------------------------------------------------------------------------------
    // Geometry
    // ------------------------------------------------------------------------------------------
    private void BuildStrips()
    {
        var sections = _def.Sections;
        if (sections.Count < 2)
            throw new Packages.PackageException($"aero.surface '{Name}': needs at least two sections.");
        bool vertical = _def.Orientation == "vertical";

        var pos = new List<Vec3d>();
        var chord = new List<Vec3d>();
        var up = new List<Vec3d>();
        var area = new List<double>();
        var chordLen = new List<double>();
        var sweepCos = new List<double>();
        var hingeRatio = new List<double>();
        var inc = new List<double>();
        var spanCoord = new List<double>();
        double tanSqWeighted = 0, panelAreaSum = 0;

        for (int k = 0; k + 1 < sections.Count; k++)
        {
            var a = sections[k];
            var b = sections[k + 1];
            var leA = Vec(a.Le);
            var leB = Vec(b.Le);
            var qcA = leA - new Vec3d(a.Chord * 0.25, 0, 0);
            var qcB = leB - new Vec3d(b.Chord * 0.25, 0, 0);
            double panelSpan = (qcB - qcA).Length;
            int n = Math.Max(1, (int)Math.Ceiling(panelSpan / _def.StripLength));
            var spanOut = (qcB - qcA).Normalized();
            double cosSweep = Math.Sqrt(Math.Max(1e-6, 1 - spanOut.X * spanOut.X));
            // Typical control hinge line at ~72 % chord.
            var hlA = leA - new Vec3d(a.Chord * 0.72, 0, 0);
            var hlB = leB - new Vec3d(b.Chord * 0.72, 0, 0);
            var hlDir = (hlB - hlA).Normalized();
            double cosHinge = Math.Sqrt(Math.Max(1e-6, 1 - hlDir.X * hlDir.X));

            // Half-chord sweep for the DATCOM lift slope, measured in the surface plane.
            var hcA = leA - new Vec3d(a.Chord * 0.5, 0, 0);
            var hcB = leB - new Vec3d(b.Chord * 0.5, 0, 0);
            var hc = hcB - hcA;
            double lateral = Math.Sqrt(hc.Y * hc.Y + hc.Z * hc.Z);
            double panelArea = 0.5 * (a.Chord + b.Chord) * lateral;
            if (lateral > 1e-6)
            {
                double tanHalf = hc.X / lateral;
                tanSqWeighted += tanHalf * tanHalf * panelArea;
                panelAreaSum += panelArea;
            }

            for (int j = 0; j < n; j++)
            {
                double t0 = j / (double)n, t1 = (j + 1) / (double)n, tm = 0.5 * (t0 + t1);
                var p0 = Vec3d.Lerp(qcA, qcB, t0);
                var p1 = Vec3d.Lerp(qcA, qcB, t1);
                double c = MathUtil.Lerp(a.Chord, b.Chord, tm);
                var chordN = (Vec3d.UnitX - spanOut * Vec3d.Dot(Vec3d.UnitX, spanOut)).Normalized();
                var normal = Vec3d.Cross(spanOut, chordN).Normalized(); // right side: points up (−Z); fin: −Y
                pos.Add(Vec3d.Lerp(p0, p1, 0.5));
                chord.Add(chordN);
                up.Add(normal);
                // Simple sweep theory works in the plane normal to the span axis: the strip's chord there
                // is c·cosΛ, so its area is c·cosΛ·length (the true surface area, not c·length).
                area.Add(c * cosSweep * (p1 - p0).Length);
                chordLen.Add(c);
                sweepCos.Add(cosSweep);
                hingeRatio.Add(cosHinge / cosSweep);
                inc.Add(MathUtil.Lerp(a.Incidence, b.Incidence, tm) * MathUtil.DegToRad);
                var mid = Vec3d.Lerp(p0, p1, 0.5);
                spanCoord.Add(vertical ? -mid.Z : Math.Abs(mid.Y));
            }
        }
        _tanSqHalfChordSweep = panelAreaSum > 0 ? tanSqWeighted / panelAreaSum : 0;

        int half = pos.Count;
        _half = _def.Mirror ? half : 0;
        _areaTotal = area.Sum() * (_def.Mirror ? 2 : 1);
        var rootQc = Vec(sections[0].Le) - new Vec3d(sections[0].Chord * 0.25, 0, 0);
        var tipQc = Vec(sections[^1].Le) - new Vec3d(sections[^1].Chord * 0.25, 0, 0);
        double semiSpan = vertical ? Math.Abs(tipQc.Z - rootQc.Z) : Math.Abs(tipQc.Y - rootQc.Y);
        // Mirrored surfaces span both sides; a single fin acts like half a wing reflected in the fuselage.
        _spanTotal = _def.Mirror ? 2 * (Math.Abs(tipQc.Y)) : 2 * semiSpan;
        _geometricAspectRatio = _spanTotal * _spanTotal / (_def.Mirror ? _areaTotal : 2 * _areaTotal);
        _aspectRatio = _def.AspectRatio ?? _geometricAspectRatio;

        // Schrenk lift distribution: average of planform and elliptic chord, normalised to unit mean.
        var dist = new double[half];
        double halfArea = area.Sum();
        double rootCoord = spanCoord.Min(), tipCoord = spanCoord.Max() + 1e-6;
        double ellipticRootChord = 4 * halfArea / (Math.PI * Math.Max(tipCoord - rootCoord, 1e-3));
        double weighted = 0, plain = 0;
        for (int i = 0; i < half; i++)
        {
            double eta = Math.Clamp((spanCoord[i] - rootCoord) / (tipCoord - rootCoord), 0, 0.999);
            double schrenk = 0.5 * (chordLen[i] + ellipticRootChord * Math.Sqrt(1 - eta * eta));
            dist[i] = schrenk / chordLen[i];
            weighted += dist[i] * area[i];
            plain += area[i];
        }
        for (int i = 0; i < half; i++)
            dist[i] *= plain / weighted;

        if (_def.BodyHalfWidth is { } halfWidth && !vertical)
            ApplyBodyCarryOver(halfWidth, tipCoord, area, sweepCos, spanCoord, dist);

        // Each strip's lift slope is effectively a·cosΛ (simple sweep theory); normalise so the surface as
        // a whole matches the DATCOM swept-wing slope.
        double cosWeighted = 0, distWeighted = 0;
        for (int i = 0; i < half; i++)
        {
            cosWeighted += area[i] * dist[i] * sweepCos[i];
            distWeighted += area[i] * dist[i];
        }
        _sweepSlopeFactor = cosWeighted / distWeighted;
        _finiteSlope = AirfoilModel.SweptWingSlope(_def.Airfoil.LiftSlope, _aspectRatio, _tanSqHalfChordSweep) / _sweepSlopeFactor;

        int count = _def.Mirror ? 2 * half : half;
        _pos = new Vec3d[count];
        _chord = new Vec3d[count];
        _up = new Vec3d[count];
        _span = new Vec3d[count];
        _area = new double[count];
        _chordLength = new double[count];
        _streamChord = new double[count];
        _incidence = new double[count];
        _sweepCos = new double[count];
        _hingeRatio = new double[count];
        _liftDist = new double[count];
        _spanCoord = new double[count];
        _left = new bool[count];
        _stripNormalForce = new double[count];
        _sep = new double[count];
        _sepTarget = new double[count];
        _alphaRec = new double[count];
        _alphaPrev = new double[count];
        _alphaStall = new double[count];
        _alphaStallNeg = new double[count];
        _sCl = new double[count];
        _sCd = new double[count];
        _sCm = new double[count];
        _sQa = new double[count];
        _sValid = new bool[count];
        _sStalled = new bool[count];
        _sR = new Vec3d[count];
        _sVp = new Vec3d[count];
        for (int s = 0; s < count; s++)
        {
            int i = s % half;
            bool left = s >= half;
            static Vec3d Mirror(Vec3d v) => new(v.X, -v.Y, v.Z);
            _pos[s] = left ? Mirror(pos[i]) : pos[i];
            _chord[s] = left ? Mirror(chord[i]) : chord[i];
            _up[s] = left ? Mirror(up[i]) : up[i];
            _span[s] = Vec3d.Cross(_chord[s], _up[s]);
            _area[s] = area[i];
            _chordLength[s] = chordLen[i] * sweepCos[i];
            _streamChord[s] = chordLen[i];
            _incidence[s] = inc[i];
            _sweepCos[s] = sweepCos[i];
            _hingeRatio[s] = hingeRatio[i];
            _liftDist[s] = dist[i];
            _spanCoord[s] = spanCoord[i];
            _left[s] = left;
        }

        var centroid = Vec3d.Zero;
        double total = 0;
        for (int s = 0; s < count; s++)
        {
            centroid += _pos[s] * _area[s];
            total += _area[s];
        }
        _centroid = centroid / total;
    }

    /// <summary>
    /// Rescales the Schrenk loading so the covered strips carry K_B(W)/(K_W(B) + K_B(W)) of the
    /// α-lift, keeping the total unchanged.
    /// </summary>
    private static void ApplyBodyCarryOver(double halfWidth, double semiSpan, List<double> area, List<double> sweepCos,
        List<double> spanCoord, double[] dist)
    {
        double t = Math.Clamp(halfWidth / Math.Max(semiSpan, 1e-3), 0.0, 0.8);
        double kwb = WingInPresenceOfBody(t);
        double kbw = (1 + t) * (1 + t) - kwb; // slender-body total (1 + d/b)²
        double coveredShare = kbw / (kwb + kbw);
        double covered = 0, exposed = 0;
        for (int i = 0; i < dist.Length; i++)
        {
            double w = area[i] * dist[i] * sweepCos[i];
            if (spanCoord[i] < halfWidth) covered += w; else exposed += w;
        }
        if (covered <= 0 || exposed <= 0)
            return;
        double total = covered + exposed;
        double coveredScale = coveredShare * total / covered;
        double exposedScale = (1 - coveredShare) * total / exposed;
        for (int i = 0; i < dist.Length; i++)
            dist[i] *= spanCoord[i] < halfWidth ? coveredScale : exposedScale;
    }

    /// <summary>K_W(B) of slender-body theory for body radius / wing semi-span τ (NACA TR-1307).</summary>
    private static double WingInPresenceOfBody(double t)
    {
        if (t < 1e-6)
            return 1.0;
        double inv = 1 / t - t;
        double num = (1 + t * t * t * t) * (0.5 * Math.Atan(0.5 * inv) + Math.PI / 4) - t * t * (inv + 2 * Math.Atan(t));
        return 2 / Math.PI * num / ((1 - t) * (1 - t));
    }

    private void AssignDevices()
    {
        int n = _pos.Length;
        _teDevice = Enumerable.Repeat(-1, n).ToArray();
        _spoiler = Enumerable.Repeat(-1, n).ToArray();
        _leDevice = Enumerable.Repeat(-1, n).ToArray();
        _incDevice = Enumerable.Repeat(-1, n).ToArray();
        for (int d = 0; d < _devices.Count; d++)
        {
            var def = _devices[d].Def;
            for (int s = 0; s < n; s++)
            {
                if (_spanCoord[s] < def.From || _spanCoord[s] > def.To)
                    continue;
                switch (def.Kind)
                {
                    case "flap" or "plain": _teDevice[s] = d; break;
                    case "spoiler": _spoiler[s] = d; break;
                    case "slat": _leDevice[s] = d; break;
                    case "incidence": _incDevice[s] = d; break;
                    default: throw new Packages.PackageException($"aero.surface '{Name}': unknown device kind '{def.Kind}'.");
                }
            }
        }
    }
}
