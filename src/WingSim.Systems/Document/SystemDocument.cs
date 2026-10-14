using System.Text.Json.Serialization;

namespace WingSim.Systems.Document;

/// <summary>
/// One systems file of a package (<c>systems/*.json</c>, schema <c>wingsim.systems/1</c>): the channels of a JSBSim
/// <c>&lt;system&gt;</c> file or the rules of a FlightGear <c>&lt;autopilot&gt;</c>/<c>&lt;property-rule&gt;</c> file,
/// with every property already renamed to its bus variable (research 14 A2 §3.1). Written by <c>tools/fgimport</c>,
/// compiled by <see cref="Runtime.SystemGraph"/>. The format keeps the source's structure (one channel per
/// <c>&lt;channel&gt;</c>, blocks in file order, conditions in JSBSim's textual form) so an import diffs line by line
/// against the XML it came from.
/// </summary>
public sealed class SystemDocument
{
    /// <summary>The schema identifier every document carries.</summary>
    public const string SchemaId = "wingsim.systems/1";

    /// <summary>Kind of a document made from a JSBSim <c>&lt;system&gt;</c>/<c>&lt;flight_control&gt;</c> file.</summary>
    public const string JsbsimKind = "jsbsim";

    /// <summary>Kind of a document made from FlightGear property rules (<c>&lt;autopilot&gt;</c>, <c>&lt;property-rule&gt;</c>).</summary>
    public const string FgRulesKind = "fg-rules";

    /// <summary>Schema identifier (<see cref="SchemaId"/>).</summary>
    public string Schema { get; set; } = SchemaId;

    /// <summary>Name of the system (the source file name without extension).</summary>
    public string Name { get; set; } = "";

    /// <summary>Where the data came from (file and revision), for traceability and credits.</summary>
    public string? Source { get; set; }

    /// <summary>Licence of the source data (e.g. <c>GPL-2.0-only</c>); the derived JSON inherits it.</summary>
    public string? Licence { get; set; }

    /// <summary><see cref="JsbsimKind"/> or <see cref="FgRulesKind"/>.</summary>
    public string Kind { get; set; } = JsbsimKind;

    /// <summary>
    /// The rate the source was written for, Hz: 120 for JSBSim systems (FlightGear runs JSBSim at 120 Hz), the rate group
    /// the property rules run in for FlightGear rules (they run per frame in FlightGear; 60 Hz here, deterministic).
    /// A channel runs every <see cref="ChannelSpec.Execrate"/> periods of this rate.
    /// </summary>
    public double BaseRateHz { get; set; } = 120;

    /// <summary>Properties the file declares (<c>&lt;property value="…"&gt;</c>), with their initial values.</summary>
    public List<PropertyDeclaration> Properties { get; set; } = [];

    /// <summary>Channels, executed in order.</summary>
    public List<ChannelSpec> Channels { get; set; } = [];
}

/// <summary>A declared variable and its initial value.</summary>
public sealed class PropertyDeclaration
{
    /// <summary>Bus variable name.</summary>
    public string Name { get; set; } = "";

    /// <summary>Initial value.</summary>
    public double Initial { get; set; }

    /// <summary>The source property path (traceability; optional).</summary>
    public string? Source { get; set; }
}

/// <summary>A JSBSim <c>&lt;channel&gt;</c> (or the rule list of a FlightGear file): blocks executed in order.</summary>
public sealed class ChannelSpec
{
    /// <summary>Channel name.</summary>
    public string Name { get; set; } = "";

    /// <summary>
    /// Execution period in periods of <see cref="SystemDocument.BaseRateHz"/> (JSBSim <c>execrate</c>; 1 = every
    /// frame). The blocks see a time step of <c>Execrate / BaseRateHz</c>.
    /// </summary>
    public int Execrate { get; set; } = 1;

    /// <summary>Variable that enables the channel (JSBSim <c>execute=</c>), or null.</summary>
    public string? Enable { get; set; }

    /// <summary>The blocks, in execution order.</summary>
    public List<BlockSpec> Blocks { get; set; } = [];
}

/// <summary>
/// One block: a JSBSim FCS component (<see cref="Op"/> = the JSBSim element name, e.g. <c>switch</c>,
/// <c>fcs_function</c>, <c>actuator</c>) or a FlightGear rule (<c>fg_filter</c>, <c>fg_flipflop</c>, <c>fg_logic</c>,
/// <c>fg_pid</c>, <c>fg_pi_simple</c>, <c>fg_predict</c>). Only the fields of its kind are set; everything else is
/// omitted from the JSON. Semantics per kind: <c>docs/AIRCRAFT_PACKAGES.md</c> "Systems".
/// </summary>
public sealed class BlockSpec
{
    /// <summary>Block kind.</summary>
    public string Op { get; set; } = "";

    /// <summary>Name in the source (traceability).</summary>
    public string? Name { get; set; }

    /// <summary>Output variables (the component's own property and its <c>&lt;output&gt;</c>s).</summary>
    [JsonConverter(typeof(CompactStringListConverter))]
    public List<string>? Out { get; set; }

    /// <summary>JSBSim inputs: variable names, a leading <c>-</c> negates.</summary>
    [JsonConverter(typeof(CompactStringListConverter))]
    public List<string>? In { get; set; }

    // ---- switch -------------------------------------------------------------------------------------------------

    /// <summary>Switch: value when no test passes (absent = 0).</summary>
    public Param? Default { get; set; }

    /// <summary>Switch: tests in order; the first that passes sets the output.</summary>
    public List<SwitchTest>? Tests { get; set; }

    // ---- fcs_function ---------------------------------------------------------------------------------------------

    /// <summary>fcs_function: the expression.</summary>
    public Expr? Function { get; set; }

    // ---- common ---------------------------------------------------------------------------------------------------

    /// <summary>Output limits (JSBSim <c>&lt;clipto&gt;</c>).</summary>
    public ClipSpec? Clip { get; set; }

    /// <summary>Gain (pure_gain, scheduled_gain, aerosurface_scale, deadband, sensor).</summary>
    public Param? Gain { get; set; }

    /// <summary>Constant bias (summer, actuator, sensor).</summary>
    public double? Bias { get; set; }

    /// <summary>Transport delay in frames of the channel (actuator, sensor, switch).</summary>
    public int? Delay { get; set; }

    /// <summary>Lookup table (scheduled_gain).</summary>
    public TableSpec? Table { get; set; }

    // ---- aerosurface_scale ----------------------------------------------------------------------------------------

    /// <summary>aerosurface_scale: input domain [min, max] (default [-1, 1]).</summary>
    [JsonConverter(typeof(CompactDoubleListConverter))]
    public List<double>? Domain { get; set; }

    /// <summary>aerosurface_scale: output range [min, max].</summary>
    [JsonConverter(typeof(CompactDoubleListConverter))]
    public List<double>? Range { get; set; }

    /// <summary>aerosurface_scale: scale each side of zero separately (default true).</summary>
    public bool? ZeroCentered { get; set; }

    // ---- deadband -------------------------------------------------------------------------------------------------

    /// <summary>deadband: total width.</summary>
    public Param? Width { get; set; }

    // ---- filters --------------------------------------------------------------------------------------------------

    /// <summary>Filter coefficient C1 (lag, washout, lead-lag, second order).</summary>
    public Param? C1 { get; set; }

    /// <summary>Filter coefficient C2.</summary>
    public Param? C2 { get; set; }

    /// <summary>Filter coefficient C3.</summary>
    public Param? C3 { get; set; }

    /// <summary>Filter coefficient C4.</summary>
    public Param? C4 { get; set; }

    /// <summary>Filter coefficient C5.</summary>
    public Param? C5 { get; set; }

    /// <summary>Filter coefficient C6.</summary>
    public Param? C6 { get; set; }

    // ---- pid / integrator -----------------------------------------------------------------------------------------

    /// <summary>PID proportional gain.</summary>
    public Param? Kp { get; set; }

    /// <summary>PID integral gain.</summary>
    public Param? Ki { get; set; }

    /// <summary>PID derivative gain.</summary>
    public Param? Kd { get; set; }

    /// <summary>PID integration rule: <c>rect</c>, <c>trap</c>, <c>ab2</c> (default with a <c>ki</c>), <c>ab3</c>.</summary>
    public string? Integrator { get; set; }

    /// <summary>PID: the ISA (<c>type="standard"</c>) form, Kp·(e + I + Kd·ė).</summary>
    public bool? Standard { get; set; }

    /// <summary>PID: integrator hold (|x| ≥ 1e-6) and reset (x &lt; 0) variable.</summary>
    public string? Trigger { get; set; }

    /// <summary>PID: derivative of the input from this variable instead of the backward difference.</summary>
    public string? Pvdot { get; set; }

    // ---- actuator -------------------------------------------------------------------------------------------------

    /// <summary>Actuator: rate limit when the output increases, units/s.</summary>
    public Param? RateUp { get; set; }

    /// <summary>Actuator: rate limit when the output decreases, units/s (positive number).</summary>
    public Param? RateDown { get; set; }

    /// <summary>Actuator and sensor: first-order lag as a bandwidth, 1/s (JSBSim's <c>&lt;lag&gt;</c>, Tustin).</summary>
    public Param? Lag { get; set; }

    /// <summary>Actuator: deadband width.</summary>
    public double? Deadband { get; set; }

    /// <summary>Actuator: hysteresis width.</summary>
    public double? Hysteresis { get; set; }

    /// <summary>
    /// Actuator and sensor: failure variable (research 14 A1 contract, <c>failures.&lt;system&gt;.&lt;item&gt;.mode</c>):
    /// actuator 1 = zero, 2 = hard-over, 3 = stuck (the <see cref="Sdk.Control.ActuatorFailure"/> numbers); sensor
    /// 1 = stuck, 5 = railed high, 8 = railed low. Absent: the block cannot fail.
    /// </summary>
    public string? Failure { get; set; }

    // ---- sensor ---------------------------------------------------------------------------------------------------

    /// <summary>Sensor noise.</summary>
    public NoiseSpec? Noise { get; set; }

    /// <summary>Sensor drift rate, units/s.</summary>
    public double? DriftRate { get; set; }

    /// <summary>Sensor quantisation.</summary>
    public QuantizationSpec? Quantization { get; set; }

    /// <summary>Accelerometer/gyro/magnetometer: measuring axis 1 = X, 2 = Y, 3 = Z.</summary>
    public int? Axis { get; set; }

    /// <summary>Accelerometer/gyro/magnetometer: orientation roll, pitch, yaw, rad.</summary>
    [JsonConverter(typeof(CompactDoubleListConverter))]
    public List<double>? Orientation { get; set; }

    /// <summary>Accelerometer/magnetometer: location in structural axes, in.</summary>
    [JsonConverter(typeof(CompactDoubleListConverter))]
    public List<double>? Location { get; set; }

    // ---- kinematic ------------------------------------------------------------------------------------------------

    /// <summary>Kinematic: detent positions.</summary>
    [JsonConverter(typeof(CompactDoubleListConverter))]
    public List<double>? Detents { get; set; }

    /// <summary>Kinematic: transit time to each detent from the one below, s (first is unused).</summary>
    [JsonConverter(typeof(CompactDoubleListConverter))]
    public List<double>? Times { get; set; }

    /// <summary>Kinematic: the input is a position, not a fraction of the last detent.</summary>
    public bool? NoScale { get; set; }

    // ---- angle / waypoint -----------------------------------------------------------------------------------------

    /// <summary>Unit of the output: <c>DEG</c>/<c>RAD</c> (angle, waypoint heading), <c>FT</c>/<c>M</c> (waypoint distance).</summary>
    public string? Unit { get; set; }

    /// <summary>Angle, waypoint: variables of the source/target angles or coordinates with their units.</summary>
    public List<UnitVariable>? Operands { get; set; }

    // ---- distributor ----------------------------------------------------------------------------------------------

    /// <summary>Distributor: only the first passing case is applied.</summary>
    public bool? Exclusive { get; set; }

    /// <summary>Distributor: cases.</summary>
    public List<DistributorCase>? Cases { get; set; }

    // ---- linear_actuator ------------------------------------------------------------------------------------------

    /// <summary>Linear actuator: named parameters (<c>set</c>, <c>reset</c>, <c>versus</c>, <c>bias</c>).</summary>
    public Dictionary<string, Param>? Settings { get; set; }

    // ---- FlightGear rules -----------------------------------------------------------------------------------------

    /// <summary>FlightGear filter type (<c>gain</c>, <c>exponential</c>, <c>noise-spike</c>…) or flip-flop type (<c>RS</c>, <c>monostable</c>…).</summary>
    public string? Type { get; set; }

    /// <summary>FlightGear: the rule's <c>&lt;input&gt;</c> list (the first enabled one is used).</summary>
    public List<FgValue>? Inputs { get; set; }

    /// <summary>FlightGear: <c>&lt;reference&gt;</c> list (subtracted from the input; set point of the controllers).</summary>
    public List<FgValue>? Reference { get; set; }

    /// <summary>FlightGear: output lower limit list (<c>&lt;min&gt;</c>/<c>&lt;u_min&gt;</c>).</summary>
    public List<FgValue>? Min { get; set; }

    /// <summary>FlightGear: output upper limit list (<c>&lt;max&gt;</c>/<c>&lt;u_max&gt;</c>).</summary>
    public List<FgValue>? Max { get; set; }

    /// <summary>FlightGear: periodic output range (<c>&lt;period&gt;</c>).</summary>
    public FgPeriod? Period { get; set; }

    /// <summary>FlightGear: named value lists of the rule (<c>gain</c>, <c>filter-time</c>, <c>Kp</c>, <c>time</c>…).</summary>
    public Dictionary<string, List<FgValue>>? Params { get; set; }

    /// <summary>FlightGear: scalar settings (<c>alpha</c>, <c>beta</c>, <c>gamma</c>, <c>Ts</c>, <c>startup-its</c>…).</summary>
    public Dictionary<string, double>? Constants { get; set; }

    /// <summary>
    /// FlightGear logic and flip-flop inputs (<c>S</c>, <c>R</c>, <c>J</c>, <c>K</c>, <c>D</c>, <c>clock</c>, or the
    /// logic input names) in ordinal name order, as FlightGear keeps them (a logic uses the first).
    /// </summary>
    public List<NamedCondition>? Conditions { get; set; }

    /// <summary>FlightGear logic and flip-flop outputs, in name order.</summary>
    public List<DigitalOutput>? DigitalOutputs { get; set; }

    /// <summary>FlightGear logic/flip-flop: invert the output.</summary>
    public bool? Inverted { get; set; }

    /// <summary>FlightGear: enable condition of the rule.</summary>
    public FgEnable? Enable { get; set; }

    /// <summary>FlightGear: <c>update-interval-secs</c> (the rule runs when this much time has accumulated).</summary>
    public double? Interval { get; set; }

    /// <summary>FlightGear analog rules: write the output back to the active input while disabled.</summary>
    public bool? FeedbackIfDisabled { get; set; }

    /// <summary>FlightGear filters: state on enable, <c>input</c> (default), <c>output</c> or <c>none</c>.</summary>
    public string? InitializeTo { get; set; }
}

/// <summary>A JSBSim switch test: the condition and the value it selects.</summary>
public sealed class SwitchTest
{
    /// <summary>The value when the condition passes (number or variable).</summary>
    public Param Value { get; set; }

    /// <summary>The condition (JSBSim <c>&lt;test logic=…&gt;</c>).</summary>
    public JsbCondition Condition { get; set; } = new();
}

/// <summary>
/// A JSBSim condition (<c>FGCondition</c>): a comparison in JSBSim's textual form <c>"a op b"</c>
/// (<c>op</c> ∈ <c>eq ne lt le gt ge == != &lt; &lt;= &gt; &gt;=</c>, <c>a</c> a variable, <c>b</c> a number or a
/// variable, either variable negated with a leading <c>-</c>), or a group of conditions joined by <c>and</c>/<c>or</c>.
/// JSON: a string, or <c>{"or": [...]}</c> / <c>{"and": [...]}</c>.
/// </summary>
[JsonConverter(typeof(JsbConditionConverter))]
public sealed class JsbCondition
{
    /// <summary>The comparison text, for a leaf.</summary>
    public string? Text { get; set; }

    /// <summary>True for OR groups, false for AND groups (JSBSim's default).</summary>
    public bool Or { get; set; }

    /// <summary>Group members (empty for a leaf).</summary>
    public List<JsbCondition> Children { get; set; } = [];
}

/// <summary>Output limits: <c>min</c>/<c>max</c> (numbers or variables); <c>cyclic</c> wraps instead of clamping.</summary>
public sealed class ClipSpec
{
    /// <summary>Lower limit.</summary>
    public Param Min { get; set; }

    /// <summary>Upper limit.</summary>
    public Param Max { get; set; }

    /// <summary>Wrap into [min, max) instead of clamping.</summary>
    public bool? Cyclic { get; set; }
}

/// <summary>Sensor noise (JSBSim <c>&lt;noise variation=… distribution=…&gt;</c>).</summary>
public sealed class NoiseSpec
{
    /// <summary>Amplitude: a fraction of the signal (<see cref="Absolute"/> false) or in signal units.</summary>
    public double Variance { get; set; }

    /// <summary>Absolute (true) or percent (false, JSBSim's default) noise.</summary>
    public bool? Absolute { get; set; }

    /// <summary>Gaussian (true) or uniform (false, JSBSim's default) distribution.</summary>
    public bool? Gaussian { get; set; }
}

/// <summary>Sensor quantisation: <c>2^bits</c> steps over [min, max].</summary>
public sealed class QuantizationSpec
{
    /// <summary>Number of bits.</summary>
    public int Bits { get; set; }

    /// <summary>Lower end of the range.</summary>
    public double Min { get; set; }

    /// <summary>Upper end of the range.</summary>
    public double Max { get; set; }

    /// <summary>Variable that receives the quantised count (optional).</summary>
    public string? Out { get; set; }
}

/// <summary>A variable with an angle or length unit (angle and waypoint operands).</summary>
public sealed class UnitVariable
{
    /// <summary>Role (<c>source</c>, <c>target</c>, <c>source_latitude</c>…).</summary>
    public string Role { get; set; } = "";

    /// <summary>Variable.</summary>
    public string Var { get; set; } = "";

    /// <summary>Unit (<c>DEG</c> or <c>RAD</c>, default RAD).</summary>
    public string? Unit { get; set; }
}

/// <summary>A distributor case: when the test passes (or always, without one) each variable gets its value.</summary>
public sealed class DistributorCase
{
    /// <summary>The test (null = always).</summary>
    public JsbCondition? Test { get; set; }

    /// <summary>Assignments.</summary>
    public List<Assignment> Assign { get; set; } = [];
}

/// <summary>A variable assignment.</summary>
public sealed class Assignment
{
    /// <summary>Variable written.</summary>
    public string Var { get; set; } = "";

    /// <summary>Value (number or variable).</summary>
    public Param Value { get; set; }
}

/// <summary>Periodic range of a FlightGear value or output.</summary>
public sealed class FgPeriod
{
    /// <summary>Lower end.</summary>
    public FgValue Min { get; set; } = new();

    /// <summary>Upper end.</summary>
    public FgValue Max { get; set; } = new();
}

/// <summary>Enable of a FlightGear rule: a condition, or a variable (optionally compared with a value).</summary>
public sealed class FgEnable
{
    /// <summary>Condition (takes precedence).</summary>
    public FgCondition? Condition { get; set; }

    /// <summary>Enable variable (true when non-zero, or when equal to <see cref="Value"/>).</summary>
    public string? Var { get; set; }

    /// <summary>Value the variable must equal (FlightGear compares strings; numbers here).</summary>
    public double? Value { get; set; }
}

/// <summary>A named FlightGear condition (logic and flip-flop inputs).</summary>
public sealed class NamedCondition
{
    /// <summary>Input name.</summary>
    public string Name { get; set; } = "";

    /// <summary>The condition.</summary>
    public FgCondition Condition { get; set; } = new();
}

/// <summary>A digital output of a FlightGear logic or flip-flop.</summary>
public sealed class DigitalOutput
{
    /// <summary>Output name (outputs are ordered by name, the first is the state).</summary>
    public string Name { get; set; } = "";

    /// <summary>Variable.</summary>
    public string Var { get; set; } = "";

    /// <summary>Written inverted.</summary>
    public bool? Inverted { get; set; }
}
