using System.Diagnostics;
using System.Globalization;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;
using WingSim.Core.Diagnostics;
using WingSim.Engine.Animation;
using WingSim.Engine.Cameras;
using WingSim.Engine.Graphics;
using WingSim.Engine.Graphics.Airport;
using WingSim.Engine.Graphics.Clouds;
using WingSim.Engine.Graphics.Lighting;
using WingSim.Engine.Graphics.Lights;
using WingSim.Engine.Graphics.Models;
using WingSim.Engine.Graphics.Post;
using WingSim.Engine.Graphics.Terrain;
using WingSim.Engine.Input;
using WingSim.Engine.Input.Bindings;
using WingSim.Engine.Settings;
using WingSim.Engine.UI;
using WingSim.Engine.UI.Rendering;
using WingSim.Environment.Celestial;
using WingSim.Environment.Surface;
using WingSim.Game.Menus;
using WingSim.Simulation;
using WingSim.World;
using WingSim.World.Airports;

namespace WingSim.Game;

/// <summary>
/// Application: owns the MonoGame lifecycle and the session state machine — flight setup (menu over a live
/// preview of the selected aircraft at the selected airport), loading, flying, paused (menu over the frozen
/// flight). Physics runs at a fixed 240 Hz; rendering interpolates between the last two simulated states and goes
/// through <see cref="FrameRenderer"/>, which draws the world through the <see cref="FlightScene"/>; the simulation
/// loop itself is the <see cref="SimulationSession"/>. This class is the <see cref="ISimulatorShell"/> the menus talk to.
/// </summary>
public sealed partial class WingSimGame : Microsoft.Xna.Framework.Game
{
    private enum Mode
    {
        Setup,
        Loading,
        Flying,
        Paused,
    }

    /// <summary>Fixed frame step of <c>--dump-frames</c> runs, s (reproducible instants across settings).</summary>
    private const double CaptureStep = 1.0 / 60.0;

    private readonly GraphicsDeviceManager _graphics;
    private readonly CommandLineOptions _options;
    private readonly SimulationSession _session = new();
    private readonly FlightScene _scene;
    private readonly CaptureController _capture;
    private readonly RenderContext _render = new();
    private readonly Stopwatch _frameTimer = new();
    private readonly MainThreadWork _mainThread = new();
    private int _uploadsThisFrame;

    private Mode _mode = Mode.Setup;
    private ModelRenderer _modelRenderer = null!;
    private FrameRenderer _frame = null!;
    private SkyLighting _skyLighting = null!;
    private CloudRenderer? _clouds;
    private CloudRendererSettings _cloudSettings = new();
    private readonly WingSim.Engine.Graphics.Atmosphere.AtmosphereRendererSettings _atmosphereSettings = new(); // march steps follow the cloud quality
    private DebugHud _hud = null!;
    private DateTime _utc;
    private Matrix _modelToRender;
    private Matrix _previousModelToRender; // last frame's, relative to last frame's camera (TAA motion vectors)
    private bool _hasPreviousModelToRender;
    private AirportLightingMode _airportLighting;
    private IAircraftCamera[] _cameras = [];
    private int _camera;
    private AircraftOrbitCamera _menuCamera = null!;
    private float _menuIdle;
    private double _lightsClock; // s, flash patterns of the exterior lights
    // s, the render's animation clock (RenderContext.Time): the sum of the frames' steps, so a capture run or a recorded
    // preview animates by its fixed step. MonoGame's TotalGameTime followed the wall clock: a recorded preview frame took
    // the 0.27–0.30 s of its PNG write, and the wet runway's rain rings moved by that much between frames (the whole-frame
    // flicker of core-p-realwx-sbrj went with the disk and the machine's load: 7 656 ppm alone, 9 381 after two scenes).
    private double _renderClock;
    private AircraftPose? _viewerPose; // --model: fixed pose, no physics

    private AircraftPose _pose;
    private MouseState _previousMouse;
    private bool _paused, _showHud = true;
    private double _fps, _frameMs;
    private readonly Stopwatch _updateTimer = new();
    private double _shakeTime;              // --orbit-shake: its clock (sim time) and the offset applied last frame
    private Vector2 _shakeOffset;
    private double _terrainPixelsPerCell = 6; // GraphicsPresets.TerrainPixelsPerCell of the current preset
    private CityDetail _cityDetail = CityDetail.High; // the preset's city detail, or --city
    private double _updateMs; // CPU time of Update (capture runs report it)
    private double _presentMs; // CPU time of the last presentation (EndDraw: submission, swapchain), for --check-compute

    public WingSimGame(CommandLineOptions options)
    {
        _options = options;
        _scene = new FlightScene(this);
        _capture = new CaptureController(this);
        if (!options.Automation)
        {
            _settingsPath = UserSettings.DefaultPath;
            _settings = UserSettings.Load(_settingsPath, Console.WriteLine);
        }
        var g = _settings.Graphics;
        bool explicitSize = options.Given("--size") || options.Automation;
        _graphics = new GraphicsDeviceManager(this)
        {
            PreferredBackBufferWidth = explicitSize || g.Width <= 0 ? options.Width : g.Width,
            PreferredBackBufferHeight = explicitSize || g.Height <= 0 ? options.Height : g.Height,
            SynchronizeWithVerticalRetrace = (options.Given("--vsync") ? options.VSync : g.VSync) && !options.Capture && options.UiScreenshot is null,
            GraphicsProfile = GraphicsProfile.HiDef,
            // The scene renders into an RGBA16F target with its own depth buffer; the back buffer only
            // receives the tonemapped, anti-aliased image and the UI (MSAA there would be wasted).
            PreferMultiSampling = false,
            PreferredDepthStencilFormat = DepthFormat.None,
        };
        Content.RootDirectory = "Content";
        IsMouseVisible = true;
        IsFixedTimeStep = false;
        Window.Title = "WingSim";
        Window.AllowUserResizing = true;
        Window.TextInput += (_, e) => _ui?.OnTextInput(e.Character);
    }

    private static string DataRoot => WingSim.Core.IO.DataPaths.Root;

    private static string AircraftRoot => Path.Combine(DataRoot, "aircraft");

    private static string CacheDirectory => WingSim.Core.IO.DataPaths.Cache;

    protected override void LoadContent()
    {
        // Rendering.
        // Captures always read an off-screen target: MonoGame's Vulkan GetBackBufferData submits the frame with the
        // swapchain semaphores Present then uses again.
        if (_options.ScreenshotPath is not null || _options.DumpFramesPath is not null || _options.UiScreenshot is not null)
            _offscreen = new RenderTarget2D(GraphicsDevice, _options.Width, _options.Height, false, SurfaceFormat.Color, DepthFormat.None);
        _modelRenderer = new ModelRenderer(GraphicsDevice, Content.Load<Effect>("Shaders/Model"));
        _frame = new FrameRenderer(GraphicsDevice, name => Content.Load<Effect>("Shaders/" + name));
        _frame.Lighting.ViewCascades = false; // flat airfield: the aircraft (focus cascade) is the only caster
        _frame.Lighting.Apply(_options.Lighting);
        _frame.CaptureLampLayer = _options.CheckLamps is not null; // the lamps' own energy, frame to frame
        if (_options.GpuTiming)
            _frame.Profiler = GpuProfiler.TryCreate(GraphicsDevice) ?? throw new InvalidOperationException("GPU timer queries are unavailable.");
        _skyLighting = new SkyLighting(GraphicsDevice);
        _hud = new DebugHud(GraphicsDevice, Content.Load<SpriteFont>("Fonts/Hud"));
        _airportLighting = _options.AirportLighting;
        CreateCloudRenderer();
        CreateWeatherRenderers();
        ApplyGraphicsSettings(initial: true);

        // Input.
        _bindings = InputBindings.Compile(_settings.Controls.Bindings, Console.WriteLine);
        _input = new InputFrame(_bindings);
        _inputHelp = InputHelp.Compose(_bindings);
        _units = new UnitSystem(_settings.Units);
        _showHud = _options.Automation ? !_options.NoHud : _settings.Interface.ShowDebugOverlay;

        // Catalogues: airports, aircraft, weather presets.
        _airports = OpenAirportCatalog();
        _aircraftList = AircraftCatalog.Scan(AircraftRoot);
        _weatherPresets = Environment.Weather.WeatherPresets.LoadAll(Path.Combine(DataRoot, "weather"), Console.WriteLine);

        InitialiseSetup();
        bool flyNow = _options.Fly || _options.Capture;
        // Automation flies at once: the load is profiled from the world build to the first frames (research 14 P1 §4).
        if (flyNow)
            LoadProfile.Current = StartLoadProfile($"{_setup.AircraftId}, --fly {_setup.Start}".ToLowerInvariant());
        BuildWorld(_setup.Airport, _setup.Runways);
        _menuCamera = new AircraftOrbitCamera(DefaultViewGeometry) { };
        _menuCamera.Orbit.Pitch = 0.10f;
        _menuCamera.Orbit.Yaw = 2.35f;

        CreateMenus();
        InitialiseAudio();

        if (flyNow)
        {
            // Automation: load synchronously and fly at once, exactly as the command line describes.
            var loaded = LoadAircraft(_setup.AircraftId, _options.ModelPath);
            ApplyWeatherToEntity(loaded.Entity);
            if (_options.ModelPath is null)
                PlaceForFlight(loaded.Entity, _setup);
            if (_options.Position is { } position)
                StartAtPosition(loaded.Entity, position);
            if (_options.ColdAndDark)
                loaded.Entity.SetColdAndDark();
            Install(loaded);
            UpdateAnchor();
            foreach (var (name, value) in _options.Sets)
                _aircraft!.Instance.Variables[name] = value;
            if (_options.AudioCapturePath is not null)
            {
                // The sound of a scripted flight, rendered on the simulation clock (research 14 E2): no window frames.
                CreateCameras(_options.Orbit is not null || _options.AudioSweep is not null ? "orbit" : _options.Camera);
                UpdatePose();
                RunAudioCapture();
                _exitAfterAudioCapture = true;
                return;
            }
            var timedSets = _options.TimedSets.OrderBy(s => s.Time).ToList();
            int nextTimedSet = 0;
            int steps = (int)(_options.SimSeconds / _session.Clock.Step);
            var trace = _options.TraceInterval > 0 ? new FlightTrace(_aircraft!) : null;
            int traceEvery = Math.Max(1, (int)Math.Round(_options.TraceInterval / _session.Clock.Step));
            // Scripted keys go through the player's input path at 60 frames per second of simulated time.
            bool scripted = _options.ScriptedKeys.Count > 0;
            var scriptFrame = scripted ? new InputFrame(_bindings) : null;
            int frameEvery = Math.Max(1, (int)Math.Round(1.0 / 60 / _session.Clock.Step));
            if (scripted)
            {
                _flightInput!.PitchMode = _options.KeyboardPitch ?? _settings.Controls.KeyboardPitch;
                _flightInput.AutoTrim = _settings.Controls.KeyboardAutoTrim;
            }
            for (int i = 0; i < steps; i++)
            {
                double time = i * _session.Clock.Step;
                while (nextTimedSet < timedSets.Count && timedSets[nextTimedSet].Time <= time + 1e-9)
                {
                    _aircraft!.Instance.Variables[timedSets[nextTimedSet].Name] = timedSets[nextTimedSet].Value;
                    nextTimedSet++;
                }
                if (scriptFrame is not null && i % frameEvery == 0)
                {
                    scriptFrame.Update(new KeyboardState(ScriptedKeysDown(time)), -1);
                    _flightInput!.Update(scriptFrame, frameEvery * _session.Clock.Step);
                }
                if (trace is not null && i % traceEvery == 0)
                {
                    Console.WriteLine(trace.Line(time));
                    if (_weather is not null)
                        Console.WriteLine(trace.Weather(_aircraft!.Time, _aircraft.FlightModel.Weather.Snapshot));
                    if (trace.HasAvionics)
                        Console.WriteLine(trace.Avionics(time));
                    if (scripted)
                    {
                        Console.WriteLine(trace.Pitch(time));
                    }
                    else
                    {
                        Console.WriteLine(trace.Breakdown());
                        Console.WriteLine(trace.Gear());
                    }
                }
                _session.StepOnce();
            }
            LoadCompanions();
            if (_options.ModelPath is null)
                _lightsClock = _options.LightsClock ?? 0.5; // start between flashes: the exposure snaps to the first frame
            else
                _viewerPose = ViewerPose();
            CreateCameras(_options.Orbit is not null || _viewerPose is not null ? "orbit" : _options.Camera);
            _capture.Settling = _options.Capture && _gameWorld.IsReal;
            if (_options.Scene == "colorchecker")
                CreateColorChecker();
            _mode = Mode.Flying;
            _menus.Show(MenuScreen.None);
            LoadProfile.Current = null;
        }
        else
        {
            _mode = Mode.Setup;
            _menus.Show(MenuScreen.Setup);
            StartPreview();
            if (_options.UiScreenshot is { } screen)
                PrepareUiScreenshot(screen);
        }
        UpdatePose();
    }

    /// <summary>The <c>--keys</c> keys held at simulated time <paramref name="time"/> (automation only).</summary>
    private Keys[] ScriptedKeysDown(double time)
    {
        var down = new List<Keys>();
        foreach (var (start, key, duration) in _options.ScriptedKeys)
        {
            if (time >= start && time < start + duration)
                down.Add(key);
        }
        return [.. down];
    }

    protected override void UnloadContent()
    {
        SaveSettings();
        _audio?.Dispose();
        _loaded?.Dispose();
        DisposeCompanions();
        _previewTask = null;
        _worldTask = null;
        DisposeWorld();
        _pavement?.Dispose();
        _airportServices?.Dispose();
        _hud.Dispose();
        _skyLighting.Dispose();
        _frame.Dispose();
        _modelRenderer.Dispose();
        _clouds?.Dispose();
        DisposeWeather();
        _colorChecker?.Dispose();
        _offscreen?.Dispose();
        _frame.Profiler?.Dispose();
        DisposeComputeCheck();
        DisposeMenus();
        DisposeGlobe();
    }

    /// <summary><c>--audio-capture</c> ran in LoadContent: the first update quits.</summary>
    private bool _exitAfterAudioCapture;

    protected override void Update(GameTime gameTime)
    {
        if (_exitAfterAudioCapture)
        {
            Exit();
            return;
        }
        _updateTimer.Restart();
        double dt = _capture.FrameStep(gameTime);
        var keyboard = GlitchInputFrozen ? default : Keyboard.GetState();
        _input.Update(keyboard, _options.Automation ? -1 : _settings.Controls.Joystick);

        // The frame's GPU work point, before anything is drawn: background-load uploads and disposals, installs
        // and world builds, thumbnail loads and read-backs. The device cache is reset at the end of Update so the
        // draw passes rebind what they use (these steps change render targets and bindings behind the passes' backs).
        _uploadsThisFrame = _mainThread.Process(_mode == Mode.Loading ? 12 : 6);
        UpdateGlitchCheck();
        UpdateAudioDeviceCheck();
        ProcessMenuCommands();
        PollBackgroundWork();
        PollWorldTask();
        ProcessThumbnailReadback();

        switch (_mode)
        {
            case Mode.Flying when !_options.Capture:
                UpdateFlightKeys(keyboard, dt);
                UpdateMouseCamera();
                break;
            case Mode.Setup:
                if (!GlobeShown)
                    UpdateMenuCamera((float)dt); // the globe takes the mouse itself (LocationGlobe)
                break;
        }

        bool running = _mode == Mode.Flying && !_paused;
        if (running)
            _utc = _utc.AddSeconds(dt);
        UpdateTimeTransition(dt);
        UpdateWeatherTransition(dt);
        SettleExposureAfterMenuEdit();
        KeepTakeoffPlanCurrent();

        if (_mode != Mode.Loading)
        {
            // Airports (W3): stream around the aircraft (or the previewed start) and upload finished GPU data. The runway
            // condition reaches the tyres through the ground provider (GroundSample), not from here.
            var focus = _aircraft?.State.PositionEcef ?? Wgs84.GeodeticToEcef(_gameWorld.AirportReference);
            _gameWorld.Airports.Update(focus);
        }
        if (_mode != Mode.Loading && _aircraft is not null)
        {
            // Fixed 240 Hz steps; the session holds still while paused, for a fixed viewer pose or streaming terrain,
            // and after a crash (R resets with a repaired aircraft).
            _session.Advance(dt, running, hold: _viewerPose is not null || _capture.Settling);
            _aircraft.Frame(_mode == Mode.Flying ? dt : 0);
            UpdateAnchor();
            UpdatePose();
            UpdateTrails(dt);
            _animator?.Apply(running ? dt : 0);
            _instance!.UpdateTransforms();
        }
        else if (_mode != Mode.Loading)
        {
            UpdatePose();
        }
        if (_mode != Mode.Loading)
        {
            var camera = ActiveCamera;
            if (camera is CockpitCamera cockpit)
                cockpit.Buffet = CockpitBuffet();
            if (_options.OrbitRate is { } orbitRate && camera is AircraftOrbitCamera orbiting)
                orbiting.Orbit.Yaw += MathHelper.ToRadians(orbitRate) * (float)dt;
            if (_options.OrbitShake is { } shake && camera is AircraftOrbitCamera shaken)
            {
                _shakeTime += dt;
                double amplitude = MathHelper.ToRadians(shake) / 1.6;
                var offset = new Vector2(
                    (float)(amplitude * (Math.Sin(2 * Math.PI * 7.3 * _shakeTime) + 0.6 * Math.Sin(2 * Math.PI * 11.9 * _shakeTime + 1.0))),
                    (float)(amplitude * (Math.Sin(2 * Math.PI * 6.1 * _shakeTime + 2.0) + 0.6 * Math.Sin(2 * Math.PI * 12.7 * _shakeTime))));
                shaken.Orbit.Yaw += offset.X - _shakeOffset.X;
                shaken.Orbit.Pitch += offset.Y - _shakeOffset.Y;
                _shakeOffset = offset;
            }
            camera.Update(_pose, dt);
            if (_mode == Mode.Setup)
                FrameMenuCamera();
            UpdateAudio(running && !_capture.Settling ? dt : 0);
        }
        ResetDeviceBindings(); // after every GPU-touching step of the update (uploads, installs, cloud maps)
        base.Update(gameTime);
        _updateMs = _updateTimer.Elapsed.TotalMilliseconds;
    }

    /// <summary>Simulator hot keys and the flight controls, through the user's bindings.</summary>
    private void UpdateFlightKeys(KeyboardState keyboard, double dt)
    {
        var f = _input;
        if (f.Pressed(InputAction.Menu))
        {
            OpenPauseMenu();
            f.Suppress();
            return;
        }
        if (_aircraft is null)
            return;
        _flightInput!.PitchMode = _settings.Controls.KeyboardPitch;
        _flightInput.AutoTrim = _settings.Controls.KeyboardAutoTrim;
        _flightInput.Update(f, _paused ? 0 : dt);
        if (f.Pressed(InputAction.Pause)) _paused = !_paused;
        if (f.Pressed(InputAction.DebugOverlay)) _showHud = !_showHud;
        if (f.Pressed(InputAction.NextCamera))
        {
            _camera = (_camera + 1) % _cameras.Length;
            _frame.InvalidateHistory(); // camera cut: nothing to reproject
        }
        if (f.Pressed(InputAction.ResetRunway) || f.Pressed(InputAction.ResetApproach))
        {
            var reset = f.Pressed(InputAction.ResetApproach) ? StartKind.Approach : StartKind.Runway;
            var start = _setup.Start;
            _setup.Start = reset;
            PlaceForFlight(_aircraft, _setup);
            _setup.Start = start;
            _frame.InvalidateHistory();
        }
        if (f.Pressed(InputAction.TimeForward)) _utc = _utc.AddMinutes(30);
        if (f.Pressed(InputAction.TimeBack)) _utc = _utc.AddMinutes(-30);
        if (f.Pressed(InputAction.Screenshot)) _capture.SaveScreenshot(Path.Combine("screenshots", $"wingsim-{DateTime.Now:yyyyMMdd-HHmmss}.png"));
        if (f.Pressed(InputAction.AirportLights)) _airportLighting = (AirportLightingMode)(((int)_airportLighting + 1) % 3);
        if (f.Pressed(InputAction.CycleAntiAliasing)) _frame.Settings.AntiAliasing = AntiAliasingModes.Next(_frame.Settings.AntiAliasing);
        if (f.Pressed(InputAction.ToggleVSync))
        {
            _graphics.SynchronizeWithVerticalRetrace = !_graphics.SynchronizeWithVerticalRetrace;
            _graphics.ApplyChanges();
        }
        if (f.Pressed(InputAction.ExposureDebug)) _frame.Settings.DebugEv = !_frame.Settings.DebugEv;
        if (f.Pressed(InputAction.CycleTonemapper))
            _frame.Settings.Tonemapper = (Tonemapper)(((int)_frame.Settings.Tonemapper + 1) % TonemapperCount);
        _ = keyboard;
    }

    private static readonly int TonemapperCount = Enum.GetValues<Tonemapper>().Length;

    /// <summary>Forgets the device's cached buffer, texture and target bindings (see Update).</summary>
    private void ResetDeviceBindings()
    {
        var device = GraphicsDevice;
        device.SetRenderTarget(null);
        device.SetVertexBuffer(null);
        device.Indices = null;
        for (int i = 0; i < 16; i++)
        {
            device.Textures[i] = null;
            device.SamplerStates[i] = SamplerState.LinearClamp;
        }
    }

    /// <summary>
    /// <c>--ui-screenshot</c> runs whose window was clamped by the window manager (a 2560×1440 capture on a
    /// 1080p desktop) draw into an off-screen target of exactly <c>--size</c>; otherwise they use the back buffer,
    /// like a normal session.
    /// </summary>
    private RenderTarget2D? _offscreen;

    private int OutputWidth => _offscreen?.Width ?? GraphicsDevice.PresentationParameters.BackBufferWidth;

    private int OutputHeight => _offscreen?.Height ?? GraphicsDevice.PresentationParameters.BackBufferHeight;

    /// <summary><c>--scene colorchecker</c> (colour science): the chart 420 m down the runway, sun at 60°.</summary>
    private void CreateColorChecker()
    {
        _utc = ColorCheckerScene.MorningUtcForElevation(_options.Date ?? DateTime.UtcNow.Date, _gameWorld.AirportReference.Latitude, _gameWorld.AirportReference.Longitude);
        _colorChecker = new ColorCheckerScene(GraphicsDevice);
        // Ground height from the physics ground provider: valid for the flat airfield and the globe alike.
        var chartEcef = Wgs84.GeodeticToEcef(_gameWorld.Airports.TakeoffPosition(AirportSession.LinedUpCg + 300)); // 300 m ahead of the lined-up aircraft
        var chart = _space.ToRender(chartEcef);
        double aboveGround = _gameWorld.Ground.Query(chartEcef).HeightAboveGround;
        _colorChecker.Centre = new Vec3d(chart.X, chart.Y - aboveGround, chart.Z);
    }

    private IAircraftCamera ActiveCamera => _mode == Mode.Setup || _cameras.Length == 0 ? _menuCamera : _cameras[_camera];

    /// <summary>
    /// <c>--model</c>: the glb stands level on the runway heading, its bounding-box centre as the pivot
    /// (the orbit camera's target) and its lowest point on the ground.
    /// </summary>
    private AircraftPose ViewerPose()
    {
        var b = _model!.Bounds;
        var centre = (b.Min + b.Max) * 0.5f;
        var centreBody = Vector3.Transform(centre, Frames.ModelToBody);
        var (ground, heading) = PreviewPosition();
        var position = ground with { Height = ground.Height + centre.Y - b.Min.Y };
        var state = WingSim.Physics.RigidBody.RigidBodyState.FromGeodetic(position, 0, 0, heading, Vec3d.Zero);
        return new AircraftPose(_space.ToRender(state.PositionEcef), _space.BodyToRender(state.BodyToEcef), new Vec3d(centreBody.X, centreBody.Y, centreBody.Z));
    }

    private void UpdatePose()
    {
        if (_viewerPose is { } viewer)
        {
            _pose = viewer;
            return;
        }
        if (_aircraft is null)
        {
            // No aircraft yet (preview loading): look at the start position.
            var p = PreviewPosition();
            var state = WingSim.Physics.RigidBody.RigidBodyState.FromGeodetic(p.Position with { Height = p.Position.Height + 4 }, 0, 0, p.Heading, Vec3d.Zero);
            _pose = new AircraftPose(_space.ToRender(state.PositionEcef), _space.BodyToRender(state.BodyToEcef), Vec3d.Zero);
            return;
        }
        // Interpolate between the last two physics states for smooth motion at any frame rate.
        double a = _session.Alpha;
        var prev = _aircraft.PreviousState;
        var cur = _aircraft.State;
        var position = Vec3d.Lerp(prev.PositionEcef, cur.PositionEcef, a);
        var attitude = Quatd.Slerp(prev.BodyToEcef, cur.BodyToEcef, a);
        _pose = new AircraftPose(_space.ToRender(position), _space.BodyToRender(attitude), _aircraft.FlightModel.Mass.Cg);
    }

    private void UpdateMouseCamera()
    {
        var mouse = GlitchInputFrozen ? _previousMouse : Mouse.GetState();
        if (IsActive && (mouse.LeftButton == ButtonState.Pressed || mouse.RightButton == ButtonState.Pressed))
            _cameras[_camera].Look((mouse.X - _previousMouse.X) * 0.005f, (mouse.Y - _previousMouse.Y) * 0.005f);
        int wheel = mouse.ScrollWheelValue - _previousMouse.ScrollWheelValue;
        if (wheel != 0)
            _cameras[_camera].Zoom(MathF.Pow(0.9f, wheel / 120f));
        _previousMouse = mouse;
    }

    /// <summary>Flight setup: a slow cinematic orbit; drag on the scene (not on a panel) turns it, the wheel zooms.</summary>
    private void UpdateMenuCamera(float dt)
    {
        var mouse = GlitchInputFrozen ? _previousMouse : Mouse.GetState();
        bool overUi = _ui is not null && _ui.MouseCaptured;
        bool dragging = IsActive && !overUi && (mouse.LeftButton == ButtonState.Pressed || mouse.RightButton == ButtonState.Pressed)
                        && (_previousMouse.LeftButton == ButtonState.Pressed || _previousMouse.RightButton == ButtonState.Pressed);
        if (dragging)
        {
            _menuCamera.Look((mouse.X - _previousMouse.X) * 0.005f, (mouse.Y - _previousMouse.Y) * 0.005f);
            _menuCamera.Orbit.Pitch = Math.Clamp(_menuCamera.Orbit.Pitch, 0.02f, 0.9f);
            _menuIdle = 0;
        }
        int wheel = mouse.ScrollWheelValue - _previousMouse.ScrollWheelValue;
        if (wheel != 0 && !overUi)
        {
            _menuCamera.Zoom(MathF.Pow(0.9f, wheel / 120f));
            _menuIdle = 0;
        }
        _previousMouse = mouse;
        _menuIdle += dt;
        if (_menuIdle > 2.5f && _options.UiScreenshot is null)
            _menuCamera.Look(0.035f * dt * Math.Min(1, (_menuIdle - 2.5f) * 0.5f), 0);
    }

    /// <summary>Shifts the orbit centre to the camera's left so the aircraft sits in the open right part of the screen.</summary>
    private void FrameMenuCamera()
    {
        float yaw = _menuCamera.Orbit.Yaw;
        var right = new Vec3d(MathF.Cos(yaw), 0, MathF.Sin(yaw));
        _menuCamera.TargetOffset = right * (-0.30 * _menuCamera.Orbit.Distance) + new Vec3d(0, -0.02 * _menuCamera.Orbit.Distance, 0);
        _menuCamera.Update(_pose, 0);
    }

    protected override void Draw(GameTime gameTime)
    {
        _frameTimer.Restart();
        float dt = (float)_capture.FrameStep(gameTime);
        _renderClock += dt;
        // Capture runs: the first counted frame starts every temporal sequence afresh (see RestartTemporalSequences),
        // so identical runs render identical frames however many frames the terrain took to stream in. (Every
        // candidate restarts: the terrain can go back to streaming after this frame's tile requests, and then the
        // next one is the first counted frame.)
        if (_options.Capture && _capture.Frames == 0 && !_capture.TerrainSettling())
            _frame.RestartTemporalSequences();
        bool menuVisible = _menus.Visible;
        bool globe = GlobeShown;
        if (_globeWasShown && !globe)
            _frame.InvalidateHistory(); // back to the 3D view: the temporal history is of a scene not drawn meanwhile
        _globeWasShown = globe;

        if (globe)
        {
            // The flight setup's globe replaces the 3D preview (WingSimGame.Globe.cs); the profiler times it and the menus.
            _frame.Profiler?.BeginFrame();
            _frame.Profiler?.Begin(Engine.Graphics.GpuSection.Frame);
            DrawGlobe(dt);
        }
        else if (_mode != Mode.Loading)
        {
            var cam = ActiveCamera;
            float fovScale = cam is CockpitCamera cockpit ? cockpit.FieldOfViewScale : 1f;
            double cameraHeight = _aircraft is not null ? Wgs84.EcefToGeodetic(_aircraft.State.PositionEcef).Height : _gameWorld.FieldElevation;
            _render.SetProjection(MathHelper.ToRadians(_options.FieldOfViewDeg) * fovScale, OutputWidth / (float)OutputHeight, 0.1f, _gameWorld.FarPlane(cameraHeight));
            cam.Apply(_render);
            _colorChecker?.ApplyCamera(_render);
            _render.Time = (float)_renderClock;
            // --still-lights holds every flash clock where the run started (stability checks of a still scene).
            if (!_options.StillLights)
                _render.FlashClock = _render.Time;
            var geoidAt = _aircraft?.State.Geodetic ?? _gameWorld.AirportReference; // N changes by < 1 m per km
            _skyLighting.GeoidUndulation = _gameWorld.GeoidUndulation(geoidAt.Latitude, geoidAt.Longitude);
            _skyLighting.Update(_render, _utc, _space);
            ApplyWeatherVisuals();
            if (_colorChecker is not null)
                _frame.Settings.FixedEv100 = ColorCheckerScene.IncidentEv(_render);

            if (_aircraft is not null || _viewerPose is not null)
            {
                // Aircraft: model (glTF) → body (datum) → about the CG → render orientation → camera-relative.
                var cg = _pose.CgDatum;
                _modelToRender = Frames.ModelToBody
                                 * Matrix.CreateTranslation(new Vector3((float)-cg.X, (float)-cg.Y, (float)-cg.Z))
                                 * _pose.BodyToRender
                                 * Matrix.CreateTranslation(_render.Relative(_pose.CgRender));
                if (!_hasPreviousModelToRender)
                    _previousModelToRender = _modelToRender;
                UpdateCompanionTransforms();
                // Parts drawn only near the camera (the flight deck, research 14 E1 §3.1): the camera is at the render origin.
                _instance?.UpdatePartVisibility(Vector3.Transform(Vector3.Zero, Matrix.Invert(_modelToRender)));
                // Once per aircraft: what its flight deck sees of the outdoors through the windows (CabinVisibility).
                if (_cabinPending && _instance is not null)
                {
                    var eye = ViewGeometry.CockpitEye;
                    _instance.Cabin = Engine.Graphics.Models.CabinVisibility.Render(GraphicsDevice, _modelRenderer, _instance, Engine.Graphics.Frames.BodyToModel(eye.X, eye.Y, eye.Z));
                    _cabinPending = false;
                    Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"Cabin: {_instance.Cabin.Mean * 100:0.0} % of the directions from the eye leave through the windows"));
                }
            }
            if (_cockpitLamps is not null)
            {
                _cockpitLamps.Update(test: _options.LampTest);
                _modelRenderer.SetLamps(_cockpitLamps.Values);
            }

            // Lens ghosts belong to cameras, not to the pilot's eye.
            _frame.Settings.LensGhosts = cam is not CockpitCamera;
            // The aircraft's own lamps' shadow maps only seen from outside: from the flight deck their beams are ahead and
            // below, and what they would light inside is already left out (interior parts take only shadowed lights).
            _frame.Lighting.LampShadows = _lampShadows && cam is not CockpitCamera;

            // Exterior lights (sprites + surface lighting) for this frame's pose.
            _frame.Lights.Clear();
            if (!_options.StillLights)
                _lightsClock += dt;
            double lightsWindow = dt;
            if (_options is { Capture: true, LightsClock: { } shotClock })
            {
                // Screenshot of a given flash instant: the last frame lands exactly on --lights-clock; earlier
                // frames (the exposure snap among them) step back 0.35 s at a time, between flashes.
                _lightsClock = shotClock - (_options.ScreenshotFrames - 1 - _capture.Frames) * 0.35;
                lightsWindow = 1.0 / 60;
            }
            if (_exteriorLights is not null)
            {
                _exteriorLights.GroundHeight = _scene.GetLightingFocus(_render)?.GroundHeight; // the lamps' pools light the airframe back
                _exteriorLights.Update(_render, _frame.Lights, _modelToRender, _lightsClock, lightsWindow);
            }
            // Apron floodlights light the aircraft, buildings and grass too (W3), whenever the aerodrome lighting is on.
            bool floodlit = AirportLightingControl.Brightness(_airportLighting, _skyLighting.SunElevation) > 0;
            _scenery?.AddFloodlights(_render, _frame.Lights, floodlit);
            if (_scenery is not null)
            {
                // The aeronautical lights on the aircraft: the near ones as local lights, the rest as the IBL's night layer.
                _scenery.LightBrightness = (float)AirportLightingControl.Brightness(_airportLighting, _skyLighting.SunElevation);
                if (_frame.Lighting.NearAirportLights && _scene.GetLightingFocus(_render) is { } nearFocus)
                    _scenery.AddNearLights(_render, _frame.Lights, nearFocus.Center);
            }
            _frame.EnvironmentLights = _scenery;
            _frame.ResolvedLights = _scenery; // the airport lights are drawn after the resolve
            ApplyLampWhite(floodlit && _scenery is not null ? _scenery.FloodlitIlluminanceBelowCamera(_render) : 0);
            if (_clouds is not null)
            {
                // In flight the clouds sit where the weather's integrated drift puts them at the simulation time, the same
                // field the aircraft flies through (frozen while paused); behind the menus they drift on their own.
                if (_mode == Mode.Flying)
                    _clouds.Time = _session.Clock.Time;
                else if (_mode == Mode.Setup)
                    _clouds.Time += dt;
            }
            var output = menuVisible ? _backdrop.SceneTarget(OutputWidth, OutputHeight) : _offscreen;
            if (_gameWorld.City is { } city) // 3D city: streaming and LOD selection before the shadow casters need it
            {
                city.Detail = _cityDetail;
                city.LocalHour = (_utc + FlightSetup.UtcOffsetAt(_setup.Airport, _utc)).TimeOfDay.TotalHours;
                city.SunElevation = _skyLighting.SunElevation;
                city.ShadowDistance = _frame.Lighting.ShadowDistance;
                city.GroundLuminance = _gameWorld.NightLights is { } groundLights
                    ? groundLights.MeanWithin(3_000) * WingSim.World.Terrain.Layers.NightLightField.LightsOn(_skyLighting.SunElevation * MathUtil.RadToDeg)
                    : 0;
                city.Profiler = _frame.Profiler;
                city.Prepare(_render);
            }
            // View shadow cascades only while buildings can cast into them (their clears and draws cost GPU time).
            _frame.Lighting.ViewCascades = _gameWorld.City?.CastsShadows ?? false;
            UpdateSkyglow(_render);
            _frame.Render(_render, _scene, dt, output);
            if (menuVisible)
                _backdrop.Process(_offscreen);
            // This frame's pose becomes "previous" for the next frame's motion vectors.
            _previousModelToRender = _modelToRender;
            _hasPreviousModelToRender = true;
            _instance?.CapturePreviousPose();
            CaptureThumbnailIfDue();
        }
        else
        {
            GraphicsDevice.SetRenderTarget(_offscreen);
            GraphicsDevice.Clear(Color.Black);
        }

        _frameMs = _frameTimer.Elapsed.TotalMilliseconds;
        if (dt > 0)
            _fps = _fps * 0.95 + 0.05 / dt;
        if (_showHud && _mode == Mode.Flying && _aircraft is not null)
            DrawHud();
        if (globe)
            _frame.Profiler?.Begin(Engine.Graphics.GpuSection.Menus);
        DrawMenus(dt);
        if (globe)
        {
            _frame.Profiler?.End(Engine.Graphics.GpuSection.Menus);
            _frame.Profiler?.End(Engine.Graphics.GpuSection.Frame);
        }
        if (_offscreen is not null)
            GraphicsDevice.SetRenderTarget(null); // Present needs the back buffer bound; the capture reads the target

        base.Draw(gameTime);
        ProfileFrame(_frameTimer.Elapsed);
        UpdateComputeCheck();

        // No frames while the terrain streams in: saving a PNG per frame slowed the loop to ~1 fps, which starved
        // the per-frame mesh uploads, so dump runs never got past the coarsest tiles (and recorded no real scene).
        if (_options.DumpFramesPath is { } dumpDir && _options.UiScreenshot is null && !_capture.TerrainSettling())
            _capture.SaveScreenshot(Path.Combine(dumpDir, string.Create(CultureInfo.InvariantCulture, $"frame_{_capture.Frames:000}.png")));
        if (_options.UiScreenshot is not null)
            UpdateUiScreenshot();
        else
            _capture.Update();
    }

    /// <summary>Presents the frame (submission, swapchain), timed for <c>--check-compute</c>.</summary>
    protected override void EndDraw()
    {
        long start = System.Diagnostics.Stopwatch.GetTimestamp();
        base.EndDraw();
        _presentMs = System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds;
    }

    private static readonly (double X, double Y) FloodlightWhite = WingSim.Environment.Celestial.Colorimetry.Chromaticity(
        WingSim.Environment.Celestial.Colorimetry.BlackbodyColor(4000));

    /// <summary>
    /// Floodlit apron (W3): the scene illuminant mixes the floodlights' ≈ 4 000 K white into the natural light by
    /// illuminance (CIE XYZ sums), and once the lamps light the surroundings to photopic levels (≥ 3 lux) the
    /// adaptive white balance adapts to them almost fully, so the concrete reads grey, not sand-brown.
    /// </summary>
    private void ApplyLampWhite(double lampLux)
    {
        if (lampLux <= 0)
        {
            _render.LampAdaptation = 0;
            return;
        }
        double natural = Math.Max(_render.DirectHorizontalIlluminance + _render.DiffuseHorizontalIlluminance, 0);
        var (x1, y1) = _render.SceneIlluminant;
        var (x2, y2) = FloodlightWhite;
        // XYZ of each light per unit luminance: (x/y, 1, (1 − x − y)/y).
        double bx = natural * x1 / y1 + lampLux * x2 / y2, by = natural + lampLux, bz = natural * (1 - x1 - y1) / y1 + lampLux * (1 - x2 - y2) / y2;
        double sum = bx + by + bz;
        _render.SceneIlluminant = (bx / sum, by / sum);
        double share = lampLux / (lampLux + natural);
        _render.LampAdaptation = (float)(share * Math.Clamp(Math.Log10(lampLux / 0.3) / 1.0, 0, 1)); // 0 at 0.3 lux, full from 3 lux
    }

    private void DrawHud()
    {
        var t = _hud.Text;
        t.Append(CultureInfo.InvariantCulture,
            $"WingSim - {_aircraft!.Package.Manifest.Name}   {_fps:0} fps{(_graphics.SynchronizeWithVerticalRetrace ? " (VSync cap)" : "")}  cpu {_frameMs:0.0} ms");
        AppendGpuTiming(t);
        t.Append(CultureInfo.InvariantCulture, $"  sim {_session.Clock.Time:0.0} s  cam {_cameras[_camera].Name}{(_paused ? "  [PAUSED]" : "")}\n");
        var local = _utc + FlightSetup.UtcOffsetAt(_setup.Airport, _utc);
        t.Append(CultureInfo.InvariantCulture, $"{_setup.Airport.Ident} local {local:HH:mm}   sun {_skyLighting.SunElevation * MathUtil.RadToDeg:0.0}°   moon {_skyLighting.Moon.IlluminatedFraction * 100:0}%   EV100 {_render.EstimatedEv100:0.0}   ");
        var post = _frame.Settings;
        t.Append(CultureInfo.InvariantCulture, $"AA {AntiAliasingModes.Label(post.AntiAliasing)}");
        if (post.RenderScale != 1f)
            t.Append(CultureInfo.InvariantCulture, $" x{post.RenderScale:0.##}");
        if (post.RenderScale < 1f)
            t.Append(CultureInfo.InvariantCulture, $" {Upscalers.Label(Upscalers.Effective(post.Upscaler, post.AntiAliasing))}");
        t.Append(CultureInfo.InvariantCulture, $"  {_frame.Settings.Tonemapper}  VSync {(_graphics.SynchronizeWithVerticalRetrace ? "on" : "off")}  airport lights {_airportLighting}\n");
        if (_gameWorld.Globe is { } globe && _gameWorld.Terrain is { } terrain) // W1: terrain streaming
            t.Append(CultureInfo.InvariantCulture,
                $"Terrain: finest L{globe.FinestLevelDrawn}, {globe.DrawnTiles} tiles / {globe.DrawCalls} draws, {globe.Meshes.ResidentCount} meshes, {terrain.Count} tiles ({terrain.Bytes >> 20} MB), {terrain.PendingCount + globe.Meshes.QueuedJobs} loading\n");
        t.Append("Airport ").Append(_gameWorld.Airports.Status(_aircraft.State.PositionEcef)).Append('\n'); // W3
        t.Append(_inputHelp).Append("\n\n");
        _flightHud!.Compose(t);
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

    /// <summary>Buffet felt in the cockpit: the strongest of the wing's separated-flow buffet and the speedbrake wake.</summary>
    private float CockpitBuffet()
    {
        if (_aircraft is null || _mode != Mode.Flying)
            return 0;
        var bus = _aircraft.Instance.Variables;
        double b = 0;
        if (bus.TryResolve("aero.wing.buffet", out var wing)) b = Math.Max(b, bus[wing]);
        if (bus.TryResolve("aero.speedbrake.buffet", out var sb)) b = Math.Max(b, bus[sb]);
        return (float)Math.Clamp(b, 0, 1);
    }
}
