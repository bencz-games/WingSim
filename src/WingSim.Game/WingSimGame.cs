using System.Diagnostics;
using System.Globalization;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;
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
/// through <see cref="FrameRenderer"/>; this class supplies the world as an <see cref="IFrameScene"/> and is the
/// <see cref="ISimulatorShell"/> the menus talk to.
/// </summary>
public sealed partial class WingSimGame : Microsoft.Xna.Framework.Game, IFrameScene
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
    private readonly FixedStepClock _clock = new();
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
    private AircraftPose? _viewerPose; // --model: fixed pose, no physics

    private AircraftPose _pose;
    private MouseState _previousMouse;
    private bool _paused, _showHud = true;
    private int _frames;
    private double _fps, _frameMs;
    private readonly Stopwatch _updateTimer = new();
    private TemporalStability? _stability; // --dump-frames: frame-to-frame change of the output
    private double _shakeTime;              // --orbit-shake: its clock (sim time) and the offset applied last frame
    private Vector2 _shakeOffset;
    private GhostTrailCheck? _ghosts;      // --check-ghosts: TAA trails over the sky
    private double _terrainPixelsPerCell = 6; // GraphicsPresets.TerrainPixelsPerCell of the current preset
    private CityDetail _cityDetail = CityDetail.High; // the preset's city detail, or --city
    private double _updateMs, _benchUpdateMs, _benchDrawMs; // capture runs: CPU time of Update and of the frame render
    private readonly Stopwatch _benchTimer = new();
    private int _benchFrames;

    public WingSimGame(CommandLineOptions options)
    {
        _options = options;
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
        var bb = GraphicsDevice.PresentationParameters;
        if (_options.UiScreenshot is not null && (bb.BackBufferWidth != _options.Width || bb.BackBufferHeight != _options.Height))
            _offscreen = new RenderTarget2D(GraphicsDevice, _options.Width, _options.Height, false, SurfaceFormat.Color, DepthFormat.None);
        _modelRenderer = new ModelRenderer(GraphicsDevice, Content.Load<Effect>("Shaders/Model"));
        _frame = new FrameRenderer(GraphicsDevice, name => Content.Load<Effect>("Shaders/" + name));
        _frame.Lighting.ViewCascades = false; // flat airfield: the aircraft (focus cascade) is the only caster
        _frame.Lighting.Apply(_options.Lighting);
        if (_options.GpuTiming)
            _frame.Profiler = GpuProfiler.TryCreate() ?? throw new InvalidOperationException("GPU timer queries are unavailable.");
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
        BuildWorld(_setup.Airport, _setup.Runways);
        _menuCamera = new AircraftOrbitCamera(DefaultViewGeometry) { };
        _menuCamera.Orbit.Pitch = 0.10f;
        _menuCamera.Orbit.Yaw = 2.35f;

        CreateMenus();

        bool flyNow = _options.Fly || _options.Capture;
        if (flyNow)
        {
            // Automation: load synchronously and fly at once, exactly as the command line describes.
            var loaded = LoadAircraft(_options.Aircraft, _options.ModelPath);
            ApplyWeatherToEntity(loaded.Entity);
            if (_options.ModelPath is null)
                PlaceForFlight(loaded.Entity, _setup);
            if (_options.Position is { } position)
                StartAtPosition(loaded.Entity, position);
            Install(loaded);
            UpdateAnchor();
            foreach (var (name, value) in _options.Sets)
                _aircraft!.Instance.Variables[name] = value;
            int steps = (int)(_options.SimSeconds / _clock.Step);
            var trace = _options.TraceInterval > 0 ? new FlightTrace(_aircraft!) : null;
            int traceEvery = Math.Max(1, (int)Math.Round(_options.TraceInterval / _clock.Step));
            // Scripted keys go through the player's input path at 60 frames per second of simulated time.
            bool scripted = _options.ScriptedKeys.Count > 0;
            var scriptFrame = scripted ? new InputFrame(_bindings) : null;
            int frameEvery = Math.Max(1, (int)Math.Round(1.0 / 60 / _clock.Step));
            if (scripted)
            {
                _flightInput!.PitchMode = _options.KeyboardPitch ?? _settings.Controls.KeyboardPitch;
                _flightInput.AutoTrim = _settings.Controls.KeyboardAutoTrim;
            }
            for (int i = 0; i < steps; i++)
            {
                double time = i * _clock.Step;
                if (scriptFrame is not null && i % frameEvery == 0)
                {
                    scriptFrame.Update(new KeyboardState(ScriptedKeysDown(time)), -1);
                    _flightInput!.Update(scriptFrame, frameEvery * _clock.Step);
                }
                if (trace is not null && i % traceEvery == 0)
                {
                    Console.WriteLine(trace.Line(time));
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
                _aircraft!.Step(_clock.Step);
            }
            LoadCompanions();
            if (_options.ModelPath is null)
                _lightsClock = _options.LightsClock ?? 0.5; // start between flashes: the exposure snaps to the first frame
            else
                _viewerPose = ViewerPose();
            CreateCameras(_options.Orbit is not null || _viewerPose is not null ? "orbit" : _options.Camera);
            _terrainSettling = _options.Capture && _gameWorld.IsReal;
            if (_options.Scene == "colorchecker")
                CreateColorChecker();
            _mode = Mode.Flying;
            _menus.Show(MenuScreen.None);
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
        DisposeMenus();
        _thumbAtlas?.Dispose();
    }

    protected override void Update(GameTime gameTime)
    {
        _updateTimer.Restart();
        double dt = FrameStep(gameTime);
        var keyboard = Keyboard.GetState();
        _input.Update(keyboard, _options.Automation ? -1 : _settings.Controls.Joystick);

        // The frame's GPU work point, before anything is drawn: background-load uploads and disposals, installs
        // and world builds, thumbnail loads and read-backs. The device cache is reset at the end of Update so the
        // draw passes rebind what they use (these steps bind GL objects behind MonoGame's state tracking).
        _uploadsThisFrame = _mainThread.Process(_mode == Mode.Loading ? 12 : 6);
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
                UpdateMenuCamera((float)dt);
                break;
        }

        bool running = _mode == Mode.Flying && !_paused;
        if (running)
            _utc = _utc.AddSeconds(dt);
        UpdateTimeTransition(dt);
        UpdateWeatherTransition(dt);

        if (_mode != Mode.Loading)
        {
            // Airports (W3): stream around the aircraft (or the previewed start), upload finished GPU data,
            // report the runway condition under the gear.
            var focus = _aircraft?.State.PositionEcef ?? Wgs84.GeodeticToEcef(_gameWorld.AirportReference);
            _gameWorld.Airports.Update(focus);
            if (_aircraft is not null)
                _gameWorld.Airports.PublishRunwayCondition(_aircraft.Instance.Variables, focus);
        }
        if (_mode != Mode.Loading && _aircraft is not null)
        {
            // After a crash the airframe is gone: freeze the simulation (R resets with a repaired aircraft).
            bool crashed = _aircraft.Instance.Variables.TryResolve("damage.crashed", out var crash) && _aircraft.Instance.Variables[crash] >= 0.5;
            int steps = _clock.Accumulate(dt, !running || crashed || _viewerPose is not null || _terrainSettling ? 0 : 1);
            for (int i = 0; i < steps; i++)
                _aircraft.Step(_clock.Step);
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
        if (f.Pressed(InputAction.Screenshot)) SaveScreenshot(Path.Combine("screenshots", $"wingsim-{DateTime.Now:yyyyMMdd-HHmmss}.png"));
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
        double a = _clock.Alpha;
        var prev = _aircraft.PreviousState;
        var cur = _aircraft.State;
        var position = Vec3d.Lerp(prev.PositionEcef, cur.PositionEcef, a);
        var attitude = Quatd.Slerp(prev.BodyToEcef, cur.BodyToEcef, a);
        _pose = new AircraftPose(_space.ToRender(position), _space.BodyToRender(attitude), _aircraft.FlightModel.Mass.Cg);
    }

    private void UpdateMouseCamera()
    {
        var mouse = Mouse.GetState();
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
        var mouse = Mouse.GetState();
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
        float dt = (float)FrameStep(gameTime);
        // Capture runs: the first counted frame starts every temporal sequence afresh (see RestartTemporalSequences),
        // so identical runs render identical frames however many frames the terrain took to stream in. (Every
        // candidate restarts: the terrain can go back to streaming after this frame's tile requests, and then the
        // next one is the first counted frame.)
        if (_options.Capture && _frames == 0 && !TerrainSettling())
            _frame.RestartTemporalSequences();
        bool menuVisible = _menus.Visible;

        if (_mode != Mode.Loading)
        {
            var cam = ActiveCamera;
            float fovScale = cam is CockpitCamera cockpit ? cockpit.FieldOfViewScale : 1f;
            double cameraHeight = _aircraft is not null ? Wgs84.EcefToGeodetic(_aircraft.State.PositionEcef).Height : _gameWorld.FieldElevation;
            _render.SetProjection(MathHelper.ToRadians(_options.FieldOfViewDeg) * fovScale, OutputWidth / (float)OutputHeight, 0.1f, _gameWorld.FarPlane(cameraHeight));
            cam.Apply(_render);
            _colorChecker?.ApplyCamera(_render);
            _render.Time = (float)gameTime.TotalGameTime.TotalSeconds;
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
            }

            // Lens ghosts belong to cameras, not to the pilot's eye.
            _frame.Settings.LensGhosts = cam is not CockpitCamera;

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
            if (_exteriorLights is not null)
            {
                _exteriorLights.GroundHeight = GetLightingFocus(_render)?.GroundHeight; // the lamps' pools light the airframe back
                _exteriorLights.Update(_render, _frame.Lights, _modelToRender, _lightsClock, lightsWindow);
            }
            // Apron floodlights light the aircraft, buildings and grass too (W3), whenever the aerodrome lighting is on.
            bool floodlit = AirportLightingControl.Brightness(_airportLighting, _skyLighting.SunElevation) > 0;
            _scenery?.AddFloodlights(_render, _frame.Lights, floodlit);
            if (_scenery is not null)
            {
                // The aeronautical lights on the aircraft: the near ones as local lights, the rest as the IBL's night layer.
                _scenery.LightBrightness = (float)AirportLightingControl.Brightness(_airportLighting, _skyLighting.SunElevation);
                if (_frame.Lighting.NearAirportLights && GetLightingFocus(_render) is { } nearFocus)
                    _scenery.AddNearLights(_render, _frame.Lights, nearFocus.Center);
            }
            _frame.EnvironmentLights = _scenery;
            ApplyLampWhite(floodlit && _scenery is not null ? _scenery.FloodlitIlluminanceBelowCamera(_render) : 0);
            if (_clouds is not null) // drift with the wind in flight and behind the menus, not while paused
                _clouds.Time += (_mode == Mode.Flying && !_paused) || _mode == Mode.Setup ? dt : 0;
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
            _frame.Render(_render, this, dt, output);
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
        DrawMenus(dt);
        if (_offscreen is not null)
            GraphicsDevice.SetRenderTarget(null); // Present needs the back buffer bound; the capture reads the target

        base.Draw(gameTime);

        // No frames while the terrain streams in: saving a PNG per frame slowed the loop to ~1 fps, which starved
        // the per-frame mesh uploads, so dump runs never got past the coarsest tiles (and recorded no real scene).
        if (_options.DumpFramesPath is { } dumpDir && !TerrainSettling())
            SaveScreenshot(Path.Combine(dumpDir, string.Create(CultureInfo.InvariantCulture, $"frame_{_frames:000}.png")));
        if (_options.UiScreenshot is not null)
            UpdateUiScreenshot();
        else
            UpdateCapture();
    }

    /// <summary>
    /// Time step of this frame. Capture runs (<c>--screenshot</c>, <c>--dump-frames</c>) advance a fixed 1/60 s per
    /// frame, and nothing at all while the terrain is still streaming in: the time of day, the cloud field, the
    /// weather and the exposure adaptation must not depend on how long the settle took (a 388 s settle on a loaded
    /// machine drifted the clouds and left the exposure adapted to the half-loaded view, washing the shot out).
    /// </summary>
    private double FrameStep(GameTime gameTime)
    {
        if (!_options.Capture)
            return gameTime.ElapsedGameTime.TotalSeconds;
        return TerrainSettling() ? 0 : CaptureStep;
    }

    /// <summary>Screenshot runs (vsync off) report the mean frame time of their second half (GPU bound).</summary>
    private void UpdateCapture()
    {
        if (!_options.Capture)
            return;
        _terrainSettling = TerrainSettling();
        if (_terrainSettling)
            return; // the frame does not count until the terrain has streamed in
        if (_gameWorld.Globe is { } globe)
        {
            if (_frames == 0)
            {
                // (The held frames metered a half-loaded scene: Draw restarted the exposure, the TAA history and the
                // jitter sequences before this first counted frame.)
                Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                    $"Terrain settled after {_terrainWait.Elapsed.TotalSeconds:0.0} s: {globe.Meshes.ResidentCount} meshes, finest level {globe.FinestLevelDrawn}"));
                _frameStats = new double[_options.ScreenshotFrames, 4];
            }
            // Hitch measurement (W1): wall-clock frame interval, terrain main-thread time, uploaded bytes.
            _frameStats![_frames, 0] = TargetElapsedTime.TotalMilliseconds;
            _frameStats[_frames, 1] = globe.CpuMilliseconds;
            _frameStats[_frames, 2] = globe.Meshes.LastUploadBytes;
            _frameStats[_frames, 3] = globe.AllocatedBytes;
        }
        if (_frames == _options.ScreenshotFrames / 2)
        {
            _benchTimer.Restart();
            _frame.Profiler?.ResetAverages();
        }
        else if (_frames > _options.ScreenshotFrames / 2)
        {
            _benchFrames++;
            _benchUpdateMs += _updateMs;
            _benchDrawMs += _frameMs;
        }

        if (++_frames >= _options.ScreenshotFrames)
        {
            if (_benchFrames > 0)
                Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                    $"Average frame time over {_benchFrames} frames: {_benchTimer.Elapsed.TotalMilliseconds / _benchFrames:0.00} ms (CPU: update {_benchUpdateMs / _benchFrames:0.00} ms, scene render {_benchDrawMs / _benchFrames:0.00} ms)"));
            var meter = _frame.ReadMeter();
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"Exposure: metered EV100 {meter.X:0.00} (reflected {meter.Y:0.00}, incident {meter.Z:0.00}), sky estimate {_render.EstimatedEv100:0.00}, lamps lit {_exteriorLights?.LitCount ?? 0}"));
            if (_scenery is not null && GetLightingFocus(_render) is { } focus)
            {
                // Night-lighting acceptance: what the airport's lights deliver at the aircraft (the IBL layer's input).
                var e = _scenery.AeronauticalIlluminance(_render, focus.Center);
                var far = _scenery.AeronauticalIlluminance(_render, focus.Center, AirportScenery.NearLightRadius);
                Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                    $"Airport lights at the aircraft: {0.2126f * e.X + 0.7152f * e.Y + 0.0722f * e.Z:0.000} lux (linear RGB {e.X:0.000}, {e.Y:0.000}, {e.Z:0.000}), of which beyond {AirportScenery.NearLightRadius:0} m (IBL layer) {0.2126f * far.X + 0.7152f * far.Y + 0.0722f * far.Z:0.000} lux; near local lights deliver {_scenery.NearIlluminance:0.000} lux; brightness step {_scenery.LightBrightness:0.00}"));
            }
            if (_options.CheckExposure is { } range)
            {
                bool passed = meter.X >= range.Min && meter.X <= range.Max;
                Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                    $"Exposure check {(passed ? "PASSED" : "FAILED")}: EV100 {meter.X:0.00}, expected {range.Min:0.0} to {range.Max:0.0}"));
                if (!passed)
                    System.Environment.ExitCode = 4;
            }
            if (_frame.Profiler is { } gpu)
            {
                Console.WriteLine(gpu.Report());
                if (_pavement is { } pavement) // W3: pavement budget, and its shading work with --pavement-pixels
                {
                    double ms = gpu.Mean(GpuSection.Pavement);
                    static (double Surfaces, double Skirts) Sum(PavementRenderer.PixelCounter c)
                    {
                        double surfaces = 0;
                        for (int k = 0; k < 4; k++)
                            surfaces += c.PerFrame((PavementMesh.Variant)k);
                        return (surfaces, c.PerFrame(PavementMesh.Variant.SkirtAsphalt) + c.PerFrame(PavementMesh.Variant.SkirtConcrete));
                    }
                    var (visible, visibleSkirts) = Sum(pavement.Visible);
                    var (raster, rasterSkirts) = Sum(pavement.Rasterized);
                    string pixels = pavement.CountPixels
                        ? string.Create(CultureInfo.InvariantCulture, $"; pixels per frame, visible / rasterized (all shaded): surfaces {visible / 1000:0.0} / {raster / 1000:0.0} k, skirts {visibleSkirts / 1000:0.0} / {rasterSkirts / 1000:0.0} k")
                        : "";
                    Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                        $"Pavement: {ms:0.000} ms, budget {PavementRenderer.BudgetMs:0.00} ms (GTX 1050 Ti, High, 1600x900 runway view): {(ms <= PavementRenderer.BudgetMs ? "within" : "OVER")}{pixels}"));
                }
            }
            if (_stability is { } stability)
            {
                Console.WriteLine(stability.ToString());
                if (_options.CheckFlicker is { } flickerLimit)
                {
                    double ppm = stability.FractionAbove(8) * 1e6;
                    bool passed = ppm <= flickerLimit;
                    Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                        $"Flicker check {(passed ? "PASSED" : "FAILED")}: {ppm:0} ppm of pixel-frames change by > 8 levels (limit {flickerLimit:0})"));
                    if (!passed)
                        System.Environment.ExitCode = 7;
                }
            }
            if (_ghosts is { } ghosts && _options.CheckGhosts is { } ghostLimit)
            {
                bool passed = ghosts.Max <= ghostLimit;
                Console.WriteLine($"{ghosts} -> {(passed ? "PASSED" : "FAILED")} (limit {ghostLimit})");
                if (!passed)
                    System.Environment.ExitCode = 5;
            }
            Console.WriteLine(WeatherReport());
            if (_gameWorld.Globe is { } terrainStats) // W1
                Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                    $"Terrain: {terrainStats.DrawnTiles} tiles, {terrainStats.DrawCalls} draws, {terrainStats.Triangles / 1000} k triangles, finest L{terrainStats.FinestLevelDrawn}, CPU {terrainStats.CpuMilliseconds:0.00} ms, {terrainStats.AllocatedBytes} B allocated"));
            if (_frameStats is { } stats)
                Console.WriteLine(FrameStatistics(stats));
            if (_gameWorld.Globe is { } layeredStats && _gameWorld.Layers is { } layerStats) // W2
                Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                    $"Layers: {layeredStats.LayeredTiles} tiles layered, {layerStats.ImageryCount} imagery + {layerStats.SurfaceCount} surface textures ({layerStats.GpuBytes >> 20} MB, {(layerStats.CompressedImagery ? "BC1" : "RGBA8")}), imagery {layerStats.ResidentLevels()}"));
            if (_gameWorld.City is { } cityStats) // CITY
                Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                    $"City: {cityStats.Detail}, {cityStats.TilesSelected} tiles selected, {cityStats.DrawCalls} draws, {cityStats.Triangles / 1000} k triangles (near/mid/blocks/skyline {cityStats.LevelTriangles[0] / 1000}/{cityStats.LevelTriangles[1] / 1000}/{cityStats.LevelTriangles[2] / 1000}/{cityStats.LevelTriangles[3] / 1000} k, range factor {cityStats.RangeFactor:0.00}, view cascades {(cityStats.CastsShadows ? "on" : "off")}, {cityStats.NearCasterTriangles / 1000} k near triangles within the gate), {cityStats.ResidentMeshes} meshes ({cityStats.GpuBytes >> 20} MB: near {cityStats.LevelBytes(0).Bytes >> 20} MB/{cityStats.LevelBytes(0).Tiles}, mid {cityStats.LevelBytes(1).Bytes >> 20} MB/{cityStats.LevelBytes(1).Tiles}, far {(cityStats.LevelBytes(2).Bytes + cityStats.LevelBytes(3).Bytes) >> 20} MB/{cityStats.LevelBytes(2).Tiles}), {cityStats.AllocatedBytes} B allocated"));
            if (_gameWorld.NightLights is { } night) // W2: skyglow sources
                Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                    $"Night lights: L{night.Level} field v{night.Version}, {night.ValidCells} cells with data, mean {night.MeanWithin(4_000):0.000} cd/m² within 4 km, {night.MeanWithin(30_000):0.000} within 30 km (lights on)"));
            if (_options.ScreenshotPath is { } path)
            {
                SaveScreenshot(path);
                if (_colorChecker is not null)
                    ColorCheckerAnalysis(path, (float)CaptureStep);
                if (_options.CheckHaze)
                    CheckHazeVeil();
                if (_options.CheckNightColour is { } maxKelvin)
                    CheckNightColour(maxKelvin);
            }
            Exit();
        }
    }

    /// <inheritdoc />
    public void DrawOpaque(RenderContext ctx)
    {
        var profiler = _frame.Profiler;
        _pavement!.Wetness = RunwayWetness();
        if (_airportLights is not null)
        {
            _airportLights.Wetness = _pavement.Wetness; // the lights' reflections in the water film
            _airportLights.Glare = _frame.LightGlare;   // and their halos, as the aircraft's lamps'
            _airportLights.ExposureBias = _frame.Settings.ExposureBias;
        }
        float brightness = (float)AirportLightingControl.Brightness(_airportLighting, _skyLighting.SunElevation);
        _pavement.Floodlights = brightness > 0 ? 1 : 0; // apron floodlights: switched with the aerodrome lighting
        profiler?.Begin(GpuSection.Pavement);
        _scenery!.DrawPavement(ctx); // first: the terrain under it is dropped (stencil on the flat ground, airport map on the globe)
        profiler?.End(GpuSection.Pavement);
        _pavement.CountFragments(ctx, _scenery.Airports); // --pavement-pixels only, outside the timed section
        _gameWorld.DrawTerrain(ctx);
        if (_gameWorld.City is { } city)
        {
            city.LocalLightReach = _gameWorld.Globe?.LocalLightReach ?? default;
            city.Draw(ctx);
        }
        _scenery.DrawBuildings(ctx);
        _scenery.Furniture.Lit = brightness > 0;
        profiler?.Begin(GpuSection.Furniture);
        _scenery.DrawFurniture(ctx);
        profiler?.End(GpuSection.Furniture);
        profiler?.Begin(GpuSection.Aircraft);
        if (_instance is not null)
            _modelRenderer.DrawOpaque(_instance, _modelToRender);
        DrawCompanionsOpaque();
        _colorChecker?.Draw(_modelRenderer, ctx);
        profiler?.End(GpuSection.Aircraft);

        // Aeronautical lights once the opaque scene is complete (they test occlusion against its linear
        // depth; this binds the colour target alone) and before the clouds, which dim them.
        _scenery.DrawLights(ctx, _frame.Targets, brightness);
    }

    /// <summary>
    /// Visual wetness of the pavements (0 dry … 1 flooded) from the reported runway condition (weather
    /// snapshot) or the gear's runway-condition inputs (<c>runway.rwycc</c>, <c>runway.contaminant_depth_mm</c>),
    /// whichever is wetter.
    /// </summary>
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

    private float RunwayWetness()
    {
        if (_aircraft is null)
            return WetnessOf(_weatherApplied.RunwayCondition.Contaminant);
        var bus = _aircraft.Instance.Variables;
        float wet = 0f;
        if (bus.TryResolve("weather.runway_contaminant", out var contaminant))
            wet = WetnessOf((RunwayContaminant)(int)bus[contaminant]);
        if (bus.TryResolve("runway.contaminant_depth_mm", out var depth) && bus[depth] > 0)
            wet = Math.Max(wet, (float)Math.Clamp(0.5 + bus[depth] / 6.0, 0, 1)); // 3 mm = standing water
        if (bus.TryResolve("runway.rwycc", out var rwycc) && bus[rwycc] < 6)
            wet = Math.Max(wet, 0.5f);
        return Math.Max(wet, (float)(_weather?.Snapshot.Medium.SurfaceWetness ?? 0)); // rain, melting snow, fog drip
    }

    private static float WetnessOf(RunwayContaminant contaminant) => contaminant switch
    {
        RunwayContaminant.Wet or RunwayContaminant.SlipperyWet => 0.5f,
        RunwayContaminant.StandingWater => 1f,
        RunwayContaminant.Slush => 0.8f,
        _ => 0f,
    };

    // ---- Lighting passes (workstream R2) -------------------------------------------------------------

    /// <inheritdoc />
    public LightingFocus? GetLightingFocus(RenderContext ctx)
    {
        if (_model is null)
            return null;
        // Bounding sphere of the rest-pose model, with 10 % margin for wing flex, gear and surfaces.
        var bounds = _model.Bounds;
        var center = Vector3.Transform((bounds.Min + bounds.Max) * 0.5f, _modelToRender);
        float radius = (bounds.Max - bounds.Min).Length() * 0.55f;
        (center, radius) = IncludeCompanions(center, radius);
        var cg = _pose.CgRender;
        float groundY = ctx.Relative(new Vec3d(cg.X, _gameWorld.GroundRenderY(_space, cg), cg.Z)).Y; // ground below the aircraft
        return new LightingFocus(center, radius, groundY);
    }

    /// <inheritdoc />
    public void BeginFrame(RenderContext ctx)
    {
        _modelRenderer.BeginFrame(ctx);
        if (_gameWorld.Layers is { } layers) // W2: the sea state follows the weather's surface wind
        {
            var cp = ctx.CameraPosition;
            var camera = Wgs84.EcefToGeodetic(_space.Anchor.LocalToEcef(new Vec3d(cp.X, -cp.Z, cp.Y)));
            var surfaceWind = _weatherApplied.SurfaceWind;
            double towards = (surfaceWind.FromDirectionDeg + 180) * Math.PI / 180, speed = surfaceWind.SpeedKt * WingSim.Core.Units.Units.KnotsToMps;
            layers.Wind = new Vector2((float)(Math.Sin(towards) * speed), (float)(Math.Cos(towards) * speed));
            layers.Latitude = camera.LatitudeDegrees;
            layers.Time = ctx.Time;
            _gameWorld.NightLights?.Update(camera.LatitudeDegrees, camera.LongitudeDegrees); // skyglow sources around the camera
        }
        if (_scenery is { } scenery) // W3: the windsocks follow the weather's surface wind
        {
            scenery.Furniture.WindFrom = _weatherApplied.SurfaceWind.FromDirectionDeg * Math.PI / 180;
            scenery.Furniture.WindKnots = _weatherApplied.SurfaceWind.SpeedKt;
        }
        _gameWorld.Prepare(ctx); // terrain streaming + LOD selection (W1), before the depth pre-pass
    }

    /// <inheritdoc />
    public bool DrawShadowCasters(RenderContext ctx, in ShadowCasterPass pass)
    {
        // The city's buildings cast into the view cascades; the flat ground casts nothing; the aircraft casts into
        // the focus map and the local lights' maps.
        if (pass.Kind == ShadowCascadeKind.View)
            return _gameWorld.City?.DrawShadowCasters(ctx, pass, _frame.Lighting.ShadowDistance) ?? false;
        if (_instance is null)
            return false;
        _modelRenderer.DrawShadowCaster(_instance, _modelToRender, pass.ViewProjection);
        DrawCompanionShadows(pass.ViewProjection);
        return true;
    }

    /// <inheritdoc />
    public void DrawDepthPrepass(RenderContext ctx)
    {
        _gameWorld.DrawTerrainPrepass(ctx);
        _gameWorld.City?.DrawPrepass(ctx);
        _scenery!.DrawPavementPrepass(ctx);
        _modelRenderer.Pass = ModelPass.DepthPrepass;
        _scenery.DrawBuildings(ctx);
        _scenery.DrawFurniture(ctx);
        if (_instance is not null)
            _modelRenderer.DrawOpaque(_instance, _modelToRender);
        DrawCompanionsOpaque();
        _colorChecker?.Draw(_modelRenderer, ctx);
        _modelRenderer.Pass = ModelPass.Shaded;
    }
    // ---- End of lighting passes ------------------------------------------------------------------------

    /// <inheritdoc />
    public void DrawTransparent(RenderContext ctx)
    {
        if (_instance is not null)
            _modelRenderer.DrawTransparent(_instance, _modelToRender);
        DrawCompanionsTransparent();
    }

    /// <inheritdoc />
    public void DrawMotionVectors(RenderContext ctx, Texture2D sceneDepth)
    {
        if (_instance is not null)
            _modelRenderer.DrawMotionVectors(_instance, _modelToRender, _previousModelToRender, ctx, sceneDepth);
        DrawCompanionMotionVectors(ctx, sceneDepth);
    }

    private void DrawHud()
    {
        var t = _hud.Text;
        t.Append(CultureInfo.InvariantCulture,
            $"WingSim - {_aircraft!.Package.Manifest.Name}   {_fps:0} fps{(_graphics.SynchronizeWithVerticalRetrace ? " (VSync cap)" : "")}  cpu {_frameMs:0.0} ms");
        AppendGpuTiming(t);
        t.Append(CultureInfo.InvariantCulture, $"  sim {_clock.Time:0.0} s  cam {_cameras[_camera].Name}{(_paused ? "  [PAUSED]" : "")}\n");
        var local = _utc + FlightSetup.UtcOffsetAt(_setup.Airport, _utc);
        t.Append(CultureInfo.InvariantCulture, $"{_setup.Airport.Ident} local {local:HH:mm}   sun {_skyLighting.SunElevation * MathUtil.RadToDeg:0.0}°   moon {_skyLighting.Moon.IlluminatedFraction * 100:0}%   EV100 {_render.EstimatedEv100:0.0}   ");
        var post = _frame.Settings;
        t.Append(CultureInfo.InvariantCulture, $"AA {AntiAliasingModes.Label(post.AntiAliasing)}");
        if (post.RenderScale != 1f)
            t.Append(CultureInfo.InvariantCulture, $" x{post.RenderScale:0.##}");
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

    /// <summary><c>--check-night-colour</c>: colour temperature of the lit ground (see <see cref="NightColourCheck"/>).</summary>
    private void CheckNightColour(double maxKelvin)
    {
        int w = OutputWidth, h = OutputHeight;
        var pixels = new Color[w * h];
        if (_offscreen is { } target)
            target.GetData(pixels);
        else
            GraphicsDevice.GetBackBufferData(pixels);
        float horizon = HazeVeilCheck.HorizonRow(_render, h);
        int first = float.IsFinite(horizon) ? Math.Clamp((int)horizon + h / 50, 0, h) : h / 2;
        var r = NightColourCheck.Analyze(pixels, w, first, h);
        bool passed = r.LitPixels > 0 && r.Cct <= maxKelvin;
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"Night colour check {(passed ? "PASSED" : "FAILED")}: lit ground {r.LitPixels} px at {r.Cct:0} K (xy {r.X:0.000}, {r.Y:0.000}), median code {r.MedianCode:0}, limit {maxKelvin:0} K"));
        if (!passed)
            System.Environment.ExitCode = 6;
    }

    /// <summary><c>--check-ghosts</c>: ghost pixels over the sky in this frame (see <see cref="GhostTrailCheck"/>).</summary>
    private void CountGhosts(Color[] pixels, int w, int h)
    {
        var depthTarget = _frame.Targets.LinearDepth;
        if (depthTarget.Width != w || depthTarget.Height != h)
            throw new InvalidOperationException("--check-ghosts needs render scale 1.");
        var depth = new float[w * h];
        depthTarget.GetData(depth);
        (_ghosts ??= new GhostTrailCheck()).Add(pixels, depth, w, h);
    }

    /// <summary><c>--check-haze</c>: compares the near surfaces above and below eye level (see <see cref="HazeVeilCheck"/>).</summary>
    private void CheckHazeVeil()
    {
        int w = OutputWidth, h = OutputHeight;
        var depthTarget = _frame.Targets.LinearDepth;
        if (depthTarget.Width != w || depthTarget.Height != h)
            throw new InvalidOperationException("--check-haze needs render scale 1.");
        var pixels = new Color[w * h];
        if (_offscreen is { } target)
            target.GetData(pixels);
        else
            GraphicsDevice.GetBackBufferData(pixels);
        var depth = new float[w * h];
        depthTarget.GetData(depth);
        var result = HazeVeilCheck.Analyze(pixels, depth, w, h, HazeVeilCheck.HorizonRow(_render, h));
        Console.WriteLine($"Haze check {(result.Passed ? "PASSED" : "FAILED")}: {result.Message}");
        if (!result.Passed)
            System.Environment.ExitCode = 3;
    }

    private void SaveScreenshot(string path)
    {
        int w = OutputWidth, h = OutputHeight;
        var pixels = new Color[w * h];
        if (_offscreen is { } target)
            target.GetData(pixels);
        else
            GraphicsDevice.GetBackBufferData(pixels);
        // The back buffer's alpha carries post-processing data (anti-aliasing luma), not coverage: save opaque.
        for (int i = 0; i < pixels.Length; i++)
            pixels[i].A = 255;
        // --dump-frames: flicker metric over the last two thirds of the run (TAA has converged by then).
        if (_options.DumpFramesPath is not null && _frames >= _options.ScreenshotFrames / 3)
        {
            (_stability ??= new TemporalStability()).Add(pixels);
            if (_options.CheckGhosts is not null)
                CountGhosts(pixels, w, h);
        }
        using var texture = new Texture2D(GraphicsDevice, w, h);
        texture.SetData(pixels);
        var full = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        using var stream = File.Create(full);
        texture.SaveAsPng(stream, w, h);
        Console.WriteLine($"Screenshot saved: {full}");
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
