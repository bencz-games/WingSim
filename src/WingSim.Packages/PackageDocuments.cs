using System.Text.Json.Serialization;

namespace WingSim.Packages;

/// <summary><c>package.json</c>: identity of the package and where its parts live.</summary>
public sealed class PackageManifest
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";

    /// <summary>Free-form category used by the UI: airliner, ga, helicopter, fighter, glider, balloon…</summary>
    public string Category { get; set; } = "";

    public string Version { get; set; } = "0.0.0";

    /// <summary>Airframe manufacturer shown in the aircraft selection (optional).</summary>
    public string? Manufacturer { get; set; }

    /// <summary>One or two sentences for the aircraft selection (optional).</summary>
    public string? Description { get; set; }

    /// <summary>Selection thumbnail (PNG/JPEG, 16:9) relative to the package (optional).</summary>
    public string? Thumbnail { get; set; }

    public string Credits { get; set; } = "CREDITS.md";

    /// <summary>
    /// The 3D model: a <c>.glb</c>, or a model manifest (<c>.json</c>, <see cref="Model.ModelManifestDocument"/>) that
    /// composes glTF parts (airframe, engine variants, flight deck).
    /// </summary>
    public string Model { get; set; } = "model/model.glb";

    /// <summary>
    /// Options of the model manifest's variant groups this package uses (e.g. <c>"engine": "cfm56"</c>); a group not
    /// listed takes its default.
    /// </summary>
    public Dictionary<string, string>? ModelVariants { get; set; }

    /// <summary>The clickable flight deck (<c>cockpit.json</c>, <see cref="Cockpit.CockpitDocument"/>), optional.</summary>
    public string? FlightDeck { get; set; }
    public string Variables { get; set; } = "variables.json";
    public string Animations { get; set; } = "animations.json";
    public string? FlightModel { get; set; }

    /// <summary>Exterior lights (<c>lights.json</c>, optional; see <see cref="Lighting.LightsDocument"/>).</summary>
    public string? Lights { get; set; }

    /// <summary>Operational performance data (<c>performance.json</c>, optional; see <see cref="Performance.PerformanceDocument"/>).</summary>
    public string? Performance { get; set; }

    /// <summary>
    /// Failure catalogue for the instructor station, scenarios and tests (<c>failures.json</c>, optional; see
    /// <see cref="Failures.FailureCatalogDocument"/>). The failures themselves are bus variables registered by whoever
    /// implements them (components, scripts).
    /// </summary>
    public string? Failures { get; set; }

    /// <summary>C# script files, compiled together, executed in this order.</summary>
    public List<string> Scripts { get; set; } = [];

    /// <summary>
    /// Sound files (<c>wingsim.sounds/1</c>, research 14 E2; <c>docs/AIRCRAFT_PACKAGES.md</c> "Som"), merged in this order:
    /// a later file replaces sounds of the same name, disables and patches earlier ones. Read by <c>WingSim.Audio</c>;
    /// here only paths, checked to exist.
    /// </summary>
    public List<string> Sounds { get; set; } = [];

    /// <summary>
    /// Data-defined systems (optional; research 14 A2, <c>docs/AIRCRAFT_PACKAGES.md</c> "Systems"): the systems graphs
    /// (<c>systems/*.json</c>, executed in this order every fixed step, before the scripts) and their interface with the
    /// rest of the aircraft (<c>systems/interface.json</c>). Loaded by <c>WingSim.Systems</c>; here only paths.
    /// </summary>
    public SystemsSection? Systems { get; set; }

    /// <summary>
    /// Cockpit set-up per start situation (<c>runway</c>, <c>approach</c>, <c>cruise</c>…): variable → value,
    /// applied before the aircraft is placed (so the trim sees the configuration) and again after. Lets each
    /// package start configured the way its crew would (take-off flaps, trim, RTO), without the host knowing
    /// the aircraft.
    /// </summary>
    public Dictionary<string, Dictionary<string, double>> StartStates { get; set; } = [];

    /// <summary>
    /// Flight conditions of the in-air starts (optional). The host places every aircraft at the same places
    /// (10 NM final, cruise over the field), but only the package knows at what speed and altitude its type
    /// flies there: an E-2D cannot trim at FL350 / M0.78.
    /// </summary>
    public StartConditionsSection? StartConditions { get; set; }

    /// <summary>What the generic cockpit controls (keyboard, joystick, text HUD) drive (optional).</summary>
    public CockpitSection? Cockpit { get; set; }

    /// <summary>External camera distances and the pilot's eye point (optional; defaults scale with the model).</summary>
    public CameraSection? Cameras { get; set; }

    /// <summary>
    /// Published overall dimensions of the type, with their source (optional for loading, required by the scale
    /// tests): the rendered model is measured against them, so a wrong unit, a source scaled to the wrong length
    /// or a winglet modelled too flat shows up as a failing test instead of an aircraft that looks too small next
    /// to the airport.
    /// </summary>
    public DimensionsSection? Dimensions { get; set; }

    /// <summary>
    /// Engine instruments of the text HUD (optional): each item is shown for every engine (or summed), its
    /// <c>var</c> templated with <c>{n}</c> = 1..engines. Absent: N1, total thrust and total fuel flow.
    /// </summary>
    public List<HudItem>? Hud { get; set; }
}

/// <summary>
/// <c>package.json</c> <c>cockpit</c>: the parts of the cockpit the host's generic input and HUD need to know,
/// because they differ per type (number of thrust levers, flap detents) while the variables stay standard.
/// </summary>
public sealed class CockpitSection
{
    /// <summary>Number of thrust levers: <c>controls.throttle.N</c> / <c>controls.reverser.N</c>, N = 1..engines. Null = counted on the bus.</summary>
    public int? Engines { get; set; }

    /// <summary>Flap lever detent names; the lever value (<c>controls.flaps.lever</c>) is the index.</summary>
    public List<string>? FlapDetents { get; set; }

    /// <summary>Has a speedbrake lever (<c>controls.speedbrake.lever</c>). Null = whether the variable exists.</summary>
    public bool? Speedbrake { get; set; }

    /// <summary>
    /// The speedbrake lever has an ARMED detent (<c>controls.speedbrake.lever</c> = −1) for the automatic ground
    /// spoilers; the package's systems move the lever to UP on touchdown or in a rejected take-off.
    /// </summary>
    public bool SpeedbrakeArm { get; set; }

    /// <summary>Unit label shown next to <c>controls.stab_trim</c> (e.g. "u" for stabilizer units).</summary>
    public string TrimUnit { get; set; } = "";

    /// <summary>
    /// Travel of <c>controls.stab_trim</c> [min, max] that the trim switches stop at. Null = no stop in the input
    /// (the package's systems limit the surface).
    /// </summary>
    public double[]? TrimRange { get; set; }

    /// <summary>Speed of <c>controls.stab_trim</c> while a trim switch is held, units/s (the main electric trim rate).</summary>
    public double TrimRate { get; set; } = 0.3;

    /// <summary>
    /// Rudder trim travel either side, in the cockpit indicator's units (<c>controls.rudder_trim</c>, + right); 0 =
    /// no rudder trim. The package's systems turn it into rudder (and pedal) position.
    /// </summary>
    public double RudderTrimRange { get; set; }

    /// <summary>Rudder trim speed while the knob is held, units/s.</summary>
    public double RudderTrimRate { get; set; } = 1.0;

    /// <summary>
    /// Thrust lever quadrant (optional): TLA range, detents (A320 IDLE/CL/FLX-MCT/TOGA), reverse interlock and how the
    /// autothrottle uses the levers. Absent: free levers, no detents, reverse needs idle, autothrottle drives the levers.
    /// </summary>
    public ThrustLeverSection? ThrustLevers { get; set; }

    /// <summary>
    /// Engine start and fuel controls the generic input and the Engines menu offer (start levers, ENG MASTER,
    /// condition levers, start switches, ENG MODE). Variables may contain <c>{n}</c>, the engine number.
    /// </summary>
    public List<EngineControlDefinition>? EngineControls { get; set; }
}

/// <summary>
/// <c>package.json</c> <c>cockpit.thrustLevers</c>. The bus keeps <c>controls.throttle.N</c> (0..1 over the forward
/// range) and <c>controls.reverser.N</c> (0..1 over the reverse range); the detents are positions on that 0..1 scale.
/// </summary>
public sealed class ThrustLeverSection
{
    /// <summary>Thrust lever angle at 0 and at 1 of the forward range, degrees (display; e.g. A320 [0, 45]).</summary>
    public double[]? TlaRange { get; set; }

    /// <summary>Thrust lever angle at 0 and at 1 of the reverse range, degrees (e.g. A320 [0, −20]).</summary>
    public double[]? ReverseTlaRange { get; set; }

    /// <summary>Detents of the forward range in increasing order (none: a free lever, e.g. 737).</summary>
    public List<ThrustLeverDetent>? Detents { get; set; }

    /// <summary>Capture zone either side of a detent, fraction of the forward range: a lever left inside it drops into the detent.</summary>
    public double DetentCapture { get; set; } = 0.02;

    /// <summary>The reverse range can only be entered from forward idle (the reverser interlock).</summary>
    public bool ReverseRequiresIdle { get; set; } = true;

    /// <summary>
    /// <c>"driven"</c>: the autothrottle moves the levers and the pilot overrides by moving them (Boeing); <c>"fixed"</c>:
    /// the levers stay where the pilot put them and the autothrust commands thrust elsewhere (Airbus).
    /// </summary>
    public string Autothrottle { get; set; } = "driven";
}

/// <summary>One named detent of the thrust levers.</summary>
public sealed class ThrustLeverDetent
{
    /// <summary>Detent name as engraved on the quadrant (IDLE, CL, FLX/MCT, TOGA).</summary>
    public string Name { get; set; } = "";

    /// <summary>Lever position, 0..1 of the forward range.</summary>
    public double At { get; set; }
}

/// <summary>
/// <c>package.json</c> <c>cockpit.engineControls</c> item: one engine start or fuel control. <see cref="Kind"/> is
/// <c>toggle</c> (two positions), <c>selector</c> (several positions, values 0..labels−1) or <c>momentary</c> (a
/// button held in, value 1 while pressed; the package's systems release it).
/// </summary>
public sealed class EngineControlDefinition
{
    /// <summary>Bus variable; <c>{n}</c> is the engine number when <see cref="PerEngine"/>.</summary>
    public string Var { get; set; } = "";

    /// <summary><c>toggle</c>, <c>selector</c> or <c>momentary</c>.</summary>
    public string Kind { get; set; } = "toggle";

    /// <summary>Position names in value order (value = index).</summary>
    public List<string> Labels { get; set; } = [];

    /// <summary>Control name shown in the Engines menu; <c>{n}</c> is the engine number.</summary>
    public string Label { get; set; } = "";

    /// <summary>One control per engine (default) or one for the aircraft.</summary>
    public bool PerEngine { get; set; } = true;
}

/// <summary><c>package.json</c> <c>systems</c>: the package's systems graphs and their interface.</summary>
public sealed class SystemsSection
{
    /// <summary>Systems graph files relative to the package, in execution order.</summary>
    public List<string> Files { get; set; } = [];

    /// <summary>The interface file (inputs from WingSim, exports, pending inputs), or null for none.</summary>
    public string? Interface { get; set; }
}

/// <summary><c>package.json</c> <c>cameras</c>. Distances in metres; the eye in body axes from the nose datum.</summary>
public sealed class CameraSection
{
    /// <summary>Pilot eye point [x, y, z], body axes (X fwd, Y right, Z down) from the nose datum, m.</summary>
    public double[]? CockpitEye { get; set; }

    public double? ChaseDistance { get; set; }
    public double? TailDistance { get; set; }
    public double? OrbitDistance { get; set; }
}

/// <summary>
/// <c>package.json</c> <c>dimensions</c>: published overall dimensions, metres. <see cref="Height"/> is the
/// height on the ground at rest (struts and tyres at their static compression), as manufacturers publish it.
/// </summary>
public sealed class DimensionsSection
{
    /// <summary>Wing span (widest point, wing-tip devices included), m.</summary>
    public double Span { get; set; }

    /// <summary>Overall length (nose to the aftmost point: tail cone, boom or fin), m.</summary>
    public double Length { get; set; }

    /// <summary>Height on the ground at rest, m.</summary>
    public double Height { get; set; }

    /// <summary>Main-gear track (distance between the main-gear strut centre lines), m; optional.</summary>
    public double? Track { get; set; }

    /// <summary>Wheelbase (nose-gear axle to the main-gear axles), m; optional.</summary>
    public double? Wheelbase { get; set; }

    /// <summary>Where the numbers come from (fact sheet, airport planning document).</summary>
    public string Source { get; set; } = "";
}

/// <summary>One engine instrument row of the text HUD.</summary>
public sealed class HudItem
{
    public string Label { get; set; } = "";

    /// <summary>Variable name; <c>{n}</c> is replaced by the engine number (1-based).</summary>
    public string Var { get; set; } = "";

    /// <summary>.NET numeric format of each value (invariant culture).</summary>
    public string Format { get; set; } = "0.0";

    /// <summary>Unit text after the values.</summary>
    public string Unit { get; set; } = "";

    /// <summary>Display factor (e.g. 0.001 for N → kN).</summary>
    public double Scale { get; set; } = 1.0;

    /// <summary>Show the sum over all engines instead of one value per engine.</summary>
    public bool Total { get; set; }
}

/// <summary><c>package.json</c> <c>startConditions</c>.</summary>
public sealed class StartConditionsSection
{
    public ApproachStart? Approach { get; set; }
    public CruiseStart? Cruise { get; set; }
}

/// <summary>Final approach start: on the extended centre line, trimmed on the glide path.</summary>
public sealed class ApproachStart
{
    public double DistanceNm { get; set; } = 10;
    public double GlidePathDeg { get; set; } = 3;
    public double Kcas { get; set; } = 145;
}

/// <summary>Cruise start over the field, trimmed level. Exactly one of <see cref="Mach"/> or <see cref="Kcas"/> applies (Mach wins).</summary>
public sealed class CruiseStart
{
    public double AltitudeFt { get; set; } = 35_000;
    public double? Mach { get; set; }
    public double? Kcas { get; set; }
}

/// <summary>One entry of <c>variables.json</c>.</summary>
public sealed class VariableDefinition
{
    public string Name { get; set; } = "";
    public string Unit { get; set; } = "";
    public double Initial { get; set; }
    public string Description { get; set; } = "";
}

/// <summary><c>animations.json</c>: declarative bindings from variables to model nodes.</summary>
public sealed class AnimationDocument
{
    public List<AnimationBinding> Bindings { get; set; } = [];
}

/// <summary>
/// A binding drives one node (or a chain of bones for <see cref="Beam"/>). Exactly one of the
/// behaviour members must be set. Angles are degrees, translations metres in aircraft body axes
/// (X forward, Y right, Z down) so authors never need to know a node's local orientation.
/// </summary>
public sealed class AnimationBinding
{
    public string? Node { get; set; }
    public List<string>? Nodes { get; set; }

    /// <summary>
    /// Model part (<c>model.json</c>) whose nodes the names refer to; null = the first part that has the node. Bindings
    /// of a part's own animation file are scoped to that part.
    /// </summary>
    public string? Part { get; set; }

    public RotateBehaviour? Rotate { get; set; }
    public SpinBehaviour? Spin { get; set; }
    public TranslateBehaviour? Translate { get; set; }
    public KeyframeBehaviour? Keyframes { get; set; }
    public BeamBehaviour? Beam { get; set; }

    /// <summary>Shows the node (and its subtree) only while a variable is in a range (FlightGear <c>select</c>).</summary>
    public VisibleBehaviour? Visible { get; set; }

    /// <summary>Turns the node about its hinge to keep pointing at a point of another node (FlightGear <c>locked-track</c>).</summary>
    public LookAtBehaviour? LookAt { get; set; }

    [JsonIgnore]
    public IEnumerable<string> TargetNodes => Node is not null ? [Node] : Nodes ?? [];
}

/// <summary>Node visibility: shown while <c>Min ≤ var ≤ Max</c> (a missing bound is open).</summary>
public sealed class VisibleBehaviour
{
    public string Var { get; set; } = "";
    public double? Min { get; set; }
    public double? Max { get; set; }
}

/// <summary>
/// A link that keeps pointing at another part of the mechanism (gear torque links, side stays, door actuators;
/// FlightGear's <c>locked-track</c>). The node turns about its local X (its hinge) so that <see cref="TrackAxis"/>
/// points at <see cref="TargetPoint"/>, which moves with <see cref="Target"/>. With <see cref="Elbow"/> the node is
/// the first link of a two-link chain reaching the target (the elbow is the joint at rest), and <see cref="Slave"/>
/// (a child node hinged at the elbow about a parallel axis) closes it. Points and axes in body axes at rest.
/// </summary>
public sealed class LookAtBehaviour
{
    /// <summary>Node whose motion the target point follows.</summary>
    public string Target { get; set; } = "";

    /// <summary>The tracked point at rest, body axes (m).</summary>
    public double[] TargetPoint { get; set; } = [0, 0, 0];

    /// <summary>Direction in the node that points at the target (single link), body axes at rest.</summary>
    public double[] TrackAxis { get; set; } = [0, 0, 1];

    /// <summary>Joint between the two links at rest, body axes (m); null for a single link.</summary>
    public double[]? Elbow { get; set; }

    /// <summary>Second link (child node hinged at the elbow), or null.</summary>
    public string? Slave { get; set; }
}

/// <summary>Rotation about the node's local X axis (its hinge): <c>angle = var * Scale + Offset</c>.</summary>
public sealed class RotateBehaviour
{
    public string Var { get; set; } = "";
    public double Scale { get; set; } = 1.0;
    public double Offset { get; set; }
}

/// <summary>Continuous rotation about local X at <c>var</c> revolutions per minute.</summary>
public sealed class SpinBehaviour
{
    public string Var { get; set; } = "";
    public double Scale { get; set; } = 1.0;

    /// <summary>
    /// Number of identical blades/spokes. When set, the visible step per rendered frame is capped below
    /// half the blade spacing so fast rotors never strobe (the "wagon wheel" effect) at any frame rate.
    /// </summary>
    public int Blades { get; set; }
}

/// <summary>Translation along a body-axis direction: <c>offset = Axis * (var * Scale)</c>.</summary>
public sealed class TranslateBehaviour
{
    public string Var { get; set; } = "";
    public double[] Axis { get; set; } = [0, 0, 1];
    public double Scale { get; set; } = 1.0;
}

/// <summary>Piecewise-linear pose as a function of one variable (Fowler flaps, slat tracks, gear doors).</summary>
public sealed class KeyframeBehaviour
{
    public string Var { get; set; } = "";
    public List<Keyframe> Keys { get; set; } = [];
}

public sealed class Keyframe
{
    /// <summary>Value of the driving variable at this key.</summary>
    public double At { get; set; }

    /// <summary>Rotation about local X, degrees.</summary>
    public double Rotate { get; set; }

    /// <summary>Translation in body axes (X fwd, Y right, Z down), metres.</summary>
    public double[] Translate { get; set; } = [0, 0, 0];
}

/// <summary>
/// Flexible beam (wing): bone <c>i</c> (1-based) bends about its local X by <c>Bend</c> and twists about
/// its local Y by <c>Twist</c>. Variable names contain <c>{i}</c>, replaced by the two-digit bone index.
/// Values are radians, relative to the previous bone (what a beam element's slope change is).
/// </summary>
public sealed class BeamBehaviour
{
    public string Bend { get; set; } = "";
    public string? Twist { get; set; }

    public static string VariableFor(string pattern, int index) =>
        pattern.Replace("{i}", index.ToString("00", System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    ReadCommentHandling = System.Text.Json.JsonCommentHandling.Skip,
    AllowTrailingCommas = true,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow)]
[JsonSerializable(typeof(PackageManifest))]
[JsonSerializable(typeof(List<VariableDefinition>))]
[JsonSerializable(typeof(AnimationDocument))]
[JsonSerializable(typeof(Lighting.LightsDocument))]
[JsonSerializable(typeof(Performance.PerformanceDocument))]
[JsonSerializable(typeof(Failures.FailureCatalogDocument))]
[JsonSerializable(typeof(Model.ModelManifestDocument))]
[JsonSerializable(typeof(Cockpit.CockpitDocument))]
internal sealed partial class PackageJsonContext : JsonSerializerContext;
