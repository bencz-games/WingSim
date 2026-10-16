using WingSim.Core.IO;
using WingSim.Engine.Settings;
using WingSim.Game.Menus;
using WingSim.Packages;
using WingSim.Simulation;
using WingSim.Simulation.Failures;
using WingSim.Simulation.Scenarios;
using WingSim.Simulation.Setup;

namespace WingSim.Game;

// Scenarios in the game (research 14 A1 §4–§5, FECHA 3.2): the Scenarios page lists the installed and the user's
// scenario files, flies one (ScenarioSetup applies its start, time, weather and load to the flight setup, the runner is
// attached when the flight is placed) and saves the flight as one (ScenarioSetup.Header + the instructor station's log).
// The game is also the instructor station's weather host: a METAR action becomes the session weather (sky, menus).
public sealed partial class WingSimGame : IScenarioWeather
{
    private ScenarioDocument? _pendingScenario;
    private string? _pendingScenarioPath, _runningScenarioPath;
    private List<ScenarioFile>? _scenarioFiles;

    /// <summary>The user's saved scenarios: <c>scenarios/</c> beside the settings file.</summary>
    private static string UserScenarioDirectory => Path.Combine(Path.GetDirectoryName(UserSettings.DefaultPath)!, "scenarios");

    IReadOnlyList<ScenarioFile> ISimulatorShell.Scenarios => _scenarioFiles ??= ReadScenarioFiles();

    string? ISimulatorShell.RunningScenarioPath => _aircraft?.Scenario is null ? null : _runningScenarioPath;

    private static List<ScenarioFile> ReadScenarioFiles()
    {
        var files = new List<ScenarioFile>();
        string installed = Path.Combine(DataPaths.Root, "scenarios");
        if (Directory.Exists(installed))
            files.AddRange(Directory.GetFiles(installed, "*.scenario.json").Order(StringComparer.Ordinal).Select(p => ScenarioFile.Read(p, false)));
        if (Directory.Exists(UserScenarioDirectory))
            files.AddRange(Directory.GetFiles(UserScenarioDirectory, "*.scenario.json").Order(StringComparer.Ordinal).Select(p => ScenarioFile.Read(p, true)));
        return files;
    }

    string? ISimulatorShell.FlyScenario(ScenarioFile file) => PrepareScenario(file.Document, file.Path, fly: true);

    /// <summary>
    /// The scenario's start, time, weather and load become the flight setup; it runs from the next placement for flight.
    /// Returns why it cannot, or null.
    /// </summary>
    private string? PrepareScenario(ScenarioDocument? scenario, string path, bool fly)
    {
        if (scenario is null)
            return "the scenario cannot be read";
        var entry = _aircraftList.FirstOrDefault(a => a.Id == scenario.Aircraft && a.Flyable);
        if (entry is null)
            return $"aircraft '{scenario.Aircraft}' is not installed";
        try
        {
            ScenarioSetup.Apply(scenario, _setup, _airports, entry.Mass, _weatherPresets);
        }
        catch (PackageException ex)
        {
            return ex.Message;
        }
        _pendingScenario = scenario;
        _pendingScenarioPath = path;
        _cmdTime = _cmdWeather = true;
        if (fly)
            _cmdFly = true;
        return null;
    }

    /// <summary>
    /// A placement for flight: the scenario prepared for it starts running (any other one stops), and the instructor
    /// station's METARs go to the session weather.
    /// </summary>
    private void AttachScenario(AircraftEntity aircraft)
    {
        aircraft.Instructor.Weather = this;
        aircraft.Scenario = null;
        _runningScenarioPath = null;
        if (_pendingScenario is not { } scenario)
            return;
        aircraft.Scenario = new ScenarioRunner(scenario, aircraft, _session.Clock.Step);
        _runningScenarioPath = _pendingScenarioPath;
        _pendingScenario = null;
        _pendingScenarioPath = null;
        Console.WriteLine($"Scenario '{scenario.Name}' running ({scenario.Events.Count} events, seed {scenario.Seed}).");
    }

    string? ISimulatorShell.SaveScenario(out string? failure)
    {
        failure = null;
        var aircraft = _aircraft;
        var entry = aircraft is null ? null : _aircraftList.FirstOrDefault(a => a.Id == aircraft.Package.Id);
        if (aircraft is null || entry?.Mass is not { } mass)
        {
            failure = "no flight to save";
            return null;
        }
        // The load the flight started with: the setup's, as the placement applied it.
        Span<double> payload = stackalloc double[mass.Payload.Count];
        Span<double> fuel = stackalloc double[mass.Tanks.Count];
        entry.PayloadOf(_setup, payload);
        entry.TankFill(_setup, fuel);
        var stations = new Dictionary<string, double>();
        for (int i = 0; i < mass.Payload.Count; i++)
            stations[mass.Payload[i].Name] = payload[i];
        var tanks = new Dictionary<string, double>();
        for (int i = 0; i < mass.Tanks.Count; i++)
            tanks[mass.Tanks[i].Name] = fuel[i];
        string name = $"{entry.Name} at {_setup.Airport.Ident} {_setup.Utc:yyyy-MM-dd HH:mm}Z";
        var header = ScenarioSetup.Header(_setup, name, AppliedMetar, stations, tanks, aircraft.Failures.Seed);
        // A scenario that was running keeps its events, before the instructor's.
        if (aircraft.Scenario is { } running)
            header.Events.AddRange(running.Document.Events);
        var document = aircraft.Instructor.SaveAsScenario(header, _session.Clock.Step);
        try
        {
            Directory.CreateDirectory(UserScenarioDirectory);
            string path = Path.Combine(UserScenarioDirectory,
                $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-{aircraft.Package.Id}-{_setup.Airport.Ident}.scenario.json");
            File.WriteAllText(path, document.ToJson());
            _scenarioFiles = null;
            Console.WriteLine($"Scenario saved: {path} ({document.Events.Count} events).");
            return path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            failure = ex.Message;
            return null;
        }
    }

    /// <summary>A METAR from a scenario or the instructor: the session weather becomes it (smoothly, as a menu edit).</summary>
    void IScenarioWeather.ApplyMetar(string metar)
    {
        _setup.Weather = WeatherSetup.FromMetar(metar, _setup.Airport.Reference.LatitudeDegrees, _setup.Utc);
        _setup.WeatherPresetId = null;
        _setup.WeatherCustomised = true;
        OnWeatherEdited();
    }
}
