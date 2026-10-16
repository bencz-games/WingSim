using System.Globalization;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework;
using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;
using WingSim.Core.Units;
using WingSim.Core.Diagnostics;
using WingSim.Engine.Animation;
using WingSim.Engine.Cameras;
using WingSim.Engine.Graphics.Airport;
using WingSim.Engine.Graphics.Clouds;
using WingSim.Engine.Graphics.Cockpit;
using WingSim.Engine.Graphics.Lights;
using WingSim.Engine.Graphics.Models;
using WingSim.Engine.Graphics.Terrain;
using WingSim.Engine.Graphics;
using WingSim.Engine.Input;
using WingSim.Engine.Settings;
using WingSim.Engine.UI;
using WingSim.Environment.Atmosphere;
using WingSim.Environment.Celestial;
using WingSim.Environment.Weather;
using WingSim.FlightDynamics.Initialization;
using WingSim.Game.Menus;
using WingSim.Packages;
using WingSim.Sdk.Variables;
using WingSim.Simulation;
using WingSim.World.Airports;
using WingSim.World;

namespace WingSim.Game;

/// <summary>Session: the airport world, the aircraft, starts, weather and time, and the background loads.</summary>
public sealed partial class WingSimGame
{
    /// <summary>Everything that belongs to one loaded aircraft; swapped as a unit when the aircraft changes.</summary>
    private sealed record LoadedAircraft(AircraftEntity Entity, ModelData Model, ModelInstance Instance,
        PackageAnimator? Animator, ExteriorLights? Lights, FlightDataHud FlightHud, FlightInput Input, CockpitLamps? Lamps,
        Engine.Audio.AircraftSounds? Sounds) : IDisposable
    {
        public void Dispose()
        {
            Sounds?.Dispose();
            Entity.Dispose();
            Model.Dispose();
        }
    }

    private readonly FlightSetup _setup = new();
    private readonly LoadProgress _progress = new();
    private UserSettings _settings = new();
    private string? _settingsPath;
    private Engine.Input.Bindings.InputBindings _bindings = Engine.Input.Bindings.InputBindings.Defaults();
    private Engine.Input.Bindings.InputFrame _input = null!;
    private string _inputHelp = "";
    private UnitSystem _units = null!;
    private IAirportCatalog _airports = null!;
    private AirportServices? _airportServices;
    private IReadOnlyList<AircraftEntry> _aircraftList = [];
    private readonly TakeoffPlanner _takeoffPlanner = new();
    private readonly Simulation.Performance.TakeoffWeatherTracker _takeoffWeather = new();
    private FlightDynamics.Performance.TakeoffResult? _appliedTakeoffPlan;
    private bool _awaitingTakeoff;
    private IReadOnlyList<WeatherPreset> _weatherPresets = [];

    // World of the current airport.
    private AirportInfo? _worldAirport;
    private GameWorld _gameWorld = null!;
    private RenderSpace _space = null!;
    private AirportScenery? _scenery;

    // Shared by every world: the airports' pavement and light renderers (W3).
    private PavementRenderer? _pavement;
    private AirportLightRenderer? _airportLights;

    // A world being built on a worker thread (the user picked another airport in the setup menu).
    private Task<GameWorld>? _worldTask;
    private AirportInfo? _worldTaskAirport;

    // The aircraft in the scene (null until the first one is loaded).
    private LoadedAircraft? _loaded;
    private AircraftEntity? _aircraft;
    private ModelData? _model;
    private ModelInstance? _instance;
    private bool _cabinPending;   // the instance has interior parts and its CabinVisibility is not rendered yet
    private bool _lampShadows;    // the preset gives the aircraft's own lamps shadow maps (applied outside the cockpit)
    private PackageAnimator? _animator;
    private ExteriorLights? _exteriorLights;
    private CockpitLamps? _cockpitLamps;
    private FlightDataHud? _flightHud;
    private FlightInput? _flightInput;
    private string? _aircraftError;

    // Background work.
    private Task<LoadedAircraft>? _previewTask;
    private string? _previewTaskId;
    private Task<FlyResult>? _flyTask;
    private Mode _modeBeforeLoading;

    // Weather and time transitions.
    private WeatherScenario _weatherApplied = WeatherScenario.Standard;
    private string _cloudKey = "";
    private bool _useCliClouds;
    private DateTime _timeTarget;
    private bool _timeFollowing;

    /// <summary>
    /// Time constant of the session clock following a time edited in the menus, s: the sun tracks the time slider while it
    /// is dragged and a preset (dusk, night) is reached in about half a second, whatever the distance.
    /// </summary>
    private const double TimeFollowTau = 0.12;

    /// <summary>Frames left of fast exposure adaptation after a menu edit (<see cref="SettleExposureAfterMenuEdit"/>); 0 = normal.</summary>
    private int _fastAdaptationFrames;

    /// <summary>
    /// Frames of fast adaptation after the last change of a menu edit, a new preview scene or the start of a flight (about
    /// a second). A start-up snap alone left a night scene over-exposed (owner's video, 2026-10-15: SBGR at 03:30 opened
    /// lit like dawn), for the same reason a single snap fails after an edit.
    /// </summary>
    private const int MenuEditFastFrames = 60;

    /// <summary>Exposure adaptation time constant while a menu edit settles, s (the eye's are 0.7 s brighter, 4 s darker).</summary>
    private const float MenuEditAdaptation = 0.15f;

    private sealed record FlyResult(LoadedAircraft Aircraft, bool IsNew, CloudLayers? Clouds);

    private static AircraftViewGeometry DefaultViewGeometry => new(AircraftViewGeometry.ReferenceRadius,
        AircraftViewGeometry.ChaseRadii * AircraftViewGeometry.ReferenceRadius, AircraftViewGeometry.TailRadii * AircraftViewGeometry.ReferenceRadius,
        AircraftViewGeometry.OrbitRadii * AircraftViewGeometry.ReferenceRadius, new Vec3d(-3.3, -0.55, -0.6));

    // ---- Initial set-up ------------------------------------------------------------------------------------

    /// <summary>The flight set-up at launch: the last flight (from settings), overridden by explicit command-line options.</summary>
    private void InitialiseSetup()
    {
        var last = _settings.LastFlight;
        bool automation = _options.Automation;

        // The command line, else the last flight (not in automation, which must not depend on the user's settings), else
        // the first installed package: no aircraft type is built into the simulator.
        string? id = _options.Aircraft ?? (automation ? null : last.Aircraft);
        if (id is null || !_aircraftList.Any(a => a.Id == id && a.Flyable))
            id = _aircraftList.FirstOrDefault(a => a.Flyable)?.Id ?? id ?? "";
        _setup.AircraftId = id;
        if (!automation)
        {
            _setup.FuelFraction = last.FuelFraction;
            _setup.TripFuel = last.TripFuel;
            foreach (var (station, kg) in last.Payload)
                _setup.Payload[station] = kg;
            foreach (var (tank, kg) in last.FuelTanks)
                _setup.FuelTanks[tank] = kg;
        }

        string? ident = _options.Airport ?? (automation ? null : last.Airport);
        var known = ident is null ? null : _airports.GetAirport(ident);
        if (ident is not null && known is null)
            Console.WriteLine($"Unknown airport '{ident}': starting at the default airport.");
        var airport = known
                      ?? _airports.GetAirport(AirportSession.DefaultAirport)
                      ?? _airports.GetAirport(SyntheticAirportCatalog.Ident)
                      ?? _airports.Search("", 1)[0];
        _setup.SetAirport(_airports, airport);
        if (!automation)
        {
            if (last.Runway is { } rwy && _setup.Runways.Any(r => r.Designator == rwy))
                _setup.RunwayDesignator = rwy;
            if (last.Parking is { } stand && _setup.ParkingSpots.Any(p => p.Name == stand))
                _setup.ParkingName = stand;
            _setup.ApproachDistanceNm = last.ApproachDistanceNm;
            _setup.CruiseAltitudeFt = last.CruiseAltitudeFt;
        }
        // W3: --runway (SBGR starts on 10L unless the last flight chose otherwise) and --gate.
        _setup.WeatherModel = ParseWeatherModel(_options.WeatherField ?? (automation ? "gfs" : last.WeatherModel));
        bool defaultField = _options.Airport is null && airport.Ident == AirportSession.DefaultAirport && (automation || last.Runway is null);
        if ((_options.Runway ?? (defaultField ? AirportSession.DefaultRunway : null)) is { } runwayWanted)
        {
            var match = _setup.Runways.FirstOrDefault(e => SameDesignator(e.Designator, runwayWanted));
            if (match is not null)
                _setup.RunwayDesignator = match.Designator;
            else
                Console.WriteLine($"Runway {runwayWanted} not found at {airport.Ident}; runways: {string.Join(", ", _setup.Runways.Select(e => e.Designator))}");
        }
        bool gateGiven = false;
        if (_options.Gate is { } gate)
        {
            var stand = _setup.ParkingSpots.FirstOrDefault(p => SameDesignator(p.Name, gate));
            if (stand is not null)
            {
                _setup.ParkingName = stand.Name;
                gateGiven = true;
            }
            else
            {
                Console.WriteLine($"Stand/gate '{gate}' not found at {airport.Ident} ({_setup.ParkingSpots.Count} known): " +
                    string.Join(" ", _setup.ParkingSpots.Take(40).Select(p => p.Name)));
            }
        }
        string? start = gateGiven && !_options.Given("--start") ? "parking" : _options.Given("--start") || automation ? _options.Start : last.Start;
        _setup.Start = start switch
        {
            "approach" => StartKind.Approach,
            "cruise" => StartKind.Cruise,
            "parking" when _setup.ParkingSpots.Count > 0 => StartKind.Parking,
            _ => StartKind.Runway,
        };

        if (_options.Given("--time") || _options.Given("--date") || automation)
        {
            // Local mean solar time → UTC (longitude / 15° per hour), on today's date (or --date).
            double longitude = _options.Position?.LonDeg ?? airport.Reference.LongitudeDegrees;
            double utcHours = _options.TimeOfDay - longitude / 15.0;
            _setup.Utc = DateTime.SpecifyKind((_options.Date ?? DateTime.UtcNow.Date).AddHours(utcHours), DateTimeKind.Utc);
        }
        else
        {
            // Interactive start: now, to the minute, as a real flight would be (the time page sets any other). Automation
            // keeps its fixed local solar time above, so captures and checks stay reproducible.
            var now = DateTime.UtcNow;
            _setup.Utc = DateTime.SpecifyKind(now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMinute)), DateTimeKind.Utc);
        }
        _utc = _setup.Utc;

        WeatherPreset? preset = null;
        if (_options.Weather is { } wanted)
        {
            preset = _weatherPresets.FirstOrDefault(p => p.Id == wanted)
                     ?? throw new ArgumentException($"Unknown weather preset '{wanted}' (data/weather).");
        }
        if (preset is not null)
        {
            _setup.WeatherPresetId = preset.Id;
            _setup.Weather = preset.ScenarioFor(_setup.RunwayHeadingDeg);
            _setup.WeatherWindFollowsRunway = preset.RunwayRelativeWind;
        }
        else if (_options.Fly || _options.Capture)
        {
            // Historic automation sky: ISA, calm, and the --clouds layers in metres MSL.
            _useCliClouds = true;
            _setup.WeatherPresetId = null;
            _setup.Weather = WeatherScenario.Standard;
        }
        else if (last.Weather is { } json)
        {
            try
            {
                _setup.Weather = WeatherPresets.Deserialize(json);
                _setup.WeatherPresetId = last.WeatherPreset;
                _setup.WeatherCustomised = true;
            }
            catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidDataException)
            {
                Console.WriteLine($"Saved weather ignored: {ex.Message}");
            }
        }
        if (!_useCliClouds && last.Weather is null && preset is null)
        {
            var p = MenuLookup.Preset(_weatherPresets, last.WeatherPreset ?? "few-clouds") ?? (_weatherPresets.Count > 0 ? _weatherPresets[0] : null);
            if (p is not null)
            {
                _setup.WeatherPresetId = p.Id;
                _setup.Weather = p.ScenarioFor(_setup.RunwayHeadingDeg);
                _setup.WeatherWindFollowsRunway = p.RunwayRelativeWind;
            }
        }
        if (_options.SurfaceWind is { } wind) // --wind DIR/KT over whatever the weather says (gear, waves)
        {
            _setup.Weather = _setup.Weather with { SurfaceWind = new SurfaceWindSpec(wind.FromDeg, wind.Knots) };
            _setup.WeatherWindFollowsRunway = false;
        }
        // --real-weather and --weather-snapshot: the setup's own switch is on, as when the user turns it on in the menu
        // (the weather page then shows the report in force, not the preset's).
        if (_options.RealWeather && !_setup.Weather.RealWeather)
            _setup.Weather = _setup.Weather with { RealWeather = true };
        _weatherApplied = _setup.Weather;
        if (_options.Scenario is { } scenarioPath)
        {
            var file = ScenarioFile.Read(Path.GetFullPath(scenarioPath), user: false);
            string? error = file.Error ?? PrepareScenario(file.Document, file.Path, fly: false);
            if (error is not null)
                throw new ArgumentException($"--scenario {scenarioPath}: {error}");
            _utc = _setup.Utc;
            _weatherApplied = _setup.Weather;
            _useCliClouds = false; // the scenario's weather, not the automation sky
        }
    }

    /// <summary>Runway designators and stand names compared as pilots say them: case and leading zeros ignored ("9" = "09").</summary>
    private static bool SameDesignator(string a, string b) =>
        string.Equals(a.Trim().TrimStart('0'), b.Trim().TrimStart('0'), StringComparison.OrdinalIgnoreCase);

    private static WingSim.Environment.Weather.Field.WeatherFieldSource ParseWeatherModel(string? name) => name switch
    {
        "ecmwf" => WingSim.Environment.Weather.Field.WeatherFieldSource.Ecmwf,
        "off" => WingSim.Environment.Weather.Field.WeatherFieldSource.Scenario,
        _ => WingSim.Environment.Weather.Field.WeatherFieldSource.Gfs,
    };

    /// <summary>Remembers the set-up for the next launch.</summary>
    private void StoreLastFlight()
    {
        var last = _settings.LastFlight;
        last.Aircraft = _setup.AircraftId;
        last.Airport = _setup.Airport.Ident;
        last.Runway = _setup.RunwayDesignator;
        last.Parking = _setup.ParkingName;
        last.Start = _setup.Start.ToString().ToLowerInvariant();
        last.ApproachDistanceNm = _setup.ApproachDistanceNm;
        last.CruiseAltitudeFt = _setup.CruiseAltitudeFt ?? last.CruiseAltitudeFt;
        last.WeatherPreset = _setup.WeatherPresetId;
        last.Weather = _setup.WeatherCustomised ? WeatherPresets.Serialize(_setup.Weather) : null;
        last.WeatherModel = _setup.WeatherModel switch
        {
            WingSim.Environment.Weather.Field.WeatherFieldSource.Gfs => "gfs",
            WingSim.Environment.Weather.Field.WeatherFieldSource.Ecmwf => "ecmwf",
            _ => "off",
        };
        last.FuelFraction = _setup.FuelFraction;
        last.TripFuel = _setup.TripFuel;
        last.Payload.Clear();
        foreach (var (k, v) in _setup.Payload)
            last.Payload[k] = v;
        last.FuelTanks.Clear();
        foreach (var (k, v) in _setup.FuelTanks)
            last.FuelTanks[k] = v;
    }

    // ---- World -------------------------------------------------------------------------------------------------

    /// <summary>
    /// The airport catalogue the menus search: W3's OurAirports database (every airport in the world, runways and
    /// stands from the same layouts the world is built from). Without it (offline on the very first run, before the
    /// database could be downloaded) the synthetic test field is the only airport.
    /// </summary>
    private IAirportCatalog OpenAirportCatalog()
    {
        _airportServices = AirportServices.Open(_options, msg => Console.WriteLine(msg));
        if (_airportServices is { } services)
            return services.Catalog;
        Console.WriteLine("No airport database: the synthetic test field is the only airport.");
        return new SyntheticAirportCatalog();
    }

    /// <summary>
    /// Builds the world of an airport (<see cref="GameWorld"/>: W3's airports on W1's streamed real terrain or the
    /// flat airfield) and its renderers, replacing the previous one. The airport and terrain load on the calling
    /// thread; the GPU part on the main thread (inline when called from it).
    /// </summary>
    private void BuildWorld(AirportInfo airport, IReadOnlyList<RunwayEndInfo> runways)
    {
        var profile = LoadProfile.Current;
        GameWorld world;
        using (LoadProfile.Measure("world: airport and terrain build"))
            world = CreateWorld(airport, runways);
        _mainThread.Run(() =>
        {
            using (profile?.In("world: GPU install (main thread)") ?? default)
                InstallWorld(world, airport);
        });
    }

    private GameWorld CreateWorld(AirportInfo airport, IReadOnlyList<RunwayEndInfo> runways)
    {
        var preload = new List<GeodeticPosition>();
        if (_options.Position is { } at)
            preload.Add(GeodeticPosition.FromDegrees(at.LatDeg, at.LonDeg, 0));
        return GameWorld.Create(_options, _airportServices, airport, runways, preload, msg => Console.WriteLine(msg));
    }

    /// <summary>
    /// Setup menu: builds the world of a newly picked airport on a worker thread, so the menu stays live while
    /// its layout (OSM download on a first visit) and terrain load; installed by <see cref="PollWorldTask"/>.
    /// </summary>
    private void BuildWorldInBackground(AirportInfo airport, IReadOnlyList<RunwayEndInfo> runways)
    {
        if (_worldTask is not null && _worldTaskAirport is { } pending && string.Equals(pending.Ident, airport.Ident, StringComparison.OrdinalIgnoreCase))
            return;
        var previous = _worldTask;
        _worldTaskAirport = airport;
        _worldTask = Task.Run(() =>
        {
            // One build at a time: a superseded one finishes first and is dropped by PollWorldTask.
            if (previous is not null)
            {
                try
                {
                    previous.Wait();
                }
                catch (AggregateException)
                {
                    // reported by PollWorldTask
                }
                if (previous.IsCompletedSuccessfully)
                    previous.Result.Dispose();
            }
            return CreateWorld(airport, runways);
        });
    }

    /// <summary>
    /// Installs a world built in the background (main thread); a stale one (the airport changed again) is dropped.
    /// <paramref name="starting"/>: a flight is starting (loading screen) and takes the world if it is its airport.
    /// </summary>
    private void PollWorldTask(bool starting = false)
    {
        if (_worldTask is not { IsCompleted: true } done)
            return;
        var airport = _worldTaskAirport!;
        _worldTask = null;
        _worldTaskAirport = null;
        if (done.IsFaulted)
        {
            Console.WriteLine($"Airport {airport.Ident} could not be built: {done.Exception?.GetBaseException()}");
            _aircraftError = done.Exception?.GetBaseException().Message;
            return;
        }
        var world = done.Result;
        if (!(starting || _mode == Mode.Setup) || !string.Equals(_setup.Airport.Ident, airport.Ident, StringComparison.OrdinalIgnoreCase))
        {
            world.Dispose();
            return;
        }
        InstallWorld(world, airport);
        if (_mode == Mode.Setup && _aircraft is not null)
            PlaceForPreview(_aircraft, _gameWorld);
        _frame.InvalidateHistory();
    }

    /// <summary>
    /// A flight is starting (worker thread): waits for a world still being built in the background and installs it
    /// when it is the flight's airport (else it is dropped and the flight builds its own).
    /// </summary>
    private void DrainWorldTask()
    {
        var task = _worldTask;
        if (task is null)
            return;
        try
        {
            task.Wait();
        }
        catch (AggregateException)
        {
            // PollWorldTask reports it
        }
        _mainThread.Run(() => PollWorldTask(starting: true));
    }

    private void InstallWorld(GameWorld world, AirportInfo airport)
    {
        var space = new RenderSpace(world.Layout.Frame);
        Texture2D GroundTexture(string name) => Content.Load<Texture2D>("Textures/Ground/" + name);
        world.CreateRenderers(GraphicsDevice, name => Content.Load<Effect>("Shaders/" + name), GroundTexture, space, _options.TerrainLayers);
        if (world.Globe is { } globe)
        {
            globe.Profiler = _frame.Profiler;
            globe.Lod.PixelsPerCell = _terrainPixelsPerCell;
        }
        _pavement ??= new PavementRenderer(GraphicsDevice, Content.Load<Effect>("Shaders/Pavement"), GroundTexture);
        _pavement.CountPixels = _options.PavementPixels; // W3: pavement fragments in the capture report
        _airportLights ??= new AirportLightRenderer(GraphicsDevice, Content.Load<Effect>("Shaders/AirportLights"));
        var scenery = new AirportScenery(GraphicsDevice, space, _pavement, _airportLights, _modelRenderer);
        if (world.Ground is GlobalWorld globalWorld)
            scenery.TerrainHeight = (lat, lon) => globalWorld.Terrain.Finest(lat, lon)?.SampleSurface(lat, lon, out _, out _);
        world.Airports.Attach(scenery, world.SetTerrainAirport);
        DisposeWorld();
        _gameWorld = world;
        _space = space;
        _scenery = scenery;
        _worldAirport = airport;
        BuildRadio(world, airport);
        if (_aircraft is not null)
        {
            _aircraft.FlightModel.Ground = world.Ground; // never left on the disposed world's ground
            BindAvionicsEnvironment(_aircraft);
        }
        if (_clouds is not null)
            _clouds.GroundAltitude = (float)world.FieldElevationMsl; // cloud heights are MSL, like the camera altitude
        _cloudKey = "";
        ResetWeather(world);
        ApplyVisibility(_weatherApplied);
        _frame?.InvalidateHistory();
    }

    private void DisposeWorld()
    {
        _scenery?.Dispose();
        _scenery = null;
        _gameWorld?.Dispose();
    }

    /// <summary>Re-anchors the render frame near the aircraft (W1, GameWorld) and moves what is placed in render space.</summary>
    private void UpdateAnchor()
    {
        if (_aircraft is null || _gameWorld.UpdateAnchor(_space, _aircraft.State.PositionEcef) is not { } shift)
            return;
        _scenery?.Replace(); // every airport's plan → render matrix
        if (_clouds is not null)
            _clouds.WeatherOrigin -= new Vec3d(shift.X, 0, shift.Z); // the cloud field stays on the ground
        _trails?.Shift(shift); // contrails and smoke stay where they were left
        _frame.InvalidateHistory();
    }

    /// <summary>
    /// <c>--position</c> (W1): in the air anywhere on Earth (altitude above mean sea level, at least 300 m above the
    /// terrain there), wings level on the given heading: cruise speed high up, 250 KCAS below FL150.
    /// </summary>
    private void StartAtPosition(AircraftEntity aircraft, (double LatDeg, double LonDeg, double AltitudeFt, double HeadingDeg) at)
    {
        double latRad = at.LatDeg * MathUtil.DegToRad, lonRad = at.LonDeg * MathUtil.DegToRad;
        double terrain = (_gameWorld.Ground as GlobalWorld)?.HeightAt(latRad, lonRad) ?? _gameWorld.FieldElevation;
        // The altitude is above mean sea level; the state is ellipsoidal (h = H + N).
        double height = Math.Max(at.AltitudeFt * Units.FeetToMeters + _gameWorld.GeoidUndulation(latRad, lonRad), terrain + 300);
        var start = new GeodeticPosition(latRad, lonRad, height);
        var c = aircraft.Package.Manifest.StartConditions?.Cruise ?? new CruiseStart();
        var speed = at.AltitudeFt >= 15_000
            ? c.Mach is { } mach ? TrimSpeed.FromMach(mach) : TrimSpeed.FromMach(0.78)
            : TrimSpeed.Kcas(250);
        ApplyStartState(aircraft, StartKind.Cruise);
        Report(aircraft.PlaceInAir(start, at.HeadingDeg * MathUtil.DegToRad, speed));
        ExteriorLightSwitches.ApplyDefaults(aircraft.Instance.Variables, LightingPhase.Cruise);
        ApplyStartState(aircraft, StartKind.Cruise);
    }

    private bool WorldMatches(AirportInfo airport) =>
        _worldAirport is not null && string.Equals(_worldAirport.Ident, airport.Ident, StringComparison.OrdinalIgnoreCase);

    // ---- Aircraft ------------------------------------------------------------------------------------------------

    /// <summary>
    /// Loads a package with its runtime, model and cockpit (<paramref name="modelOverride"/>: the <c>--model</c>
    /// viewer's glb, without animation). Touches no field, so it can run on a loader thread (MonoGame marshals the
    /// GPU uploads to the main thread) and a failure leaves the current aircraft flying.
    /// </summary>
    private LoadedAircraft LoadAircraft(string id, string? modelOverride = null, Action<string, double>? report = null,
        CancellationToken cancellation = default)
    {
        report?.Invoke("Reading aircraft package", 0.04);
        var profile = LoadProfile.Current;
        AircraftPackage package;
        using (LoadProfile.Measure("package: read JSON"))
            package = AircraftPackage.Load(Path.Combine(AircraftRoot, id));
        cancellation.ThrowIfCancellationRequested();
        report?.Invoke("Compiling aircraft systems", 0.10);
        var entity = AircraftEntity.Create(package, _gameWorld.Ground, new AtmosphereModel(), new WindModel(), msg => Console.WriteLine(msg));
        ModelData? model = null;
        try
        {
            cancellation.ThrowIfCancellationRequested();
            report?.Invoke("Loading 3D model and textures", 0.35);
            var loadClock = System.Diagnostics.Stopwatch.StartNew();
            var options = new GltfLoadOptions
            {
                // GPU objects are created on the main thread; the profile does not flow there, so the upload is timed here.
                RunOnGraphicsThread = profile is null ? _mainThread.Run : work => _mainThread.Run(() =>
                {
                    using (profile.In("model: GPU upload (main thread)"))
                        work();
                }),
                CompressTextures = modelOverride is null && package.ModelManifest?.TextureCompression == "bc",
            };
            // The model's glTF parts (research 14 E1 §3.1): airframe, the package's engine variant, flight deck.
            model = modelOverride is not null
                ? GltfModelLoader.Load(GraphicsDevice, modelOverride, options)
                : ModelComposer.Compose(GraphicsDevice,
                    package.ModelParts.Select(p => new ComposerPart(p.Id, p.GlbPath, p.Attach, p.CameraWithin, p.Batch, p.CameraBeyond, p.Interior)).ToList(), options);
            ReportModelLoad(package.Id, model, loadClock.Elapsed);
            cancellation.ThrowIfCancellationRequested();
            report?.Invoke("Rigging animations and lights", 0.70);
            using var rigPhase = LoadProfile.Measure("animation, light and cockpit rig");
            var instance = new ModelInstance(model);
            var bus = entity.Instance.Variables;
            var animator = modelOverride is null ? new PackageAnimator(instance, package.AnimationDocuments(), bus) : null;
            var lights = modelOverride is null ? new ExteriorLights(package.Lights, instance, bus, msg => Console.WriteLine(msg)) : null;
            var lamps = modelOverride is null && package.FlightDeck is { } flightDeck ? new CockpitLamps(flightDeck, bus) : null;
            var cockpit = CockpitLayout.Create(package.Manifest, bus);
            Engine.Audio.AircraftSounds? sounds = null;
            if (modelOverride is null)
            {
                report?.Invoke("Loading sounds", 0.85);
                using (LoadProfile.Measure("sounds: compile and synthesise"))
                    sounds = Engine.Audio.AircraftSounds.Load(package, bus, msg => Console.WriteLine(msg));
            }
            return new LoadedAircraft(entity, model, instance, animator, lights, new FlightDataHud(bus, cockpit), new FlightInput(bus, cockpit), lamps, sounds);
        }
        catch
        {
            if (model is { } m)
                _mainThread.Run(m.Dispose);
            entity.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Console record of a model load (research 14 E1 §3.3: load time and the VRAM of each part): wall time, then per part
    /// the GPU bytes of its textures (with mips, compressed or not) and of its vertex and index buffers.
    /// </summary>
    private static void ReportModelLoad(string id, ModelData model, TimeSpan elapsed)
    {
        long total = model.Parts.Sum(p => p.TextureBytes + p.BufferBytes);
        Console.WriteLine($"MODEL {id}: loaded in {elapsed.TotalSeconds:0.00} s, {model.Parts.Count} part(s), GPU {total / 1048576.0:0.0} MB, "
                          + $"{model.OpaqueDraws.Length + model.TransparentDraws.Length} node draws + {model.OpaqueBatches.Length + model.TransparentBatches.Length} batches");
        foreach (var p in model.Parts)
            Console.WriteLine($"MODEL   part {p.Id,-12} textures {p.TextureBytes / 1048576.0,7:0.0} MB  buffers {p.BufferBytes / 1048576.0,6:0.0} MB  nodes {p.NodeCount}");
    }

    /// <summary>Makes <paramref name="next"/> the current aircraft and disposes the previous one (runtime, model, textures).</summary>
    private void Install(LoadedAircraft next)
    {
        var previous = _loaded;
        _loaded = next;
        _aircraft = next.Entity;
        _session.Aircraft = _aircraft;
        _model = next.Model;
        _instance = next.Instance;
        _cabinPending = next.Instance is { } loaded && loaded.Data.Parts.Any(p => p.Interior);
        _animator = next.Animator;
        _exteriorLights = next.Lights;
        _cockpitLamps = next.Lamps;
        _flightHud = next.FlightHud;
        _flightInput = next.Input;
        _audio?.SetAircraft(next.Sounds);
        _hasPreviousModelToRender = false;
        _aircraftError = null;
        if (!ReferenceEquals(previous, next) && previous is not null)
        {
            _modelRenderer.Forget(previous.Instance);
            previous.Dispose();
        }
        var geometry = ViewGeometry;
        var orbit = _menuCamera?.Orbit;
        _menuCamera = new AircraftOrbitCamera(geometry);
        _menuCamera.Orbit.Distance = geometry.OrbitDistance * 1.2f;
        _menuCamera.Orbit.Pitch = orbit?.Pitch ?? 0.10f;
        _menuCamera.Orbit.Yaw = orbit?.Yaw ?? 2.35f;
        _frame.InvalidateHistory();
        RequestThumbnail();
    }

    private AircraftViewGeometry ViewGeometry =>
        _aircraft is null || _model is null ? DefaultViewGeometry : AircraftViewGeometry.From(_aircraft.Package.Manifest.Cameras, _model.Bounds);

    /// <summary>
    /// The views for the current aircraft: distances and eye point from the package (<c>cameras</c>), scaled
    /// from the model bounds where it gives none. <paramref name="selected"/> names the active view.
    /// </summary>
    private void CreateCameras(string selected)
    {
        var geometry = ViewGeometry;
        var orbit = new AircraftOrbitCamera(geometry);
        if (_options.Orbit is { } o)
        {
            orbit.Orbit.Yaw = MathHelper.ToRadians(o.YawDeg);
            orbit.Orbit.Pitch = MathHelper.ToRadians(o.PitchDeg);
            orbit.Orbit.Distance = o.Distance;
        }
        var targetOffset = Vec3d.Zero;
        if (_options.ViewAirport && _aircraft is not null) // W3: orbit the airport's reference point (overview screenshots)
            targetOffset = _space.ToRender(_gameWorld.Layout.Frame.OriginEcef) - _space.ToRender(_aircraft.State.PositionEcef);
        if (_options.Target is { } target)
            targetOffset += new Vec3d(target.X, target.Y, target.Z);
        orbit.TargetOffset = targetOffset;
        var cockpit = new CockpitCamera(geometry.CockpitEye);
        if (_options.Head is { } head)
            cockpit.SetHead(MathHelper.ToRadians(head.YawDeg), MathHelper.ToRadians(head.PitchDeg), head.Zoom);
        _cameras = [new ChaseCamera(geometry), new TailCamera(geometry), cockpit, orbit];
        _camera = Math.Max(0, Array.FindIndex(_cameras, c => c.Name.Equals(selected, StringComparison.OrdinalIgnoreCase)));
    }

    // ---- Starts ----------------------------------------------------------------------------------------------------

    /// <summary>
    /// Where the aircraft stands in the flight-setup preview: the stand, or lined up on the runway. Resolved on the
    /// loaded layout when the world is the set-up's airport (else on the catalog's data while it builds).
    /// </summary>
    private (GeodeticPosition Position, double Heading) PreviewPosition()
    {
        bool loaded = WorldMatches(_setup.Airport);
        if (_setup.Start == StartKind.Parking && _setup.Parking is { } stand)
            return loaded ? StandPosition(stand) : (stand.Position, stand.Heading);
        if (_setup.Runway is not { } r)
            return (_setup.Airport.Reference, 0);
        if (!loaded)
            return (Offset(r.Threshold, r.Heading, 60, r.Threshold.Height), r.Heading);
        var airports = _gameWorld.Airports;
        airports.SelectRunway(r.Designator, r.Heading);
        return (airports.TakeoffPosition(), airports.StartHeading);
    }

    /// <summary>A catalog stand on the loaded layout (by name, else the nearest OSM stand; synthesised stands as listed).</summary>
    private (GeodeticPosition Position, double Heading) StandPosition(ParkingInfo stand) =>
        _gameWorld.Airports.FindStand(stand.Name, stand.Position) ?? (stand.Position, stand.Heading);

    /// <summary>Puts an aircraft on the ground for the flight-setup preview (short settle, parking brake set).</summary>
    private void PlaceForPreview(AircraftEntity aircraft, GameWorld world)
    {
        aircraft.FlightModel.Ground = world.Ground;
        _awaitingTakeoff = false;
        BindAvionicsEnvironment(aircraft);
        var start = _setup.Start == StartKind.Parking ? StartKind.Parking : StartKind.Runway;
        ApplyStartState(aircraft, start);
        ApplyLoad(aircraft);
        var (position, heading) = PreviewPosition();
        if (start == StartKind.Parking)
            position = NoseAt(aircraft, position, heading);
        aircraft.PlaceOnGround(position, heading, settleSeconds: 2.0);
        if (aircraft.Instance.Variables.TryResolve("controls.parking_brake", out var parking))
            aircraft.Instance.Variables[parking] = 1;
        ExteriorLightSwitches.ApplyDefaults(aircraft.Instance.Variables, start == StartKind.Parking ? LightingPhase.Parked : LightingPhase.Runway);
        ApplyStartState(aircraft, start);
        if (start == StartKind.Runway)
            ApplyTakeoffPlan(aircraft, _setup);
    }

    /// <summary>
    /// Places <paramref name="aircraft"/> at the set-up's start. Where and how it flies there is the package's:
    /// its <c>startStates</c> (cockpit set-up), <c>startConditions</c> (approach and cruise speeds, altitude)
    /// and its own gear geometry for the ground starts.
    /// </summary>
    private void PlaceForFlight(AircraftEntity aircraft, FlightSetup setup)
    {
        using var phase = LoadProfile.Measure("placement and trim");
        aircraft.FlightModel.Ground = _gameWorld.Ground;
        _awaitingTakeoff = false;
        if (ReferenceEquals(aircraft, _aircraft))
            _audio?.ResetFlight(); // a new flight: no sound carried over from where the aircraft was
        BindAvionicsEnvironment(aircraft);
        var v = aircraft.Instance.Variables;
        // Approaches fly to a runway end that takes landings (one-way runways: Lukla departs on 24, lands on 06).
        var runway = (setup.Start == StartKind.Approach ? setup.ApproachRunway : setup.Runway)
                     ?? throw new InvalidOperationException($"{setup.Airport.Ident} has no runway to start from.");
        // The runway direction on the loaded layout (W3): its threshold, heading and surface profile.
        var airports = _gameWorld.Airports;
        airports.SelectRunway(runway.Designator, runway.Heading);
        double heading = airports.StartHeading;
        var conditions = aircraft.Package.Manifest.StartConditions;
        ApplyStartState(aircraft, setup.Start);
        ApplyLoad(aircraft);
        if (setup.Start == StartKind.Runway)
            ApplyTakeoffPlan(aircraft, setup);
        switch (setup.Start)
        {
            case StartKind.Approach:
            {
                // On the final approach (10 NM, 3° by default, crossing the threshold at 50 ft) with the package's
                // approach set-up (flaps, gear down) at its approach speed — trimmed hands-off.
                var a = conditions?.Approach ?? new ApproachStart();
                double distance = (_options.Automation ? a.DistanceNm : setup.ApproachDistanceNm) * Units.NauticalMilesToMeters;
                // The runway's published path (airport package, else the layout's ILS/PAPI angle, 3° by default)
                // and threshold crossing height, started no farther out than the terrain allows.
                double gamma = (setup.GlidePathDeg ?? runway.GlideSlopeDeg ?? a.GlidePathDeg) * Math.PI / 180;
                double tch = runway.ThresholdCrossingHeight;
                distance = ClearApproachDistance(airports, gamma, tch, distance);
                var p = airports.OnCentreline(-distance, tch + Math.Tan(gamma) * distance);
                Report(aircraft.PlaceInAir(p, heading, TrimSpeed.Kcas(a.Kcas), -gamma, gearDown: true));
                ExteriorLightSwitches.ApplyDefaults(v, LightingPhase.Approach);
                break;
            }
            case StartKind.Cruise:
            {
                var c = conditions?.Cruise ?? new CruiseStart();
                var speed = c.Mach is { } mach ? TrimSpeed.FromMach(mach) : c.Kcas is { } kcas ? TrimSpeed.Kcas(kcas) : TrimSpeed.FromMach(0.78);
                double altitudeFt = setup.CruiseAltitudeFt ?? c.AltitudeFt;
                var threshold = airports.ThresholdPosition();
                double n = _gameWorld.GeoidUndulation(threshold.Latitude, threshold.Longitude); // cruise altitude is MSL
                Report(aircraft.PlaceInAir(threshold with { Height = altitudeFt * Units.FeetToMeters + n }, heading, speed));
                ExteriorLightSwitches.ApplyDefaults(v, LightingPhase.Cruise);
                break;
            }
            case StartKind.Parking when setup.Parking is { } stand:
            {
                var (position, standHeading) = StandPosition(stand);
                aircraft.PlaceOnGround(NoseAt(aircraft, position, standHeading), standHeading);
                if (v.TryResolve("controls.parking_brake", out var parking))
                    v[parking] = 1;
                ExteriorLightSwitches.ApplyDefaults(v, LightingPhase.Parked);
                break;
            }
            default:
                // Lined up at the start of the take-off run (the runway end, displaced threshold or not), after a 90°
                // turn onto the centre line from the end (RunwayLineUp); without struts, a 737's CG point.
                aircraft.PlaceOnGround(aircraft.GearBase() is { } gear
                    ? airports.LineUpPosition(gear.Wheelbase, gear.NoseGearAheadOfCg) : airports.TakeoffPosition(), heading);
                if (v.TryResolve("controls.parking_brake", out var brake))
                    v[brake] = 1;
                ExteriorLightSwitches.ApplyDefaults(v, LightingPhase.Runway);
                break;
        }
        ApplyStartState(aircraft, setup.Start);
        if (setup.Start == StartKind.Runway)
            ApplyTakeoffPlan(aircraft, setup);
        AttachScenario(aircraft);
    }

    /// <summary>
    /// Runway start: the take-off configuration of the flight setup's performance calculation (the flap setting it
    /// chose or the user picked, flaps and slats already in place, the stabilizer trim for the CG) and its V1/VR/V2
    /// speed bugs.
    /// </summary>
    private void ApplyTakeoffPlan(AircraftEntity aircraft, FlightSetup setup)
    {
        var plan = _takeoffPlanner.Plan(setup, AircraftCatalog.Find(_aircraftList, aircraft.Package.Id), CurrentTakeoffWeather(setup));
        _appliedTakeoffPlan = plan;
        _awaitingTakeoff = plan is not null;
        if (plan is null)
            return;
        var v = aircraft.Instance.Variables;
        foreach (var (name, value) in plan.Selected.Flap.State)
        {
            if (v.TryResolve(name, out var h))
                v[h] = value;
        }
        if (v.TryResolve("fmc.takeoff.v1_kt", out var v1)) v[v1] = Math.Round(plan.Selected.V1);
        if (v.TryResolve("fmc.takeoff.vr_kt", out var vr)) v[vr] = Math.Round(plan.Selected.Vr);
        if (v.TryResolve("fmc.takeoff.v2_kt", out var v2)) v[v2] = Math.Round(plan.Selected.V2);
        // The reduced take-off thrust the page shows (assumed temperature: the 737's derate input, the A320's FLEX
        // temperature on the MCDU PERF page); −99 = none, full take-off thrust.
        if (v.TryResolve("fmc.takeoff.assumed_temp_c", out var flex)) v[flex] = plan.AssumedTemperatureC is { } assumed ? Math.Floor(assumed) : -99;
        // Stabilizer trim for the CG (set like the crew sets it from the load sheet before take-off).
        if (!double.IsNaN(plan.Selected.StabTrim))
        {
            double trim = Math.Round(plan.Selected.StabTrim * 4) / 4;
            if (v.TryResolve("controls.stab_trim", out var t)) v[t] = trim;
            if (v.TryResolve("fmc.takeoff.stab_trim", out var ft)) v[ft] = trim;
        }
    }

    /// <summary>
    /// The weather the take-off plan uses (manual, METAR or the global field, research 14 B1) at the set-up's runway: the
    /// director of the loaded world when it is the set-up's airport, else the set-up's own weather until that world is built.
    /// </summary>
    private Simulation.Performance.TakeoffWeather CurrentTakeoffWeather(FlightSetup setup)
    {
        if (setup.Runway is not { } runway)
            return default;
        var director = _weather is not null && WorldMatches(setup.Airport) ? _weather : null;
        return _takeoffWeather.Current(setup.Weather, director, runway.Threshold, _session.Clock.Time);
    }

    /// <summary>The take-off plan of the set-up's aircraft and runway in the weather in force (null: no runway start or no data).</summary>
    private FlightDynamics.Performance.TakeoffResult? CurrentTakeoffPlan() =>
        _setup.Start == StartKind.Runway
            ? _takeoffPlanner.Plan(_setup, AircraftCatalog.Find(_aircraftList, _setup.AircraftId), CurrentTakeoffWeather(_setup))
            : null;

    /// <summary>
    /// The take-off plan follows its inputs (temperature, QNH, wind, runway condition, load, runway, flaps; a METAR or a
    /// field that arrives late) until the take-off roll: on the set-up screen's aircraft on the runway, and on a runway
    /// start that has not moved yet. Once rolling, the crew's plan stands. A new plan is a new result object, so the check
    /// costs a reference comparison.
    /// </summary>
    private void KeepTakeoffPlanCurrent()
    {
        if (_aircraft is null || _setup.Start != StartKind.Runway || !_awaitingTakeoff || _aircraft.Package.Id != _setup.AircraftId
            || !WorldMatches(_setup.Airport))
            return;
        if (_mode is Mode.Flying or Mode.Paused && _aircraft.State.VelocityEcef.Length > 2)
        {
            _awaitingTakeoff = false; // rolling: the plan is the crew's now
            return;
        }
        if (_mode is not (Mode.Setup or Mode.Flying or Mode.Paused))
            return;
        var plan = CurrentTakeoffPlan();
        if (plan is not null && !ReferenceEquals(plan, _appliedTakeoffPlan))
            ApplyTakeoffPlan(_aircraft, _setup);
    }

    /// <summary>
    /// The approach start distance (m) along the extended centre line, at most <paramref name="requested"/>, at which
    /// the path (<paramref name="gamma"/>, crossing the threshold at <paramref name="tch"/>) keeps clear of the
    /// terrain all the way in: at least 10 m + 5 % of the distance (150 m beyond 2.8 km; roughly the PANS-OPS
    /// visual-segment surface). Where the ground rises into the path (Lukla's valley sides beyond ~3 NM on its
    /// 4° visual approach) the start moves in to 1 km short of the first conflict, never closer than 1 NM.
    /// </summary>
    private double ClearApproachDistance(AirportSession airports, double gamma, double tch, double requested)
    {
        const double step = 100, minimum = 1852;
        for (double d = step; d <= requested + 1e-6; d += step)
        {
            var p = airports.OnCentreline(-d, tch + Math.Tan(gamma) * d);
            _gameWorld.EnsureTerrain(p);
            double ground = _gameWorld.Ground.Query(Wgs84.GeodeticToEcef(p)).GroundElevation;
            double clearance = p.Height - ground;
            if (clearance < Math.Min(150, 10 + 0.05 * d))
            {
                double start = Math.Max(minimum, d - 1000);
                Console.WriteLine(FormattableString.Invariant(
                    $"Approach: terrain {clearance:0} m below the {gamma * 180 / Math.PI:0.0}° path at {d / 1852:0.0} NM: starting at {Math.Min(start, requested) / 1852:0.0} NM"));
                return Math.Min(start, requested);
            }
        }
        return requested;
    }

    /// <summary>CG position that puts this aircraft's nose gear on a stand's stop point (<see cref="AircraftEntity.CgForNoseGearAt"/>).</summary>
    private static GeodeticPosition NoseAt(AircraftEntity aircraft, GeodeticPosition stop, double heading) => aircraft.CgForNoseGearAt(stop, heading);

    /// <summary>The package's cockpit set-up for a start (package.json <c>startStates</c>; parking falls back to runway).</summary>
    private static void ApplyStartState(AircraftEntity aircraft, StartKind start)
    {
        var states = aircraft.Package.Manifest.StartStates;
        string key = start switch
        {
            StartKind.Approach => "approach",
            StartKind.Cruise => "cruise",
            StartKind.Parking when states.ContainsKey("parking") => "parking",
            _ => "runway",
        };
        if (!states.TryGetValue(key, out var state))
            return;
        var v = aircraft.Instance.Variables;
        foreach (var (name, value) in state)
        {
            if (v.TryResolve(name, out var h))
                v[h] = value;
        }
    }

    /// <summary>Payload per station and fuel from the set-up, through the mass model's bus variables.</summary>
    private void ApplyLoad(AircraftEntity aircraft)
    {
        var entry = _aircraftList.FirstOrDefault(a => a.Id == aircraft.Package.Id);
        if (entry?.Mass is not { } mass)
            return;
        var v = aircraft.Instance.Variables;
        foreach (var station in mass.Payload)
        {
            double kg = _setup.Payload.TryGetValue(station.Name, out double p) ? p : station.Mass;
            if (v.TryResolve($"payload.{station.Name}.kg", out var h))
                v[h] = kg;
        }
        var fill = entry.TankFill(_setup);
        for (int i = 0; i < mass.Tanks.Count; i++)
        {
            if (v.TryResolve($"fuel.{mass.Tanks[i].Name}.kg", out var h))
                v[h] = fill[i];
        }
        aircraft.FlightModel.Mass.SyncFromBus();
        aircraft.FlightModel.Mass.Publish();
    }

    private static void Report(TrimResult result)
    {
        if (!result.Converged)
            Console.WriteLine($"Air start {result.Message}: alpha {result.AlphaRad * MathUtil.RadToDeg:0.0}°, M{result.Mach:0.00}. [{result}]");
    }

    /// <summary>Point <paramref name="along"/> metres along a true heading from a position, at a height.</summary>
    private static GeodeticPosition Offset(GeodeticPosition from, double heading, double along, double height)
    {
        var frame = new LocalTangentFrame(from);
        var enu = new Vec3d(Math.Sin(heading) * along, Math.Cos(heading) * along, 0);
        return Wgs84.EcefToGeodetic(frame.LocalToEcef(enu)) with { Height = height };
    }

    // ---- Background loads --------------------------------------------------------------------------------------

    /// <summary>Shows the selected aircraft in the flight-setup scene (loads it on a worker thread if needed).</summary>
    private void StartPreview()
    {
        _fastAdaptationFrames = MenuEditFastFrames; // a new scene: the exposure settles in a second (SettleExposureAfterMenuEdit)
        string id = _setup.AircraftId;
        if (_aircraft is not null && _aircraft.Package.Id == id && _loaded is not null)
        {
            PlaceForPreview(_aircraft, _gameWorld);
            return;
        }
        if (_previewTask is not null && _previewTaskId == id)
            return;
        CancelPreview(); // the user picked another aircraft: stop the old preview's load and free what it made
        var entry = _aircraftList.FirstOrDefault(a => a.Id == id);
        if (entry is null || !entry.Flyable)
        {
            _aircraftError = entry?.Error;
            return;
        }
        var world = _gameWorld;
        var cancellation = new CancellationTokenSource();
        _previewCancellation = cancellation;
        var token = cancellation.Token;
        _previewTaskId = id;
        var profile = StartLoadProfile($"{id}, selected in the flight setup");
        _previewTask = Task.Run(() =>
        {
            LoadProfile.Current = profile;
            var loaded = LoadAircraft(id, null, null, token);
            profile.Mark("preview ready");
            try
            {
                ApplyWeatherToEntity(loaded.Entity, world.FieldElevationMsl);
                PlaceForPreview(loaded.Entity, world);
                return loaded;
            }
            catch
            {
                _mainThread.Run(loaded.Dispose);
                throw;
            }
        });
    }

    private CancellationTokenSource? _previewCancellation;

    /// <summary>
    /// Abandons the running preview load: it stops at its next stage, and anything it finished is disposed on the
    /// main thread (GPU objects are only created and destroyed there).
    /// </summary>
    private void CancelPreview()
    {
        if (_previewTask is not { } task)
            return;
        _previewCancellation?.Cancel();
        var cancellation = _previewCancellation;
        _ = task.ContinueWith(t =>
        {
            if (t.IsCompletedSuccessfully)
                _mainThread.Post(t.Result.Dispose);
            cancellation?.Dispose();
        }, TaskScheduler.Default);
        _previewTask = null;
        _previewTaskId = null;
        _previewCancellation = null;
    }

    /// <summary>Installs finished background loads (main thread).</summary>
    private void PollBackgroundWork()
    {
        if (_previewTask is { IsCompleted: true } preview)
        {
            _previewTask = null;
            string? id = _previewTaskId;
            _previewTaskId = null;
            _previewCancellation?.Dispose();
            _previewCancellation = null;
            if (preview.IsCanceled || preview.Exception?.GetBaseException() is OperationCanceledException)
            {
                // Superseded: nothing to show.
            }
            else if (preview.IsFaulted)
            {
                _aircraftError = preview.Exception?.GetBaseException().Message;
                Console.WriteLine($"Aircraft '{id}' failed to load: {preview.Exception?.GetBaseException()}");
            }
            else
            {
                var loaded = preview.Result;
                if (_mode != Mode.Setup || loaded.Entity.Package.Id != _setup.AircraftId)
                {
                    loaded.Dispose(); // superseded by another selection
                    if (_mode == Mode.Setup)
                        StartPreview();
                }
                else
                {
                    Install(loaded);
                    if (!ReferenceEquals(loaded.Entity.FlightModel.Ground, _gameWorld.Ground))
                        PlaceForPreview(loaded.Entity, _gameWorld);
                    CreateCameras(_options.Camera);
                }
            }
        }

        if (_flyTask is { IsCompleted: true } fly)
        {
            _flyTask = null;
            if (fly.IsFaulted)
            {
                var error = fly.Exception?.GetBaseException();
                Console.WriteLine($"Flight could not start: {error}");
                _progress.Error = error?.Message;
                _aircraftError = error?.Message;
                _mode = _modeBeforeLoading == Mode.Paused ? Mode.Paused : Mode.Setup;
                _menus.Show(_mode == Mode.Paused ? MenuScreen.Pause : MenuScreen.Setup);
                if (_mode == Mode.Setup)
                    StartPreview();
                return;
            }
            var result = fly.Result;
            string camera = _cameras.Length > 0 ? _cameras[_camera].Name : _options.Camera;
            if (result.IsNew || !ReferenceEquals(result.Aircraft, _loaded))
                Install(result.Aircraft);
            CreateCameras(camera);
            if (_clouds is not null && result.Clouds is not null)
                _clouds.Layers = result.Clouds;
            _weatherApplied = _setup.Weather;
            _timeFollowing = false;
            _utc = _setup.Utc;
            _paused = false;
            _mode = Mode.Flying;
            _menus.Show(MenuScreen.None);
            _input.Suppress();
            _frame.InvalidateHistory();
            _frame.SnapExposure();
            _fastAdaptationFrames = MenuEditFastFrames; // the snap's first guess, completed across frames (SettleExposureAfterMenuEdit)
            StoreLastFlight();
            SaveSettings();
        }
    }

    // ---- Load profile (research 14 P1 §4) ---------------------------------------------------------------------------

    private LoadProfile? _loadProfile;
    private string? _loadProfileAircraft;
    private int _loadProfileFrames;

    /// <summary>Frames of the new flight timed into the load profile (the first ones create the render pipelines).</summary>
    private const int LoadProfileFrames = 5;

    /// <summary>Starts timing the load of the setup's aircraft (<see cref="LoadProfile"/>); printed after its first frames.</summary>
    private LoadProfile StartLoadProfile(string title)
    {
        _loadProfile = new LoadProfile(title);
        _loadProfileAircraft = _setup.AircraftId;
        _loadProfileFrames = 0;
        return _loadProfile;
    }

    /// <summary>
    /// After a frame was drawn: while a load is being profiled and the aircraft flies, times the frame (the first draws
    /// create the Vulkan pipelines), marks the first interactive frame and prints the table after a few frames.
    /// </summary>
    private void ProfileFrame(TimeSpan drawTime)
    {
        if (_loadProfile is not { } profile || _mode != Mode.Flying)
            return;
        profile.Record("first frames: draw (incl. pipeline creation)", profile.Elapsed - drawTime, drawTime);
        if (++_loadProfileFrames == 1)
            profile.Mark("first interactive frame");
        if (_loadProfileFrames < LoadProfileFrames)
            return;
        Console.WriteLine(profile.FormatTable());
        _loadProfile = null;
        _loadProfileAircraft = null;
    }

    /// <summary>Applies the set-up and starts flying behind the loading screen; the window keeps rendering.</summary>
    private void BeginFly()
    {
        if (_flyTask is not null)
            return;
        var entry = _aircraftList.FirstOrDefault(a => a.Id == _setup.AircraftId);
        if (entry is null || !entry.Flyable)
            return;
        _modeBeforeLoading = _mode;
        _progress.Error = null;
        _progress.Report("Preparing flight", 0);
        string id = _setup.AircraftId;
        var current = _loaded;
        bool reuse = current is not null && current.Entity.Package.Id == id;
        var pending = _previewTaskId == id ? _previewTask : null;
        if (_previewTask is not null && pending is null)
            CancelPreview(); // a preview of another aircraft is still loading: stop it and free what it made
        _previewTask = null;
        _previewTaskId = null;
        _mode = Mode.Loading;
        _menus.Show(MenuScreen.Loading);
        var setup = _setup;
        // The time from selecting the aircraft to flying it: the profile of its preview load goes on, else a new one.
        var profile = _loadProfile is { } p && _loadProfileAircraft == id ? p : StartLoadProfile($"{id}, fly");
        profile.Mark("fly pressed");
        _flyTask = Task.Run(() =>
        {
            LoadProfile.Current = profile;
            if (_worldTask is not null)
            {
                _progress.Report("Building airport " + setup.Airport.Ident, 0.02);
                DrainWorldTask();
            }
            if (!WorldMatches(setup.Airport))
            {
                _progress.Report("Building airport " + setup.Airport.Ident, 0.02);
                BuildWorld(setup.Airport, setup.Runways);
            }
            LoadedAircraft aircraft;
            bool isNew;
            if (reuse)
            {
                aircraft = current!;
                isNew = false;
            }
            else if (pending is not null)
            {
                _progress.Report("Loading aircraft", 0.2);
                aircraft = pending.GetAwaiter().GetResult();
                isNew = true;
            }
            else
            {
                aircraft = LoadAircraft(id, null, (stage, f) => _progress.Report(stage, 0.05 + f * 0.75));
                isNew = true;
            }
            try
            {
                _progress.Report("Setting up the weather", 0.82);
                double elevation = _gameWorld.FieldElevationMsl;
                ApplyWeatherToEntity(aircraft.Entity, elevation);
                var clouds = BuildCloudLayers(setup.Weather, elevation);
                _progress.Report(setup.Start switch
                {
                    StartKind.Approach => "Trimming on the approach",
                    StartKind.Cruise => "Trimming in cruise",
                    StartKind.Parking => "Parking at " + (setup.ParkingName ?? "the stand"),
                    _ => "Lining up on runway " + setup.RunwayDesignator,
                }, 0.88);
                PlaceForFlight(aircraft.Entity, setup);
                _progress.Report("Ready", 1);
                return new FlyResult(aircraft, isNew, clouds);
            }
            catch
            {
                if (isNew)
                    _mainThread.Run(aircraft.Dispose);
                throw;
            }
        });
    }

    // ---- Weather ---------------------------------------------------------------------------------------------------

    /// <summary>The aircraft flies in the session's one weather state (WingSimGame.Weather.cs).</summary>
    private void ApplyWeatherToEntity(AircraftEntity entity, double? fieldElevation = null)
    {
        _ = fieldElevation; // the weather state is laid out over the world it was created for
        if (_weather is not null)
            entity.FlightModel.Weather = _weather.System;
    }

    /// <summary>
    /// The weather's prevailing visibility drives the sky's aerosol and the aerial perspective
    /// (<see cref="SkyLighting.VisibilityM"/>); <c>--visibility</c> overrides it. Fog stays a ground layer and is
    /// not folded in (the sky model is one aerosol column).
    /// </summary>
    private void ApplyVisibility(WeatherScenario scenario)
    {
        _ = scenario; // the weather's haze drives it every frame (ApplyWeatherVisuals)
        if (_options.VisibilityKm is { } km)
            _skyLighting.VisibilityM = km * 1000;
    }

    private CloudLayers? BuildCloudLayers(WeatherScenario scenario, double elevation)
    {
        if (_useCliClouds)
            return _options.Clouds is { } spec ? CloudLayers.Parse(spec, _options.CloudSeed) : null;
        return scenario.Clouds.Count == 0 ? null : scenario.BuildClouds(elevation, _options.CloudSeed);
    }

    /// <summary>Rebuilds the cloud field when the layers changed (types, coverage, heights).</summary>
    private void UpdateClouds(WeatherScenario scenario, bool force = false)
    {
        if (_clouds is null || _gameWorld is null)
            return;
        string key = _useCliClouds ? "cli" : CloudKey(scenario, _gameWorld.FieldElevationMsl);
        if (!force && key == _cloudKey)
            return;
        _cloudKey = key;
        _clouds.Layers = BuildCloudLayers(scenario, _gameWorld.FieldElevationMsl);
    }

    private static string CloudKey(WeatherScenario s, double elevation)
    {
        var sb = new System.Text.StringBuilder();
        sb.Append(elevation.ToString("0", CultureInfo.InvariantCulture));
        foreach (var c in s.Clouds)
            sb.Append(CultureInfo.InvariantCulture, $"|{c.Type}:{c.CoverageOktas}:{c.BaseFtAgl:0}:{c.TopFtAgl:0}");
        return sb.ToString();
    }

    /// <summary>The menu edited the weather: immediate in the set-up, a smooth blend in flight.</summary>
    private void OnWeatherEdited()
    {
        _useCliClouds = false;
        _weatherApplied = _setup.Weather;
        ApplyWeatherScenario(_setup.Weather, _mode == Mode.Setup ? 0 : InFlightWeatherTransition);
        if (_mode != Mode.Flying)
            _fastAdaptationFrames = MenuEditFastFrames;
    }

    /// <summary>Weather transitions run in the weather director (WingSimGame.Weather.cs), in simulation time.</summary>
    private void UpdateWeatherTransition(double dt)
    {
        _ = dt;
        UpdateWeather();
    }

    // ---- Time ----------------------------------------------------------------------------------------------------------

    /// <summary>
    /// The menu changed the date or time: the session clock follows it smoothly (<see cref="TimeFollowTau"/>), instantly
    /// across more than half a day. Every edit retargets the follower without restarting it, so a slider dragged frame by
    /// frame moves the sun with it (a restarted ease-in held it in place until release: owner's report, 2026-10-15).
    /// </summary>
    private void OnTimeEdited()
    {
        var target = _setup.Utc;
        if (Math.Abs((target - _utc).TotalHours) > 14 || (_options.UiScreenshot is not null && _options.UiScreenshot != "setup-time-change"))
        {
            _utc = target;
            _timeFollowing = false;
            return;
        }
        if (target == (_timeFollowing ? _timeTarget : _utc))
            return; // the page re-reported the time it already shows
        _timeTarget = target;
        _timeFollowing = true;
    }

    private void UpdateTimeTransition(double dt)
    {
        if (!_timeFollowing)
            return;
        var gap = _timeTarget - _utc;
        if (Math.Abs(gap.TotalSeconds) < 1)
        {
            _utc = _timeTarget;
            _timeFollowing = false;
            if (_mode != Mode.Flying)
                _fastAdaptationFrames = MenuEditFastFrames;
        }
        else
        {
            _utc += gap * (1 - Math.Exp(-dt / TimeFollowTau));
            if (_mode != Mode.Flying)
                _fastAdaptationFrames = MenuEditFastFrames;
        }
    }

    /// <summary>
    /// A time or weather edit in the menus shows its result at once: the eye's adaptation (<c>PostSettings</c>: 0.7 s
    /// brighter, 4 s darker) is the pilot's in flight, but in a menu a noon-to-dusk change settled only after about 10 s
    /// (owner's report, 2026-10-15). While an edit changes the scene and for <see cref="MenuEditFastFrames"/> frames after,
    /// the exposure adapts with <see cref="MenuEditAdaptation"/>. Snapping it instead failed twice: every frame, it
    /// followed each flash of the strobes and the beacon (0.72 EV pulses of the whole picture at night); once, it missed
    /// the fixed point the light sprites (drawn with the adapted exposure) reach only across frames.
    /// </summary>
    private void SettleExposureAfterMenuEdit()
    {
        if (_frame is null)
            return;
        _frame.AdaptationOverride = _fastAdaptationFrames > 0 ? MenuEditAdaptation : null;
        if (_fastAdaptationFrames > 0)
            _fastAdaptationFrames--;
    }
}
