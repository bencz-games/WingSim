using System.Text.Json;
using System.Text.Json.Serialization;
using WingSim.Systems.Document;

namespace WingSim.Audio.Document;

/// <summary>Where a sound exists (research 14 E2 decision 3).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<SoundSpace>))]
public enum SoundSpace
{
    /// <summary>Outside the airframe: propagates through the air (delay, Doppler, absorption), through the wall to an inside listener.</summary>
    [JsonStringEnumMemberName("exterior")] Exterior,

    /// <summary>The flight deck: heard by a listener on the flight deck.</summary>
    [JsonStringEnumMemberName("cockpit")] Cockpit,

    /// <summary>The passenger cabin: heard by a listener in the cabin.</summary>
    [JsonStringEnumMemberName("cabin")] Cabin,
}

/// <summary>Volume category of the settings page.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<SoundCategory>))]
public enum SoundCategory
{
    /// <summary>Engines and APU.</summary>
    [JsonStringEnumMemberName("engines")] Engines,

    /// <summary>Airflow, gear, rain, ground roll, touchdown.</summary>
    [JsonStringEnumMemberName("environment")] Environment,

    /// <summary>Switches, levers, systems (pumps, fans, PTU).</summary>
    [JsonStringEnumMemberName("cockpit")] Cockpit,

    /// <summary>Aural warnings, chimes and callouts.</summary>
    [JsonStringEnumMemberName("warnings")] Warnings,

    /// <summary>Radio and ATC (later).</summary>
    [JsonStringEnumMemberName("atc")] Atc,
}

/// <summary>Playback mode (FlightGear's <c>&lt;mode&gt;</c>).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<SoundMode>))]
public enum SoundMode
{
    /// <summary>Plays the sample once on the rising edge of the trigger; stops if the trigger falls first.</summary>
    [JsonStringEnumMemberName("once")] Once,

    /// <summary>Loops while the trigger holds.</summary>
    [JsonStringEnumMemberName("loop")] Loop,

    /// <summary>Loops while the trigger variable changes (actuators), and 0.1 s after it stops changing.</summary>
    [JsonStringEnumMemberName("inTransit")] InTransit,
}

/// <summary>
/// One factor of a sound's volume or pitch, with FlightGear's semantics (SimGear <c>SGXmlSound::volume()</c>/
/// <c>pitch()</c>): v = input → type function → × |factor| → clamped to [min, max] (max 0 = none); a non-negative
/// factor multiplies the running product by v and adds <see cref="Offset"/> to the offsets; a negative factor
/// replaces the product by offset − v (pitch) or multiplies by v + offset (volume). An <see cref="Expression"/> term
/// multiplies the volume by its value when non-negative (the pitch always) and makes later input terms ignored. The
/// result is offsets + product; a volume is clipped to 1.
/// </summary>
public sealed class SoundTerm
{
    /// <summary>The input (a variable, or any expression read like a property).</summary>
    public Expr? Input { get; set; }

    /// <summary>FlightGear <c>&lt;expression&gt;</c> semantics (see the class remarks).</summary>
    public Expr? Expression { get; set; }

    /// <summary>FlightGear <c>&lt;internal&gt;</c>: <c>dt_play</c> or <c>dt_stop</c> (seconds playing / stopped).</summary>
    public string? Internal { get; set; }

    /// <summary><c>lin</c> (default), <c>log</c> (log₁₀|v|), <c>ln</c>, <c>sqrt</c> (√|v|), <c>inv</c>, <c>abs</c>.</summary>
    public string? Type { get; set; }

    /// <summary>Factor (default 1; negative = FlightGear's subtract form).</summary>
    public double? Factor { get; set; }

    /// <summary>Offset (default 0 for volume, 1 for pitch, as in FlightGear).</summary>
    public double? Offset { get; set; }

    /// <summary>Lower clamp (default 0).</summary>
    public double? Min { get; set; }

    /// <summary>Upper clamp (default 0 = none).</summary>
    public double? Max { get; set; }
}

/// <summary>A cone of directivity (FlightGear/OpenAL): full gain within half the inner angle, the outer gain beyond half the outer angle, linear in between.</summary>
public sealed class SoundCone
{
    /// <summary>Inner angle, degrees (full cone).</summary>
    public double Inner { get; set; } = 360;

    /// <summary>Outer angle, degrees (full cone).</summary>
    public double Outer { get; set; } = 360;

    /// <summary>Gain outside the outer cone.</summary>
    public double OuterGain { get; set; }
}

/// <summary>One sound of a package.</summary>
public sealed class SoundDefinition
{
    /// <summary>Unique name (later files replace earlier ones of the same name).</summary>
    public string Name { get; set; } = "";

    /// <summary>Sound file relative to the package (FLAC or WAV).</summary>
    public string File { get; set; } = "";

    /// <summary>Playback mode.</summary>
    public SoundMode Mode { get; set; } = SoundMode.Once;

    /// <summary>Space of the sound.</summary>
    public SoundSpace Space { get; set; } = SoundSpace.Exterior;

    /// <summary>Volume category.</summary>
    public SoundCategory Category { get; set; } = SoundCategory.Environment;

    /// <summary>
    /// For an exterior sound: whether a listener inside hears it through the wall (false when the package has an
    /// interior recording of the same source, as FlightGear's cockpit engine set). For an interior sound: whether a
    /// listener outside hears it (an open door).
    /// </summary>
    public bool? Crosses { get; set; }

    /// <summary>Trigger condition (FlightGear condition grammar of the systems graphs).</summary>
    public FgCondition? When { get; set; }

    /// <summary>Trigger variable when there is no condition (non-zero = on; for <c>inTransit</c>: changing).</summary>
    public string? Property { get; set; }

    /// <summary>
    /// With <see cref="Property"/> and mode <c>once</c>: the sound fires on every change of the variable (a switch or
    /// lever moved), not on its being non-zero.
    /// </summary>
    public bool OnChange { get; set; }

    /// <summary>Volume factors.</summary>
    public List<SoundTerm> Volume { get; set; } = [];

    /// <summary>Pitch factors.</summary>
    public List<SoundTerm> Pitch { get; set; } = [];

    /// <summary>Position, body axes (x forward, y right, z down) from the package datum, m; null = at the listener (non-positional).</summary>
    public double[]? Position { get; set; }

    /// <summary>Axis of the directivity, body axes; null = omnidirectional.</summary>
    public double[]? Axis { get; set; }

    /// <summary>Cone of directivity around <see cref="Axis"/>.</summary>
    public SoundCone? Cone { get; set; }

    /// <summary>Name of a directivity table of the file (dB versus angle from the axis), applied with the cone.</summary>
    public string? Directivity { get; set; }

    /// <summary>Distance within which the level does not grow, m (FlightGear <c>reference-dist</c>, default 60).</summary>
    public double ReferenceDistance { get; set; } = 60;

    /// <summary>Distance beyond which the sound is not played, m (FlightGear <c>max-dist</c>, default 6000).</summary>
    public double MaxDistance { get; set; } = 6000;

    /// <summary>Seconds the trigger must hold before the sound starts (FlightGear <c>delay-sec</c>).</summary>
    public double DelaySeconds { get; set; }

    /// <summary>Level correction, dB (calibration of a group of recordings).</summary>
    public double GainDb { get; set; }

    /// <summary>
    /// Absolute level of a calibrated sound, dB SPL at the reference distance, when its volume terms are 1: the sample
    /// is scaled by its RMS so it plays at this level (with <see cref="SoundSet.FullScaleSplDb"/>). Null = the
    /// recording's own level.
    /// </summary>
    public double? LevelDb { get; set; }

    /// <summary>Voice priority (higher keeps its voice when the pool is full; warnings 10).</summary>
    public int Priority { get; set; } = 5;

    /// <summary>False: kept in the file but not played (pending inputs; see <see cref="Note"/>).</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Why it is disabled, or where it comes from.</summary>
    public string? Note { get; set; }

    /// <summary>Provenance (FlightGear file and the sound's block), for the import report.</summary>
    public string? Source { get; set; }
}

/// <summary>Changes applied to the sounds of earlier files whose name matches a pattern (<c>*</c> wildcards).</summary>
public sealed class SoundPatch
{
    /// <summary>Name pattern.</summary>
    public string Match { get; set; } = "";

    /// <summary>New directivity table.</summary>
    public string? Directivity { get; set; }

    /// <summary>New axis.</summary>
    public double[]? Axis { get; set; }

    /// <summary>Added level, dB.</summary>
    public double? GainDb { get; set; }

    /// <summary>New category.</summary>
    public SoundCategory? Category { get; set; }

    /// <summary>New crossing rule.</summary>
    public bool? Crosses { get; set; }

    /// <summary>Enable or disable.</summary>
    public bool? Enabled { get; set; }

    /// <summary>Reason.</summary>
    public string? Note { get; set; }
}

/// <summary>A package's <c>sounds/*.json</c> file (schema <c>wingsim.sounds/1</c>).</summary>
public sealed class SoundDocument
{
    /// <summary>Schema id.</summary>
    public const string SchemaId = "wingsim.sounds/1";

    /// <summary>Schema id of the file.</summary>
    public string Schema { get; set; } = SchemaId;

    /// <summary>Where the file comes from.</summary>
    public string? Source { get; set; }

    /// <summary>Licence of the sounds it lists.</summary>
    public string? Licence { get; set; }

    /// <summary>The airframe wall between an exterior sound and a listener inside.</summary>
    public FuselageSpec? Fuselage { get; set; }

    /// <summary>Directivity tables: name → [angle from the axis (deg), level (dB)] pairs.</summary>
    public Dictionary<string, double[][]> DirectivityTables { get; set; } = [];

    /// <summary>The sounds.</summary>
    public List<SoundDefinition> Sounds { get; set; } = [];

    /// <summary>Sounds of earlier files removed by name.</summary>
    public List<string> Disable { get; set; } = [];

    /// <summary>Changes to sounds of earlier files.</summary>
    public List<SoundPatch> Patches { get; set; } = [];

    /// <summary>Cockpit control clicks: control kind (cockpit.json <c>kind</c>) → sound file.</summary>
    public Dictionary<string, string> ControlClicks { get; set; } = [];

    /// <summary>Level of the control clicks, dB.</summary>
    public double ControlClickGainDb { get; set; }
}

/// <summary>The wall of the airframe (see <see cref="Dsp.FuselageTransmission"/>).</summary>
public sealed class FuselageSpec
{
    /// <summary>Surface mass, kg/m².</summary>
    public double SurfaceMassKgM2 { get; set; } = 12;

    /// <summary>Leakage fraction.</summary>
    public double ApertureFraction { get; set; } = 1e-4;

    /// <summary>Source of the values.</summary>
    public string? Note { get; set; }
}

/// <summary>Reading and writing of sound files (comments and trailing commas allowed, like every package file).</summary>
public static class SoundJson
{
    /// <summary>The serializer options.</summary>
    public static JsonSerializerOptions Options { get; } = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = true,
        IndentSize = 2,
    };

    /// <summary>Reads a sound file.</summary>
    /// <param name="path">File path.</param>
    /// <returns>The document.</returns>
    public static SoundDocument Read(string path)
    {
        try
        {
            var doc = JsonSerializer.Deserialize<SoundDocument>(System.IO.File.ReadAllText(path), Options)
                      ?? throw new InvalidDataException("empty file.");
            if (doc.Schema != SoundDocument.SchemaId)
                throw new InvalidDataException($"schema '{doc.Schema}', expected '{SoundDocument.SchemaId}'.");
            return doc;
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"{path}: {ex.Message}", ex);
        }
    }

    /// <summary>Writes a sound file (deterministic).</summary>
    /// <param name="path">File path.</param>
    /// <param name="document">The document.</param>
    public static void Write(string path, SoundDocument document) =>
        System.IO.File.WriteAllText(path, JsonSerializer.Serialize(document, Options) + "\n");
}
