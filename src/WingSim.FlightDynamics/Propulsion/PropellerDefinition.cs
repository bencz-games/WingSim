namespace WingSim.FlightDynamics.Propulsion;

/// <summary>
/// <c>propulsion.propeller</c>: a propeller and its pitch-change mechanism. The blade is described by its
/// geometry (planform, twist, thickness, section polar) and the performance tables are built from it at load
/// by blade-element/momentum theory (<see cref="PropellerPerformance"/>). The shaft is driven by whatever
/// engine publishes the shaft interface for the same <see cref="Index"/> (see <see cref="PropellerShaft"/>).
/// Lengths in metres, angles in degrees, positions in datum body axes.
/// </summary>
public sealed class PropellerDefinition
{
    public string Type { get; set; } = "";
    public string Name { get; set; } = "";

    /// <summary>Engine number: the shaft interface variables are <c>engines.{index}.*</c>.</summary>
    public int Index { get; set; } = 1;

    /// <summary>Hub centre (datum) and thrust axis (body axes, forward for a tractor).</summary>
    public double[] Position { get; set; } = [0, 0, 0];
    public double[] Direction { get; set; } = [1, 0, 0];

    /// <summary>
    /// Sense of rotation seen from behind the propeller, looking along the thrust axis: <c>"clockwise"</c>
    /// (a right-hand rotation about the thrust axis — American practice, T56/54H60) or <c>"counterclockwise"</c>.
    /// </summary>
    public string Rotation { get; set; } = "clockwise";

    public double Diameter { get; set; }
    public int Blades { get; set; } = 4;

    /// <summary>Radius where the aerodynamic blade starts (spinner/shank), fraction of the tip radius.</summary>
    public double HubRatio { get; set; } = 0.2;

    public PropellerBladeDefinition Blade { get; set; } = new();

    /// <summary>Polar moment of inertia of the propeller (blades, hub, spinner), kg·m².</summary>
    public double Inertia { get; set; }

    /// <summary>Propeller rpm at 100 % (indications and the governor's reference).</summary>
    public double RatedRpm { get; set; }

    /// <summary>Bearing and seal friction torque at rated rpm, N·m (proportional to rpm).</summary>
    public double FrictionTorque { get; set; } = 50;

    public PropellerPitchDefinition Pitch { get; set; } = new();
    public PropellerGovernorDefinition Governor { get; set; } = new();

    /// <summary>Slipstream potential-core length, propeller diameters (5–6 for a free round jet).</summary>
    public double SlipstreamCore { get; set; } = 5;

    /// <summary>
    /// Fraction of the slipstream velocity a lifting surface feels. A strip model applies the jet's full dynamic
    /// pressure to the chord, but a jet about as tall as the chord turns less flow than an infinite one (finite-jet
    /// wing theory, Koning 1935; Ting, Liu &amp; Kleinstein, AIAA J. 10, 1972): 1 = momentum theory as is.
    /// </summary>
    public double SlipstreamEfficiency { get; set; } = 1.0;

    /// <summary>
    /// Multiplier on the in-plane (normal) force and the thrust-offset (P-factor) moment of the
    /// quasi-steady azimuthal blade-element analysis; 1 = theory as computed.
    /// </summary>
    public double InPlaneFactor { get; set; } = 1.0;
}

/// <summary>Blade geometry and section aerodynamics.</summary>
public sealed class PropellerBladeDefinition
{
    /// <summary>Blade angle reference station, r/R (Hamilton Standard quotes the 42-in station; 0.75 is the default).</summary>
    public double ReferenceStation { get; set; } = 0.75;

    /// <summary>Chord distribution [[r/R, c/D], …]. When absent the planform comes from <see cref="ActivityFactor"/>.</summary>
    public List<double[]>? Chord { get; set; }

    /// <summary>
    /// Activity factor per blade, AF = (10⁵/16)∫₀.₁₅¹ (c/D)·x³ dx: scales a typical paddle planform (widest
    /// at ~0.6 R) to this integral when no chord table is given.
    /// </summary>
    public double ActivityFactor { get; set; } = 100;

    /// <summary>
    /// Twist [[r/R, deg], …] relative to the reference station. When absent the blade has a constant
    /// geometric pitch of <see cref="DesignPitchRatio"/> diameters (θ(x) = atan(P/(πDx))).
    /// </summary>
    public List<double[]>? Twist { get; set; }

    /// <summary>Geometric pitch / diameter of the default helical twist.</summary>
    public double DesignPitchRatio { get; set; } = 1.5;

    /// <summary>Thickness ratio t/c along the blade [[r/R, t/c], …]: drives the compressibility drag rise.</summary>
    public List<double[]> Thickness { get; set; } = [[0.2, 0.20], [0.5, 0.08], [0.75, 0.06], [1.0, 0.04]];

    public PropellerSectionDefinition Section { get; set; } = new();
}

/// <summary>Two-dimensional section polar of the blade (all 360° of angle of attack).</summary>
public sealed class PropellerSectionDefinition
{
    /// <summary>Incompressible lift-curve slope, per radian.</summary>
    public double LiftSlope { get; set; } = 6.0;

    /// <summary>
    /// Design (ideal) lift coefficient of the camber line; the zero-lift angle is −c_li/(2π) rad
    /// (thin-airfoil theory, a = 1.0 mean line of the NACA 16 series used on propeller blades).
    /// </summary>
    public double DesignLift { get; set; } = 0.5;

    public double ClMax { get; set; } = 1.3;
    public double Cd0 { get; set; } = 0.008;

    /// <summary>Lift-dependent profile drag, Cd = Cd0 + k·(Cl − c_li)².</summary>
    public double CdLift { get; set; } = 0.008;

    /// <summary>
    /// Maximum post-stall drag (broadside), Viterna's C_D,max = 1.11 + 0.018·AR for a blade of aspect ratio AR
    /// (≈1.25 for propeller blades; 1.98 for an infinite plate).
    /// </summary>
    public double Cd90 { get; set; } = 1.25;

    /// <summary>Korn technology factor κ_A for the drag-divergence Mach number (0.87 for NACA 6/16-series sections).</summary>
    public double KornFactor { get; set; } = 0.87;
}

/// <summary>Blade angle limits and actuation (angles at the reference station).</summary>
public sealed class PropellerPitchDefinition
{
    /// <summary><c>constantSpeed</c> (governor, beta and feather) or <c>fixed</c>.</summary>
    public string Control { get; set; } = "constantSpeed";

    /// <summary>Fixed-pitch blade angle.</summary>
    public double Fixed { get; set; } = 20;

    /// <summary>Full reverse (most negative) and full feather blade angles.</summary>
    public double Reverse { get; set; } = -10;
    public double Feather { get; set; } = 88;

    /// <summary>Flight low-pitch stop: the governor never goes below this while governing.</summary>
    public double LowPitchStop { get; set; } = 15;

    /// <summary>Blade angle at which a windmilling start (unfeathering) begins governing.</summary>
    public double Start { get; set; }

    /// <summary>Pitch-change rate of the hydraulic actuator, deg/s (governing and beta).</summary>
    public double Rate { get; set; } = 20;

    /// <summary>Feathering rate on the auxiliary (feather) pump, deg/s.</summary>
    public double FeatherRate { get; set; } = 10;
}

/// <summary>Constant-speed governor (flyweights + pilot valve) gains.</summary>
public sealed class PropellerGovernorDefinition
{
    /// <summary>Blade angle rate per % rpm error, deg/s/%.</summary>
    public double Gain { get; set; } = 4.0;

    /// <summary>Blade angle rate per %/s of rpm change (flyweight rate damping), deg/s per %/s.</summary>
    public double RateGain { get; set; } = 1.0;

    /// <summary>Integral action, deg/s per %·s (removes the droop).</summary>
    public double IntegralGain { get; set; } = 0.5;

    /// <summary>Overspeed governor in beta mode: blade angle rate per % above 100 % + margin, deg/s/%.</summary>
    public double OverspeedMargin { get; set; } = 3;
}
