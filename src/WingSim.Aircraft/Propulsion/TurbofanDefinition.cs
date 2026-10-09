namespace WingSim.Aircraft.Propulsion;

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

    /// <summary>Thrust fraction f(n) = n^ThrustExponent + IdleThrustTerm·n·(1−n), n = N1/100.</summary>
    public double ThrustExponent { get; set; } = 3.0;

    /// <summary>Keeps idle thrust realistic (≈3 % of rated at ground idle) without inflating mid-range thrust.</summary>
    public double IdleThrustTerm { get; set; } = 0.11;

    /// <summary>Thrust lapse: T/T0 = σ^DensityExponent · (1 − MachLinear·M + MachQuadratic·M²).</summary>
    public double DensityExponent { get; set; } = 1.0;
    public double MachLinear { get; set; } = 0.75;
    public double MachQuadratic { get; set; } = 0.55;

    /// <summary>TSFC = (Base + Mach·M)·√θ, in lb/(lbf·h).</summary>
    public double TsfcBase { get; set; } = 0.35;
    public double TsfcMach { get; set; } = 0.29;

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

    // ---------------------------------------------------------------- Bus wiring

    public string ThrottleVar { get; set; } = "";
    public string ReverserVar { get; set; } = "";

    /// <summary>Engine start switch: 0 = GND, 1 = OFF, 2 = CONT, 3 = FLT. Empty: always OFF.</summary>
    public string StartSwitchVar { get; set; } = "";

    /// <summary>Fuel control (start lever): 0 = CUTOFF, 1 = RUN (IDLE detent). Empty: always RUN.</summary>
    public string FuelControlVar { get; set; } = "";

    /// <summary>Ignition select: 0 = IGN L, 1 = BOTH, 2 = IGN R. Empty: BOTH.</summary>
    public string IgnitionSelectVar { get; set; } = "";

    /// <summary>Starter air available (duct pressure from APU, cross-bleed or ground cart). Empty: always available.</summary>
    public string StarterAirVar { get; set; } = "";

    /// <summary>Air/ground sensing (weight on wheels). Empty: always ground idle.</summary>
    public string GroundVar { get; set; } = "";

    /// <summary>Approach idle inputs: flap angle (deg), gear position (1 = down) and engine anti-ice (bool). Optional.</summary>
    public string FlapVar { get; set; } = "";
    public string GearVar { get; set; } = "";
    public string AntiIceVar { get; set; } = "";
}
