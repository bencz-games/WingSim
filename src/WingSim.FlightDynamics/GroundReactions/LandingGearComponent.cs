using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;
using WingSim.FlightDynamics.Executive;
using WingSim.Physics.Contact;
using WingSim.Physics.RigidBody;
using WingSim.Sdk.Variables;

namespace WingSim.FlightDynamics.GroundReactions;

/// <summary>One wheel of a leg: lateral offset (body Y, m) of its centre plane from the leg contact datum.</summary>
public sealed class WheelDefinition
{
    public double Y { get; set; }
}

/// <summary><c>gear.strut</c>: one landing gear leg (oleo strut, unsprung mass, tyres, brakes, steering).</summary>
public sealed class LandingGearDefinition
{
    public string Type { get; set; } = "";
    public string Name { get; set; } = "";

    /// <summary>Prefix of the published variables, e.g. "gear.main.L".</summary>
    public string Variables { get; set; } = "";

    /// <summary>Bottom of the unloaded tyre with the strut fully extended (datum), body axes from the model datum.</summary>
    public double[] Contact { get; set; } = [0, 0, 0];

    /// <summary>Strut stroke, m.</summary>
    public double Stroke { get; set; } = 0.35;

    /// <summary>Effective gas column length of the air spring, m (must exceed the stroke).</summary>
    public double GasLength { get; set; } = 0.45;

    /// <summary>Air spring force when fully extended (pre-load), N.</summary>
    public double ExtendedForce { get; set; }

    public double PolytropicExponent { get; set; } = 1.1;

    /// <summary>Orifice damping, N·s²/m² (force = c·v·|v|), compression and rebound.</summary>
    public double DampingCompression { get; set; }
    public double DampingRebound { get; set; }

    /// <summary>
    /// Linear damping, N·s/m (seal friction, metering pin bleed). Without it the quadratic orifice has no
    /// damping near rest and a parked aircraft keeps bouncing on its struts.
    /// </summary>
    public double DampingLinear { get; set; }

    /// <summary>
    /// Metering pin: multiplier of the compression orifice coefficient against the stroke fraction, [s/stroke, factor]
    /// pairs (absent = constant orifice). A tapered pin closes the orifice as the strut compresses, so the damping force
    /// stays high deep in the stroke where the closing speed has dropped: the load–stroke curve flattens and the strut
    /// absorbs more energy within its limit load instead of running onto the stop (Currey, <i>Aircraft Landing Gear
    /// Design</i>, ch. 5).
    /// </summary>
    public double[][]? MeteringPin { get; set; }

    /// <summary>End-of-stroke (bottoming) stiffness, N/m, and damping, N·s/m.</summary>
    public double BottomingStiffness { get; set; } = 5e7;
    public double BottomingDamping { get; set; } = 2e6;

    /// <summary>
    /// Strut compression drawn in the 3D model, m. The published <c>compression_m</c> (oleo slide) is relative
    /// to it. Tyre deflection is published separately: a rigid, round tyre mesh cut by the ground plane by
    /// that deflection reads as the flattened contact patch of a loaded tyre.
    /// </summary>
    public double ModelCompression { get; set; }

    /// <summary>Unsprung mass (wheels, tyres, brakes, axle, inner cylinder), kg. Carried in the aircraft mass.</summary>
    public double UnsprungMass { get; set; } = 400;

    /// <summary>Wheels on this leg; empty = one wheel on the datum.</summary>
    public List<WheelDefinition> Wheels { get; set; } = [];

    public TyreDefinition Tyre { get; set; } = new();

    /// <summary>Brake of each wheel; null for unbraked legs (nose gear).</summary>
    public BrakeDefinition? Brake { get; set; }

    /// <summary>Anti-skid of each braked wheel; null = none (wheels can lock).</summary>
    public AntiSkidDefinition? AntiSkid { get; set; }

    /// <summary>Pilot pedal brake (0..1), parking brake (bool), autobrake pressure command (0..1), anti-skid operative (bool).</summary>
    public string? BrakeVar { get; set; }
    public string? ParkingBrakeVar { get; set; }
    public string? AutoBrakeVar { get; set; }
    public string AntiSkidVar { get; set; } = "systems.antiskid";

    /// <summary>Steering: tiller (±TillerAngle) and pedals (±PedalAngle), degrees.</summary>
    public string? TillerVar { get; set; }
    public string? PedalVar { get; set; }
    public double TillerAngle { get; set; }
    public double PedalAngle { get; set; }
    public double SteeringRate { get; set; } = 25;

    /// <summary>
    /// Optional authority schedules against ground speed: [speed m/s, fraction of the angle] pairs. Aircraft
    /// with electronic steering (e.g. Airbus) reduce tiller authority with speed; mechanically linked
    /// systems (737) leave them out (full authority, the tyre saturates instead).
    /// </summary>
    public double[][]? TillerSchedule { get; set; }
    public double[][]? PedalSchedule { get; set; }

    /// <summary>Gear extension variable (0 up .. 1 down); contact only when down and locked.</summary>
    public string PositionVar { get; set; } = "gear.position";

    /// <summary>Equivalent flat-plate drag area when extended, m².</summary>
    public double DragArea { get; set; }

    /// <summary>Torque that stops the wheels when the gear retracts (brakes on the mains, snubbers on the nose), N·m.</summary>
    public double RetractionTorque { get; set; } = 2000;

    /// <summary>
    /// Design limit vertical ground load of the leg, N (the load of the 10 ft/s limit landing, 14 CFR 25.473).
    /// The leg collapses above <see cref="UltimateFactor"/> × limit (25.303 factor of safety). 0 = never.
    /// </summary>
    public double LimitLoad { get; set; }
    public double UltimateFactor { get; set; } = 1.5;

    /// <summary>Ultimate side (lateral ground) load, N: a hard crabbed touchdown breaks the leg sideways. 0 = never.</summary>
    public double SideUltimateLoad { get; set; }
}

/// <summary>
/// Oleo-pneumatic landing gear leg with an unsprung mass and pneumatic tyres in series, wheel spin
/// dynamics, carbon brakes with anti-skid, and nose-wheel steering.
/// <para><b>Vertical.</b> The air spring is polytropic, F = F_ext·(L/(L−s))^n (soft near extension, very stiff
/// near the end of the stroke), the oil orifice gives quadratic damping, stronger on rebound. The unsprung
/// mass sits between the strut and the tyres (each a stiff, lightly damped spring), so on first contact the
/// tyre takes the load progressively instead of the strut damper seeing the full sink rate in one step.
/// The wheel-hop mode (~14 Hz, ω·dt ≈ 0.4 at 240 Hz) is integrated inside the component with linearised
/// implicit sub-steps.</para>
/// <para><b>Tangential.</b> Each tyre carries contact-patch deflection states (see <see cref="TyreModel"/>) and a
/// spin rate ω. The tyre-torsion × wheel-inertia mode (~40 Hz) is stiff, so (u_x, ω) are advanced with an
/// implicit 2×2 solve per sub-step, with the brake (and rolling resistance) as Coulomb friction on ω with an
/// exact stick test: a held wheel has ω = 0 exactly and the brake torque is the reaction.</para>
/// <para><b>Coupling to the rigid body.</b> All gear states are advanced once per step in <see cref="PreStep"/>
/// over the coming step, from the start-of-step kinematics, and the step-averaged ground forces are applied
/// unchanged in the four RK4 stages. Averaging over the step makes the force correspond to the mid-step
/// configuration, which with a constant-force RK4 step is a symplectic (energy-neutral) spring coupling; the
/// next step then corrects the tyre deflections for the velocity change the body actually went through. The
/// result is exact static equilibrium (a parked aircraft does not creep) and no artificial damping or growth.</para>
/// </summary>
public sealed class LandingGearComponent : FlightComponent
{
    /// <summary>Internal sub-steps per physics step (960 Hz at 240 Hz) for the wheel-hop and wheel-spin modes.</summary>
    public const int Substeps = 4;

    private const double ContactLoadThreshold = 1.0;     // N, weight-on-wheels
    private const double AirborneArmTime = 1.0;          // s in the air before the touchdown protection re-arms
    private const double MaxAirframeAcceleration = 50.0; // m/s², clamp of the estimated attachment acceleration

    private readonly LandingGearDefinition _def;
    private readonly TyreDefinition _tyre;
    private readonly BrakeModel? _brakeModel;
    private readonly LookupTable1D? _tillerSchedule, _pedalSchedule, _meteringPin;
    private readonly Vec3d _contact;
    private readonly double[] _wheelY;
    private readonly Wheel[] _wheels;
    private readonly double _hydroplaningSpeed, _tyreDamping;
    private double _carriedDamping;

    /// <summary>
    /// Tyre deflection over which the airframe-carrying share of the tyre damping builds up, m (Hunt–Crossley:
    /// hysteretic damping grows with the deflection, so first contact has no viscous spike).
    /// </summary>
    private const double CarriedDampingDeflection = 0.02;

    /// <summary>Strut stroke over which a topped-out (rigid) strut blends back to a free one, m.</summary>
    private const double TopOutBlend = 0.01;

    private VariableBus _bus = null!;
    private VarHandle _position, _brake, _parking, _autobrake, _antiSkidOn, _tiller, _pedals, _rwycc, _depth;
    private VarHandle _weatherRwycc, _weatherDepth;
    private bool _weatherResolved;
    private VarHandle _outCompression, _outLoad, _outWow, _outWheelRpm, _outSteer, _outDamage;
    private VarHandle _outStrut, _outTyre, _outStrutForce, _outWheelSpeed, _outDrag, _outSide, _outBrakePsi;
    private VarHandle _outBrakeTemp, _outWheelTemp, _outAntiSkid, _outTouchdownSink, _outTyreDamage, _outSlip, _outSurface;
    // Failures (research 14 A1 §3.3): tyres burst on this leg (count, from the first wheel), its brakes lost.
    private VarHandle _tyreBurst, _brakeLoss;

    // Strut / unsprung state.
    private double _s, _sDot;
    private double _prevNormalVelocity;
    private bool _hasPrevNormalVelocity;

    private double _steering;      // rad
    private double _gearDown;      // 0..1
    private double _brakeCommand;  // 0..1
    private bool _parkingSet, _antiSkidEnabled;
    private bool _collapsed, _thermalInitialised;
    private double _airborneTime, _groundTime;

    // A placement (reset or repair) puts the wheels on the ground by settling them: that first contact is no touchdown,
    // so it records no closing speed (the sound model would play it as a landing). Cleared by that contact, or by
    // AirborneArmTime in the air (a placement in flight: the next contact is a real one).
    private bool _placementContact = true;
    private bool _touchdownProtection;

    // Results of the step, applied in every RK stage and published in PostStep.
    private Vec3d _forceBody, _momentBody;
    private double _load, _strutForce, _meanDeflection, _sideForce, _longForce, _touchdownSink;
    private bool _wow;

    /// <summary>Everything a single tyre/wheel carries from step to step, plus its geometry for the current step.</summary>
    private struct Wheel
    {
        public double Ux, Uy, Omega;     // contact-patch deflections (m), spin rate (rad/s, + = rolling forward)
        public double VxPrev, VyPrev;    // slip velocities used to integrate the previous step
        public bool HadContact;
        public double Pressure;          // tyre inflation, 1 full .. 0 burst and flat (a fuse plug melt is the brake's state)
        public BrakeState Brake;
        public AntiSkidState AntiSkid;

        // Per-step geometry and results.
        public Vec3d R;                  // datum point from the CG, body axes
        public Vec3d NormalEcef, ForwardEcef, SideEcef;
        public double Penetration, Closing, Vx, Vy;
        public SurfaceType Surface;
        public double GroundRwycc, GroundDepthMm; // runway condition reported by the ground under this wheel
        public double Load, Fx, Fy;      // step-averaged ground forces, N
    }

    public LandingGearComponent(LandingGearDefinition def) : base(def.Name)
    {
        if (def.GasLength <= def.Stroke)
            throw new Packages.PackageException($"gear.strut '{def.Name}': gasLength must exceed stroke.");
        if (def.UnsprungMass <= 0)
            throw new Packages.PackageException($"gear.strut '{def.Name}': unsprungMass must be positive.");
        def.Tyre.Validate(def.Name);
        _def = def;
        _tyre = def.Tyre;
        _contact = Vec(def.Contact);
        _brakeModel = def.Brake is null ? null : new BrakeModel(def.Brake, def.Name);
        _tillerSchedule = Schedule(def.TillerSchedule, def.Name, "tillerSchedule");
        _pedalSchedule = Schedule(def.PedalSchedule, def.Name, "pedalSchedule");
        _meteringPin = Schedule(def.MeteringPin, def.Name, "meteringPin");
        _wheelY = def.Wheels.Count == 0 ? [0.0] : def.Wheels.Select(w => w.Y).ToArray();
        _wheels = new Wheel[_wheelY.Length];
        // Wheel-hop damping: ζ of critical for one tyre against its share of the unsprung mass (PreStep adds the
        // airframe's effective mass while the strut is topped out).
        _tyreDamping = 2 * _tyre.VerticalDampingRatio * Math.Sqrt(_tyre.VerticalStiffness * def.UnsprungMass / _wheelY.Length);
        _hydroplaningSpeed = TyreModel.HydroplaningSpeed(_tyre.PressurePsi);
        for (int i = 0; i < _wheels.Length; i++)
        {
            BrakeModel.Reset(ref _wheels[i].Brake, 288.15);
            _wheels[i].Pressure = 1;
        }
    }

    public bool Collapsed => _collapsed;

    /// <summary>The package data of the leg (read-only use: structural limits, geometry).</summary>
    public LandingGearDefinition Definition => _def;

    /// <inheritdoc/>
    public override void Reset()
    {
        _carriedDamping = 0;
        _s = _sDot = _prevNormalVelocity = 0;
        _hasPrevNormalVelocity = false;
        _steering = _gearDown = _brakeCommand = 0;
        _parkingSet = _antiSkidEnabled = false;
        _collapsed = _thermalInitialised = false;
        _airborneTime = _groundTime = 0;
        _touchdownProtection = false;
        _burstTyres = 0;
        _forceBody = _momentBody = Vec3d.Zero;
        _load = _strutForce = _meanDeflection = _sideForce = _longForce = _touchdownSink = 0;
        _wow = false;
        _placementContact = true;
        Array.Clear(_wheels);
        for (int i = 0; i < _wheels.Length; i++)
        {
            BrakeModel.Reset(ref _wheels[i].Brake, 288.15);
            _wheels[i].Pressure = 1;
        }
    }

    public override void Repair()
    {
        _collapsed = false;
        _bus[_outDamage] = 0;
        _bus[_tyreBurst] = 0;
        if (_brakeLoss.IsValid)
            _bus[_brakeLoss] = 0;
        _burstTyres = 0;
        // A new flight (placement) is a new aircraft (research 14 A0 §5.2: a reset reproduces a fresh flight bit for
        // bit): strut extended and at rest, wheels not spinning, no contact history, anti-skid and touchdown timers
        // cleared, brakes and wheels back at ambient with intact fuse plugs (as a new aircraft's first step sets them).
        _bus[_outTyreDamage] = 0;
        _thermalInitialised = false;
        _s = _sDot = 0;
        _prevNormalVelocity = 0;
        _hasPrevNormalVelocity = false;
        _airborneTime = _groundTime = 0;
        _touchdownProtection = false;
        _touchdownSink = 0;
        _placementContact = true;
        _carriedDamping = 0;
        for (int i = 0; i < _wheels.Length; i++)
        {
            ref var w = ref _wheels[i];
            w.Ux = w.Uy = w.Omega = w.VxPrev = w.VyPrev = 0;
            w.HadContact = false;
            w.AntiSkid = default;
            w.Pressure = 1;
            BrakeModel.Reset(ref w.Brake, 288.15);
        }
    }

    /// <summary>Vertical tyre–ground load of the leg (all wheels), N.</summary>
    public double Load => _load;

    /// <summary>Strut stroke (compression from fully extended), m.</summary>
    public double StrutCompression => _s;

    /// <summary>Strut rate, m/s (+ compressing).</summary>
    public double StrutVelocity => _sDot;

    /// <summary>Force in the strut (air spring + damping + bottoming), N.</summary>
    public double StrutForce => _strutForce;

    /// <summary>Mean tyre deflection of the leg, m.</summary>
    public double TyreDeflection => _meanDeflection;

    public int WheelCount => _wheels.Length;

    /// <summary>Wheel peripheral speed ω·R_e, m/s.</summary>
    public double WheelSpeed(int i) => _wheels[i].Omega * _tyre.RollingRadius;

    /// <summary>Ground speed of the wheel along its rolling direction, m/s.</summary>
    public double WheelGroundSpeed(int i) => _wheels[i].Vx;

    /// <summary>Longitudinal ground force on the wheel (+ forward), vertical load, N.</summary>
    public double WheelLongitudinalForce(int i) => _wheels[i].Fx;
    public double WheelLoad(int i) => _wheels[i].Load;

    public BrakeState WheelBrake(int i) => _wheels[i].Brake;

    public override void Bind(VariableBus bus)
    {
        _bus = bus;
        _position = bus.Register(_def.PositionVar, "ratio", 1.0);
        _brake = _def.BrakeVar is null ? VarHandle.Invalid : bus.Register(_def.BrakeVar, "ratio");
        _parking = _def.ParkingBrakeVar is null ? VarHandle.Invalid : bus.Register(_def.ParkingBrakeVar, "bool");
        _autobrake = _def.AutoBrakeVar is null
            ? VarHandle.Invalid
            : bus.Register(_def.AutoBrakeVar, "ratio", 0, "", "Autobrake metered pressure command, fraction of full pressure");
        _antiSkidOn = bus.Register(_def.AntiSkidVar, "bool", 1, "", "Anti-skid operative");
        _tiller = _def.TillerVar is null ? VarHandle.Invalid : bus.Register(_def.TillerVar, "ratio");
        _pedals = _def.PedalVar is null ? VarHandle.Invalid : bus.Register(_def.PedalVar, "ratio");
        _rwycc = bus.Register("runway.rwycc", "code", SurfaceFriction.Dry, "",
            "Runway condition code override (ICAO GRF / FAA TALPA): 6 dry … 0 nil; the ground under each wheel and the weather also apply, the worst wins");
        _depth = bus.Register("runway.contaminant_depth_mm", "mm", 0, "", "Standing water / slush depth");

        string p = _def.Variables + ".";
        _outCompression = bus.Register(p + "compression_m", "m", 0, Name, "Strut compression relative to the 3D model pose");
        _outLoad = bus.Register(p + "load_n", "N", 0, Name, "Vertical tyre-ground load");
        _outWow = bus.Register(p + "wow", "bool", 0, Name, "Weight on wheels");
        _outWheelRpm = bus.Register(p + "wheel_rpm", "rpm", 0, Name);
        _outSteer = bus.Register(p + "steering_deg", "deg", 0, Name);
        _outStrut = bus.Register(p + "strut_m", "m", 0, Name, "Strut stroke from fully extended");
        _outTyre = bus.Register(p + "tyre_deflection_m", "m", 0, Name);
        _outStrutForce = bus.Register(p + "strut_force_n", "N", 0, Name);
        _outWheelSpeed = bus.Register(p + "wheel_speed_mps", "m/s", 0, Name, "Mean wheel peripheral speed ω·R");
        _outDrag = bus.Register(p + "drag_n", "N", 0, Name, "Longitudinal ground force opposing motion (spin-up, rolling, braking)");
        _outSide = bus.Register(p + "side_force_n", "N", 0, Name);
        _outBrakePsi = bus.Register(p + "brake_pressure_psi", "psi", 0, Name);
        _outBrakeTemp = bus.Register(p + "brake_temp_c", "°C", 15, Name, "Hottest brake heat sink");
        _outWheelTemp = bus.Register(p + "wheel_temp_c", "°C", 15, Name, "Hottest wheel rim (fuse plugs)");
        _outAntiSkid = bus.Register(p + "antiskid_active", "bool", 0, Name);
        _outTouchdownSink = bus.Register(p + "touchdown_sink_mps", "m/s", 0, Name, "Closing speed at the last touchdown (first contact after flight; a placement's settling contact records 0)");
        _outSlip = bus.Register(p + "slip_speed_mps", "m/s", 0, Name,
            "Fastest sliding speed of a loaded tyre over the ground, |(V_x − ωR, V_y)|: spin-up at touchdown, a skid, a scrubbing turn");
        _outSurface = bus.Register(p + "surface", "enum", -1, Name,
            "Surface under the first loaded wheel (SurfaceType: 0 asphalt, 1 concrete, 2 grass, 3 dirt, 4 water, 5 gravel); -1 in the air");
        _outDamage = bus.Register("damage." + _def.Variables, "bool", 0, Name, "Gear collapsed");
        _outTyreDamage = bus.Register("damage." + _def.Variables + ".tyre", "bool", 0, Name, "Tyre deflated (fuse plug melted)");
        _tyreBurst = bus.Register("failures." + _def.Variables + ".tyre_burst", "count", 0, Name,
            $"Failure: number of burst tyres on this leg (0..{_wheelY.Length}): each runs on its rim, deflated");
        _brakeLoss = _brakeModel is null
            ? VarHandle.Invalid
            : bus.Register("failures." + _def.Variables + ".brake_loss", "bool", 0, Name,
                "Failure: no brake pressure reaches this leg's brakes (pedals, autobrake and parking brake)");
    }

    /// <summary>Whether wheel <paramref name="i"/> runs deflated: its fuse plugs melted or its tyre burst.</summary>
    private bool Deflated(int i, in Wheel w) => w.Brake.FuseMelted || (i < _burstTyres && w.Pressure < 0.5);

    /// <summary>
    /// Inflation of wheel <paramref name="i"/>'s tyre, 1 full .. 0 flat: fuse plugs melted are flat (their state change is
    /// already a slow thermal event), a burst tyre loses its air over <see cref="BurstDeflationTime"/>.
    /// </summary>
    private static double Inflation(in Wheel w) => w.Brake.FuseMelted ? 0 : w.Pressure;

    /// <summary>
    /// Time a burst tyre takes to lose its pressure, s [est: the air leaves a carcass rupture in a few tenths of a second].
    /// Instantaneous deflation dropped the loaded leg onto its rim within one step, and the impact read as an ultimate
    /// load that collapsed the leg.
    /// </summary>
    private const double BurstDeflationTime = 0.3;

    private int _burstTyres;

    public override void PreStep(StepContext env, in RigidBodyState state)
    {
        double dt = env.Dt;
        ReadInputs(state, dt);
        if (!_thermalInitialised)
        {
            for (int i = 0; i < _wheels.Length; i++)
                BrakeModel.Reset(ref _wheels[i].Brake, env.Air.Temperature);
            _thermalInitialised = true;
        }

        _forceBody = Vec3d.Zero;
        _momentBody = Vec3d.Zero;
        bool down = _gearDown >= 0.98 && !_collapsed;
        double airflow = _gearDown > 0.01 ? env.TrueAirspeed : 0;

        if (!down)
        {
            AirborneStep(env, dt, retracting: _gearDown < 0.98, airflow);
            return;
        }

        // ---- Geometry of every wheel at the start of the step ----
        double sinSteer = Math.Sin(_steering), cosSteer = Math.Cos(_steering);
        var wheelForwardBody = new Vec3d(cosSteer, sinSteer, 0);
        var forwardEcefRaw = state.BodyToEcef.Rotate(wheelForwardBody);
        double closingSum = 0, normalVelocitySum = 0;
        var normalSum = Vec3d.Zero;
        double nearest = double.MinValue;
        for (int i = 0; i < _wheels.Length; i++)
        {
            ref var w = ref _wheels[i];
            double y = _wheelY[i];
            var datum = _contact + new Vec3d(-y * sinSteer, y * cosSteer, 0);
            w.R = datum - env.Cg;
            var position = state.PointPositionEcef(w.R);
            var ground = env.Ground.Query(position);
            var n = ground.NormalEcef;
            var v = state.PointVelocityEcef(w.R);
            double vn = Vec3d.Dot(v, n);
            w.NormalEcef = n;
            w.Penetration = -ground.HeightAboveGround;
            w.Closing = -vn;
            w.Surface = ground.Surface;
            w.GroundRwycc = ground.Rwycc;
            w.GroundDepthMm = ground.ContaminantDepth * 1000;
            w.ForwardEcef = forwardEcefRaw.RejectFrom(n).Normalized();
            w.SideEcef = Vec3d.Cross(w.ForwardEcef, n); // right
            w.Vx = Vec3d.Dot(v, w.ForwardEcef);
            w.Vy = Vec3d.Dot(v, w.SideEcef);
            closingSum += w.Closing;
            normalVelocitySum += vn;
            normalSum += n;
            nearest = Math.Max(nearest, w.Penetration);
        }
        double invCount = 1.0 / _wheels.Length;
        var legNormal = normalSum.Normalized();
        double normalVelocity = normalVelocitySum * invCount;

        // Attachment (airframe) acceleration along the normal, from the previous step (one-step lag; it only
        // enters the unsprung equation through m_u, which is ~1 % of the airframe mass on the leg).
        double airframeAccel = _hasPrevNormalVelocity
            ? Math.Clamp((normalVelocity - _prevNormalVelocity) / dt, -MaxAirframeAcceleration, MaxAirframeAcceleration)
            : 0;
        _prevNormalVelocity = normalVelocity;
        _hasPrevNormalVelocity = true;

        // Effective gravity (gravitation + centrifugal) along the normal, positive down.
        var pos = state.PositionEcef;
        var omega = Wgs84.EarthRotationEcef;
        var gEff = Wgs84.GravitationEcef(pos) - Vec3d.Cross(omega, Vec3d.Cross(omega, pos));
        double gravityNormal = -Vec3d.Dot(gEff, legNormal);

        // Tyre damping. Rubber hysteresis is a loss factor (η ≈ 0.1: equivalent ζ = η/2 at whatever mode the tyre
        // springs), not a fixed viscous coefficient. With a working strut the tyre's own mode is the wheel hop on the
        // unsprung mass; with the strut topped out (the nose gear at take-off thrust: thrust line below the CG, nose
        // load below the extension pre-load) the leg is a rigid link and the tyres carry the airframe's effective
        // mass at the contact, m_eff = 1/(1/m + (r×n)·I⁻¹·(r×n)) — ≈ 12 t at the 737 nose wheel. A viscous
        // coefficient sized for the 90 kg wheel left that pitch-heave mode at ζ ≈ 0.01, and the nose bounced off
        // the runway on millimetre roughness.
        double topped = 1 - MathUtil.SmoothStep(0, TopOutBlend, _s);
        double carried = 0;
        if (topped > 0)
        {
            var rxn = Vec3d.Cross(_contact - env.Cg, state.BodyToEcef.InverseRotate(legNormal));
            carried = topped / (1 / env.Mass + Vec3d.Dot(rxn, env.InverseInertia * rxn));
        }
        // Extra damping of the tyres carrying the airframe (on top of the wheel-hop value).
        _carriedDamping = 2 * _tyre.VerticalDampingRatio * Math.Sqrt(_tyre.VerticalStiffness * (_def.UnsprungMass + carried) / _wheels.Length)
                          - _tyreDamping;

        // ---- Vertical: unsprung mass between strut and tyres, implicit sub-steps ----
        double sDotStart = _sDot;
        bool mayTouch = nearest + Math.Max(0, closingSum * invCount) * dt > _s - 1e-3 || _s > 0 || _sDot != 0;
        for (int i = 0; i < _wheels.Length; i++)
            _wheels[i].Load = 0;
        double strutForceMax = 0;
        if (mayTouch)
            strutForceMax = VerticalSubsteps(dt, gravityNormal + airframeAccel);
        else
            _strutForce = ComputeStrutForce(0, 0, out _, out _);

        double tyreLoad = 0, deflectionSum = 0;
        for (int i = 0; i < _wheels.Length; i++)
        {
            tyreLoad += _wheels[i].Load;
            deflectionSum += Math.Max(0, _wheels[i].Penetration + _wheels[i].Closing * dt - _s);
        }
        // Force the airframe receives through the strut: tyre load minus the unsprung mass's relative
        // acceleration (the aircraft's mass already includes the unsprung mass and its weight).
        double transmitted = tyreLoad - _def.UnsprungMass * (_sDot - sDotStart) / dt;
        _meanDeflection = deflectionSum * invCount;
        if (mayTouch)
            _strutForce = strutForceMax;

        // ---- Brakes, anti-skid, then tangential tyre forces and wheel spin ----
        bool wow = tyreLoad > ContactLoadThreshold;
        UpdateAirGround(wow, dt);
        double rwycc = _bus[_rwycc], depth = _bus[_depth];
        // The reported runway condition of the weather (weather.runway_rwycc / _contaminant_depth_mm, published by
        // the flight model after the components bind, hence resolved here) applies too: the worse of the two wins,
        // so a scenario's wet or contaminated runway reaches the tyres without a script copying it over.
        if (!_weatherResolved)
        {
            _bus.TryResolve("weather.runway_rwycc", out _weatherRwycc);
            _bus.TryResolve("weather.runway_contaminant_depth_mm", out _weatherDepth);
            _weatherResolved = true;
        }
        if (_weatherRwycc.IsValid)
            rwycc = Math.Min(rwycc, _bus[_weatherRwycc]);
        if (_weatherDepth.IsValid)
            depth = Math.Max(depth, _bus[_weatherDepth]);
        double sideTotal = 0, longTotal = 0;
        for (int i = 0; i < _wheels.Length; i++)
        {
            ref var w = ref _wheels[i];
            // The pavement under this wheel (GroundSample) may report a worse condition than the bus inputs and the weather.
            double brakeEnergy = TangentialStep(ref w, dt, Math.Min(rwycc, w.GroundRwycc), Math.Max(depth, w.GroundDepthMm), Inflation(w));
            if (_brakeModel is not null)
                _brakeModel.UpdateThermal(ref w.Brake, brakeEnergy, env.Air.Temperature, airflow, dt);
            sideTotal += w.Fy;
            longTotal += w.Fx;

            // Apply: vertical share of the transmitted load + tangential forces at the ground contact point.
            double share = tyreLoad > 0 ? w.Load / tyreLoad : invCount;
            var forceEcef = w.NormalEcef * (transmitted * share) + w.ForwardEcef * w.Fx + w.SideEcef * w.Fy;
            var forceBody = state.BodyToEcef.InverseRotate(forceEcef);
            var normalBody = state.BodyToEcef.InverseRotate(w.NormalEcef);
            var point = w.R + normalBody * Math.Max(0, w.Penetration);
            _forceBody += forceBody;
            _momentBody += Vec3d.Cross(point, forceBody);
        }

        _load = tyreLoad;
        _sideForce = sideTotal;
        _longForce = longTotal;
        if (wow && !_wow)
        {
            _touchdownSink = _placementContact ? 0 : Math.Max(0, closingSum * invCount);
            _placementContact = false;
        }
        _wow = wow;

        // Structural limits: vertical ultimate (25.473 limit × 1.5) or side ultimate → the leg collapses.
        if ((_def.LimitLoad > 0 && tyreLoad > _def.LimitLoad * _def.UltimateFactor)
            || (_def.SideUltimateLoad > 0 && Math.Abs(sideTotal) > _def.SideUltimateLoad))
        {
            _collapsed = true;
        }
    }

    public override void AddLoads(in LoadContext ctx, ref Wrench loads, bool isFirstStage)
    {
        // Aerodynamic drag of the extended gear (depends on the stage's airspeed).
        if (_def.DragArea > 0 && _gearDown > 0.01)
        {
            var rho = ctx.Step.Air.Density;
            var va = ctx.AirVelocityAt(_contact);
            loads.AddForceAtPoint(va * (-0.5 * rho * va.Length * _def.DragArea * _gearDown), ctx.FromCg(_contact));
        }
        // Ground forces: step-averaged, constant over the RK stages (see the class remarks).
        loads.Force += _forceBody;
        loads.Moment += _momentBody;
    }

    public override void PostStep(StepContext env, in RigidBodyState state)
    {
        bool down = _gearDown >= 0.98 && !_collapsed;
        double omegaSum = 0, pressure = 0, brakeTemp = 0, wheelTemp = 0;
        bool antiSkid = false, flat = false;
        for (int i = 0; i < _wheels.Length; i++)
        {
            ref var w = ref _wheels[i];
            omegaSum += w.Omega;
            pressure += w.Brake.Pressure;
            brakeTemp = Math.Max(brakeTemp, w.Brake.HeatSinkTemperature);
            wheelTemp = Math.Max(wheelTemp, w.Brake.WheelTemperature);
            antiSkid |= w.AntiSkid.Active;
            flat |= Deflated(i, w);
        }
        double invCount = 1.0 / _wheels.Length;
        double kelvin = Core.Units.Units.CelsiusToKelvinOffset;
        _bus[_outCompression] = (down ? _s : 0) - _def.ModelCompression;
        _bus[_outLoad] = _load;
        _bus[_outWow] = _wow ? 1 : 0;
        _bus[_outWheelRpm] = omegaSum * invCount * Core.Units.Units.RadPerSecToRpm;
        _bus[_outSteer] = _steering * MathUtil.RadToDeg;
        _bus[_outStrut] = _s;
        _bus[_outTyre] = _meanDeflection;
        _bus[_outStrutForce] = _strutForce;
        _bus[_outWheelSpeed] = omegaSum * invCount * _tyre.RollingRadius;
        _bus[_outDrag] = -_longForce;
        _bus[_outSide] = _sideForce;
        _bus[_outBrakePsi] = _brakeModel is null ? 0 : pressure * invCount * _brakeModel.Definition.MaxPressurePsi;
        _bus[_outBrakeTemp] = _brakeModel is null ? env.Air.Temperature - kelvin : brakeTemp - kelvin;
        _bus[_outWheelTemp] = _brakeModel is null ? env.Air.Temperature - kelvin : wheelTemp - kelvin;
        _bus[_outAntiSkid] = antiSkid ? 1 : 0;
        _bus[_outTouchdownSink] = _touchdownSink;
        double slip = 0;
        int surface = -1;
        for (int i = 0; i < _wheels.Length; i++)
        {
            ref var w = ref _wheels[i];
            if (w.Load <= 0)
                continue;
            double sx = w.Vx - w.Omega * _tyre.RollingRadius;
            slip = Math.Max(slip, Math.Sqrt(sx * sx + w.Vy * w.Vy));
            if (surface < 0)
                surface = (int)w.Surface;
        }
        _bus[_outSlip] = slip;
        _bus[_outSurface] = surface;
        _bus[_outDamage] = _collapsed ? 1 : 0;
        _bus[_outTyreDamage] = flat ? 1 : 0;
    }

    // ------------------------------------------------------------------------------------------------

    private void ReadInputs(in RigidBodyState state, double dt)
    {
        _gearDown = _bus[_position];
        _burstTyres = (int)Math.Clamp(Math.Round(_bus[_tyreBurst]), 0, _wheels.Length);
        for (int i = 0; i < _burstTyres; i++)
            _wheels[i].Pressure = Math.Max(0, _wheels[i].Pressure - dt / BurstDeflationTime);
        double brake = _brake.IsValid ? _bus[_brake] : 0;
        if (_autobrake.IsValid)
            brake = Math.Max(brake, _bus[_autobrake]);
        _parkingSet = _parking.IsValid && _bus[_parking] >= 0.5;
        if (_parkingSet)
            brake = 1;
        // A lost brake (a burst line, a failed brake unit) receives no pressure from any source.
        if (_brakeLoss.IsValid && _bus[_brakeLoss] >= 0.5)
            brake = 0;
        _brakeCommand = _brakeModel is null ? 0 : Math.Clamp(brake, 0, 1);
        _antiSkidEnabled = _def.AntiSkid is not null && _bus[_antiSkidOn] >= 0.5 && !_parkingSet;

        // Steering: tiller + pedals with optional speed schedules; centring cams hold the wheel straight when
        // the strut is extended (no weight on the leg), as on the 737.
        double speed = Math.Abs(state.VelocityBody.X);
        double steerTarget = 0;
        if (_wow)
        {
            if (_tiller.IsValid)
                steerTarget += _bus[_tiller] * _def.TillerAngle * (_tillerSchedule?.Evaluate(speed) ?? 1.0);
            if (_pedals.IsValid)
                steerTarget += _bus[_pedals] * _def.PedalAngle * (_pedalSchedule?.Evaluate(speed) ?? 1.0);
        }
        double limit = Math.Max(_def.TillerAngle, _def.PedalAngle);
        steerTarget = Math.Clamp(steerTarget, -limit, limit) * MathUtil.DegToRad;
        _steering = MathUtil.MoveTowards(_steering, steerTarget, _def.SteeringRate * MathUtil.DegToRad * dt);
    }

    private void UpdateAirGround(bool wow, double dt)
    {
        if (wow)
        {
            if (_airborneTime > AirborneArmTime)
            {
                _touchdownProtection = true;
                _groundTime = 0;
            }
            _airborneTime = 0;
            _groundTime += dt;
            if (_def.AntiSkid is not null && _groundTime > _def.AntiSkid.TouchdownInhibitTime)
                _touchdownProtection = false;
        }
        else
        {
            _airborneTime += dt;
            _groundTime = 0;
            if (_airborneTime > AirborneArmTime)
                _placementContact = false;
        }
    }

    /// <summary>Gear up, in transit or collapsed: no ground contact, the strut extends, the wheels spin down.</summary>
    private void AirborneStep(StepContext env, double dt, bool retracting, double airflow)
    {
        _s = 0;
        _sDot = 0;
        _load = 0;
        _strutForce = 0;
        _meanDeflection = 0;
        _sideForce = 0;
        _longForce = 0;
        _hasPrevNormalVelocity = false;
        UpdateAirGround(false, dt);
        _wow = false;
        double torque = _tyre.BearingTorque + (retracting ? _def.RetractionTorque : 0);
        for (int i = 0; i < _wheels.Length; i++)
        {
            ref var w = ref _wheels[i];
            w.Ux = w.Uy = 0;
            w.HadContact = false;
            w.Load = w.Fx = w.Fy = 0;
            double dOmega = torque / _tyre.Inertia * dt;
            w.Omega = Math.Abs(w.Omega) <= dOmega ? 0 : w.Omega - Math.Sign(w.Omega) * dOmega;
            if (_brakeModel is not null)
            {
                // Gear up or in transit: retraction braking is the fixed RetractionTorque above; pedal pressure is
                // held off by the anti-skid air-mode logic when it is operative.
                _brakeModel.UpdatePressure(ref w.Brake, _antiSkidEnabled ? 0 : _brakeCommand, dt);
                _brakeModel.UpdateThermal(ref w.Brake, 0, env.Air.Temperature, airflow, dt);
            }
        }
    }

    /// <summary>
    /// Advances the strut stroke s and rate ṡ over the coming step with the airframe moving at its start-of-step
    /// normal velocity. Each sub-step is linearised implicit Euler on ṡ (Δ = ṡ₁ − ṡ₀):
    /// (m_u/h + Σ(k_t·h + c_t) + K_s·h + C_s)·Δ = ΣF_t(pred) − F_s(pred) − m_u·(g + a_airframe).
    /// Fills the step-averaged tyre loads and returns the peak strut force.
    /// </summary>
    private double VerticalSubsteps(double dt, double gravityPlusAirframe)
    {
        double h = dt / Substeps;
        double m = _def.UnsprungMass;
        double kt = _tyre.VerticalStiffness;
        double ct = _tyreDamping;
        double s = _s, sDot = _sDot, strutMax = 0;
        for (int j = 1; j <= Substeps; j++)
        {
            double tau = j * h;
            double sPred = s + h * sDot;
            double fs = ComputeStrutForce(sPred, sDot, out double ks, out double cs);
            double numerator = -fs - m * gravityPlusAirframe;
            double denominator = m / h + ks * h + cs;
            for (int i = 0; i < _wheels.Length; i++)
            {
                ref var w = ref _wheels[i];
                double deflection = w.Penetration + w.Closing * tau - sPred;
                if (deflection <= 0)
                    continue;
                double ctw = ct + _carriedDamping * MathUtil.SmoothStep(0, CarriedDampingDeflection, deflection);
                double ft = TyreVerticalForce(deflection, w.Closing - sDot, kt, ctw, Inflation(w), out double k);
                numerator += ft;
                denominator += k * h + ctw;
            }
            sDot += numerator / denominator;
            s += h * sDot;
            if (s < 0)
            {
                // Top-out stop: the fully extended strut is a rigid link.
                s = 0;
                if (sDot < 0)
                    sDot = 0;
            }
            strutMax = Math.Max(strutMax, ComputeStrutForce(s, sDot, out _, out _));
            for (int i = 0; i < _wheels.Length; i++)
            {
                ref var w = ref _wheels[i];
                double deflection = w.Penetration + w.Closing * tau - s;
                if (deflection > 0)
                    w.Load += TyreVerticalForce(deflection, w.Closing - sDot, kt,
                        ct + _carriedDamping * MathUtil.SmoothStep(0, CarriedDampingDeflection, deflection), Inflation(w), out _) / Substeps;
            }
        }
        _s = s;
        _sDot = sDot;
        return strutMax;
    }

    /// <summary>Strut force (air spring + orifice + bottoming), with its stroke and rate derivatives.</summary>
    private double ComputeStrutForce(double s, double sDot, out double stiffness, out double damping)
    {
        double sc = Math.Clamp(s, 0, _def.Stroke);
        double gap = _def.GasLength - sc;
        double air = _def.ExtendedForce * Math.Pow(_def.GasLength / gap, _def.PolytropicExponent);
        stiffness = _def.PolytropicExponent * air / gap;
        double orifice = sDot > 0
            ? _def.DampingCompression * (_meteringPin?.Evaluate(sc / _def.Stroke) ?? 1)
            : _def.DampingRebound;
        double force = air + orifice * sDot * Math.Abs(sDot) + _def.DampingLinear * sDot;
        damping = 2 * orifice * Math.Abs(sDot) + _def.DampingLinear;
        if (s > _def.Stroke)
        {
            force += _def.BottomingStiffness * (s - _def.Stroke) + _def.BottomingDamping * Math.Max(0, sDot);
            stiffness += _def.BottomingStiffness;
            if (sDot > 0)
                damping += _def.BottomingDamping;
        }
        return force;
    }

    /// <summary>
    /// One tyre's vertical force (≥ 0) for a deflection and deflection rate at an inflation (1 full .. 0 flat), and its
    /// local stiffness.
    /// </summary>
    private double TyreVerticalForce(double deflection, double rate, double kt, double ct, double inflation, out double stiffness)
    {
        // A deflated tyre (fuse plug melted, burst) keeps only its carcass's structural stiffness (≈ 15 % [est]): the air
        // spring scales with the inflation pressure. The leg sinks until the rim bears on the ground through the folded
        // carcass, at ≈ 85 % of the inflated tyre's rim deflection [est: the carcass layers between rim and ground]; so a
        // flat tyre deflects more than an inflated one under the same load, as the leg sits lower.
        double k = kt * (0.15 + 0.85 * inflation);
        double rim = _tyre.RimDeflection * (0.85 + 0.15 * inflation);
        double f;
        if (deflection <= rim)
        {
            f = k * deflection;
            stiffness = k;
        }
        else
        {
            double kRim = kt * _tyre.RimStiffnessFactor;
            f = k * rim + kRim * (deflection - rim);
            stiffness = kRim;
        }
        return Math.Max(0, f + ct * rate);
    }

    /// <summary>
    /// Brake pressure and anti-skid for one wheel, then the tangential tyre model with wheel spin over the
    /// coming step (implicit sub-steps). Returns the energy dissipated in the brake, J.
    /// </summary>
    private double TangentialStep(ref Wheel w, double dt, double rwycc, double depth, double inflation)
    {
        double fz = w.Load;
        double R = _tyre.RollingRadius;
        double inertia = _tyre.Inertia;

        // Correct the deflections for the body's actual velocity change over the last step (the previous
        // integration assumed the start-of-step velocity; RK4 with a constant force moved the contact point by
        // the mean of the two velocities). This keeps u equal to the true contact-patch displacement.
        if (w.HadContact && fz > 0)
        {
            w.Ux -= (w.Vx - w.VxPrev) * dt * 0.5;
            w.Uy -= (w.Vy - w.VyPrev) * dt * 0.5;
        }
        w.VxPrev = w.Vx;
        w.VyPrev = w.Vy;

        // Surface grip at this speed; tyre data scaled to it (peak slips scale with μ, shapes do not).
        var grip = SurfaceFriction.Evaluate(w.Surface, rwycc, depth, w.Vx, _hydroplaningSpeed);

        // Brake pressure: command → anti-skid limit → hydraulic lag.
        double brakeTorque = 0;
        if (_brakeModel is not null)
        {
            double target = _brakeCommand;
            if (_antiSkidEnabled && fz > 0)
            {
                bool inhibit = _touchdownProtection && Math.Abs(w.Omega * R) < _def.AntiSkid!.TouchdownSpinUpSpeed;
                target = Math.Min(target, AntiSkid.Update(_def.AntiSkid!, ref w.AntiSkid, w.Vx, w.Omega * R, _brakeCommand, inhibit, dt,
                    grip.PeakFactor));
            }
            else if (_antiSkidEnabled)
            {
                // In the air the anti-skid's touchdown protection keeps the brakes released, so pedals held
                // before touchdown cannot stop the wheels spinning up (and blowing the tyres).
                target = 0;
                w.AntiSkid.PressureLimit = 0;
                w.AntiSkid.Active = false;
            }
            else
            {
                w.AntiSkid.PressureLimit = 1;
                w.AntiSkid.Active = false;
            }
            _brakeModel.UpdatePressure(ref w.Brake, target, dt);
            brakeTorque = _brakeModel.TorqueCapacity(w.Brake);
        }

        double h = dt / Substeps;
        if (fz <= 0)
        {
            // Off the ground: no contact patch, the wheel coasts against bearing friction and the brake.
            w.Ux = w.Uy = 0;
            w.HadContact = false;
            w.Fx = w.Fy = 0;
            double dOmega = (brakeTorque + _tyre.BearingTorque) / inertia * dt;
            double before = w.Omega;
            w.Omega = Math.Abs(before) <= dOmega ? 0 : before - Math.Sign(before) * dOmega;
            return brakeTorque * Math.Abs(before + w.Omega) * 0.5 * dt;
        }
        w.HadContact = true;

        double mu = _tyre.PeakFriction * grip.PeakFactor;
        double slideRatio = _tyre.SlidingFriction * grip.SlidingFactor / mu;
        double rolling = _tyre.RollingResistance * grip.RollingFactor * (3 - 2 * inflation);
        double frictionCapacity = brakeTorque + rolling * fz * R + _tyre.BearingTorque;
        double brakeShare = frictionCapacity > 0 ? brakeTorque / frictionCapacity : 0;

        double sigmaX = _tyre.RelaxationLongitudinal, sigmaY = _tyre.RelaxationLateral;
        double peakQx = _tyre.SlipStiffness * _tyre.PeakSlipRatio / _tyre.PeakFriction;
        double peakQy = _tyre.CorneringStiffness * Math.Tan(_tyre.PeakSlipAngle * MathUtil.DegToRad) / _tyre.PeakFriction;
        double kqx = _tyre.SlipStiffness / (sigmaX * mu);   // q per metre of deflection
        double kqy = _tyre.CorneringStiffness / (sigmaY * mu);
        double vx = w.Vx, vy = w.Vy, speed = Math.Abs(vx);
        double lowSpeed = Math.Max(0, 1 - speed / _tyre.LowSpeedLimit);
        double dampX = _tyre.LowSpeedDampingLongitudinal * lowSpeed / mu;
        double dampY = _tyre.LowSpeedDampingLateral * lowSpeed / mu;
        // Beyond the peak the deflection may grow into the sliding range only when rolling; at rest it is
        // capped at the peak, so a tyre that has slid and stopped holds the friction force, not more.
        double qCapFactor = 1 + (_tyre.SlidingSlipFactor - 1) * Math.Min(1, speed / _tyre.LowSpeedLimit);
        double forceScale = R * mu * fz;   // torque on the wheel per unit normalised longitudinal force
        double relaxY = speed / sigmaY;
        double decayY = Math.Exp(-relaxY * h);

        double ux = w.Ux, uy = w.Uy, omega = w.Omega;
        double sumFx = 0, sumFy = 0, energy = 0;
        for (int j = 0; j < Substeps; j++)
        {
            // Lateral deflection: exact solution of u̇ = −v_y − |V|·u/σ over the sub-step.
            if (speed > 1e-6)
            {
                double uInf = -sigmaY * vy / speed;
                uy = uInf + (uy - uInf) * decayY;
            }
            else
            {
                uy -= vy * h;
            }

            // Longitudinal deflection and wheel spin, implicit and linearised around the current state:
            //   u₁(1 + h|V|/σ) − hR·ω₁ = u₀ − hV
            //   ω₁ = ω₀ − (h/I)·[R·μ·F_z·(f₀ + G(u₁ − u₀) − D(V − Rω₁)) + T_friction]
            TyreModel.CombinedForce(kqx * ux, kqy * uy, peakQx, peakQy, slideRatio, _tyre.SlidingSlipFactor,
                out double fx0, out _, out double dfx);
            double g = dfx * kqx;
            double a = 1 + h * speed / sigmaX;
            double b1 = ux - h * vx;
            double e = 1 + h * forceScale * dampX * R / inertia;
            double c = h * forceScale * g / inertia;
            double b2 = omega - h / inertia * forceScale * (fx0 - g * ux - dampX * vx);
            double det = a * e + h * R * c;
            double omegaFree = (a * b2 - c * b1) / det;
            double slope = a * h / inertia / det;   // dω₁/dT_friction
            double omega1, frictionTorque;
            double reach = slope * frictionCapacity;
            if (omegaFree > reach)
            {
                omega1 = omegaFree - reach;
                frictionTorque = frictionCapacity;
            }
            else if (omegaFree < -reach)
            {
                omega1 = omegaFree + reach;
                frictionTorque = -frictionCapacity;
            }
            else
            {
                omega1 = 0;     // held: brake / rolling friction react whatever torque is needed
                frictionTorque = omegaFree / slope;
            }
            ux = (b1 + h * R * omega1) / a;
            energy += brakeShare * Math.Abs(frictionTorque * omega1) * h;
            omega = omega1;

            // Keep the deflections inside the friction limit.
            double qx = kqx * ux, qy = kqy * uy;
            double q = Math.Sqrt(qx * qx + qy * qy);
            if (q > 1e-12)
            {
                double cap = TyreModel.PeakQ(qx / q, qy / q, peakQx, peakQy) * qCapFactor;
                if (q > cap)
                {
                    ux *= cap / q;
                    uy *= cap / q;
                    qx *= cap / q;
                    qy *= cap / q;
                }
            }
            TyreModel.CombinedForce(qx, qy, peakQx, peakQy, slideRatio, _tyre.SlidingSlipFactor, out double fx, out double fy, out _);
            fx -= dampX * (vx - R * omega);
            fy -= dampY * vy;
            double f = Math.Sqrt(fx * fx + fy * fy);
            if (f > 1)
            {
                fx /= f;
                fy /= f;
            }
            sumFx += fx;
            sumFy += fy;
        }
        w.Ux = ux;
        w.Uy = uy;
        w.Omega = omega;
        w.Fx = mu * fz * sumFx / Substeps;
        w.Fy = mu * fz * sumFy / Substeps;
        return energy;
    }

    private static LookupTable1D? Schedule(double[][]? pairs, string owner, string name)
    {
        if (pairs is null)
            return null;
        if (pairs.Length < 2 || pairs.Any(p => p.Length != 2))
            throw new Packages.PackageException($"gear.strut '{owner}': {name} needs at least two [speed, factor] pairs.");
        try
        {
            return new LookupTable1D(pairs.Select(p => p[0]).ToArray(), pairs.Select(p => p[1]).ToArray());
        }
        catch (ArgumentException ex)
        {
            throw new Packages.PackageException($"gear.strut '{owner}': {name}: {ex.Message}", ex);
        }
    }
}
