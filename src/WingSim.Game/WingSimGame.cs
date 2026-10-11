using System.Diagnostics;
using System.Globalization;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using WingSim.Aircraft.FlightModel;
using WingSim.Aircraft.Packages;
using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;
using WingSim.Core.Units;
using WingSim.Engine.Animation;
using WingSim.Engine.Cameras;
using WingSim.Engine.Graphics;
using WingSim.Engine.Graphics.Airport;
using WingSim.Engine.Graphics.Clouds;
using WingSim.Engine.Graphics.Models;
using WingSim.Engine.Graphics.Lighting;
using WingSim.Engine.Graphics.Lights;
using WingSim.Engine.Graphics.Post;
using WingSim.Engine.Graphics.Terrain;
using WingSim.Engine.Input;
using WingSim.Engine.UI;
using WingSim.Environment.Atmosphere;
using WingSim.Environment.Celestial;
using WingSim.Environment.Surface;
using WingSim.Environment.Weather;
using WingSim.Simulation;
using WingSim.World;
using WingSim.World.Airports;

namespace WingSim.Game;

/// <summary>
/// Application: owns the MonoGame lifecycle and wires world, simulation, input and rendering.
/// Physics runs at a fixed 240 Hz; rendering interpolates between the last two simulated states.
/// Rendering goes through <see cref="FrameRenderer"/> (HDR, photometric units, one display transform);
/// this class supplies the world content as an <see cref="IFrameScene"/>.
/// </summary>
public sealed class WingSimGame : Microsoft.Xna.Framework.Game, IFrameScene
{
    /// <summary>Fixed frame step of <c>--dump-frames</c> runs, s (reproducible instants across settings).</summary>
    private const double CaptureStep = 1.0 / 60.0;

    // ---- World (workstreams W1, W3): real geography and every airport, see GameWorld ----------------
    private GameWorld _gameWorld = null!;
    private AirportSession _airports = null!; // = _gameWorld.Airports: database, streaming, start position
    private GeodeticPosition AirportReference => _gameWorld.AirportReference;
    private double FieldElevation => _gameWorld.FieldElevation;
    private double _timeLongitudeDeg; // where --time is local solar time
    private readonly Stopwatch _terrainWait = new();
    private bool _terrainSettling; // capture runs: simulation held until the terrain has streamed in
    private double[,]? _frameStats; // capture runs: per-frame interval, terrain CPU time, upload bytes
    // ---- End of world ---------------------------------------------------------------------------------

    private readonly GraphicsDeviceManager _graphics;
    private readonly CommandLineOptions _options;
    private readonly FixedStepClock _clock = new();
    private readonly RenderContext _render = new();
    private readonly Stopwatch _frameTimer = new();

    private RenderSpace _space = null!;
    private AircraftEntity _aircraft = null!;
    private ModelData _model = null!;
    private ModelInstance _instance = null!;
    private PackageAnimator? _animator;
    private ExteriorLights? _exteriorLights;
    private double _lightsClock; // s, flash patterns of the exterior lights
    private AircraftPose? _viewerPose; // --model: fixed pose, no physics
    private ModelRenderer _modelRenderer = null!;
    private FrameRenderer _frame = null!;
    private SkyLighting _skyLighting = null!;
    private DateTime _utc;
    private Matrix _modelToRender;
    private Matrix _previousModelToRender; // last frame's, relative to last frame's camera (TAA motion vectors)
    private bool _hasPreviousModelToRender;
    private PavementRenderer _pavement = null!;
    private AirportScenery _scenery = null!;
    private AirportLightingMode _airportLighting;
    private DebugHud _hud = null!;
    private FlightDataHud _flightHud = null!;
    private FlightInput _input = null!;
    private IAircraftCamera[] _cameras = [];
    private int _camera;

    // Aircraft selection (workstream G2): installed packages, the current start, the last load failure.
    private IReadOnlyList<string> _installedAircraft = [];
    private string _start = "runway";
    private string? _aircraftMessage;

    private AircraftPose _pose;
    private MouseState _previousMouse;
    private bool _paused, _showHud = true;
    private int _frames;
    private double _fps, _frameMs;
    private CloudRenderer? _clouds;
    private ColorCheckerScene? _colorChecker;
    private readonly Stopwatch _benchTimer = new();
    private int _benchFrames;

    public WingSimGame(CommandLineOptions options)
    {
        _options = options;
        _graphics = new GraphicsDeviceManager(this)
        {
            PreferredBackBufferWidth = options.Width,
            PreferredBackBufferHeight = options.Height,
            SynchronizeWithVerticalRetrace = options.VSync && !options.Capture,
            GraphicsProfile = GraphicsProfile.HiDef,
            // The scene renders into an RGBA16F target with its own depth buffer; the back buffer only
            // receives the tonemapped, FXAA-filtered image and the HUD (MSAA there would be wasted).
            PreferMultiSampling = false,
            PreferredDepthStencilFormat = DepthFormat.None,
        };
        Content.RootDirectory = "Content";
        IsMouseVisible = true;
        IsFixedTimeStep = false;
        Window.Title = "WingSim";
        Window.AllowUserResizing = true;
    }

    protected override void LoadContent()
    {
        // ---- World (W1 terrain, W3 airports: start at --airport, SBGR 10L by default; real or flat) ----
        var preload = new List<GeodeticPosition>();
        if (_options.Position is { } at)
            preload.Add(GeodeticPosition.FromDegrees(at.LatDeg, at.LonDeg, 0));
        _gameWorld = GameWorld.Create(_options, preload, msg => Console.WriteLine(msg));
        _airports = _gameWorld.Airports;
        _space = new RenderSpace(_gameWorld.Layout.Frame);
        _timeLongitudeDeg = _options.Position?.LonDeg ?? AirportReference.LongitudeDegrees;
        _terrainSettling = _options.Capture && _gameWorld.IsReal;
        // ---- End of world --------------------------------------------------------------------------

        _installedAircraft = AircraftPackage.FindInstalled(AircraftRoot);
        _start = _options.Start;
        var loaded = LoadAircraft(_options.Aircraft, _options.ModelPath);
        StartAt(loaded.Entity, _start);
        if (_options.Position is { } position)
            StartAtPosition(loaded.Entity, position);
        Install(loaded);
        UpdateAnchor();
        foreach (var (name, value) in _options.Sets)
            _aircraft.Instance.Variables[name] = value;
        int steps = (int)(_options.SimSeconds / _clock.Step);
        for (int i = 0; i < steps; i++)
            _aircraft.Step(_clock.Step);

        if (_options.ModelPath is null)
            _lightsClock = _options.LightsClock ?? 0.5; // start between flashes: the exposure snaps to the first frame
        else
            _viewerPose = ViewerPose();

        _modelRenderer = new ModelRenderer(GraphicsDevice, Content.Load<Effect>("Shaders/Model"));
        _frame = new FrameRenderer(GraphicsDevice, name => Content.Load<Effect>("Shaders/" + name));
        _frame.Lighting.ViewCascades = false; // the aircraft (focus cascade) is the only caster; terrain does not cast yet
        _frame.Lighting.Apply(_options.Lighting);
        _frame.Settings.AntiAliasing = _options.AntiAliasing;
        _frame.Settings.RenderScale = _options.RenderScale;
        if (_options.Sharpen is { } sharpen)
            _frame.Settings.TaaSharpness = sharpen;
        if (_options.Tonemap is { } tonemap)
            _frame.Settings.Tonemapper = tonemap;
        if (_options.Look is { } look)
            _frame.Settings.Look = look;
        if (_options.WhiteBalance is { } whiteBalance)
            _frame.Settings.WhiteBalance = whiteBalance;
        _frame.Settings.FixedEv100 = _options.FixedEv100;
        if (_options.GpuTiming)
            _frame.Profiler = GpuProfiler.TryCreate() ?? throw new InvalidOperationException("GPU timer queries are unavailable.");
        _skyLighting = new SkyLighting(GraphicsDevice);
        if (_options.VisibilityKm is { } visibilityKm)
            _skyLighting.VisibilityM = visibilityKm * 1000;
        // Local mean solar time → UTC (longitude / 15° per hour), on today's date (or --date).
        double utcHours = _options.TimeOfDay - _timeLongitudeDeg / 15.0;
        _utc = (_options.Date ?? DateTime.UtcNow.Date).AddHours(utcHours);
        if (_options.Scene == "colorchecker")
        {
            // Colour validation: the chart lies on the runway 300 m past the aircraft, sun at 60°.
            _utc = ColorCheckerScene.MorningUtcForElevation(_options.Date ?? DateTime.UtcNow.Date, AirportReference.Latitude, AirportReference.Longitude);
            _colorChecker = new ColorCheckerScene(GraphicsDevice);
        }
        // Ground and airports (workstreams R3, W1, W3): terrain, and the pavements, buildings and lights of
        // every loaded airport, streamed by the airport session.
        Texture2D GroundTexture(string name) => Content.Load<Texture2D>("Textures/Ground/" + name);
        _gameWorld.CreateRenderers(GraphicsDevice, name => Content.Load<Effect>("Shaders/" + name), GroundTexture, _space);
        if (_gameWorld.Globe is { } globeRenderer)
            globeRenderer.Profiler = _frame.Profiler;
        _pavement = new PavementRenderer(GraphicsDevice, Content.Load<Effect>("Shaders/Pavement"), GroundTexture);
        _scenery = new AirportScenery(GraphicsDevice, _space, _pavement,
            new AirportLightRenderer(GraphicsDevice, Content.Load<Effect>("Shaders/AirportLights")), _modelRenderer);
        _airports.Attach(_scenery, _gameWorld.SetTerrainAirport);
        _airportLighting = _options.AirportLighting;
        if (_colorChecker is not null)
        {
            // Ground height from the physics ground provider: valid for the flat airfield and the globe alike.
            var chartEcef = Wgs84.GeodeticToEcef(_airports.TakeoffPosition(360)); // 300 m ahead of the aircraft
            var chart = _space.ToRender(chartEcef);
            double aboveGround = _gameWorld.Ground.Query(chartEcef).HeightAboveGround;
            _colorChecker.Centre = new Vec3d(chart.X, chart.Y - aboveGround, chart.Z);
        }
        _hud = new DebugHud(GraphicsDevice, Content.Load<SpriteFont>("Fonts/Hud"));
        _showHud = !_options.NoHud;

        // Volumetric clouds (workstream E) through the frame's volumetrics hook.
        if (_options.Clouds is { } cloudSpec)
        {
            var sky = _skyLighting;
            _clouds = new CloudRenderer(GraphicsDevice, Content.Load<Effect>("Shaders/Clouds"))
            {
                Layers = CloudLayers.Parse(cloudSpec, _options.CloudSeed),
                GroundAltitude = (float)_airports.StartAirport.Layout.FieldElevation,
                ShadowScene = false, // the lit shaders apply the cloud shadow to the direct sun (Lighting.fxh)
                // Direct sun (lux) at any altitude: lit cloud tops after ground sunset, pink sunsets.
                SunIlluminance = (altitude, elevation) =>
                {
                    var t = sky.Atmosphere.SunTransmittance(altitude, new Vec3d(Math.Cos(elevation), 0, Math.Sin(elevation)))
                            * Photometry.SolarIlluminance;
                    return new Vector3((float)t.R, (float)t.G, (float)t.B);
                },
            };
            _frame.Volumetrics = _clouds;
        }

        CreateCameras(_options.Orbit is not null || _viewerPose is not null ? "orbit" : _options.Camera);
        UpdatePose();
    }

    // ---- Aircraft selection (workstream G2) ------------------------------------------------------------

    private static string AircraftRoot => Path.Combine(AppContext.BaseDirectory, "data", "aircraft");

    /// <summary>Everything that belongs to one loaded aircraft; swapped as a unit when the aircraft changes.</summary>
    private sealed record LoadedAircraft(AircraftEntity Entity, ModelData Model, ModelInstance Instance,
        PackageAnimator? Animator, ExteriorLights? Lights, FlightDataHud FlightHud, FlightInput Input);

    /// <summary>
    /// Loads a package with its runtime, model and cockpit (<paramref name="modelOverride"/>: the <c>--model</c>
    /// viewer's glb, without animation). Touches no field, so a failure leaves the current aircraft flying;
    /// whatever was created before the failure is disposed.
    /// </summary>
    private LoadedAircraft LoadAircraft(string id, string? modelOverride = null)
    {
        var package = AircraftPackage.Load(Path.Combine(AircraftRoot, id));
        var entity = AircraftEntity.Create(package, _gameWorld.Ground, new AtmosphereModel(), new WindModel(), msg => Console.WriteLine(msg));
        ModelData? model = null;
        try
        {
            model = GltfModelLoader.Load(GraphicsDevice, modelOverride ?? package.ModelPath);
            var instance = new ModelInstance(model);
            var bus = entity.Instance.Variables;
            var animator = modelOverride is null ? new PackageAnimator(instance, package.Animations, bus) : null;
            var lights = modelOverride is null ? new ExteriorLights(package.Lights, instance, bus, msg => Console.WriteLine(msg)) : null;
            var cockpit = CockpitLayout.Create(package.Manifest, bus);
            return new LoadedAircraft(entity, model, instance, animator, lights, new FlightDataHud(bus, cockpit), new FlightInput(bus, cockpit));
        }
        catch
        {
            model?.Dispose();
            entity.Dispose();
            throw;
        }
    }

    /// <summary>Makes <paramref name="next"/> the current aircraft and disposes the previous one (runtime, model, textures).</summary>
    private void Install(LoadedAircraft next)
    {
        AircraftEntity? previousAircraft = _aircraft; // null on the first load
        ModelData? previousModel = _model;
        _aircraft = next.Entity;
        _model = next.Model;
        _instance = next.Instance;
        _animator = next.Animator;
        _exteriorLights = next.Lights;
        _flightHud = next.FlightHud;
        _input = next.Input;
        _hasPreviousModelToRender = false;
        previousAircraft?.Dispose();
        previousModel?.Dispose();
    }

    /// <summary>
    /// Ctrl+A / Ctrl+Shift+A: the next (previous) installed package, placed at the current start. A package that
    /// fails to load is reported and skipped; the current aircraft keeps flying if none other loads.
    /// </summary>
    private void CycleAircraft(int direction, KeyboardState keyboard)
    {
        int count = _installedAircraft.Count;
        if (_viewerPose is not null || count == 0)
            return;
        string currentId = _aircraft.Package.Id;
        int current = IndexOf(_installedAircraft, currentId);
        for (int step = 1; step <= count; step++)
        {
            int index = current < 0 ? step - 1 : ((current + direction * step) % count + count) % count;
            string id = _installedAircraft[index];
            if (id == currentId)
                break; // full circle: nothing else loads
            LoadedAircraft? loaded = null;
            try
            {
                loaded = LoadAircraft(id);
                StartAt(loaded.Entity, _start);
            }
            // A broken package (bad JSON, script errors, missing model, an aircraft that cannot be placed) must not
            // take the session down: any failure of this one package is reported and the next one is tried.
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                loaded?.Entity.Dispose();
                loaded?.Model.Dispose();
                _aircraftMessage = $"{id}: {ex.Message}";
                Console.WriteLine($"Aircraft '{id}' failed to load: {ex}");
                continue;
            }
            int camera = _camera;
            Install(loaded);
            CreateCameras(_cameras[camera].Name);
            loaded.Input.EndFrame(keyboard); // the held Ctrl+A must not count as a new press for the new input
            _aircraftMessage = null;
            _frame.InvalidateHistory();
            Console.WriteLine($"Aircraft: {_aircraft.Package.Manifest.Name} ({id})");
            return;
        }
    }

    private static int IndexOf(IReadOnlyList<string> list, string value)
    {
        for (int i = 0; i < list.Count; i++)
        {
            if (string.Equals(list[i], value, StringComparison.Ordinal))
                return i;
        }
        return -1;
    }

    /// <summary>
    /// The views for the current aircraft: distances and eye point from the package (<c>cameras</c>), scaled
    /// from the model bounds where it gives none. <paramref name="selected"/> names the active view.
    /// </summary>
    private void CreateCameras(string selected)
    {
        var geometry = AircraftViewGeometry.From(_aircraft.Package.Manifest.Cameras, _model.Bounds);
        var orbit = new AircraftOrbitCamera(geometry);
        if (_options.Orbit is { } o)
        {
            orbit.Orbit.Yaw = MathHelper.ToRadians(o.YawDeg);
            orbit.Orbit.Pitch = MathHelper.ToRadians(o.PitchDeg);
            orbit.Orbit.Distance = o.Distance;
        }
        var targetOffset = Vec3d.Zero;
        if (_options.ViewAirport) // W3: orbit the start airport's reference point (overview screenshots)
            targetOffset = _space.ToRender(_airports.StartAirport.Layout.Frame.OriginEcef) - _space.ToRender(_aircraft.State.PositionEcef);
        if (_options.Target is { } target)
            targetOffset += new Vec3d(target.X, target.Y, target.Z);
        orbit.TargetOffset = targetOffset;
        _cameras = [new ChaseCamera(geometry), new TailCamera(geometry), new CockpitCamera(geometry.CockpitEye), orbit];
        _camera = Math.Max(0, Array.FindIndex(_cameras, c => c.Name.Equals(selected, StringComparison.OrdinalIgnoreCase)));
    }

    // ---- End of aircraft selection ---------------------------------------------------------------------

    private void StartAt(string start) => StartAt(_aircraft, start);

    /// <summary>
    /// Places <paramref name="aircraft"/> at a start situation. Where and how it flies there is the package's:
    /// its <c>startStates</c> (cockpit set-up), <c>startConditions</c> (approach and cruise speeds, altitude)
    /// and its own gear geometry for the ground start.
    /// </summary>
    private void StartAt(AircraftEntity aircraft, string start)
    {
        var v = aircraft.Instance.Variables;
        var conditions = aircraft.Package.Manifest.StartConditions;
        double heading = _airports.StartHeading;
        if (start == "runway" && _airports.StartStand is not null)
            start = "gate";
        ApplyStartState(aircraft, start);
        switch (start)
        {
            case "approach":
            {
                // On the final approach of the start runway (10 NM, 3° by default, crossing the threshold at
                // 50 ft) with the package's approach set-up (flaps, gear down) at its approach speed — trimmed hands-off.
                var a = conditions?.Approach ?? new ApproachStart();
                double distance = a.DistanceNm * Units.NauticalMilesToMeters;
                double gamma = a.GlidePathDeg * Math.PI / 180;
                var p = _airports.OnCentreline(-distance, 15 + Math.Tan(gamma) * distance);
                Report(aircraft.PlaceInAir(p, heading, TrimSpeed.Kcas(a.Kcas), -gamma, gearDown: true));
                ExteriorLightSwitches.ApplyDefaults(v, LightingPhase.Approach);
                break;
            }
            case "cruise":
            {
                var c = conditions?.Cruise ?? new CruiseStart();
                var speed = c.Mach is { } mach ? TrimSpeed.FromMach(mach) : c.Kcas is { } kcas ? TrimSpeed.Kcas(kcas) : TrimSpeed.FromMach(0.78);
                Report(aircraft.PlaceInAir(_airports.ThresholdPosition() with { Height = c.AltitudeFt * Units.FeetToMeters }, heading, speed));
                ExteriorLightSwitches.ApplyDefaults(v, LightingPhase.Cruise);
                break;
            }
            case "gate":
            {
                // At the stand (--gate): nose on the stop position, parked (engines running, parking brake set).
                var stand = _airports.StartStand!.Value;
                var back = PlanPoint.FromHeading(stand.Heading) * -GateSetback;
                aircraft.PlaceOnGround(_airports.PlanToGeodetic(stand.Position + back), stand.Heading);
                if (v.TryResolve("controls.parking_brake", out var brake))
                    v[brake] = 1;
                ExteriorLightSwitches.ApplyDefaults(v, LightingPhase.Parked);
                break;
            }
            default:
                aircraft.PlaceOnGround(_airports.TakeoffPosition(), heading);
                if (v.TryResolve("controls.parking_brake", out var parking))
                    v[parking] = 1;
                ExteriorLightSwitches.ApplyDefaults(v, LightingPhase.Runway);
                break;
        }
        ApplyStartState(aircraft, start);
    }

    // ---- World (workstream W1) -----------------------------------------------------------------------

    /// <summary>
    /// <c>--position</c>: in the air anywhere on Earth (altitude above mean sea level, at least 1 000 ft above
    /// the terrain there), wings level on the given heading: cruise speed high up, 250 KCAS below FL150.
    /// </summary>
    private void StartAtPosition(AircraftEntity aircraft, (double LatDeg, double LonDeg, double AltitudeFt, double HeadingDeg) at)
    {
        double latRad = at.LatDeg * MathUtil.DegToRad, lonRad = at.LonDeg * MathUtil.DegToRad;
        double terrain = (_gameWorld.Ground as GlobalWorld)?.HeightAt(latRad, lonRad) ?? FieldElevation;
        double height = Math.Max(at.AltitudeFt * Units.FeetToMeters, terrain + 300);
        var start = new GeodeticPosition(latRad, lonRad, height);
        var c = aircraft.Package.Manifest.StartConditions?.Cruise ?? new CruiseStart();
        var speed = at.AltitudeFt >= 15_000
            ? c.Mach is { } mach ? TrimSpeed.FromMach(mach) : TrimSpeed.FromMach(0.78)
            : TrimSpeed.Kcas(250);
        ApplyStartState(aircraft, "cruise");
        Report(aircraft.PlaceInAir(start, at.HeadingDeg * MathUtil.DegToRad, speed));
        ExteriorLightSwitches.ApplyDefaults(aircraft.Instance.Variables, LightingPhase.Cruise);
        ApplyStartState(aircraft, "cruise");
    }

    /// <summary>Re-anchors the render frame near the aircraft (GameWorld) and moves what is placed in render space.</summary>
    private void UpdateAnchor()
    {
        if (_gameWorld.UpdateAnchor(_space, _aircraft.State.PositionEcef) is not { } shift)
            return;
        _scenery?.Replace(); // every airport's plan → render matrix
        if (_clouds is not null)
            _clouds.WeatherOrigin -= new Vec3d(shift.X, 0, shift.Z); // the cloud field stays on the ground
        _frame?.InvalidateHistory();
    }

    /// <summary>Capture runs: wait (up to <c>--terrain-wait</c> s) until the terrain has finished streaming in.</summary>
    private bool TerrainSettling()
    {
        if (!_options.Capture || _gameWorld.Globe is not { } globe)
            return false;
        if (!_terrainWait.IsRunning)
            _terrainWait.Start();
        return !globe.IsSettled && _terrainWait.Elapsed.TotalSeconds < _options.TerrainWait;
    }
    /// <summary>Frame interval and terrain main-thread time of a capture run: mean, 99th percentile, worst (skipping the first 10 frames).</summary>
    private static string FrameStatistics(double[,] stats)
    {
        int n = stats.GetLength(0) - 10;
        if (n <= 0)
            return "";
        var frame = new double[n];
        var cpu = new double[n];
        double uploaded = 0, allocatedMax = 0;
        int allocating = 0;
        for (int i = 0; i < n; i++)
        {
            frame[i] = stats[i + 10, 0];
            cpu[i] = stats[i + 10, 1];
            uploaded += stats[i + 10, 2];
            allocatedMax = Math.Max(allocatedMax, stats[i + 10, 3]);
            allocating += stats[i + 10, 3] > 0 ? 1 : 0;
        }
        string Line(double[] v)
        {
            Array.Sort(v);
            return string.Create(CultureInfo.InvariantCulture, $"mean {v.Average():0.00} p99 {v[(int)(0.99 * (v.Length - 1))]:0.00} max {v[^1]:0.00} ms");
        }
        return string.Create(CultureInfo.InvariantCulture,
            $"Frames ({n}): interval {Line(frame)}; terrain CPU {Line(cpu)}; {uploaded / 1048576:0.0} MB of meshes uploaded; terrain allocations in {allocating} frames (max {allocatedMax:0} B)");
    }
    // ---- End of world ---------------------------------------------------------------------------------

    /// <summary>The package's cockpit set-up for this start (package.json <c>startStates</c>).</summary>
    private static void ApplyStartState(AircraftEntity aircraft, string start)
    {
        if (!aircraft.Package.Manifest.StartStates.TryGetValue(start is "approach" or "cruise" or "gate" ? start : "runway", out var state)
            && !aircraft.Package.Manifest.StartStates.TryGetValue("runway", out state))
            return;
        var v = aircraft.Instance.Variables;
        foreach (var (name, value) in state)
        {
            if (v.TryResolve(name, out var h))
                v[h] = value;
        }
    }

    private static void Report(TrimResult result)
    {
        if (!result.Converged)
            Console.WriteLine($"Trim did not converge: {result}");
    }

    /// <summary>Distance from a stand's stop position (nose wheel) back to the reference point the aircraft is placed by, m.</summary>
    private const double GateSetback = 14;

    protected override void UnloadContent()
    {
        _aircraft.Dispose();
        _model.Dispose();
        _scenery.Dispose();
        _gameWorld.Dispose();
        _hud.Dispose();
        _skyLighting.Dispose();
        _frame.Dispose();
        _modelRenderer.Dispose();
        _clouds?.Dispose();
        _colorChecker?.Dispose();
        _frame.Profiler?.Dispose();
    }

    protected override void Update(GameTime gameTime)
    {
        double dt = _options.DumpFramesPath is null ? gameTime.ElapsedGameTime.TotalSeconds : CaptureStep;
        var keyboard = Keyboard.GetState();
        if (keyboard.IsKeyDown(Keys.Escape))
            Exit();

        if (!_options.Capture)
        {
            _input.Update(keyboard, dt);
            if (_input.Pressed(keyboard, Keys.P)) _paused = !_paused;
            if (_input.Pressed(keyboard, Keys.H)) _showHud = !_showHud;
            if (_input.Pressed(keyboard, Keys.C))
            {
                _camera = (_camera + 1) % _cameras.Length;
                _frame.InvalidateHistory(); // camera cut: nothing to reproject
            }
            if (_input.Pressed(keyboard, Keys.R))
            {
                _start = keyboard.IsKeyDown(Keys.LeftShift) ? "approach" : "runway";
                StartAt(_start);
                _frame.InvalidateHistory();
            }
            if (_input.Pressed(keyboard, Keys.T)) _utc = _utc.AddMinutes(keyboard.IsKeyDown(Keys.LeftShift) ? -30 : 30);
            if (_input.Pressed(keyboard, Keys.F12)) SaveScreenshot(Path.Combine("screenshots", $"wingsim-{DateTime.Now:yyyyMMdd-HHmmss}.png"));
            // Ctrl+L: L alone (and Shift+L) are the aircraft's exterior light switches.
            bool ctrlDown = keyboard.IsKeyDown(Keys.LeftControl) || keyboard.IsKeyDown(Keys.RightControl);
            if (ctrlDown && _input.Pressed(keyboard, Keys.L)) _airportLighting = (AirportLightingMode)(((int)_airportLighting + 1) % 3);
            if (_input.Pressed(keyboard, Keys.F3)) _frame.Settings.AntiAliasing = AntiAliasingModes.Next(_frame.Settings.AntiAliasing);
            if (_input.Pressed(keyboard, Keys.F11))
            {
                _graphics.SynchronizeWithVerticalRetrace = !_graphics.SynchronizeWithVerticalRetrace;
                _graphics.ApplyChanges();
            }
            if (_input.Pressed(keyboard, Keys.F9)) _frame.Settings.DebugEv = !_frame.Settings.DebugEv;
            if (_input.Pressed(keyboard, Keys.F10))
                _frame.Settings.Tonemapper = (Tonemapper)(((int)_frame.Settings.Tonemapper + 1) % Enum.GetValues<Tonemapper>().Length);
            // Ctrl+A / Ctrl+Shift+A: next / previous installed aircraft (last, so the new aircraft's input takes over).
            if (ctrlDown && _input.Pressed(keyboard, Keys.A))
                CycleAircraft(keyboard.IsKeyDown(Keys.LeftShift) || keyboard.IsKeyDown(Keys.RightShift) ? -1 : 1, keyboard);
            _input.EndFrame(keyboard);
            UpdateMouse();
        }

        if (!_paused)
            _utc = _utc.AddSeconds(dt);
        // After a crash the airframe is gone: freeze the simulation (R resets with a repaired aircraft).
        bool crashed = _aircraft.Instance.Variables.TryResolve("damage.crashed", out var crash) && _aircraft.Instance.Variables[crash] >= 0.5;
        // Airports (W3): stream around the aircraft, upload finished GPU data, report the runway condition.
        _airports.Update(_aircraft.State.PositionEcef);
        _airports.PublishRunwayCondition(_aircraft.Instance.Variables, _aircraft.State.PositionEcef);
        int steps = _clock.Accumulate(dt, _paused || crashed || _viewerPose is not null || _terrainSettling ? 0 : 1);
        for (int i = 0; i < steps; i++)
            _aircraft.Step(_clock.Step);
        _aircraft.Frame(dt);

        UpdateAnchor();
        UpdatePose();
        _cameras[_camera].Update(_pose, dt);
        _animator?.Apply(_paused ? 0 : dt);
        _instance.UpdateTransforms();
        base.Update(gameTime);
    }

    /// <summary>
    /// <c>--model</c>: the glb stands level on the runway heading, its bounding-box centre as the pivot
    /// (the orbit camera's target) and its lowest point on the ground.
    /// </summary>
    private AircraftPose ViewerPose()
    {
        var b = _model.Bounds;
        var centre = (b.Min + b.Max) * 0.5f;
        var centreBody = Vector3.Transform(centre, Frames.ModelToBody);
        var ground = _airports.TakeoffPosition(120);
        var position = ground with { Height = ground.Height + centre.Y - b.Min.Y };
        var state = WingSim.Physics.RigidBody.RigidBodyState.FromGeodetic(position, 0, 0, _airports.StartHeading, Vec3d.Zero);
        return new AircraftPose(_space.ToRender(state.PositionEcef), _space.BodyToRender(state.BodyToEcef), new Vec3d(centreBody.X, centreBody.Y, centreBody.Z));
    }

    private void UpdatePose()
    {
        if (_viewerPose is { } viewer)
        {
            _pose = viewer;
            return;
        }
        // Interpolate between the last two physics states for smooth motion at any frame rate.
        double a = _clock.Alpha;
        var prev = _aircraft.PreviousState;
        var cur = _aircraft.State;
        var position = Vec3d.Lerp(prev.PositionEcef, cur.PositionEcef, a);
        var attitude = Quatd.Slerp(prev.BodyToEcef, cur.BodyToEcef, a);
        _pose = new AircraftPose(_space.ToRender(position), _space.BodyToRender(attitude), _aircraft.FlightModel.Mass.Cg);
    }

    private void UpdateMouse()
    {
        var mouse = Mouse.GetState();
        if (IsActive && (mouse.LeftButton == ButtonState.Pressed || mouse.RightButton == ButtonState.Pressed))
            _cameras[_camera].Look((mouse.X - _previousMouse.X) * 0.005f, (mouse.Y - _previousMouse.Y) * 0.005f);
        int wheel = mouse.ScrollWheelValue - _previousMouse.ScrollWheelValue;
        if (wheel != 0)
            _cameras[_camera].Zoom(MathF.Pow(0.9f, wheel / 120f));
        _previousMouse = mouse;
    }

    protected override void Draw(GameTime gameTime)
    {
        _frameTimer.Restart();
        var pp = GraphicsDevice.PresentationParameters;
        var cam = _cameras[_camera];
        float fovScale = cam is CockpitCamera cockpit ? cockpit.FieldOfViewScale : 1f;
        double cameraHeight = Wgs84.EcefToGeodetic(_aircraft.State.PositionEcef).Height;
        _render.SetProjection(MathHelper.ToRadians(55) * fovScale, pp.BackBufferWidth / (float)pp.BackBufferHeight, 0.1f, _gameWorld.FarPlane(cameraHeight));
        cam.Apply(_render);
        _colorChecker?.ApplyCamera(_render);
        _render.Time = (float)gameTime.TotalGameTime.TotalSeconds;
        _skyLighting.Update(_render, _utc, _space);
        if (_colorChecker is not null)
            _frame.Settings.FixedEv100 = ColorCheckerScene.IncidentEv(_render);

        // Aircraft: model (glTF) → body (datum) → about the CG → render orientation → camera-relative.
        var cg = _pose.CgDatum;
        _modelToRender = Frames.ModelToBody
                         * Matrix.CreateTranslation(new Vector3((float)-cg.X, (float)-cg.Y, (float)-cg.Z))
                         * _pose.BodyToRender
                         * Matrix.CreateTranslation(_render.Relative(_pose.CgRender));

        if (!_hasPreviousModelToRender)
            _previousModelToRender = _modelToRender;

        // Lens ghosts belong to cameras, not to the pilot's eye.
        _frame.Settings.LensGhosts = cam is not CockpitCamera;
        float dt = _options.DumpFramesPath is null ? (float)gameTime.ElapsedGameTime.TotalSeconds : (float)CaptureStep;

        // Exterior lights (sprites + surface lighting) for this frame's pose.
        _frame.Lights.Clear();
        _lightsClock += dt;
        double lightsWindow = dt;
        if (_options is { Capture: true, LightsClock: { } shotClock })
        {
            // Screenshot of a given flash instant: the last frame lands exactly on --lights-clock; earlier
            // frames (the exposure snap among them) step back 0.35 s at a time, between flashes.
            _lightsClock = shotClock - (_options.ScreenshotFrames - 1 - _frames) * 0.35;
            lightsWindow = 1.0 / 60;
        }
        _exteriorLights?.Update(_render, _frame.Lights, _modelToRender, _lightsClock, lightsWindow);
        _frame.Render(_render, this, dt);
        // This frame's pose becomes "previous" for the next frame's motion vectors.
        _previousModelToRender = _modelToRender;
        _hasPreviousModelToRender = true;
        _instance.CapturePreviousPose();

        _frameMs = _frameTimer.Elapsed.TotalMilliseconds;
        if (dt > 0)
            _fps = _fps * 0.95 + 0.05 / dt;
        if (_showHud)
            DrawHud();

        base.Draw(gameTime);

        if (_options.DumpFramesPath is { } dumpDir)
            SaveScreenshot(Path.Combine(dumpDir, string.Create(CultureInfo.InvariantCulture, $"frame_{_frames:000}.png")));

        // Screenshot runs (vsync off) report the mean frame time of their second half (GPU bound).
        if (_options.Capture)
        {
            if (_frames == _options.ScreenshotFrames / 2)
            {
                _benchTimer.Restart();
                _frame.Profiler?.ResetAverages();
            }
            else if (_frames > _options.ScreenshotFrames / 2) _benchFrames++;
        }

        _terrainSettling = TerrainSettling();
        if (_terrainSettling)
            return; // the frame does not count until the terrain has streamed in
        if (_options.Capture && _gameWorld.Globe is { } globe)
        {
            if (_frames == 0)
            {
                Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                    $"Terrain settled after {_terrainWait.Elapsed.TotalSeconds:0.0} s: {globe.Meshes.ResidentCount} meshes, finest level {globe.FinestLevelDrawn}"));
                _frameStats = new double[_options.ScreenshotFrames, 4];
            }
            // Hitch measurement (W1): wall-clock frame interval, terrain main-thread time, uploaded bytes.
            _frameStats![_frames, 0] = gameTime.ElapsedGameTime.TotalMilliseconds;
            _frameStats[_frames, 1] = globe.CpuMilliseconds;
            _frameStats[_frames, 2] = globe.Meshes.LastUploadBytes;
            _frameStats[_frames, 3] = globe.AllocatedBytes;
        }
        if (_options.Capture && ++_frames >= _options.ScreenshotFrames)
        {
            if (_benchFrames > 0)
                Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                    $"Average frame time over {_benchFrames} frames: {_benchTimer.Elapsed.TotalMilliseconds / _benchFrames:0.00} ms"));
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"Exposure: metered EV100 {_frame.ReadAdaptedEv():0.00}, sky estimate {_render.EstimatedEv100:0.00}, lamps lit {_exteriorLights?.LitCount ?? 0}"));
            if (_frame.Profiler is { } gpu)
                Console.WriteLine(gpu.Report());
            if (_gameWorld.Globe is { } terrainStats) // W1
                Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                    $"Terrain: {terrainStats.DrawnTiles} tiles, {terrainStats.DrawCalls} draws, {terrainStats.Triangles / 1000} k triangles, finest L{terrainStats.FinestLevelDrawn}, CPU {terrainStats.CpuMilliseconds:0.00} ms, {terrainStats.AllocatedBytes} B allocated"));
            if (_frameStats is { } stats)
                Console.WriteLine(FrameStatistics(stats));
            if (_options.ScreenshotPath is { } path)
            {
                SaveScreenshot(path);
                if (_colorChecker is not null)
                    ColorCheckerAnalysis(path, dt);
            }
            Exit();
        }
    }

    /// <inheritdoc />
    public void DrawOpaque(RenderContext ctx)
    {
        _pavement.Wetness = RunwayWetness();
        _scenery.DrawPavement(ctx); // first: the terrain under it is dropped (stencil on the flat ground, airport map on the globe)
        _gameWorld.DrawTerrain(ctx);
        _scenery.DrawBuildings(ctx);
        _modelRenderer.DrawOpaque(_instance, _modelToRender);
        _colorChecker?.Draw(_modelRenderer, ctx);

        // Aeronautical lights once the opaque scene is complete (they test occlusion against its linear
        // depth; this binds the colour target alone) and before the clouds, which dim them.
        float brightness = (float)AirportLightingControl.Brightness(_airportLighting, _skyLighting.SunElevation);
        _scenery.DrawLights(ctx, _frame.Targets, brightness);
    }

    /// <summary>
    /// Visual wetness of the pavements (0 dry … 1 flooded) from the reported runway condition (weather
    /// snapshot) or the gear's runway-condition inputs (<c>runway.rwycc</c>, <c>runway.contaminant_depth_mm</c>),
    /// whichever is wetter.
    /// </summary>
    private float RunwayWetness()
    {
        var bus = _aircraft.Instance.Variables;
        float wet = 0f;
        if (bus.TryResolve("weather.runway_contaminant", out var contaminant))
        {
            wet = (RunwayContaminant)(int)bus[contaminant] switch
            {
                RunwayContaminant.Wet or RunwayContaminant.SlipperyWet => 0.5f,
                RunwayContaminant.StandingWater => 1f,
                RunwayContaminant.Slush => 0.8f,
                _ => 0f,
            };
        }
        if (bus.TryResolve("runway.contaminant_depth_mm", out var depth) && bus[depth] > 0)
            wet = Math.Max(wet, (float)Math.Clamp(0.5 + bus[depth] / 6.0, 0, 1)); // 3 mm = standing water
        if (bus.TryResolve("runway.rwycc", out var rwycc) && bus[rwycc] < 6)
            wet = Math.Max(wet, 0.5f);
        return wet;
    }

    // ---- Lighting passes (workstream R2) -------------------------------------------------------------

    /// <inheritdoc />
    public LightingFocus? GetLightingFocus(RenderContext ctx)
    {
        // Bounding sphere of the rest-pose model, with 10 % margin for wing flex, gear and surfaces.
        var bounds = _model.Bounds;
        var center = Vector3.Transform((bounds.Min + bounds.Max) * 0.5f, _modelToRender);
        float radius = (bounds.Max - bounds.Min).Length() * 0.55f;
        var cg = _pose.CgRender;
        float groundY = ctx.Relative(new Vec3d(cg.X, _gameWorld.GroundRenderY(_space, cg), cg.Z)).Y; // ground below the aircraft
        return new LightingFocus(center, radius, groundY);
    }

    /// <inheritdoc />
    public void BeginFrame(RenderContext ctx)
    {
        _modelRenderer.BeginFrame(ctx);
        _gameWorld.Prepare(ctx); // terrain streaming + LOD selection, before the depth pre-pass
    }

    /// <inheritdoc />
    public bool DrawShadowCasters(RenderContext ctx, in ShadowCasterPass pass)
    {
        // The flat ground casts nothing; the aircraft only needs the focus map.
        if (pass.Kind != ShadowCascadeKind.Focus)
            return false;
        _modelRenderer.DrawShadowCaster(_instance, _modelToRender, pass.ViewProjection);
        return true;
    }

    /// <inheritdoc />
    public void DrawDepthPrepass(RenderContext ctx)
    {
        _gameWorld.DrawTerrainPrepass(ctx);
        _scenery.DrawPavementPrepass(ctx);
        _modelRenderer.Pass = ModelPass.DepthPrepass;
        _scenery.DrawBuildings(ctx);
        _modelRenderer.DrawOpaque(_instance, _modelToRender);
        _colorChecker?.Draw(_modelRenderer, ctx);
        _modelRenderer.Pass = ModelPass.Shaded;
    }
    // ---- End of lighting passes ------------------------------------------------------------------------

    /// <inheritdoc />
    public void DrawTransparent(RenderContext ctx) => _modelRenderer.DrawTransparent(_instance, _modelToRender);

    /// <inheritdoc />
    public void DrawMotionVectors(RenderContext ctx, Texture2D sceneDepth) =>
        _modelRenderer.DrawMotionVectors(_instance, _modelToRender, _previousModelToRender, ctx, sceneDepth);

    private void DrawHud()
    {
        var t = _hud.Text;
        t.Append(CultureInfo.InvariantCulture,
            $"WingSim - {_aircraft.Package.Manifest.Name}   {_fps:0} fps  draw {_frameMs:0.0} ms");
        if (_aircraftMessage is { } failure)
            t.Append("  [aircraft load failed: ").Append(failure).Append(']');
        AppendGpuTiming(t);
        t.Append(CultureInfo.InvariantCulture, $"  sim {_clock.Time:0.0} s  cam {_cameras[_camera].Name}{(_paused ? "  [PAUSED]" : "")}\n");
        double localHours = (_utc.TimeOfDay.TotalHours + _timeLongitudeDeg / 15.0 + 24) % 24;
        t.Append(CultureInfo.InvariantCulture, $"Local time {(int)localHours:00}:{(int)(localHours % 1 * 60):00} (T/Shift+T +/-30 min)   sun {_skyLighting.SunElevation * MathUtil.RadToDeg:0.0}°   moon {_skyLighting.Moon.IlluminatedFraction * 100:0}%   EV100 {_render.EstimatedEv100:0.0}   ");
        var post = _frame.Settings;
        t.Append(CultureInfo.InvariantCulture, $"F3 AA {AntiAliasingModes.Label(post.AntiAliasing)}");
        if (post.RenderScale != 1f)
            t.Append(CultureInfo.InvariantCulture, $" x{post.RenderScale:0.##}");
        t.Append(CultureInfo.InvariantCulture, $"  F9 EV view  F10 {_frame.Settings.Tonemapper}  F11 VSync {(_graphics.SynchronizeWithVerticalRetrace ? "on" : "off")}  Ctrl+L airport lights {_airportLighting}\n");
        t.Append("Airport ").Append(_airports.Status(_aircraft.State.PositionEcef)).Append('\n');
        if (_gameWorld.Globe is { } globe && _gameWorld.Terrain is { } terrain) // W1: terrain streaming
            t.Append(CultureInfo.InvariantCulture,
                $"Terrain: finest L{globe.FinestLevelDrawn}, {globe.DrawnTiles} tiles / {globe.DrawCalls} draws, {globe.Meshes.ResidentCount} meshes, {terrain.Count} tiles ({terrain.Bytes >> 20} MB), {terrain.PendingCount + globe.Meshes.QueuedJobs} loading\n");
        t.Append(FlightInput.Help).Append("\n\n");
        _flightHud.Compose(t);
        _hud.Draw(new Vector2(16, 12));
    }

    /// <summary>GPU frame time and the anti-aliasing share of it (<c>--gpu-timing</c>).</summary>
    private void AppendGpuTiming(System.Text.StringBuilder t)
    {
        if (_frame.Profiler is not { } gpu)
            return;
        double aa = gpu.Last(GpuSection.MotionVectors) + gpu.Last(GpuSection.TaaResolve) + gpu.Last(GpuSection.PostAntiAliasing);
        t.Append(CultureInfo.InvariantCulture, $"  gpu {gpu.Last(GpuSection.Frame):0.0} ms (AA {aa:0.00})");
    }

    /// <summary>
    /// <c>--scene colorchecker</c> capture: renders the frame once per display transform into an off-screen
    /// target and writes the measurements (<c>path</c> with the extension .md) and the measurement / before
    /// images next to the screenshot. The measurement view (linear, white-balanced to the illuminant) gives
    /// each patch's scene value, from which the CPU reference predicts every other transform.
    /// </summary>
    private void ColorCheckerAnalysis(string path, float dt)
    {
        var scene = _colorChecker!;
        var settings = _frame.Settings;
        var saved = (settings.Tonemapper, settings.Look, settings.WhiteBalance, settings.ExposureBias);
        int w = GraphicsDevice.PresentationParameters.BackBufferWidth, h = GraphicsDevice.PresentationParameters.BackBufferHeight;
        using var target = new RenderTarget2D(GraphicsDevice, w, h, false, SurfaceFormat.Color, DepthFormat.None);
        var pixels = new Color[w * h];
        string stem = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, Path.GetFileNameWithoutExtension(path));

        (Rgb[] Patches, Rgb[] Panels) Capture(Tonemapper tonemapper, DisplayLook look, WhiteBalanceMode wb, float bias, string? image)
        {
            settings.Tonemapper = tonemapper;
            settings.Look = look;
            settings.WhiteBalance = wb;
            settings.ExposureBias = bias;
            // A few frames per variant so TAA converges on the new image.
            for (int i = 0; i < 8; i++)
                _frame.Render(_render, this, dt, target);
            target.GetData(pixels);
            if (image is not null)
            {
                using var stream = File.Create(image);
                target.SaveAsPng(stream, w, h);
            }
            return scene.Measure(pixels, w, h);
        }

        var text = new System.Text.StringBuilder();
        var inv = CultureInfo.InvariantCulture;
        text.Append(inv, $"# ColorChecker capture\n\nSun elevation {_skyLighting.SunElevation * MathUtil.RadToDeg:0.0}°, visibility {_skyLighting.VisibilityM / 1000:0} km, ");
        text.Append(inv, $"illuminance on the chart {_render.DirectHorizontalIlluminance:0} lux direct + {_render.DiffuseHorizontalIlluminance:0} lux sky, ");
        text.Append(inv, $"fixed exposure EV100 {settings.FixedEv100:0.00} (incident meter, C = 250). Illuminant xy ({_render.SceneIlluminant.X:0.0000}, {_render.SceneIlluminant.Y:0.0000}), daylight white xy ({_render.DaylightIlluminant.X:0.0000}, {_render.DaylightIlluminant.Y:0.0000}).\n");

        var measurement = Capture(Tonemapper.Measurement, DisplayLook.Natural, WhiteBalanceMode.Illuminant, 0, stem + "-measurement.png");
        ColorCheckerScene.Report(text, "Measurement view (linear, white balance on the illuminant)", measurement.Patches, null);
        ColorCheckerScene.ReportPanels(text, measurement.Panels);

        // Scene values under the illuminant balance → the daylight balance, for the CPU predictions.
        var x = ColorCheckerScene.SceneValues(measurement.Patches);
        var toDaylight = Colorimetry.WhiteBalance(_render.DaylightIlluminant, 1) * Colorimetry.WhiteBalance(_render.SceneIlluminant, 1).Inverted();
        Rgb[] Predict(Tonemapper tonemapper, PhotographicLook look, double bias) => x.Select(c =>
        {
            var v = toDaylight * new Vec3d(c.R, c.G, c.B) * Math.Pow(2, bias);
            return DisplayTransform.Apply(new Rgb(v.X, v.Y, v.Z), tonemapper, look);
        }).ToArray();

        var natural = Capture(Tonemapper.Photographic, DisplayLook.Natural, WhiteBalanceMode.Daylight, 0, stem + "-after.png");
        ColorCheckerScene.Report(text, "Default: photographic, natural look, daylight balance", natural.Patches, Predict(Tonemapper.Photographic, PhotographicLook.Natural, 0));
        var filmic = Capture(Tonemapper.Photographic, DisplayLook.Filmic, WhiteBalanceMode.Daylight, 0, null);
        ColorCheckerScene.Report(text, "Photographic, filmic look, daylight balance", filmic.Patches, Predict(Tonemapper.Photographic, PhotographicLook.Filmic, 0));
        var pbr = Capture(Tonemapper.PbrNeutral, DisplayLook.Natural, WhiteBalanceMode.Daylight, 0, null);
        ColorCheckerScene.Report(text, "Khronos PBR Neutral, daylight balance", pbr.Patches, Predict(Tonemapper.PbrNeutral, PhotographicLook.Natural, 0));
        var agx = Capture(Tonemapper.AgX, DisplayLook.Natural, WhiteBalanceMode.Daylight, 0, null);
        ColorCheckerScene.Report(text, "AgX base, daylight balance", agx.Patches, Predict(Tonemapper.AgX, PhotographicLook.Natural, 0));
        // The previous pipeline: AgX base, partial (eye) adaptation, exposure normalised to sensor saturation
        // (1 / (1.2·2^EV) instead of π·100 / (C·2^EV): −0.59 EV at the same EV100).
        float before = (float)Math.Log2(1 / 1.2 / Photometry.DisplayKey);
        var old = Capture(Tonemapper.AgX, DisplayLook.Natural, WhiteBalanceMode.Adaptive, before, stem + "-before.png");
        ColorCheckerScene.Report(text, "Before: AgX base, adaptive balance, saturation-normalised exposure", old.Patches, null);

        (settings.Tonemapper, settings.Look, settings.WhiteBalance, settings.ExposureBias) = saved;
        GraphicsDevice.SetRenderTarget(null);
        File.WriteAllText(stem + ".md", text.ToString());
        Console.WriteLine(text.ToString());
    }

    private void SaveScreenshot(string path)
    {
        int w = GraphicsDevice.PresentationParameters.BackBufferWidth;
        int h = GraphicsDevice.PresentationParameters.BackBufferHeight;
        var pixels = new Color[w * h];
        GraphicsDevice.GetBackBufferData(pixels);
        // The back buffer's alpha carries post-processing data (anti-aliasing luma), not coverage: save opaque.
        for (int i = 0; i < pixels.Length; i++)
            pixels[i].A = 255;
        using var texture = new Texture2D(GraphicsDevice, w, h);
        texture.SetData(pixels);
        var full = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        using var stream = File.Create(full);
        texture.SaveAsPng(stream, w, h);
        Console.WriteLine($"Screenshot saved: {full}");
    }
}
