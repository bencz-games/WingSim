namespace WingSim.FlightDynamics.Propulsion;

/// <summary>
/// <c>propulsion.piston</c>: a supercharged reciprocating engine (radial or in-line) driving a
/// <see cref="PropellerComponent"/> through a reduction gear. Calibrated at load to the rated power at the rated
/// rpm and manifold pressure (sea level, ISA, best-power mixture); everything else follows from the air flow.
/// Pressures in inHg, temperatures in °C, powers in hp.
/// </summary>
public sealed class PistonDefinition
{
    public string Type { get; set; } = "";
    public string Name { get; set; } = "";

    /// <summary>Engine number: <c>engines.{index}.*</c> and the propeller of the same index.</summary>
    public int Index { get; set; } = 1;

    /// <summary>Exhaust stack thrust application point (datum) and direction.</summary>
    public double[] Position { get; set; } = [0, 0, 0];
    public double[] Direction { get; set; } = [1, 0, 0];

    /// <summary>Swept volume, litres, and compression ratio.</summary>
    public double Displacement { get; set; } = 71.5;
    public double CompressionRatio { get; set; } = 6.7;

    /// <summary>Rated (take-off) power at <see cref="RatedRpm"/> and <see cref="RatedManifoldPressure"/>, hp.</summary>
    public double RatedPower { get; set; } = 3500;
    public double RatedRpm { get; set; } = 2700;
    public double RatedManifoldPressure { get; set; } = 59.5;

    /// <summary>Propeller rpm / engine rpm.</summary>
    public double GearRatio { get; set; } = 0.375;

    /// <summary>Crankshaft, cylinders' moving parts, impeller drive: polar inertia at engine speed, kg·m².</summary>
    public double RotorInertia { get; set; } = 8;

    /// <summary>Volumetric efficiency at the rated point.</summary>
    public double VolumetricEfficiency { get; set; } = 0.85;

    /// <summary>Friction mean effective pressure FMEP = a + b·(rpm/1000) + c·(rpm/1000)², kPa.</summary>
    public double[] FrictionMep { get; set; } = [97, 15, 5];

    // ------------------------------------------------------------------ induction

    /// <summary>Supercharger impeller diameter, m, and its gear ratios (impeller / crankshaft), low then high blower.</summary>
    public double ImpellerDiameter { get; set; } = 0.343;
    public double[] BlowerRatios { get; set; } = [6.374, 8.0];

    /// <summary>Impeller adiabatic efficiency and slip factor.</summary>
    public double BlowerEfficiency { get; set; } = 0.70;
    public double SlipFactor { get; set; } = 0.9;

    /// <summary>Throttle valve: fraction of the upstream pressure passed at closed throttle (idle air bleed).</summary>
    public double ThrottleMinimum { get; set; } = 0.12;

    /// <summary>
    /// Turbosupercharger (optional): maximum pressure ratio of the turbo compressor (1 = none), the carburettor deck
    /// pressure its regulator holds, inHg, and the intercooler effectiveness.
    /// </summary>
    public double TurboMaxPressureRatio { get; set; } = 1;
    public double TurboDeckPressure { get; set; } = 31;
    public double IntercoolerEffectiveness { get; set; } = 0.6;

    /// <summary>Mixture lever position of the rating (take-off: AUTO RICH = 1).</summary>
    public double RatedMixture { get; set; } = 1;

    /// <summary>Carburettor heat: rise of the induction air temperature, °C.</summary>
    public double CarbHeatRise { get; set; } = 40;

    /// <summary>Intake ram recovery (fraction of the dynamic pressure recovered).</summary>
    public double RamRecovery { get; set; } = 0.8;

    // ------------------------------------------------------------------ fuel and combustion

    /// <summary>Stoichiometric fuel/air ratio (avgas 0.0667) and the fuel's heating value, J/kg.</summary>
    public double StoichiometricFuelAir { get; set; } = 0.0667;
    public double FuelHeatingValue { get; set; } = 43.5e6;

    /// <summary>
    /// Mixture lever (0 = idle cut-off .. 1 = full rich) → equivalence ratio φ = FAR/FAR_st, [[lever, φ], …].
    /// The automatic mixture control holds φ for each lever position at any density.
    /// </summary>
    public List<double[]> MixtureSchedule { get; set; } = [[0.0, 0.0], [0.05, 0.75], [0.5, 1.0], [1.0, 1.30]];

    /// <summary>Indicated power relative to best power versus φ [[φ, factor], …] (spark-ignition engine trend).</summary>
    public List<double[]> MixturePower { get; set; } =
        [[0.55, 0], [0.65, 0.55], [0.75, 0.78], [0.85, 0.90], [1.0, 0.97], [1.15, 1.0], [1.3, 0.99], [1.5, 0.93], [1.7, 0.83], [1.9, 0.66], [2.1, 0]];

    /// <summary>Power with one magneto only, fraction of both.</summary>
    public double SingleMagnetoFactor { get; set; } = 0.97;

    /// <summary>Residual exhaust stack thrust per hp, N/hp.</summary>
    public double ExhaustThrustPerHp { get; set; } = 0.25;

    // ------------------------------------------------------------------ start and governor

    /// <summary>Starter torque (engine shaft) at zero speed, N·m, falling to zero at <see cref="StarterFreeRpm"/>.</summary>
    public double StarterTorque { get; set; } = 900;
    public double StarterFreeRpm { get; set; } = 250;

    /// <summary>Speed below which the engine stops firing, rpm.</summary>
    public double FiringRpm { get; set; } = 120;

    /// <summary>Constant-speed governor range (engine rpm) selected by the propeller lever 0 .. 1.</summary>
    public double MinGovernedRpm { get; set; } = 1500;
    public double MaxGovernedRpm { get; set; } = 2700;

    /// <summary>Cylinder head temperature: CHT = OAT + k·P/(cooling) model, °C at rated power, and its time constant.</summary>
    public double ChtRated { get; set; } = 240;
    public double ChtTau { get; set; } = 60;

    // ------------------------------------------------------------------ bus wiring

    public string ThrottleVar { get; set; } = "";
    public string MixtureVar { get; set; } = "";

    /// <summary>Propeller (rpm) lever, 0 = low rpm .. 1 = high rpm. Empty: maximum rpm.</summary>
    public string PropLeverVar { get; set; } = "";

    /// <summary>Supercharger gear: 0 low, 1 high. Optional.</summary>
    public string BlowerVar { get; set; } = "";
    public string CarbHeatVar { get; set; } = "";

    /// <summary>Magnetos: 0 off, 1 left, 2 right, 3 both. Empty: both.</summary>
    public string MagnetoVar { get; set; } = "";

    /// <summary>Starter switch (bool). Optional.</summary>
    public string StarterVar { get; set; } = "";

    /// <summary>Feather button (bool), for engines with full-feathering propellers. Optional.</summary>
    public string FeatherVar { get; set; } = "";
}
