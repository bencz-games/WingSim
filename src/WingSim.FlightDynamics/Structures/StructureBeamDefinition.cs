namespace WingSim.FlightDynamics.Structures;

/// <summary>
/// <c>structure.beam</c> in <c>flight_model.json</c>: a flexible lifting surface modelled as a cantilever
/// finite-element beam on its elastic axis, clamped at the side of body. Geometry is given for the
/// right-hand side (y &gt; 0) and mirrored. Element <c>i</c> spans bone <c>i+1</c> of the rig, so the
/// number of elements must match the bone chain (the last bone, e.g. a winglet, stays rigid).
/// </summary>
public sealed class StructureBeamDefinition
{
    public string Type { get; set; } = "";
    public string Name { get; set; } = "";

    /// <summary><c>aero.surface</c> whose strip normal forces load the beam.</summary>
    public string Surface { get; set; } = "";

    /// <summary>Prefix of the published variables, e.g. <c>structure.wing</c> → <c>structure.wing.L.bend.01</c>.</summary>
    public string Variables { get; set; } = "";

    /// <summary>Also build the left-hand side (mirror of the right-hand geometry).</summary>
    public bool Mirror { get; set; } = true;

    /// <summary>Elastic-axis point at the root (side of body), right side, datum, m.</summary>
    public double[] ElasticAxisRoot { get; set; } = [0, 0, 0];

    /// <summary>Elastic-axis point at the tip of the flexible beam (winglet root), right side, datum, m.</summary>
    public double[] ElasticAxisTip { get; set; } = [0, 0, 0];

    /// <summary>Streamwise chord at each node (elements + 1 values), m.</summary>
    public double[] Chords { get; set; } = [];

    /// <summary>EI per element, N·m².</summary>
    public double[] BendingStiffness { get; set; } = [];

    /// <summary>GJ per element, N·m².</summary>
    public double[] TorsionStiffness { get; set; } = [];

    /// <summary>Structural (dry) mass per element, kg/m of elastic axis.</summary>
    public double[] MassPerLength { get; set; } = [];

    /// <summary>Torsional radius of gyration as a fraction of the chord: <c>I_θ = m·(k·c)²</c>.</summary>
    public double TorsionGyrationRatio { get; set; } = 0.25;

    /// <summary>Distance of the aerodynamic centre ahead of the elastic axis, fraction of the chord.</summary>
    public double AerodynamicCentreOffset { get; set; } = 0.13;

    /// <summary>
    /// Section pitching moment coefficient about the aerodynamic centre, used for the twisting moment
    /// <c>q·c²·Cm</c> until the surface exposes its strip pitching moments (see the component remarks).
    /// </summary>
    public double PitchingMoment { get; set; }

    public List<BeamPointMassDefinition> PointMasses { get; set; } = [];
    public List<BeamFuelBayDefinition> Fuel { get; set; } = [];

    /// <summary>Number of retained modes (4–6 recommended).</summary>
    public int Modes { get; set; } = 6;

    /// <summary>Structural damping ratio of every retained mode.</summary>
    public double StructuralDamping { get; set; } = 0.02;

    /// <summary>
    /// Effective lift-curve slope (per radian of plunge angle <c>ẇ/V</c>, sweep included) of the
    /// quasi-steady aerodynamic damping <c>−½ρV·a·c·ẇ</c> per unit span. 0 disables it.
    /// </summary>
    public double AeroDampingLiftSlope { get; set; } = 2.0;

    /// <summary>Wing fuel change, as a fraction of the side's beam mass, that triggers a modal rebuild.</summary>
    public double RebuildMassFraction { get; set; } = 0.02;

    /// <summary>Positive and negative manoeuvre limit load factors (14 CFR 25.337).</summary>
    public double LimitLoadFactor { get; set; } = 2.5;
    public double NegativeLimitLoadFactor { get; set; } = -1.0;

    /// <summary>Ultimate / limit (14 CFR 25.303).</summary>
    public double UltimateFactor { get; set; } = 1.5;

    /// <summary>Weight/fuel cases whose limit root moments define the overstress envelope.</summary>
    public List<BeamLimitCaseDefinition> LimitCases { get; set; } = [];

    /// <summary>
    /// Deformation fed back into the strips (twist, slope, plunge). Not available yet: the aerodynamic
    /// side of the interface belongs to the aero workstream (see the component remarks). Must be false.
    /// </summary>
    public bool AeroFeedback { get; set; }
}

/// <summary>A mass rigidly attached to the beam (engine + nacelle + pylon, main gear, winglet).</summary>
public sealed class BeamPointMassDefinition
{
    public string Name { get; set; } = "";
    public double Mass { get; set; }

    /// <summary>Centre of mass, right side, datum, m.</summary>
    public double[] Position { get; set; } = [0, 0, 0];

    /// <summary>Own pitch inertia about an axis parallel to the elastic axis, kg·m².</summary>
    public double PitchInertia { get; set; }

    /// <summary>
    /// Optional variable (N, may contain <c>{side}</c>) of an upward reaction applied at this point, e.g.
    /// the main gear strut load that the 737 gear trunnion feeds into the wing.
    /// </summary>
    public string? LoadVar { get; set; }

    /// <summary>
    /// Upward load at this point in the ground reference shape (the 3D model's pose), N: for the main
    /// gear, its static share of the reference weight. Without it the parked wing would sit slightly
    /// above the modelled shape.
    /// </summary>
    public double ReferenceLoad { get; set; }
}

/// <summary>Fuel carried by the beam, read from the mass model's tank variables (<c>fuel.&lt;tank&gt;.kg</c>).</summary>
public sealed class BeamFuelBayDefinition
{
    /// <summary>Tank feeding the left-hand side.</summary>
    public string Left { get; set; } = "";

    /// <summary>Tank feeding the right-hand side.</summary>
    public string Right { get; set; } = "";

    /// <summary>Relative fuel mass per unit length on each element (normalised internally; 0 = no tank).</summary>
    public double[] Distribution { get; set; } = [];

    /// <summary>
    /// Fraction of a limit case's wing fuel (<see cref="BeamLimitCaseDefinition.WingFuel"/>) held in this bay (a wing
    /// split into inner and outer tanks: their capacity ratio). Absent: the wing fuel is split evenly between the bays.
    /// </summary>
    public double? WingFuelShare { get; set; }
}

/// <summary>A point of the V-n envelope used for the overstress limit root moment.</summary>
public sealed class BeamLimitCaseDefinition
{
    public string Name { get; set; } = "";

    /// <summary>Aircraft mass, kg.</summary>
    public double Mass { get; set; }

    /// <summary>Fuel in each wing tank feeding the beam, kg per side.</summary>
    public double WingFuel { get; set; }
}

/// <summary>Per-step inputs of <see cref="StructureBeamComponent.Advance"/> that come from the rigid body.</summary>
/// <param name="Dt">Step, s.</param>
/// <param name="AirDensity">kg/m³.</param>
/// <param name="TrueAirspeed">m/s.</param>
/// <param name="AircraftMass">kg (scales the test lift knob).</param>
/// <param name="Cg">Centre of gravity, datum, m.</param>
/// <param name="AngularVelocityBody">Inertial angular velocity, body axes, rad/s.</param>
public readonly record struct BeamEnvironment(double Dt, double AirDensity, double TrueAirspeed, double AircraftMass,
    Core.Mathematics.Vec3d Cg, Core.Mathematics.Vec3d AngularVelocityBody);
