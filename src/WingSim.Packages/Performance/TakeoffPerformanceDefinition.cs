namespace WingSim.Packages.Performance;

/// <summary>
/// <c>performance.json</c>: the aircraft's operational performance data, the simulator's equivalent of the AFM /
/// FCOM performance chapters an EFB computes from. Generated from the package's own flight model (so what the
/// calculator promises is what the simulation flies) and validated against published data per package.
/// </summary>
public sealed class PerformanceDocument
{
    /// <summary>Where the numbers come from (free text, shown nowhere; for maintainers).</summary>
    public string? Source { get; set; }

    public TakeoffPerformanceDefinition? Takeoff { get; set; }
}

/// <summary>
/// FAR/CS 25 take-off performance: speeds and field length per take-off flap setting, with the AFM corrections
/// (wind, slope, wet runway) and the assumed-temperature limit.
/// </summary>
public sealed class TakeoffPerformanceDefinition
{
    /// <summary>Mass the stall speeds and the field-length model are referred to, kg (usually MTOW).</summary>
    public double ReferenceMass { get; set; }

    /// <summary>Maximum take-off mass (structural), kg.</summary>
    public double MaximumMass { get; set; }

    /// <summary>V2 / VSR (14 CFR 25.107(b): 1.13 for jets).</summary>
    public double V2OverVsr { get; set; } = 1.13;

    /// <summary>Minimum control speeds on the ground and in the air, KCAS (V1 ≥ VMCG; V2 ≥ 1.1 VMCA; VR ≥ 1.05 VMCA).</summary>
    public double Vmcg { get; set; }

    public double Vmca { get; set; }

    /// <summary>V2 − VR, kt, against mass, kg: [[mass, spread], …] (rotation to the screen height).</summary>
    public double[][] RotationSpread { get; set; } = [];

    /// <summary>Minimum gross second-segment gradient with one engine out (25.121(b): 0.024 for twins).</summary>
    public double MinimumSecondSegmentGradient { get; set; } = 0.024;

    /// <summary>Fraction of the reported headwind credited, and factor on a tailwind (25.105(d)(1): 0.5 / 1.5).</summary>
    public double HeadwindFactor { get; set; } = 0.5;

    public double TailwindFactor { get; set; } = 1.5;

    /// <summary>Field length change per percent of runway slope, uphill and downhill (fractions per %).</summary>
    public double UphillPerPercent { get; set; }

    public double DownhillPerPercent { get; set; }

    /// <summary>Field length factor on a wet runway (RWYCC 5). Contaminated runways (RWYCC ≤ 4) have no data.</summary>
    public double WetFactor { get; set; } = 1.15;

    /// <summary>Largest thrust reduction of the assumed-temperature method (AC 25-13: 25 %).</summary>
    public double MaxThrustReduction { get; set; } = 0.25;

    /// <summary>Body x of the leading edge of the mean aerodynamic chord and its length, m (CG in % MAC).</summary>
    public double Lemac { get; set; }

    public double Mac { get; set; }

    /// <summary>Travel of the take-off trim in cockpit units, [min, max] (737: 0–17 units; A320: THS −4 … 13.5° nose up).</summary>
    public double[] TrimRange { get; set; } = [0, 17];

    /// <summary>
    /// How the cockpit reads the take-off trim: "units" (Boeing stabilizer trim units, the default) or "deg" (an Airbus
    /// THS in degrees nose up, shown as UP/DN as on the MCDU PERF TAKE OFF page).
    /// </summary>
    public string TrimUnit { get; set; } = "units";

    /// <summary>Body x of the CG the flaps' take-off trim (<see cref="TakeoffFlapDefinition.Trim"/>) is given for, m.</summary>
    public double TrimReferenceCg { get; set; }

    /// <summary>
    /// A take-off trim set by the CG alone, the same for every flap setting: [[CG % MAC, trim], …] (cockpit units). The
    /// Airbus practice (FCOM PER-TOF, the MCDU PERF TAKE OFF THS): a rotation setting, which gives the standard
    /// rotation with the standard stick input at any CONF, not the trim of the initial climb (the fly-by-wire trims
    /// itself after lift-off). Replaces the flaps' <see cref="TakeoffFlapDefinition.Trim"/> when given.
    /// </summary>
    public List<double[]>? TrimByCg { get; set; }

    /// <summary>Take-off flap settings, in increasing deflection.</summary>
    public List<TakeoffFlapDefinition> Flaps { get; set; } = [];
}

/// <summary>One take-off flap setting.</summary>
public sealed class TakeoffFlapDefinition
{
    /// <summary>Detent name as the cockpit shows it ("5").</summary>
    public string Name { get; set; } = "";

    /// <summary>Reference stall speed at <see cref="TakeoffPerformanceDefinition.ReferenceMass"/>, KCAS.</summary>
    public double Vsr { get; set; }

    /// <summary>Field length = C + K·(W/W_ref)²/(σ·T/T_ref), m (T: total static take-off thrust, T_ref at sea level ISA).</summary>
    public double FieldLengthK { get; set; }

    public double FieldLengthC { get; set; }

    /// <summary>Second-segment gradient = A·T/W − B (T total static take-off thrust, W weight).</summary>
    public double ClimbA { get; set; }

    public double ClimbB { get; set; }

    /// <summary>Balanced V1 below VR, kt.</summary>
    public double V1BelowVr { get; set; }

    /// <summary>
    /// Take-off stabilizer trim (cockpit units) at <see cref="TakeoffPerformanceDefinition.TrimReferenceCg"/>, and its
    /// change per metre of CG travel forward (+x). Null = the package has no take-off trim data.
    /// </summary>
    public double? Trim { get; set; }

    public double TrimPerMetre { get; set; }

    /// <summary>Cockpit and surface state that sets this take-off configuration (flap lever, flaps, slats), bus variables.</summary>
    public Dictionary<string, double> State { get; set; } = [];
}
