using System.Text.Json;
using System.Text.Json.Serialization;
using WingSim.Packages;

namespace WingSim.Simulation.Scenarios;

/// <summary>
/// A <c>*.scenario.json</c> file (schema <c>wingsim.scenario/1</c>, research 14 A1 §4.2): events with conditions,
/// delays and repeats that set or ramp bus variables and inject failures, a trace to record and expectations for tests.
/// Inspired by JSBSim's <c>FGScript</c> (<c>&lt;event&gt;</c>, <c>&lt;condition&gt;</c>, <c>&lt;set&gt;</c>,
/// <c>&lt;delay&gt;</c>, <c>persistent</c>) with WingSim's variable names. The same file runs headless in a test and in
/// the game; <see cref="ScenarioRunner"/> executes it on the fixed step.
/// </summary>
public sealed class ScenarioDocument
{
    /// <summary>Format identifier, <c>wingsim.scenario/1</c>.</summary>
    public string Schema { get; set; } = "";

    /// <summary>Title.</summary>
    public string Name { get; set; } = "";

    /// <summary>What the scenario trains or checks (optional).</summary>
    public string? Description { get; set; }

    /// <summary>Aircraft package id the scenario is written for.</summary>
    public string Aircraft { get; set; } = "";

    /// <summary>Where and how the flight starts; applied by the host (the runner applies <see cref="ScenarioStart.State"/>).</summary>
    public ScenarioStart? Start { get; set; }

    /// <summary>Weather at the start; applied by the host.</summary>
    public ScenarioWeather? Weather { get; set; }

    /// <summary>Gross mass and CG; applied by the host.</summary>
    public ScenarioLoadsheet? Loadsheet { get; set; }

    /// <summary>Seed of every random choice of the scenario (random failures): the same seed repeats the same flight.</summary>
    public ulong Seed { get; set; }

    /// <summary>The events, in evaluation order.</summary>
    public List<ScenarioEvent> Events { get; set; } = [];

    /// <summary>Variables to record and at what rate (optional).</summary>
    public ScenarioRecord? Record { get; set; }

    /// <summary>When the scenario is over (optional: it runs until the host stops it).</summary>
    public ScenarioEnd? End { get; set; }

    /// <summary>Checks on the final state, used by tests.</summary>
    public List<ScenarioExpectation> Expect { get; set; } = [];

    /// <summary>Reads a scenario file (JSON with comments); every malformed file raises a <see cref="PackageException"/> naming it.</summary>
    /// <param name="path">The file.</param>
    /// <returns>The parsed document.</returns>
    public static ScenarioDocument Load(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            var doc = JsonSerializer.Deserialize(stream, ScenarioJsonContext.Default.ScenarioDocument)
                      ?? throw new PackageException($"{path}: empty document.");
            if (doc.Schema != "wingsim.scenario/1")
                throw new PackageException($"{path}: unknown schema '{doc.Schema}' (expected wingsim.scenario/1).");
            return doc;
        }
        catch (JsonException ex)
        {
            throw new PackageException($"{path}: {ex.Message}", ex);
        }
    }

    /// <summary>Parses scenario JSON text.</summary>
    /// <param name="json">The document.</param>
    /// <returns>The parsed document.</returns>
    public static ScenarioDocument Parse(string json) =>
        JsonSerializer.Deserialize(json, ScenarioJsonContext.Default.ScenarioDocument) ?? throw new PackageException("Empty scenario.");

    /// <summary>The document as JSON (what "save as scenario" writes).</summary>
    /// <returns>Indented JSON.</returns>
    public string ToJson() => JsonSerializer.Serialize(this, ScenarioJsonContext.Default.ScenarioDocument);
}

/// <summary>Start of a scenario.</summary>
public sealed class ScenarioStart
{
    /// <summary>Airport ident (ICAO).</summary>
    public string? Airport { get; set; }

    /// <summary>Runway designator.</summary>
    public string? Runway { get; set; }

    /// <summary>Position on the airport (<c>lineup</c>, a stand name).</summary>
    public string? Position { get; set; }

    /// <summary>Start time, ISO 8601 UTC.</summary>
    public string? Utc { get; set; }

    /// <summary>The package's start state (<c>startStates</c> key: runway, approach, cruise).</summary>
    public string? State { get; set; }
}

/// <summary>Weather of a scenario: exactly one of <see cref="Metar"/>, <see cref="Preset"/> or <see cref="Custom"/>.</summary>
public sealed class ScenarioWeather
{
    /// <summary>A METAR to decode (a real-weather flight is saved with the report in force: the scenario stays the same).</summary>
    public string? Metar { get; set; }

    /// <summary>A weather preset id (<c>data/weather/&lt;id&gt;.json</c>), with its wind relative to the runway if it says so.</summary>
    public string? Preset { get; set; }

    /// <summary>A weather scenario as <c>WeatherPresets.Serialize</c> writes it (an edited weather).</summary>
    public string? Custom { get; set; }
}

/// <summary>Load sheet of a scenario.</summary>
public sealed class ScenarioLoadsheet
{
    /// <summary>Gross mass, kg.</summary>
    public double? GrossMassKg { get; set; }

    /// <summary>CG, % MAC.</summary>
    public double? CgPctMac { get; set; }

    /// <summary>Fuel on board, kg, loaded in the package's standard order (null: the package's initial fuel).</summary>
    public double? FuelKg { get; set; }

    /// <summary>Payload per station, kg (exact; replaces the split for <see cref="CgPctMac"/>).</summary>
    public Dictionary<string, double>? Payload { get; set; }

    /// <summary>Fuel per tank, kg (exact; replaces <see cref="FuelKg"/>).</summary>
    public Dictionary<string, double>? FuelTanks { get; set; }
}

/// <summary>
/// An event: fires on the rising edge of <see cref="When"/>, or <see cref="After"/> another event, or at the start when
/// it has neither; runs its <see cref="Do"/> actions.
/// </summary>
public sealed class ScenarioEvent
{
    /// <summary>Name other events refer to.</summary>
    public string Id { get; set; } = "";

    /// <summary>Condition (rising edge).</summary>
    public ScenarioConditionDocument? When { get; set; }

    /// <summary>Delay after another event.</summary>
    public ScenarioAfter? After { get; set; }

    /// <summary>Repeats: every N seconds, or on each new rising edge without <see cref="ScenarioRepeat.Every"/>.</summary>
    public ScenarioRepeat? Repeat { get; set; }

    /// <summary>Actions.</summary>
    public List<ScenarioAction> Do { get; set; } = [];
}

/// <summary>
/// A condition: exactly one of <see cref="All"/>, <see cref="Any"/>, <see cref="Var"/> (with one comparison) or
/// <see cref="Time"/> (scenario time at or after, s).
/// </summary>
public sealed class ScenarioConditionDocument
{
    /// <summary>Every sub-condition holds.</summary>
    public List<ScenarioConditionDocument>? All { get; set; }

    /// <summary>At least one sub-condition holds.</summary>
    public List<ScenarioConditionDocument>? Any { get; set; }

    /// <summary>Variable compared.</summary>
    public string? Var { get; set; }

    /// <summary>Equal to.</summary>
    public double? Eq { get; set; }

    /// <summary>Not equal to.</summary>
    public double? Ne { get; set; }

    /// <summary>Less than.</summary>
    public double? Lt { get; set; }

    /// <summary>Less than or equal to.</summary>
    public double? Le { get; set; }

    /// <summary>Greater than.</summary>
    public double? Gt { get; set; }

    /// <summary>Greater than or equal to.</summary>
    public double? Ge { get; set; }

    /// <summary>Scenario time at or after, s.</summary>
    public double? Time { get; set; }
}

/// <summary>A delay after another event.</summary>
public sealed class ScenarioAfter
{
    /// <summary>The event's id.</summary>
    public string Event { get; set; } = "";

    /// <summary>Delay, s.</summary>
    public double Seconds { get; set; }
}

/// <summary>Repetition of an event.</summary>
public sealed class ScenarioRepeat
{
    /// <summary>Period, s; null: re-armed by the condition going false (falling edge).</summary>
    public double? Every { get; set; }

    /// <summary>Total number of firings (the first included); null: unlimited.</summary>
    public int? Times { get; set; }
}

/// <summary>
/// An action: exactly one of <see cref="Set"/> (with <see cref="Value"/>), <see cref="Ramp"/> (with <see cref="To"/>
/// and <see cref="Seconds"/>), <see cref="RandomFailure"/>, <see cref="Repair"/>, <see cref="Arm"/> (with
/// <see cref="Trigger"/>), <see cref="Disarm"/>, <see cref="ClearArmed"/>, <see cref="RepairAll"/> or
/// <see cref="Weather"/>. The instructor station's actions are these (what "save as scenario" writes).
/// </summary>
public sealed class ScenarioAction
{
    /// <summary>Variable written at once.</summary>
    public string? Set { get; set; }

    /// <summary>Value of <see cref="Set"/>.</summary>
    public double? Value { get; set; }

    /// <summary>Variable moved linearly, one increment per fixed step, from its value when the event fires.</summary>
    public string? Ramp { get; set; }

    /// <summary>Final value of <see cref="Ramp"/>.</summary>
    public double? To { get; set; }

    /// <summary>Duration of <see cref="Ramp"/>, s.</summary>
    public double? Seconds { get; set; }

    /// <summary>A failure drawn from a pool at a random time.</summary>
    public RandomFailureAction? RandomFailure { get; set; }

    /// <summary>Failure variable (or pattern) repaired: written back to 0, and what was armed for it dropped.</summary>
    public string? Repair { get; set; }

    /// <summary>Failure variable armed in the aircraft's failure scheduler, with <see cref="Trigger"/>, <see cref="Value"/> (1 by default) and <see cref="Duration"/>.</summary>
    public string? Arm { get; set; }

    /// <summary>Trigger of <see cref="Arm"/>.</summary>
    public ScenarioTriggerDocument? Trigger { get; set; }

    /// <summary>How long an armed failure lasts once triggered, s (null: until repaired).</summary>
    public double? Duration { get; set; }

    /// <summary>Armed failure dropped, by its scheduler id (the arming order of the flight: 1 for the first armed).</summary>
    public int? Disarm { get; set; }

    /// <summary>Every armed failure dropped (failed ones stay failed).</summary>
    public bool? ClearArmed { get; set; }

    /// <summary>Every failure repaired and every armed one dropped.</summary>
    public bool? RepairAll { get; set; }

    /// <summary>
    /// A weather action: <c>gust</c> (a (1 − cos) gust of <see cref="SpeedKt"/> from <see cref="FromDeg"/> over
    /// <see cref="DurationS"/>: a third rising, a third held, a third decaying) or <c>metar</c> (the weather of
    /// <see cref="Metar"/>).
    /// </summary>
    public string? Weather { get; set; }

    /// <summary>Peak speed of a gust, kt.</summary>
    public double? SpeedKt { get; set; }

    /// <summary>Direction a gust blows from, degrees true (null: head-on, the aircraft's true heading when it fires).</summary>
    public double? FromDeg { get; set; }

    /// <summary>Duration of a gust, s.</summary>
    public double? DurationS { get; set; }

    /// <summary>The report of a <c>metar</c> weather action.</summary>
    public string? Metar { get; set; }
}

/// <summary>
/// A trigger of an armed failure (<see cref="ScenarioAction.Arm"/>): exactly one of <see cref="Now"/>, <see cref="At"/>
/// (scheduler time, s), <see cref="Within"/> ([from, to] s, drawn with the scenario's seed), <see cref="MtbfHours"/> or
/// <see cref="When"/> (rising edge of a condition).
/// </summary>
public sealed class ScenarioTriggerDocument
{
    /// <summary>At the next step.</summary>
    public bool? Now { get; set; }

    /// <summary>At this scheduler time, s.</summary>
    public double? At { get; set; }

    /// <summary>At a random time in [from, to], s.</summary>
    public double[]? Within { get; set; }

    /// <summary>Randomly with this mean time between failures, h.</summary>
    public double? MtbfHours { get; set; }

    /// <summary>On the rising edge of this condition.</summary>
    public ScenarioConditionDocument? When { get; set; }

    /// <summary>How the instructor station shows a condition trigger ("IAS ≥ 140 kt").</summary>
    public string? Description { get; set; }
}

/// <summary>One failure of <see cref="Pool"/>, drawn with the scenario's seed, fails at a time drawn in <see cref="Within"/>.</summary>
public sealed class RandomFailureAction
{
    /// <summary>Failure variables or patterns (<c>failures.engine.*.flameout</c>).</summary>
    public List<string> Pool { get; set; } = [];

    /// <summary>Window after the event, [from, to] s.</summary>
    public double[] Within { get; set; } = [0, 0];

    /// <summary>Value written (1 = failed; a severity for ratio failures).</summary>
    public double Value { get; set; } = 1;
}

/// <summary>What to record.</summary>
public sealed class ScenarioRecord
{
    /// <summary>Samples per second.</summary>
    public double RateHz { get; set; } = 20;

    /// <summary>Variables or patterns.</summary>
    public List<string> Vars { get; set; } = [];
}

/// <summary>End of the scenario.</summary>
public sealed class ScenarioEnd
{
    /// <summary>The scenario is over once this holds.</summary>
    public ScenarioConditionDocument? When { get; set; }
}

/// <summary>An expectation on the final state.</summary>
public sealed class ScenarioExpectation
{
    /// <summary>Variable.</summary>
    public string Var { get; set; } = "";

    /// <summary>[min, max].</summary>
    public double[] Within { get; set; } = [];

    /// <summary>When it is checked (<c>end</c>).</summary>
    public string At { get; set; } = "end";
}

/// <summary>System.Text.Json source generation for the scenario format (no reflection).</summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    ReadCommentHandling = JsonCommentHandling.Skip,
    AllowTrailingCommas = true,
    WriteIndented = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow)]
[JsonSerializable(typeof(ScenarioDocument))]
internal sealed partial class ScenarioJsonContext : JsonSerializerContext;
