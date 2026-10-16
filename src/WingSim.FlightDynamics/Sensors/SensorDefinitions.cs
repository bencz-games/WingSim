namespace WingSim.FlightDynamics.Sensors;

/// <summary>
/// <c>"type": "sensor.pitot_static"</c>: the pitot probes and static sources of an aircraft (research 14 A4 §2). Positions
/// in datum coordinates (m, body axes X fwd, Y right, Z down).
/// </summary>
public sealed class PitotStaticDefinition
{
    /// <summary>Component type (the registry key).</summary>
    public string Type { get; set; } = "";

    /// <summary>Component name.</summary>
    public string Name { get; set; } = "pitot_static";

    /// <summary>Bus variable of the aircraft lift coefficient the position error depends on.</summary>
    public string LiftCoefficientVar { get; set; } = "aero.wing.cl";

    /// <summary>The pitot probes.</summary>
    public List<PitotProbeDefinition> Probes { get; set; } = [];

    /// <summary>The static sources (each one a set of cross-connected ports).</summary>
    public List<StaticSourceDefinition> StaticSources { get; set; } = [];
}

/// <summary>A pitot probe, its drain and its line to the transducer.</summary>
public sealed class PitotProbeDefinition
{
    /// <summary>Identifier: bus names <c>pitot.&lt;id&gt;.*</c>, <c>failures.pitot.&lt;id&gt;.*</c>.</summary>
    public string Id { get; set; } = "";

    /// <summary>Probe tip, datum coordinates, m.</summary>
    public double[] Position { get; set; } = [0, 0, 0];

    /// <summary>Probe axis (where the inlet points), body axes.</summary>
    public double[]? Axis { get; set; }

    /// <summary>Half-angle of the cone within which the probe recovers the full total pressure, deg (Gracey: 15–20°).</summary>
    public double InsensitiveAngleDeg { get; set; } = 17;

    /// <summary>Inlet diameter, mm.</summary>
    public double InletDiameterMm { get; set; } = 4;

    /// <summary>Drain hole diameter, mm (water drain; 0 = none).</summary>
    public double DrainDiameterMm { get; set; } = 0.6;

    /// <summary>Pressure coefficient outside the drain hole, referred to q_c (on the probe body, slightly below static) [est].</summary>
    public double DrainPressureCoefficient { get; set; } = -0.05;

    /// <summary>Line from the probe to the transducer.</summary>
    public PneumaticLineDefinition Line { get; set; } = new();
}

/// <summary>A static source: ports manifolded together, the line to the transducer and the position error.</summary>
public sealed class StaticSourceDefinition
{
    /// <summary>Identifier: bus names <c>static.&lt;id&gt;.*</c>, <c>failures.static.&lt;id&gt;.port_blocked</c>.</summary>
    public string Id { get; set; } = "";

    /// <summary>The ports (two cross-connected ones, one on each side, cancel the first-order sideslip error).</summary>
    public List<StaticPortDefinition> Ports { get; set; } = [];

    /// <summary>Line from the ports to the transducer.</summary>
    public PneumaticLineDefinition Line { get; set; } = new();

    /// <summary>Static-pressure position error of the source's ports.</summary>
    public PositionErrorDefinition PositionError { get; set; } = new();
}

/// <summary>A flush static port.</summary>
public sealed class StaticPortDefinition
{
    /// <summary>Port position, datum coordinates, m.</summary>
    public double[] Position { get; set; } = [0, 0, 0];

    /// <summary>Side of the fuselage (+1 right, −1 left) for the sideslip term; default: the sign of y.</summary>
    public double? Side { get; set; }
}

/// <summary>A pneumatic line: tube and the volume downstream of it (tube + transducer).</summary>
public sealed class PneumaticLineDefinition
{
    /// <summary>Tube length, m.</summary>
    public double LengthM { get; set; } = 1;

    /// <summary>Tube inner diameter, mm.</summary>
    public double DiameterMm { get; set; } = 4;

    /// <summary>Volume of the tube and the transducer, cm³.</summary>
    public double VolumeCm3 { get; set; } = 20;
}

/// <summary>
/// Static-pressure position error of a port, Δp_s/q_c = a₀ + a_CL·C_L + a_α·α + a_M2·M² + a_β2·β² + side·a_β·β + Σ terms
/// (research 14 A4 §2.3; β in rad).
/// </summary>
public sealed class PositionErrorDefinition
{
    /// <summary>Constant part.</summary>
    public double A0 { get; set; }

    /// <summary>Per unit of aircraft lift coefficient (the wing's bound vortex: its upwash at the ports).</summary>
    public double Cl { get; set; }

    /// <summary>Per radian of angle of attack (the fuselage's own crossflow at the ports).</summary>
    public double Alpha { get; set; }

    /// <summary>Per M² (compressibility of the local flow).</summary>
    public double Mach2 { get; set; }

    /// <summary>Per β² (rad⁻²): what remains of sideslip after cross-connection.</summary>
    public double Beta2 { get; set; }

    /// <summary>First-order sideslip term of one port (rad⁻¹), with the port's side sign; cancels in a symmetric pair.</summary>
    public double Beta { get; set; }

    /// <summary>Configuration increments (flaps, gear, speedbrakes) by bus variable.</summary>
    public List<PositionErrorTermDefinition> Terms { get; set; } = [];
}

/// <summary>A configuration increment of the position error: <c>perUnit · var</c>.</summary>
public sealed class PositionErrorTermDefinition
{
    /// <summary>Bus variable (e.g. <c>surfaces.flap.L.deg</c>, <c>gear.position</c>).</summary>
    public string Var { get; set; } = "";

    /// <summary>Increment of Δp/q_c per unit of the variable.</summary>
    public double PerUnit { get; set; }
}

/// <summary><c>"type": "sensor.aoa_vane"</c>: an angle-of-attack vane on the fuselage (research 14 A4 §3).</summary>
public sealed class AoaVaneDefinition
{
    /// <summary>Component type (the registry key).</summary>
    public string Type { get; set; } = "";

    /// <summary>Component name.</summary>
    public string Name { get; set; } = "aoa";

    /// <summary>Vane number: bus names <c>aoa.N.*</c>, failure <c>failures.aoa.N</c>.</summary>
    public int Index { get; set; } = 1;

    /// <summary>Vane pivot, datum coordinates, m.</summary>
    public double[] Position { get; set; } = [0, 0, 0];

    /// <summary>Side of the fuselage, +1 right, −1 left: sign of the sideslip term.</summary>
    public double Side { get; set; } = -1;

    /// <summary>Local flow angle per unit of the angle at the vane's position (fuselage upwash; 1.1–1.4 on a nose) [est].</summary>
    public double Upwash { get; set; } = 1.25;

    /// <summary>Installation offset, deg.</summary>
    public double OffsetDeg { get; set; }

    /// <summary>Vane angle per unit of sideslip, with <see cref="Side"/> (crossflow around the nose) [est].</summary>
    public double SideslipGain { get; set; } = 0.5;

    /// <summary>Undamped natural frequency of the vane at <see cref="ReferenceSpeedKt"/>, Hz (ω_n ∝ √q̄) [est].</summary>
    public double NaturalFrequencyHz { get; set; } = 10;

    /// <summary>Equivalent airspeed at which <see cref="NaturalFrequencyHz"/> holds, kt.</summary>
    public double ReferenceSpeedKt { get; set; } = 250;

    /// <summary>Damping ratio of the vane (aerodynamic damping and the damper) [est].</summary>
    public double Damping { get; set; } = 0.5;

    /// <summary>Equivalent airspeed below which the airflow cannot move the vane against its friction, kt [est].</summary>
    public double MinimumSpeedKt { get; set; } = 25;

    /// <summary>Mechanical range of the vane, deg (min, max).</summary>
    public double[] RangeDeg { get; set; } = [-30, 70];

    /// <summary>Offset of the <c>Bias</c> failure, deg (a vane bent on the ground: 20° on Lion Air 610 / ET302) [est].</summary>
    public double FailureBiasDeg { get; set; } = 20;

    /// <summary>Resolver resolution, deg.</summary>
    public double QuantumDeg { get; set; } = 0.044;
}

/// <summary><c>"type": "sensor.tat_probe"</c>: a total air temperature probe (research 14 A4 §3).</summary>
public sealed class TatProbeDefinition
{
    /// <summary>Component type (the registry key).</summary>
    public string Type { get; set; } = "";

    /// <summary>Component name.</summary>
    public string Name { get; set; } = "tat";

    /// <summary>Probe number: bus names <c>tat.N.*</c>, failure <c>failures.tat.N</c>.</summary>
    public int Index { get; set; } = 1;

    /// <summary>Recovery factor of the probe (Rosemount 102-type: ≈ 0.98) [verificar].</summary>
    public double Recovery { get; set; } = 0.98;

    /// <summary>Time constant of the sensing element, s [est].</summary>
    public double TimeConstant { get; set; } = 1.0;
}

/// <summary>
/// <c>"type": "sensor.inertial_unit"</c>: a strapdown inertial reference unit (an ADIRU's IR part, research 14 A4 §4):
/// navigation-grade gyros and accelerometers, the strapdown mechanisation, gyrocompass alignment and the modes.
/// </summary>
public sealed class InertialUnitDefinition
{
    /// <summary>Component type (the registry key).</summary>
    public string Type { get; set; } = "";

    /// <summary>Component name.</summary>
    public string Name { get; set; } = "iru";

    /// <summary>Unit number: bus names <c>iru.N.*</c>, failure <c>failures.ir.N</c>.</summary>
    public int Index { get; set; } = 1;

    /// <summary>Position of the unit, datum coordinates, m (its accelerometers feel the lever arm).</summary>
    public double[] Position { get; set; } = [0, 0, 0];

    /// <summary>
    /// Mode selector variable: 0 OFF, 1 ALIGN, 2 NAV, 3 ATT (registered with <see cref="ModeInitial"/>). An aircraft
    /// whose panel differs (the A320's OFF/NAV/ATT, or an IR that loses its power) has its avionics script write it.
    /// </summary>
    public string ModeVar { get; set; } = "";

    /// <summary>Initial position of the mode selector (2 = NAV: the start conditions are aligned).</summary>
    public double ModeInitial { get; set; } = 2;

    /// <summary>
    /// Static pressure variable (Pa) that damps the vertical channel (baro-inertial loop); empty: the vertical channel is
    /// damped by nothing and diverges, as an unaided INS does.
    /// </summary>
    public string StaticPressureVar { get; set; } = "";

    /// <summary>Time constant of the third-order baro-inertial loop, s [est].</summary>
    public double VerticalLoopTimeConstant { get; set; } = 60;

    /// <summary>Alignment time by |latitude|: pairs [latitude deg, seconds].</summary>
    public double[][] AlignTime { get; set; } = [[0, 600], [60, 600], [70.2, 1020], [78.25, 1020]];

    /// <summary>Highest |latitude| at which the unit aligns, deg (gyrocompassing needs Ω·cos φ).</summary>
    public double MaxAlignLatitudeDeg { get; set; } = 78.25;

    /// <summary>Displacement during the alignment that restarts it, m.</summary>
    public double AlignMotionLimitM { get; set; } = 0.5;

    /// <summary>
    /// Time from the start of an alignment after which the unit's attitude (not its heading) is valid: the levelling
    /// phase, s [est: FlightGear's A320 shows the PFD attitude 20–25 s into the alignment].
    /// </summary>
    public double AttitudeAvailableSeconds { get; set; } = 20;

    /// <summary>
    /// Time the attitude takes to erect on the accelerometers when ATT is selected without a navigation solution (an IR
    /// lost in flight), s; the attitude is flagged meanwhile [est].
    /// </summary>
    public double AttErectionSeconds { get; set; } = 30;

    /// <summary>
    /// Variable of the crew's ATT-mode heading entry, true degrees (−1 = none); empty: <c>iru.N.att_heading_entry_deg</c>.
    /// </summary>
    public string HeadingEntryVar { get; set; } = "";

    /// <summary>Error model of the inertial sensors.</summary>
    public InertialErrorDefinition Errors { get; set; } = new();

    /// <summary>Seed of the turn-on errors and the noise.</summary>
    public ulong Seed { get; set; } = 1;
}

/// <summary>
/// Error model of navigation-grade inertial sensors, 1σ per axis (ARINC 704 class, research 14 A4 §4.1 [verificar]).
/// Turn-on biases, scale factors and misalignments are drawn from the seed; the random walks are white noise.
/// </summary>
public sealed class InertialErrorDefinition
{
    /// <summary>Gyro bias, deg/h (ring laser gyros: 0.003–0.01).</summary>
    public double GyroBiasDegPerHour { get; set; } = 0.005;

    /// <summary>Angle random walk, deg/√h (0.001–0.003).</summary>
    public double GyroRandomWalkDegPerRootHour { get; set; } = 0.002;

    /// <summary>Gyro scale-factor error, ppm (1–5).</summary>
    public double GyroScaleFactorPpm { get; set; } = 2;

    /// <summary>Accelerometer bias, µg (20–50).</summary>
    public double AccelBiasMicroG { get; set; } = 30;

    /// <summary>Velocity random walk, µg/√Hz.</summary>
    public double AccelNoiseMicroGPerRootHz { get; set; } = 10;

    /// <summary>Accelerometer scale-factor error, ppm.</summary>
    public double AccelScaleFactorPpm { get; set; } = 50;

    /// <summary>Axis misalignment of the sensor triads, µrad (5–20).</summary>
    public double MisalignmentMicroRad { get; set; } = 10;
}

/// <summary><c>"type": "sensor.radio_altimeter"</c>: an FMCW radio altimeter (ARINC 707, research 14 A4 §5).</summary>
public sealed class RadioAltimeterDefinition
{
    /// <summary>Component type (the registry key).</summary>
    public string Type { get; set; } = "";

    /// <summary>Component name.</summary>
    public string Name { get; set; } = "ra";

    /// <summary>Unit number: bus names <c>ra.N.*</c>, failure <c>failures.ra.N</c>.</summary>
    public int Index { get; set; } = 1;

    /// <summary>Antenna position (belly), datum coordinates, m.</summary>
    public double[] Position { get; set; } = [0, 0, 0];

    /// <summary>Half-power half-angle of the antenna beam, deg [est: 20–30].</summary>
    public double HalfBeamDeg { get; set; } = 25;

    /// <summary>Number of rings of the beam sampling grid (beyond the centre ray).</summary>
    public int Rings { get; set; } = 4;

    /// <summary>Azimuths per ring.</summary>
    public int Azimuths { get; set; } = 12;

    /// <summary>Measurement rate, Hz (rate group).</summary>
    public double RateHz { get; set; } = 60;

    /// <summary>
    /// Aircraft installation delay, m: subtracted from the measured range so the altimeter reads about zero with the
    /// main wheels on the ground (the antenna's height on the ground).
    /// </summary>
    public double ZeroOffsetM { get; set; }

    /// <summary>Upper end of the indicating range, ft (above: no computed data).</summary>
    public double MaxIndicatedFt { get; set; } = 2500;

    /// <summary>Range at which a nadir return from land just reaches the detection threshold, ft [est].</summary>
    public double DetectionRangeFt { get; set; } = 6000;

    /// <summary>Random error (1σ), ft.</summary>
    public double NoiseFt { get; set; } = 0.3;

    /// <summary>Normalised radar cross-section of land at normal incidence (diffuse, cos² law) [est].</summary>
    public double LandSigma0 { get; set; } = 0.3;

    /// <summary>Mean-square slope of calm water (Cox–Munk, wind 0–2 m/s) for the specular return [est].</summary>
    public double WaterMeanSquareSlope { get; set; } = 0.006;
}

/// <summary>
/// <c>"type": "sensor.standby_compass"</c>: the cockpit magnetic compass, a pendulous card in fluid (research 14 A4 §4.3).
/// </summary>
public sealed class StandbyCompassDefinition
{
    /// <summary>Component type (the registry key).</summary>
    public string Type { get; set; } = "";

    /// <summary>Component name.</summary>
    public string Name { get; set; } = "standby_compass";

    /// <summary>Natural period of the card about its pivot, s [est: 2–4].</summary>
    public double PeriodS { get; set; } = 3;

    /// <summary>Damping ratio of the fluid [est: 0.3–0.6].</summary>
    public double Damping { get; set; } = 0.45;

    /// <summary>Time constant of the card's tilt toward the apparent vertical, s [est].</summary>
    public double TiltTimeConstant { get; set; } = 0.3;

    /// <summary>Largest tilt of the card before it touches the bowl, deg.</summary>
    public double MaxTiltDeg { get; set; } = 18;

    /// <summary>Deviation coefficients A, B, C, D, E (deg) of the compass card: δ = A + B sin ψ + C cos ψ + D sin 2ψ + E cos 2ψ.</summary>
    public double[] Deviation { get; set; } = [0, 0, 0, 0, 0];
}

/// <summary>
/// <c>"type": "sensor.magnetometer"</c>: a three-axis magnetometer (flux valve) in body axes, as JSBSim's
/// <c>FGMagnetometer</c>, with hard- and soft-iron errors.
/// </summary>
public sealed class MagnetometerDefinition
{
    /// <summary>Component type (the registry key).</summary>
    public string Type { get; set; } = "";

    /// <summary>Component name.</summary>
    public string Name { get; set; } = "magnetometer";

    /// <summary>Unit number: bus names <c>magnetometer.N.*</c>.</summary>
    public int Index { get; set; } = 1;

    /// <summary>Hard-iron field of the airframe at the sensor, nT, body axes.</summary>
    public double[] HardIronNt { get; set; } = [0, 0, 0];

    /// <summary>Soft-iron matrix (row-major 3×3; identity = none).</summary>
    public double[] SoftIron { get; set; } = [1, 0, 0, 0, 1, 0, 0, 0, 1];

    /// <summary>Noise (1σ), nT.</summary>
    public double NoiseNt { get; set; } = 30;

    /// <summary>Update rate of the WMM field at the aircraft, Hz.</summary>
    public double FieldRateHz { get; set; } = 1;
}

/// <summary><c>"type": "sensor.nav_receiver"</c>: a radio navigation receiver (research 14 A4 §6.2).</summary>
public sealed class NavReceiverDefinition
{
    /// <summary>Component type (the registry key).</summary>
    public string Type { get; set; } = "";

    /// <summary>Component name.</summary>
    public string Name { get; set; } = "nav";

    /// <summary>Receiver number: bus names <c>nav.N.*</c> (VHF) or <c>adf.N.*</c>, failure <c>failures.nav.N</c>/<c>failures.adf.N</c>.</summary>
    public int Index { get; set; } = 1;

    /// <summary><c>vhf</c> (VOR, localizer, the paired glide slope and DME) or <c>adf</c>.</summary>
    public string Kind { get; set; } = "vhf";

    /// <summary>Antenna position, datum coordinates, m.</summary>
    public double[] Antenna { get; set; } = [0, 0, 0];

    /// <summary>Frequency variable (MHz for VHF, kHz for ADF), registered by the receiver.</summary>
    public string FrequencyVar { get; set; } = "";

    /// <summary>Initial frequency (MHz or kHz).</summary>
    public double FrequencyInitial { get; set; }

    /// <summary>Selected course variable (VOR OBS / ILS front course), deg magnetic; empty: none.</summary>
    public string CourseVar { get; set; } = "";

    /// <summary>Output rate, Hz.</summary>
    public double RateHz { get; set; } = 20;

    /// <summary>VOR signal-in-space error of a station (1σ), deg (ICAO Annex 10: ±1.4° 95 % [verificar]).</summary>
    public double VorErrorDeg { get; set; } = 0.7;

    /// <summary>DME error (1σ), NM.</summary>
    public double DmeErrorNm { get; set; } = 0.05;

    /// <summary>Time to search and lock a DME after tuning or signal recovery, s.</summary>
    public double DmeLockTimeS { get; set; } = 1.5;
}
