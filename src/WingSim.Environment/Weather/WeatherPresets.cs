using System.Text.Json;
using System.Text.Json.Serialization;

namespace WingSim.Environment.Weather;

/// <summary>
/// A named weather scenario from <c>data/weather/&lt;id&gt;.json</c>. The <see cref="Icon"/> is a symbolic name the
/// UI maps to a glyph (unknown names fall back to a generic cloud), so presets stay plain data.
/// </summary>
/// <param name="Id">File name without extension.</param>
/// <param name="Name">Display name.</param>
/// <param name="Description">One-line description for the menu.</param>
/// <param name="Icon">Symbolic icon name.</param>
/// <param name="Order">Sort order in the menu.</param>
/// <param name="Scenario">The weather.</param>
/// <param name="RunwayRelativeWind">
/// Wind directions are relative to the departure runway (0 = straight down the runway as a headwind, 90 = from
/// the right), so a "crosswind" preset is a crosswind at any airport. Use <see cref="ScenarioFor"/>.
/// </param>
public sealed record WeatherPreset(string Id, string Name, string Description, string Icon, int Order,
    WeatherScenario Scenario, bool RunwayRelativeWind = false)
{
    /// <summary>The scenario with its wind directions made true for a runway heading (degrees true).</summary>
    public WeatherScenario ScenarioFor(double runwayHeadingDeg)
    {
        if (!RunwayRelativeWind)
            return Scenario;
        static double Rotate(double deg, double by) => ((deg + by) % 360 + 360) % 360;
        var s = Scenario;
        return s with
        {
            SurfaceWind = s.SurfaceWind with { FromDirectionDeg = Rotate(s.SurfaceWind.FromDirectionDeg, runwayHeadingDeg) },
            WindsAloft = s.WindsAloft.Select(l => l with { FromDirectionDeg = Rotate(l.FromDirectionDeg, runwayHeadingDeg) }).ToArray(),
        };
    }
}

/// <summary>Loading and saving of <see cref="WeatherScenario"/> documents and the preset folder.</summary>
public static class WeatherPresets
{
    /// <summary>File layout of a preset: metadata around the scenario.</summary>
    internal sealed class PresetDocument
    {
        public string Name { get; set; } = "";
        public string Description { get; set; } = "";
        public string Icon { get; set; } = "cloud";
        public int Order { get; set; } = 100;
        public bool RunwayRelativeWind { get; set; }
        public WeatherScenario? Scenario { get; set; }
    }

    /// <summary>
    /// Every <c>*.json</c> preset under <paramref name="directory"/>, by <see cref="WeatherPreset.Order"/> then name.
    /// A malformed file is reported through <paramref name="log"/> and skipped.
    /// </summary>
    public static IReadOnlyList<WeatherPreset> LoadAll(string directory, Action<string>? log = null)
    {
        var presets = new List<WeatherPreset>();
        if (!Directory.Exists(directory))
            return presets;
        foreach (string path in Directory.EnumerateFiles(directory, "*.json"))
        {
            try
            {
                presets.Add(Load(path));
            }
            catch (Exception ex) when (ex is JsonException or InvalidDataException or IOException)
            {
                log?.Invoke($"Weather preset '{path}' skipped: {ex.Message}");
            }
        }
        presets.Sort((a, b) => a.Order != b.Order ? a.Order.CompareTo(b.Order) : string.CompareOrdinal(a.Name, b.Name));
        return presets;
    }

    /// <summary>Reads one preset file; the id is the file name without extension.</summary>
    public static WeatherPreset Load(string path)
    {
        using var stream = File.OpenRead(path);
        var doc = JsonSerializer.Deserialize(stream, WeatherJsonContext.Default.PresetDocument)
                  ?? throw new InvalidDataException("empty document");
        var scenario = doc.Scenario ?? throw new InvalidDataException("missing \"scenario\"");
        Validate(scenario);
        return new WeatherPreset(Path.GetFileNameWithoutExtension(path), doc.Name, doc.Description, doc.Icon, doc.Order, scenario,
            doc.RunwayRelativeWind);
    }

    /// <summary>Serialises a scenario (settings files, saved situations).</summary>
    public static string Serialize(WeatherScenario scenario) =>
        JsonSerializer.Serialize(scenario, WeatherJsonContext.Default.WeatherScenario);

    /// <summary>Parses a scenario written by <see cref="Serialize"/>.</summary>
    public static WeatherScenario Deserialize(string json)
    {
        var scenario = JsonSerializer.Deserialize(json, WeatherJsonContext.Default.WeatherScenario)
                       ?? throw new InvalidDataException("empty document");
        Validate(scenario);
        return scenario;
    }

    /// <summary>Rejects values no weather can have (a typo in a preset fails at load, naming the field).</summary>
    public static void Validate(WeatherScenario s)
    {
        ArgumentNullException.ThrowIfNull(s);
        if (s.SurfaceWind is null || s.WindsAloft is null || s.Clouds is null || s.RunwayCondition is null)
            throw new InvalidDataException("surfaceWind, windsAloft, clouds and runwayCondition are required");
        if (s.SurfaceTemperatureC is < -90 or > 60)
            throw new InvalidDataException($"surfaceTemperatureC {s.SurfaceTemperatureC} outside -90..60");
        if (s.QnhHpa is < 870 or > 1085)
            throw new InvalidDataException($"qnhHpa {s.QnhHpa} outside 870..1085");
        if (s.SurfaceWind.SpeedKt < 0 || s.SurfaceWind.GustKt < 0)
            throw new InvalidDataException("surface wind speeds must not be negative");
        if (!(s.VisibilityM > 0))
            throw new InvalidDataException("visibilityM must be positive");
        foreach (var c in s.Clouds)
        {
            if (c.CoverageOktas is < 0 or > 8)
                throw new InvalidDataException($"cloud coverage {c.CoverageOktas} outside 0..8 oktas");
            if (!(c.TopFtAgl > c.BaseFtAgl))
                throw new InvalidDataException($"cloud top {c.TopFtAgl} ft must be above its base {c.BaseFtAgl} ft");
        }
    }
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    ReadCommentHandling = JsonCommentHandling.Skip,
    AllowTrailingCommas = true,
    UseStringEnumConverter = true,
    WriteIndented = true,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow)]
[JsonSerializable(typeof(WeatherScenario))]
[JsonSerializable(typeof(WeatherPresets.PresetDocument))]
internal sealed partial class WeatherJsonContext : JsonSerializerContext;
