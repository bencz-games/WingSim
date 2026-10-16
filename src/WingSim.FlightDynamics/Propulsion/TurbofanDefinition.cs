namespace WingSim.FlightDynamics.Propulsion;

/// <summary>
/// <c>propulsion.turbofan</c> parameters. Every number has a default so old packages keep loading, but an
/// aircraft package should state its engine explicitly (see the 737 MAX 8 <c>flight_model.json</c> for the
/// sources of each value). N1/N2 are in percent of the type-certificate 100 % speeds.
/// </summary>
public sealed class TurbofanDefinition
{
    public string Type { get; set; } = "";
    public string Name { get; set; } = "";

    /// <summary>Engine number used in variable names (engines.{index}.*).</summary>
    public int Index { get; set; } = 1;

    /// <summary>Thrust application point (datum) and direction (body axes).</summary>
    public double[] Position { get; set; } = [0, 0, 0];
    public double[] Direction { get; set; } = [1, 0, 0];

    /// <summary>Sea-level static rated takeoff thrust, N.</summary>
    public double RatedThrust { get; set; }

    // ---------------------------------------------------------------- FADEC idle schedule and limits

    /// <summary>Ground idle N1 at sea level, %.</summary>
    public double IdleN1 { get; set; } = 22;

    /// <summary>Minimum flight idle N1 at sea level (in the air, clean), %.</summary>
    public double FlightIdleN1 { get; set; } = 25;

    /// <summary>Approach idle N1 at sea level (in the air with landing flaps, gear down or anti-ice), %.</summary>
    public double ApproachIdleN1 { get; set; } = 31;

    /// <summary>Every idle rises with altitude: additional N1 per 10 km (FADEC keeps core speed up).</summary>
    public double IdleN1PerTenKm { get; set; } = 8;

    public double MaxN1 { get; set; } = 101;

    /// <summary>Flap angle (deg) from which the FADEC selects approach idle in flight.</summary>
    public double ApproachIdleFlapDeg { get; set; } = 15;

    /// <summary>Seconds after touchdown before approach idle drops to ground idle.</summary>
    public double GroundIdleDelay { get; set; } = 4;

    /// <summary>N1 rpm at 100 %.</summary>
    public double N1Rpm100 { get; set; } = 3894;

    /// <summary>N2 rpm at 100 %.</summary>
    public double N2Rpm100 { get; set; } = 17167;

    /// <summary>Running core speed: N2 = N2Offset + N2PerN1·N1 (steady-state working line).</summary>
    public double N2Offset { get; set; } = 51;
    public double N2PerN1 { get; set; } = 0.47;

    // ---------------------------------------------------------------- Spool dynamics (running)

    /// <summary>
    /// FADEC acceleration schedule, %N1/s: SpoolAccelMax / (1 + SpoolAccelLowSpeed·(1 − N1/100)^SpoolAccelExponent
    /// + SpoolAccelAltitude·(1 − σ)). Little excess torque at low rotor speed makes the first seconds out of idle
    /// slow (the shape of JSBSim's FGSpoolUp), thin air slows it further.
    /// </summary>
    public double SpoolAccelMax { get; set; } = 40;
    public double SpoolAccelLowSpeed { get; set; } = 100;
    public double SpoolAccelExponent { get; set; } = 8;
    public double SpoolAccelAltitude { get; set; } = 1.0;

    /// <summary>Governor time constant near the N1 target (s) and the deceleration limit (%N1/s).</summary>
    public double SpoolGovernorTau { get; set; } = 0.5;
    public double SpoolDecelMax { get; set; } = 15;
    public double SpoolDecelTau { get; set; } = 1.2;

    // ---------------------------------------------------------------- Thrust and fuel

    /// <summary>
    /// Thrust fraction f(n) = n^k + IdleThrustTerm·n·(1−n), k = ThrustExponent + <see cref="ThrustExponentMach"/>·M². Without
    /// a <see cref="Rating"/> n = N1/100; with one, n is the corrected fan speed N1/√θ_t2 over
    /// <see cref="ThrustCorrectedN1"/>.
    /// </summary>
    public double ThrustExponent { get; set; } = 3.0;

    /// <summary>
    /// Growth of the thrust exponent with Mach (k = ThrustExponent + ThrustExponentMach·M²). At cruise Mach the net thrust
    /// of a high-bypass fan is the difference of the gross thrust and the ram drag of its airflow, both growing with the fan
    /// speed: the difference grows several times faster than either, so a 1 % change of N1 moves the net thrust by ≈ 5 %
    /// there against ≈ 3 % at take-off (Walsh &amp; Fletcher, <i>Gas Turbine Performance</i>, §7.2, net thrust =
    /// gross − ram drag). 0 (default): the exponent does not change with Mach.
    /// </summary>
    public double ThrustExponentMach { get; set; }

    /// <summary>
    /// Corrected N1 (%) at which the engine makes <see cref="RatedThrust"/> at sea level, static (f(1) = 1). 100 (default)
    /// makes the 100 % speed the rated thrust; a fan whose take-off rating sits below its 100 % speed (the CFM56-5B4: ≈ 89 %
    /// N1 at sea level, 15 °C) gives its own value, so the N1 the cockpit shows is the engine's.
    /// </summary>
    public double ThrustCorrectedN1 { get; set; } = 100;

    /// <summary>Keeps idle thrust realistic (≈3 % of rated at ground idle) without inflating mid-range thrust.</summary>
    public double IdleThrustTerm { get; set; } = 0.11;

    /// <summary>
    /// Without a <see cref="Rating"/> (legacy): T/T0 = σ^DensityExponent · (1 − MachLinear·M + MachQuadratic·M²).
    /// With one: T = RatedThrust · δ · f(N1c) · (1 − MachLinear·M + MachQuadratic·M²) and DensityExponent is unused.
    /// </summary>
    public double DensityExponent { get; set; } = 1.0;
    public double MachLinear { get; set; } = 0.75;
    public double MachQuadratic { get; set; } = 0.55;

    /// <summary>Cubic term of the Mach lapse, subtracted: (1 − MachLinear·M + MachQuadratic·M² − MachCubic·M³). 0 by default.</summary>
    public double MachCubic { get; set; }

    /// <summary>TSFC = (Base + Mach·M)·√θ, in lb/(lbf·h).</summary>
    public double TsfcBase { get; set; } = 0.35;
    public double TsfcMach { get; set; } = 0.29;

    /// <summary>
    /// Part-power TSFC: the specific consumption is multiplied by 1 + TsfcThrustSlope·(F/(δ·RatedThrust) − 1), so a
    /// turbofan burns relatively less per newton at part power (component efficiencies near the design point, cf. the
    /// ICAO Engine Emissions Databank LTO points: CFM56-5B4/3 0.336 lb/(lbf·h) at 100 %, 0.310 at 30 %). 0 (default):
    /// constant TSFC.
    /// </summary>
    public double TsfcThrustSlope { get; set; }

    /// <summary>Minimum (idle) fuel flow at sea level, kg/h.</summary>
    public double IdleFuelFlow { get; set; } = 320;

    public double ReverserEfficiency { get; set; } = 0.40;
    public double ReverserMaxN1 { get; set; } = 82;
    public double ReverserTransitTime { get; set; } = 2.0;

    /// <summary>Low-pressure spool polar moment of inertia, kg·m² (gyroscopic coupling).</summary>
    public double SpoolInertia { get; set; } = 30;

    // ---------------------------------------------------------------- Start, windmill, relight

    /// <summary>Maximum N2 the air starter can motor the core to (dry motoring), %, and its spin-up time constant, s.</summary>
    public double StarterMaxN2 { get; set; } = 28;
    public double StarterTau { get; set; } = 8;

    /// <summary>N2 at which the starter cuts out and the GND start switch releases to OFF, %.</summary>
    public double StarterCutoutN2 { get; set; } = 56;

    /// <summary>Minimum N2 for a light-off on a ground (starter) start, %, and the ignition-to-light-off delay, s.</summary>
    public double LightOffMinN2 { get; set; } = 20;
    public double LightOffDelay { get; set; } = 2.5;

    /// <summary>Core acceleration from light-off to idle, %N2/s, with and without starter assistance.</summary>
    public double StartAccelRate { get; set; } = 1.3;
    public double StartAccelRateWindmill { get; set; } = 0.9;

    /// <summary>Rundown time constants after combustion stops, s (core, fan).</summary>
    public double CoreRundownTau { get; set; } = 10;
    public double FanRundownTau { get; set; } = 6;

    /// <summary>Windmilling: N1 and N2 per unit Mach with the engine not running, and the fan drag area, m².</summary>
    public double WindmillN1PerMach { get; set; } = 32;
    public double WindmillN2PerMach { get; set; } = 30;
    public double WindmillDragArea { get; set; } = 0.6;

    // ---------------------------------------------------------------- Failures (failures.engine.N.*, research 14 A1 §3.3)

    /// <summary>
    /// Drag area of a seized fan relative to a windmilling one (<see cref="WindmillDragArea"/>). A locked disc blocks
    /// the bypass duct; ≈ 2 [est] (ESDU 81009 gives the windmilling drag; the locked-rotor ratio is to be checked).
    /// </summary>
    public double SeizedDragFactor { get; set; } = 2.0;

    /// <summary>Time constant of the rotors stopping after a seizure, s: N1 below 1 % within ≈ 2 s [est].</summary>
    public double SeizeTau { get; set; } = 0.4;

    /// <summary>EGT rise while a nacelle fire burns, °C [est].</summary>
    public double FireEgtRise { get; set; } = 80;

    /// <summary>EGT rise for the same N1 at a total loss of the power range (a degraded core), °C [est].</summary>
    public double DegradedEgtRise { get; set; } = 150;

    /// <summary>In-flight start envelope: maximum altitude (m) and minimum windmill N2 for a relight, %.</summary>
    public double RelightMaxAltitude { get; set; } = 9144;
    public double WindmillRelightMinN2 { get; set; } = 11;

    /// <summary>FADEC automatic relight: ignition is switched on when a flame-out is detected.</summary>
    public bool AutoRelight { get; set; } = true;

    // ---------------------------------------------------------------- EGT

    /// <summary>Steady running EGT = OAT + EgtBase + EgtPerN1·N1, °C; first-order response with EgtTau, s.</summary>
    public double EgtBase { get; set; } = 300;
    public double EgtPerN1 { get; set; } = 5.2;
    public double EgtTau { get; set; } = 2.0;

    /// <summary>Extra EGT at the middle of a start (light-off peak), °C, and cool-down time constant after shutdown, s.</summary>
    public double EgtStartPeak { get; set; } = 250;
    public double EgtCoolTau { get; set; } = 40;

    /// <summary>Indicated EGT limits, °C: start, take-off (5 min) and maximum continuous.</summary>
    public double EgtStartLimit { get; set; } = 753;
    public double EgtTakeoffLimit { get; set; } = 1038;
    public double EgtContinuousLimit { get; set; } = 1013;

    // ---------------------------------------------------------------- Thrust rating (FADEC/EEC)

    /// <summary>
    /// Flat-rated thrust management. Null (the default) keeps the legacy model: full throttle is
    /// <see cref="MaxN1"/> and thrust lapses with density, so a hot day costs thrust at once. With a rating the
    /// engine is modelled in corrected parameters and full throttle is the rated thrust for the conditions.
    /// </summary>
    public TurbofanRatingDefinition? Rating { get; set; }

    /// <summary>
    /// Airbus thrust levers (FADEC thrust lever angle → rating): the lever's detents select the rating it commands
    /// (CL = maximum climb, FLX/MCT = flexible take-off or maximum continuous, TOGA = take-off/go-around) and the N1
    /// between two detents is interpolated. Null (the default): the lever spans idle to the full take-off rating
    /// linearly and the rating mode comes from <see cref="RatingModeVar"/> (Boeing).
    /// </summary>
    public TurbofanLeverDetentsDefinition? LeverDetents { get; set; }

    /// <summary>Thrust rating reference for the N1 limit: 0 = TO, 1 = CLB, 2 = CON (MCT), 3 = GA. Empty: TO on the ground, CLB in the air.</summary>
    public string RatingModeVar { get; set; } = "";

    /// <summary>Assumed temperature (°C) for a reduced take-off (ATM / FLEX); values at or below OAT are ignored. Empty: none.</summary>
    public string AssumedTemperatureVar { get; set; } = "";

    /// <summary>Fixed take-off derate as a thrust fraction (0.1 = TO-1 "−10 %"). Empty: none.</summary>
    public string DerateVar { get; set; } = "";

    // ---------------------------------------------------------------- Bus wiring

    public string ThrottleVar { get; set; } = "";
    /// <summary>Reverse thrust lever (0..1). Empty or absent: the engine has no thrust reverser.</summary>
    public string ReverserVar { get; set; } = "";

    /// <summary>Engine start switch: 0 = GND, 1 = OFF, 2 = CONT, 3 = FLT. Empty: always OFF.</summary>
    public string StartSwitchVar { get; set; } = "";

    /// <summary>Fuel control (start lever): 0 = CUTOFF, 1 = RUN (IDLE detent). Empty: always RUN.</summary>
    public string FuelControlVar { get; set; } = "";

    /// <summary>Ignition select: 0 = IGN L, 1 = BOTH, 2 = IGN R. Empty: BOTH.</summary>
    public string IgnitionSelectVar { get; set; } = "";

    /// <summary>
    /// Engine fuel shutoff valve closed when ≥ 0.5 (the engine fire switch pulled on a 737, the ENG FIRE pushbutton on an
    /// A320): no fuel reaches the engine whatever the start lever says. Empty: the valve is always open.
    /// </summary>
    public string FuelShutoffVar { get; set; } = "";

    /// <summary>Starter air available (duct pressure from APU, cross-bleed or ground cart). Empty: always available.</summary>
    public string StarterAirVar { get; set; } = "";

    /// <summary>Air/ground sensing (weight on wheels). Empty: always ground idle.</summary>
    public string GroundVar { get; set; } = "";

    /// <summary>Approach idle inputs: flap angle (deg), gear position (1 = down) and engine anti-ice (bool). Optional.</summary>
    public string FlapVar { get; set; } = "";
    public string GearVar { get; set; } = "";
    public string AntiIceVar { get; set; } = "";
}

/// <summary>
/// Thrust ratings of a flat-rated turbofan, as the EEC/FADEC schedules them: a corrected fan speed
/// N1c = N1/√θ_t2 per rating that rises with pressure altitude, held constant (thrust "flat") up to the corner
/// point temperature ISA + <see cref="FlatRatedIsaDeviation"/>, above which the hot-section temperature limit
/// makes the thrust fall by <see cref="HotDayThrustLapse"/> per kelvin. Every value has a default so a package
/// can enable the model with <c>"rating": {}</c> and refine it from its engine's data.
/// </summary>
/// <remarks>
/// Corrected parameters (F/δ, N/√θ at the fan face) are the standard similarity of gas-turbine performance
/// (Walsh &amp; Fletcher, <i>Gas Turbine Performance</i>, ch. 4; Saravanamuttoo et al., <i>Gas Turbine Theory</i>,
/// §8.1); the flat-rating / corner-point structure is that of every modern turbofan TCDS (e.g. EASA E.115 note 2
/// "sea level corner point conditions") and of BADA 3's maximum-thrust model (C_Tc4 = flat-rating ΔT,
/// C_Tc5 = thrust slope above it, EUROCONTROL BADA 3.x User Manual §3.7).
/// </remarks>
public sealed class TurbofanRatingDefinition
{
    /// <summary>Corner point: thrust is flat up to ISA + this deviation (K) at every pressure altitude.</summary>
    public double FlatRatedIsaDeviation { get; set; } = 15;

    /// <summary>Thrust lost per kelvin above the corner point (fraction of the flat-rated thrust).</summary>
    public double HotDayThrustLapse { get; set; } = 0.01;

    /// <summary>Corrected N1 (%) of the take-off rating at sea level, static. 100 makes <c>ratedThrust</c> the SL static rating.</summary>
    public double TakeoffCorrectedN1 { get; set; } = 100;

    /// <summary>Corrected N1 (%) of the maximum continuous rating at sea level.</summary>
    public double ContinuousCorrectedN1 { get; set; } = 99;

    /// <summary>Corrected N1 (%) of the maximum climb rating at sea level.</summary>
    public double ClimbCorrectedN1 { get; set; } = 96;

    /// <summary>Rise of every rated corrected N1 with pressure altitude, % per 1 000 ft (sets the take-off thrust lapse with δ).</summary>
    public double CorrectedN1PerKft { get; set; } = 0.25;

    /// <summary>
    /// The take-off rating's corrected N1 (%) by pressure altitude (ft), [[ft, %], …], as the EEC schedules it; replaces
    /// <see cref="TakeoffCorrectedN1"/> + <see cref="CorrectedN1PerKft"/> for this rating. Null: the linear rise.
    /// </summary>
    public List<double[]>? TakeoffCorrectedN1Altitude { get; set; }

    /// <summary>The maximum continuous rating's corrected N1 by pressure altitude, as <see cref="TakeoffCorrectedN1Altitude"/>.</summary>
    public List<double[]>? ContinuousCorrectedN1Altitude { get; set; }

    /// <summary>The maximum climb rating's corrected N1 by pressure altitude, as <see cref="TakeoffCorrectedN1Altitude"/>.</summary>
    public List<double[]>? ClimbCorrectedN1Altitude { get; set; }

    /// <summary>Corrected fan speed limit, % (aerodynamic limit of the fan at cold, high conditions).</summary>
    public double MaxCorrectedN1 { get; set; } = 103;

    /// <summary>Largest thrust reduction an assumed temperature may give (FAA AC 25-13: 25 %).</summary>
    public double MaxAssumedTemperatureReduction { get; set; } = 0.25;
}

/// <summary>
/// Thrust lever detents of an Airbus FADEC (A320 FCOM DSC-70, "thrust levers"): lever positions (0 = IDLE, 1 = TOGA) of
/// the CL and FLX/MCT detents. In the FLX/MCT detent the engine flies the flexible take-off N1 when an assumed (FLEX)
/// temperature above the OAT is set and the take-off began there, and the maximum continuous N1 otherwise; the FLX
/// selection holds until the lever leaves the detent.
/// </summary>
public sealed class TurbofanLeverDetentsDefinition
{
    /// <summary>Lever position of the CL (maximum climb) detent.</summary>
    public double Climb { get; set; } = 0.5;

    /// <summary>Lever position of the FLX/MCT detent.</summary>
    public double FlexContinuous { get; set; } = 0.778;

    /// <summary>Half-width of a detent: a lever within it commands exactly the detent's rating.</summary>
    public double Capture { get; set; } = 0.02;
}
