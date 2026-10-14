namespace WingSim.FlightDynamics.Propulsion;

/// <summary>
/// <c>propulsion.turboshaft</c>: a single-shaft, constant-speed turboprop core (Allison T56 class) driving a
/// <see cref="PropellerComponent"/> through a reduction gear. The thermodynamic cycle is calibrated at load to
/// the rated shaft power and residual jet thrust (sea level, static, ISA, rated TIT); everything else follows
/// from the cycle. Temperatures in °C, powers in shaft horsepower, coordinator (power lever) angles in degrees.
/// </summary>
public sealed class TurboshaftDefinition
{
    public string Type { get; set; } = "";
    public string Name { get; set; } = "";

    /// <summary>Engine number: <c>engines.{index}.*</c> and the propeller of the same index.</summary>
    public int Index { get; set; } = 1;

    /// <summary>Exhaust (residual jet thrust) application point (datum) and thrust direction.</summary>
    public double[] Position { get; set; } = [0, 0, 0];
    public double[] Direction { get; set; } = [1, 0, 0];

    // ------------------------------------------------------------------ shaft

    /// <summary>Engine rpm at 100 %.</summary>
    public double RatedRpm { get; set; } = 13820;

    /// <summary>Reduction gear ratio engine rpm / propeller rpm.</summary>
    public double GearRatio { get; set; } = 13.54;

    /// <summary>Polar moment of inertia of the engine rotor (compressor, turbine, gears) at engine speed, kg·m².</summary>
    public double RotorInertia { get; set; } = 1.2;

    // ------------------------------------------------------------------ rating and cycle

    /// <summary>Rated shaft power at the propeller shaft (SL static ISA, rated TIT), hp.</summary>
    public double RatedShaftPower { get; set; } = 4600;

    /// <summary>Residual jet thrust at the rating point, N.</summary>
    public double RatedJetThrust { get; set; } = 3450;

    /// <summary>Turbine inlet temperature at the rating point (maximum rated), °C.</summary>
    public double RatedTit { get; set; } = 1077;

    public double PressureRatio { get; set; } = 9.25;
    public double CompressorEfficiency { get; set; } = 0.82;
    public double TurbineEfficiency { get; set; } = 0.88;
    public double BurnerEfficiency { get; set; } = 0.99;

    /// <summary>Combustor total-pressure loss, fraction.</summary>
    public double BurnerPressureLoss { get; set; } = 0.05;

    /// <summary>Lower heating value of the fuel, J/kg (JP-5/Jet A ≈ 43 MJ/kg).</summary>
    public double FuelHeatingValue { get; set; } = 43.0e6;

    /// <summary>Loss of compressor and turbine efficiency off the design speed: η = η₀·(1 − k·(1 − N/√θ)²).</summary>
    public double OffDesignLoss { get; set; } = 0.8;

    /// <summary>Corrected flow ∝ (N/√θ₂)^FlowSpeedExponent; pressure ratio − 1 ∝ (N/√θ₂)^PressureSpeedExponent.</summary>
    public double FlowSpeedExponent { get; set; } = 1.5;
    public double PressureSpeedExponent { get; set; } = 2.0;

    /// <summary>Inlet total-pressure recovery.</summary>
    public double RamRecovery { get; set; } = 0.97;

    /// <summary>Reduction gearbox loss: constant hp plus a fraction of the transmitted power.</summary>
    public double GearboxLossHp { get; set; } = 31;
    public double GearboxLossFraction { get; set; } = 0.005;

    /// <summary>Accessory drive load (generator, pumps) at 100 % rpm, hp (∝ N²).</summary>
    public double AccessoryHp { get; set; } = 75;

    // ------------------------------------------------------------------ fuel control

    /// <summary>Coordinator angles: maximum reverse is 0°; ground idle, flight idle (flight-idle gate), take-off.</summary>
    public double GroundIdleCoordinator { get; set; } = 9;
    public double FlightIdleCoordinator { get; set; } = 34;
    public double TakeoffCoordinator { get; set; } = 90;

    /// <summary>Scheduled TIT in the flight range [[coordinator°, °C], …] (fuel schedule + temperature datum).</summary>
    public List<double[]> TitSchedule { get; set; } = [[34, 600], [66, 940], [90, 1077]];

    /// <summary>Blade angle in the ground (beta) range [[coordinator°, blade °], …].</summary>
    public List<double[]> BetaSchedule { get; set; } = [[0, -20], [9, -5.5], [34, 13]];

    /// <summary>Fuel governor (beta range, underspeed): TIT change per % rpm error, °C/%, and integral, °C/(%·s).</summary>
    public double FuelGovernorGain { get; set; } = 60;
    public double FuelGovernorIntegral { get; set; } = 40;

    /// <summary>Fuel control minimum governing rpm in the flight range, % (adds fuel below it).</summary>
    public double MinimumGoverningRpm { get; set; } = 97;

    /// <summary>Fuel topping governor, % (cuts fuel above it).</summary>
    public double ToppingRpm { get; set; } = 105.5;

    /// <summary>Speed the fuel governor holds in the ground range (normal ground idle), %.</summary>
    public double GroundRpm { get; set; } = 98;

    /// <summary>Low-speed ground idle, % (selected by <see cref="LowRpmVar"/> in the ground range).</summary>
    public double LowRpm { get; set; } = 72;

    /// <summary>TIT slew limits of the fuel control, °C/s, and the thermocouple time constant, s.</summary>
    public double TitRiseRate { get; set; } = 300;
    public double TitFallRate { get; set; } = 600;
    public double IndicatedTitTau { get; set; } = 1.0;

    // ------------------------------------------------------------------ limits

    /// <summary>TIT limits, °C: maximum rated (5 min), military (30 min), normal rated (continuous), start limiting.</summary>
    public double TitTakeoffLimit { get; set; } = 1077;
    public double TitMilitaryLimit { get; set; } = 1049;
    public double TitContinuousLimit { get; set; } = 1010;
    public double TitStartLimit { get; set; } = 830;

    /// <summary>Speed-sensitive switch above which start limiting ends and the engine counts as running, %.</summary>
    public double RunningRpm { get; set; } = 94;

    // ------------------------------------------------------------------ start, NTS, autofeather

    /// <summary>Air-turbine starter torque at zero speed (engine shaft), N·m, falling linearly to zero at <see cref="StarterFreeRpm"/>.</summary>
    public double StarterTorque { get; set; } = 330;
    public double StarterFreeRpm { get; set; } = 80;

    /// <summary>Starter cut-out (start button pops out), %.</summary>
    public double StarterCutoutRpm { get; set; } = 60;

    /// <summary>Fuel and ignition on at this speed, %; ignition off at <see cref="IgnitionOffRpm"/>.</summary>
    public double IgnitionRpm { get; set; } = 16;
    public double IgnitionOffRpm { get; set; } = 65;

    /// <summary>Ignition-to-light-off delay, s.</summary>
    public double LightOffDelay { get; set; } = 2.0;

    /// <summary>Highest TIT the start fuel schedule allows, °C (below the start-limiting datum).</summary>
    public double StartTit { get; set; } = 800;

    /// <summary>Rotor acceleration the start fuel schedule aims for, %/s, and the limiter gain, °C per %/s per s.</summary>
    public double StartAcceleration { get; set; } = 2.2;
    public double StartAccelerationGain { get; set; } = 150;

    /// <summary>Maximum altitude for an air start, m.</summary>
    public double AirStartMaxAltitude { get; set; } = 7620;

    /// <summary>Negative torque sensing: blades driven towards feather while the shaft power is below −NtsHp.</summary>
    public double NtsHp { get; set; } = 300;

    /// <summary>Safety coupling: the reduction gear decouples (latched) below −DecoupleHp.</summary>
    public double DecoupleHp { get; set; } = 1500;

    /// <summary>Autofeather: armed above this coordinator angle with the switch on; fires below AutofeatherHp.</summary>
    public double AutofeatherCoordinator { get; set; } = 60;
    public double AutofeatherHp { get; set; } = 500;

    // ------------------------------------------------------------------ bus wiring

    /// <summary>Power lever in the flight range, 0 = flight idle .. 1 = take-off (the trim adjusts it).</summary>
    public string ThrottleVar { get; set; } = "";

    /// <summary>Power lever in the ground range, 0 = idle .. 1 = maximum reverse (on the ground only).</summary>
    public string ReverserVar { get; set; } = "";

    /// <summary>Condition lever: 0 FEATHER, 1 GROUND STOP, 2 RUN, 3 AIR START. Empty: always RUN.</summary>
    public string ConditionVar { get; set; } = "";

    /// <summary>Start button (bool, held in by its solenoid until starter cut-out).</summary>
    public string StartVar { get; set; } = "";

    /// <summary>Weight on wheels (ground range of the power lever, NTS cam-out).</summary>
    public string GroundVar { get; set; } = "";

    /// <summary>Low-speed ground idle switch (bool). Optional.</summary>
    public string LowRpmVar { get; set; } = "";

    /// <summary>Autofeather arming switch (bool). Optional.</summary>
    public string AutofeatherVar { get; set; } = "";

    /// <summary>Indicated TIT rise while a nacelle fire burns (failure <c>failures.engine.N.fire</c>), °C [est].</summary>
    public double FireTitRise { get; set; } = 50;
}
