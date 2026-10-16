using WingSim.Engine.Input.Bindings;
using WingSim.Engine.Settings;
using WingSim.Environment.Weather;
using WingSim.World.Airports;

namespace WingSim.Game.Menus;

/// <summary>Progress of a background load, written by the loader thread and read by the loading screen.</summary>
public sealed class LoadProgress
{
    private readonly Lock _lock = new();
    private string _stage = "";
    private double _fraction;

    public string Stage
    {
        get { lock (_lock) return _stage; }
    }

    public double Fraction
    {
        get { lock (_lock) return _fraction; }
    }

    /// <summary>Error message when the load failed (the menu returns to the setup screen and shows it).</summary>
    public string? Error { get; set; }

    public void Report(string stage, double fraction)
    {
        lock (_lock)
        {
            _stage = stage;
            _fraction = Math.Clamp(fraction, 0, 1);
        }
    }
}

/// <summary>A selectable display resolution.</summary>
public readonly record struct DisplayResolution(int Width, int Height);

/// <summary>
/// What the menus can see and ask of the simulator. The menus are pure UI over this contract: they edit
/// <see cref="Setup"/> and <see cref="Settings"/> and request actions; the game performs them between frames.
/// </summary>
public interface ISimulatorShell
{
    FlightSetup Setup { get; }
    UserSettings Settings { get; }
    UnitSystem Units { get; }
    IReadOnlyList<AircraftEntry> Aircraft { get; }
    IReadOnlyList<WeatherPreset> WeatherPresets { get; }
    IAirportCatalog Airports { get; }
    IRealWeatherSource? RealWeather { get; }

    /// <summary>The METAR the weather in force was decoded from when real weather is on, else null.</summary>
    string? AppliedMetar { get; }

    /// <summary>The 4D weather field in force (model, cycle, age, origin, credit line), or null.</summary>
    string? WeatherFieldStatus { get; }

    /// <summary>Take-off performance of the runway start for the current setup (null for other starts or without data).</summary>
    FlightDynamics.Performance.TakeoffResult? TakeoffPlan { get; }

    /// <summary>The weather the take-off plan is computed with (manual, METAR or the global field) and its source.</summary>
    Simulation.Performance.TakeoffWeather TakeoffWeather { get; }
    InputFrame Input { get; }
    InputBindings Bindings { get; }
    IReadOnlyList<DisplayResolution> Resolutions { get; }

    /// <summary>A flight is running (the menu is the pause menu).</summary>
    bool InFlight { get; }

    /// <summary>Id of the aircraft currently in the scene, or null.</summary>
    string? SceneAircraftId { get; }

    /// <summary>
    /// The aircraft in the scene (its bus, failure scheduler and package), or null: the pause menu's Engines and Failures
    /// pages act on it (writes take effect at the next simulation step).
    /// </summary>
    Simulation.AircraftEntity? SceneAircraft { get; }

    /// <summary>The scene aircraft's cockpit layout (engine controls, thrust lever detents), or null.</summary>
    Engine.Input.CockpitLayout? Cockpit { get; }

    /// <summary>The preview of the selected aircraft is still loading.</summary>
    bool PreviewLoading { get; }

    /// <summary>Last aircraft load failure, shown on the aircraft page.</summary>
    string? AircraftError { get; }

    LoadProgress Progress { get; }

    /// <summary>Thumbnail of an aircraft (package image or a capture of its preview), or null.</summary>
    WingSim.Engine.UI.Rendering.UiImage? ThumbnailOf(string aircraftId);

    /// <summary>Frame time and UI cost, for the settings page.</summary>
    (double FrameMs, double UiMs, long UiBytes) Diagnostics { get; }

    void AircraftSelectionChanged();
    void LocationChanged();
    void TimeChanged();
    void WeatherChanged();

    /// <summary>Applies the setup and flies (loading screen first).</summary>
    void Fly();

    /// <summary>The scenario files: installed (<c>data/scenarios</c>), then the user's saved ones.</summary>
    IReadOnlyList<ScenarioFile> Scenarios { get; }

    /// <summary>The file of the scenario running on the scene aircraft, or null.</summary>
    string? RunningScenarioPath { get; }

    /// <summary>
    /// Makes <paramref name="file"/>'s start, time, weather and load the flight setup and flies it with the scenario
    /// running; returns why it cannot (an unknown airport, an aircraft not installed), or null.
    /// </summary>
    string? FlyScenario(ScenarioFile file);

    /// <summary>
    /// Saves the flight (its setup and the instructor's actions since the placement) as a scenario in the user's folder;
    /// returns the file, or null with <paramref name="failure"/>.
    /// </summary>
    string? SaveScenario(out string? failure);

    void ResumeFlight();

    /// <summary>From the pause menu back to the flight-setup screen.</summary>
    void OpenFlightSetup();

    /// <summary>Settings were edited: apply (graphics when <paramref name="graphics"/>) and persist.</summary>
    void SettingsChanged(bool graphics);

    /// <summary>Input bindings were edited: apply and persist.</summary>
    void BindingsChanged();

    void Quit();
}
