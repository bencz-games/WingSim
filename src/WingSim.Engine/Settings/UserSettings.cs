using System.Text.Json;
using System.Text.Json.Serialization;
using WingSim.Engine.Graphics.Lights;
using WingSim.Engine.Graphics.Post;
using WingSim.Engine.Input.Bindings;

namespace WingSim.Engine.Settings;

public enum WindowMode
{
    Windowed,
    Borderless,
    Fullscreen,
}

/// <summary>Volumetric cloud march quality (steps per layer and near-field steps).</summary>
public enum CloudQuality
{
    Low,
    Medium,
    High,
    Ultra,
}

/// <summary>Sun shadow map resolution and view cascades.</summary>
public enum ShadowQuality
{
    Off,
    Low,
    Medium,
    High,
}

public enum SpeedUnit
{
    Knots,
    KilometresPerHour,
    MilesPerHour,
}

public enum AltitudeUnit
{
    Feet,
    Metres,
}

public enum PressureUnit
{
    Hectopascal,
    InchesOfMercury,
}

public enum TemperatureUnit
{
    Celsius,
    Fahrenheit,
}

public enum WeightUnit
{
    Kilograms,
    Pounds,
}

public enum DistanceUnit
{
    NauticalMiles,
    Kilometres,
}

public sealed class GraphicsSettings
{
    /// <summary>The preset the quality fields below came from (<see cref="GraphicsPresets"/>); Custom after a manual change.</summary>
    public QualityPreset Preset { get; set; } = QualityPreset.High;

    public AntiAliasingMode AntiAliasing { get; set; } = AntiAliasingMode.Taa;

    /// <summary>Scene resolution relative to the window, 0.5–2.</summary>
    public float RenderScale { get; set; } = 0.9f;

    /// <summary>How a render scale below 100 % reaches the window (TAAU or FSR 1; Auto picks per anti-aliasing mode).</summary>
    public Upscaler Upscaler { get; set; } = Upscaler.Auto;

    public CloudQuality CloudQuality { get; set; } = CloudQuality.High;
    public ShadowQuality ShadowQuality { get; set; } = ShadowQuality.High;

    /// <summary>Screen-space ambient occlusion (GTAO).</summary>
    public bool AmbientOcclusion { get; set; } = true;

    public TerrainDetail TerrainDetail { get; set; } = TerrainDetail.High;

    /// <summary>3D city buildings: reach of the levels of detail and their shadows (Off hides them).</summary>
    public CityDetail CityDetail { get; set; } = CityDetail.High;
    /// <summary>Halos of lamps at night: a camera lens's (photographs, videos) or the eye's dazzle. Not part of the presets.</summary>
    public LightGlare LightGlare { get; set; } = LightGlare.Camera;
    public bool VSync { get; set; } = true;
    public WindowMode WindowMode { get; set; } = WindowMode.Windowed;

    /// <summary>Window or fullscreen resolution, pixels (0 = default: 1600×900 windowed, desktop size otherwise).</summary>
    public int Width { get; set; }

    public int Height { get; set; }
}

public sealed class UnitSettings
{
    public SpeedUnit Speed { get; set; } = SpeedUnit.Knots;
    public AltitudeUnit Altitude { get; set; } = AltitudeUnit.Feet;
    public PressureUnit Pressure { get; set; } = PressureUnit.Hectopascal;
    public TemperatureUnit Temperature { get; set; } = TemperatureUnit.Celsius;
    public WeightUnit Weight { get; set; } = WeightUnit.Kilograms;
    public DistanceUnit Distance { get; set; } = DistanceUnit.NauticalMiles;
}

/// <summary>
/// Sound (research 14 E2): the master volume and one per category of the packages' sounds, whether the sound plays
/// while a menu is open, and the master compressor that keeps a take-off beside the engines and a quiet cockpit both
/// audible on ordinary speakers.
/// </summary>
public sealed class AudioSettings
{
    /// <summary>Sound on at all.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Master volume, 0–1.</summary>
    public float Master { get; set; } = 0.8f;

    /// <summary>
    /// Listening level, dB relative to the calibration (−20 … +20): at 0 the A320 flight deck in cruise (≈ 76 dB(A) in
    /// the simulation) plays at −20 LUFS (EBU R 128's −23 LUFS programme loudness plus 3 LU, the louder end games use), a comfortable level at a normal system volume. A presentation
    /// gain only: the physical levels the tests measure do not change.
    /// </summary>
    public float ListeningLevelDb { get; set; }

    /// <summary>Engines and APU, 0–1.</summary>
    public float Engines { get; set; } = 1f;

    /// <summary>Airflow, gear, rain, ground roll, touchdown, 0–1.</summary>
    public float Environment { get; set; } = 1f;

    /// <summary>Switches, levers, systems, 0–1.</summary>
    public float Cockpit { get; set; } = 1f;

    /// <summary>Aural warnings, chimes and callouts, 0–1.</summary>
    public float Warnings { get; set; } = 1f;

    /// <summary>Radio and cabin announcements, 0–1.</summary>
    public float Atc { get; set; } = 1f;

    /// <summary>Compress the loud scenes (recommended); off plays the levels as computed, which clip beside a jet at take-off power.</summary>
    public bool Compressor { get; set; } = true;

    /// <summary>Keep the sound playing while the simulation is paused (pause menu or pause key; frozen either way).</summary>
    public bool PlayWhilePaused { get; set; }
}

public sealed class InterfaceSettings
{
    /// <summary>Show the text flight-data overlay when a flight starts (H toggles it in flight).</summary>
    public bool ShowDebugOverlay { get; set; } = true;

    /// <summary>Menu size relative to the automatic, resolution-based scale, 0.75–1.5.</summary>
    public float UiScale { get; set; } = 1f;

    /// <summary>Show local time (true) or UTC in the time-of-day editor.</summary>
    public bool LocalTime { get; set; } = true;
}

public sealed class ControlSettings
{
    /// <summary>Joystick used for flight axes and buttons (SDL index), −1 = none.</summary>
    public int Joystick { get; set; }

    public InputBindingsDocument? Bindings { get; set; }

    /// <summary>
    /// Keyboard pitch: hold (the default: the column stays where the keys leave it, as a hand holding the yoke; Delete
    /// centres it) or spring-centred (releasing a key lets go of the yoke, so the nose drops back by the AoA gained).
    /// </summary>
    public Input.KeyboardPitchMode KeyboardPitch { get; set; } = Input.KeyboardPitchMode.Hold;

    /// <summary>Keyboard-pilot aid (not physics): released pitch keys hand the column force over to the stabilizer trim.</summary>
    public bool KeyboardAutoTrim { get; set; }
}

/// <summary>The last flight set-up, restored on the next launch.</summary>
public sealed class FlightSetupMemory
{
    public string? Aircraft { get; set; }
    public string? Airport { get; set; }
    public string? Runway { get; set; }
    public string? Parking { get; set; }

    /// <summary>runway | parking | approach | cruise</summary>
    public string? Start { get; set; }

    public double ApproachDistanceNm { get; set; } = 10;
    public double CruiseAltitudeFt { get; set; } = 35_000;
    public string? WeatherPreset { get; set; }

    /// <summary>Custom weather (null = the preset), serialised <c>WeatherScenario</c>.</summary>
    public string? Weather { get; set; }

    /// <summary>Global model behind real weather: gfs | ecmwf | off.</summary>
    public string WeatherModel { get; set; } = "gfs";

    /// <summary>Fuel load, fraction of capacity (null = the package default).</summary>
    public double? FuelFraction { get; set; }

    /// <summary>Custom fuel per tank, kg (tank name → content; empty = the standard order for the fraction).</summary>
    public Dictionary<string, double> FuelTanks { get; set; } = [];

    /// <summary>Planned trip fuel of the load sheet, kg (null = two thirds of the fuel load).</summary>
    public double? TripFuel { get; set; }

    /// <summary>Payload per station, kg (station name → mass).</summary>
    public Dictionary<string, double> Payload { get; set; } = [];
}

/// <summary>
/// Everything the user sets in the menus, persisted as JSON in the per-user configuration folder
/// (<c>~/.config/WingSim/settings.json</c> on Linux, <c>%APPDATA%\WingSim</c> on Windows,
/// <c>~/Library/Application Support/WingSim</c> on macOS). Unknown fields are ignored and missing ones keep their
/// defaults, so files from older and newer builds both load.
/// </summary>
public sealed class UserSettings
{
    /// <summary>
    /// Settings format version. 2: keyboard pitch defaults to hold; files from version 1 (or without a version) are
    /// migrated once, since spring mode let go of the yoke at every key release (owner reports of a "whip").
    /// </summary>
    public const int CurrentVersion = 2;

    /// <summary>Version of the file this was read from (0 = before versioning); written as <see cref="CurrentVersion"/>.</summary>
    public int Version { get; set; }

    public GraphicsSettings Graphics { get; set; } = new();
    public ControlSettings Controls { get; set; } = new();
    public UnitSettings Units { get; set; } = new();
    public InterfaceSettings Interface { get; set; } = new();
    public AudioSettings Audio { get; set; } = new();
    public FlightSetupMemory LastFlight { get; set; } = new();

    /// <summary>Default file location.</summary>
    public static string DefaultPath => Path.Combine(
        System.Environment.GetFolderPath(System.Environment.SpecialFolder.ApplicationData, System.Environment.SpecialFolderOption.Create),
        "WingSim", "settings.json");

    /// <summary>Loads <paramref name="path"/>; a missing or unreadable file gives the defaults (reported through <paramref name="log"/>).</summary>
    public static UserSettings Load(string path, Action<string>? log = null)
    {
        if (!File.Exists(path))
            return new UserSettings();
        try
        {
            string json = File.ReadAllText(path);
            return Parse(json);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            log?.Invoke($"Settings '{path}' could not be read ({ex.Message}); using defaults.");
            return new UserSettings();
        }
    }

    public static UserSettings Parse(string json)
    {
        var s = JsonSerializer.Deserialize(json, SettingsJsonContext.Default.UserSettings) ?? new UserSettings();
        s.Graphics ??= new();
        s.Controls ??= new();
        s.Units ??= new();
        s.Interface ??= new();
        s.Audio ??= new();
        s.LastFlight ??= new();
        s.Audio.Master = Math.Clamp(s.Audio.Master, 0f, 1f);
        s.Audio.ListeningLevelDb = Math.Clamp(s.Audio.ListeningLevelDb, -20f, 20f);
        s.Audio.Engines = Math.Clamp(s.Audio.Engines, 0f, 1f);
        s.Audio.Environment = Math.Clamp(s.Audio.Environment, 0f, 1f);
        s.Audio.Cockpit = Math.Clamp(s.Audio.Cockpit, 0f, 1f);
        s.Audio.Warnings = Math.Clamp(s.Audio.Warnings, 0f, 1f);
        s.Audio.Atc = Math.Clamp(s.Audio.Atc, 0f, 1f);
        s.Graphics.RenderScale = Math.Clamp(s.Graphics.RenderScale, PostSettings.MinRenderScale, PostSettings.MaxRenderScale);
        s.Interface.UiScale = Math.Clamp(s.Interface.UiScale, 0.75f, 1.5f);
        if (s.Version < 2)
            s.Controls.KeyboardPitch = Input.KeyboardPitchMode.Hold;
        s.Version = CurrentVersion;
        return s;
    }

    public string ToJson()
    {
        Version = CurrentVersion;
        return JsonSerializer.Serialize(this, SettingsJsonContext.Default.UserSettings);
    }

    /// <summary>Writes atomically (temporary file + rename), so a crash never leaves a truncated file.</summary>
    public void Save(string path)
    {
        string? dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (dir is not null)
            Directory.CreateDirectory(dir);
        string temp = path + ".tmp";
        File.WriteAllText(temp, ToJson());
        File.Move(temp, path, overwrite: true);
    }
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    ReadCommentHandling = JsonCommentHandling.Skip,
    AllowTrailingCommas = true,
    UseStringEnumConverter = true,
    WriteIndented = true)]
[JsonSerializable(typeof(UserSettings))]
internal sealed partial class SettingsJsonContext : JsonSerializerContext;
