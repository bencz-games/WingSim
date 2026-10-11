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
using WingSim.Engine.Graphics.Atmosphere;
using WingSim.Engine.Graphics.Clouds;
using WingSim.Engine.Graphics.Models;
using WingSim.Engine.Graphics.Particles;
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
using WingSim.Simulation.Weather;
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
    private static readonly GeodeticPosition AirportReference = GeodeticPosition.FromDegrees(-23.0, -47.0, 0);

    /// <summary>Fixed frame step of <c>--dump-frames</c> runs, s (reproducible instants across settings).</summary>
    private const double CaptureStep = 1.0 / 60.0;
    private const double FieldElevation = 600;

    private readonly GraphicsDeviceManager _graphics;
    private readonly CommandLineOptions _options;
    private readonly FixedStepClock _clock = new();
    private readonly RenderContext _render = new();
    private readonly Stopwatch _frameTimer = new();

    private FlatAirportWorld _world = null!;
    private Runway _runway = null!;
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
    private TerrainRenderer _terrain = null!;
    private PavementRenderer _pavement = null!;
    private AirportLightRenderer _airportLights = null!;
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
    // Weather (one state for physics and visuals): director, medium renderer, scripted change.
    private WeatherDirector _weather = null!;
    private AtmosphereRenderer _atmosphere = null!;
    private PrecipitationRenderer _precipitation = null!;
    private bool _weatherChanged;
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
        // World: one airport with a 3 km runway 09/27.
        _world = new FlatAirportWorld(AirportReference, FieldElevation);
        _runway = new Runway("09", AirportReference with { Height = FieldElevation }, Math.PI / 2, 3000, 45);
        _world.AddRunway(_runway);
        _world.Layout = AirportLayout.Synthesize(AirportReference, FieldElevation, _runway);
        _space = new RenderSpace(_world.Frame);

        // Weather before the aircraft: the aircraft flies in the director's weather system.
        double utcStart = _options.TimeOfDay - AirportReference.LongitudeDegrees / 15.0;
        var startUtc = (_options.Date ?? DateTime.UtcNow.Date).AddHours(utcStart);
        _weather = new WeatherDirector(FieldElevation, _world.Frame,
            WeatherSetup.Initial(_options, FieldElevation, AirportReference.LatitudeDegrees, startUtc));
        if (_options.RealWeather)
            StartRealWeather();

        _installedAircraft = AircraftPackage.FindInstalled(AircraftRoot);
        _start = _options.Start;
        var loaded = LoadAircraft(_options.Aircraft, _options.ModelPath);
        StartAt(loaded.Entity, _start);
        Install(loaded);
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
        _frame.Lighting.ViewCascades = false; // flat airfield: the aircraft (focus cascade) is the only caster
        _frame.Lighting.Apply(_options.Lighting);
        _frame.Settings.AntiAliasing = _options.AntiAliasing;
        _frame.Settings.RenderScale = _options.RenderScale;
        if (_options.Sharpen is { } sharpen)
            _frame.Settings.TaaSharpness = sharpen;
        if (_options.GpuTiming)
            _frame.Profiler = GpuProfiler.TryCreate() ?? throw new InvalidOperationException("GPU timer queries are unavailable.");
        _skyLighting = new SkyLighting(GraphicsDevice);
        // Local mean solar time → UTC (longitude / 15° per hour), on today's date (or --date).
        double utcHours = _options.TimeOfDay - AirportReference.LongitudeDegrees / 15.0;
        _utc = (_options.Date ?? DateTime.UtcNow.Date).AddHours(utcHours);
        // Ground and airport (workstream R3): terrain, pavements and aeronautical lights from the layout.
        var layout = _world.Layout;
        var planOrigin = _space.ToRender(layout.Frame.OriginEcef);
        Texture2D GroundTexture(string name) => Content.Load<Texture2D>("Textures/Ground/" + name);
        _terrain = new TerrainRenderer(GraphicsDevice, Content.Load<Effect>("Shaders/Ground"), GroundTexture, layout, planOrigin);
        _pavement = new PavementRenderer(GraphicsDevice, Content.Load<Effect>("Shaders/Pavement"), GroundTexture, layout, planOrigin);
        _airportLights = new AirportLightRenderer(GraphicsDevice, Content.Load<Effect>("Shaders/AirportLights"), layout,
            AirportLightingGenerator.Generate(layout), planOrigin);
        _airportLighting = _options.AirportLighting;
        _hud = new DebugHud(GraphicsDevice, Content.Load<SpriteFont>("Fonts/Hud"));
        _showHud = !_options.NoHud;

        // Volumetric clouds (workstream E) through the frame's volumetrics hook, drawn from the weather snapshot.
        {
            var atmosphere = _skyLighting.Atmosphere;
            _clouds = new CloudRenderer(GraphicsDevice, Content.Load<Effect>("Shaders/Clouds"))
            {
                Layers = _weather.Snapshot.Clouds,
                GroundAltitude = (float)FieldElevation,
                ShadowScene = false, // the lit shaders apply the cloud shadow to the direct sun (Lighting.fxh)
                // Direct sun (lux) at any altitude: lit cloud tops after ground sunset, pink sunsets.
                SunIlluminance = (altitude, elevation) =>
                {
                    var t = atmosphere.SunTransmittance(altitude, new Vec3d(Math.Cos(elevation), 0, Math.Sin(elevation)))
                            * Photometry.SolarIlluminance;
                    return new Vector3((float)t.R, (float)t.G, (float)t.B);
                },
            };
            _frame.Volumetrics = _clouds;
        }

        // Weather medium: fog, precipitation, crepuscular rays, light beams.
        _atmosphere = new AtmosphereRenderer(GraphicsDevice, Content.Load<Effect>("Shaders/Atmosphere"))
        {
            Clouds = _clouds,
            Lights = _frame.Lights,
        };
        _frame.Atmosphere = _atmosphere;
        _precipitation = new PrecipitationRenderer(GraphicsDevice, Content.Load<Effect>("Shaders/Precipitation")) { Lights = _frame.Lights };
        _frame.Overlays.Add(_precipitation);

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
        var entity = AircraftEntity.Create(package, _world, new AtmosphereModel(), new WindModel(), msg => Console.WriteLine(msg));
        entity.FlightModel.Weather = _weather.System;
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
        if (_options.Target is { } target)
            orbit.TargetOffset = new Vec3d(target.X, target.Y, target.Z);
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
        var threshold = _runway.Threshold;
        var conditions = aircraft.Package.Manifest.StartConditions;
        ApplyStartState(aircraft, start);
        switch (start)
        {
            case "approach":
            {
                // On the final approach (10 NM, 3° by default) with the package's approach set-up (flaps, gear
                // down) at its approach speed — trimmed hands-off.
                var a = conditions?.Approach ?? new ApproachStart();
                double distance = a.DistanceNm * Units.NauticalMilesToMeters;
                double gamma = a.GlidePathDeg * Math.PI / 180;
                var p = Offset(threshold, -distance, gamma * distance + FieldElevation);
                Report(aircraft.PlaceInAir(p, _runway.Heading, TrimSpeed.Kcas(a.Kcas), -gamma, gearDown: true));
                ExteriorLightSwitches.ApplyDefaults(v, LightingPhase.Approach);
                break;
            }
            case "cruise":
            {
                var c = conditions?.Cruise ?? new CruiseStart();
                var speed = c.Mach is { } mach ? TrimSpeed.FromMach(mach) : c.Kcas is { } kcas ? TrimSpeed.Kcas(kcas) : TrimSpeed.FromMach(0.78);
                Report(aircraft.PlaceInAir(threshold with { Height = c.AltitudeFt * Units.FeetToMeters }, _runway.Heading, speed));
                ExteriorLightSwitches.ApplyDefaults(v, LightingPhase.Cruise);
                break;
            }
            default:
                aircraft.PlaceOnGround(Offset(threshold, 120, 0), _runway.Heading);
                if (v.TryResolve("controls.parking_brake", out var parking))
                    v[parking] = 1;
                ExteriorLightSwitches.ApplyDefaults(v, LightingPhase.Runway);
                break;
        }
        ApplyStartState(aircraft, start);
    }

    /// <summary>The package's cockpit set-up for this start (package.json <c>startStates</c>).</summary>
    private static void ApplyStartState(AircraftEntity aircraft, string start)
    {
        if (!aircraft.Package.Manifest.StartStates.TryGetValue(start == "approach" || start == "cruise" ? start : "runway", out var state))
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

    /// <summary>Point <paramref name="along"/> metres down the runway centre line from the threshold.</summary>
    private GeodeticPosition Offset(GeodeticPosition threshold, double along, double height)
    {
        var frame = new LocalTangentFrame(threshold);
        var enu = new Vec3d(Math.Sin(_runway.Heading) * along, Math.Cos(_runway.Heading) * along, 0);
        return Wgs84.EcefToGeodetic(frame.LocalToEcef(enu)) with { Height = height };
    }

    protected override void UnloadContent()
    {
        _aircraft.Dispose();
        _model.Dispose();
        _terrain.Dispose();
        _pavement.Dispose();
        _airportLights.Dispose();
        _hud.Dispose();
        _skyLighting.Dispose();
        _frame.Dispose();
        _modelRenderer.Dispose();
        _clouds?.Dispose();
        _atmosphere.Dispose();
        _precipitation.Dispose();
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
                _frame.Settings.Tonemapper = _frame.Settings.Tonemapper == Tonemapper.AgX ? Tonemapper.PbrNeutral : Tonemapper.AgX;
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
        int steps = _clock.Accumulate(dt, _paused || crashed || _viewerPose is not null ? 0 : 1);
        for (int i = 0; i < steps; i++)
            _aircraft.Step(_clock.Step);
        _aircraft.Frame(dt);
        UpdateWeather();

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
        var position = Offset(_runway.Threshold, 120, FieldElevation + centre.Y - b.Min.Y);
        var state = WingSim.Physics.RigidBody.RigidBodyState.FromGeodetic(position, 0, 0, _runway.Heading, Vec3d.Zero);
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
        _render.SetProjection(MathHelper.ToRadians(55) * fovScale, pp.BackBufferWidth / (float)pp.BackBufferHeight, 0.1f, 200_000f);
        cam.Apply(_render);
        _render.Time = (float)gameTime.TotalGameTime.TotalSeconds;
        _skyLighting.Update(_render, _utc, _space);
        ApplyWeatherVisuals();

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

        if (_options.Capture && ++_frames >= _options.ScreenshotFrames)
        {
            if (_benchFrames > 0)
                Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                    $"Average frame time over {_benchFrames} frames: {_benchTimer.Elapsed.TotalMilliseconds / _benchFrames:0.00} ms"));
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"Exposure: metered EV100 {_frame.ReadAdaptedEv():0.00}, sky estimate {_render.EstimatedEv100:0.00}, lamps lit {_exteriorLights?.LitCount ?? 0}"));
            if (_frame.Profiler is { } gpu)
                Console.WriteLine(gpu.Report());
            if (_options.ScreenshotPath is { } path)
                SaveScreenshot(path);
            Exit();
        }
    }

    /// <inheritdoc />
    public void DrawOpaque(RenderContext ctx)
    {
        _pavement.Wetness = RunwayWetness();
        _pavement.Draw(ctx); // first: it marks the stencil the terrain skips
        _terrain.Draw(ctx);
        _modelRenderer.DrawOpaque(_instance, _modelToRender);

        // Aeronautical lights once the opaque scene is complete (they test occlusion against its linear
        // depth; this binds the colour target alone) and before the clouds, which dim them.
        float brightness = (float)AirportLightingControl.Brightness(_airportLighting, _skyLighting.SunElevation);
        _airportLights.Draw(ctx, _frame.Targets, brightness);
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
        return Math.Max(wet, (float)_weather.Snapshot.Medium.SurfaceWetness);
    }

    // ---- Weather -------------------------------------------------------------------------------------

    /// <summary>Live weather around the airport: fetched in the background, applied at once the first time.</summary>
    private void StartRealWeather()
    {
        _weather.RealWeatherSource = new AviationWeatherSource(AviationWeatherSource.DefaultCacheDirectory);
        _weather.RealWeatherPosition = AirportReference with { Height = FieldElevation };
        _weather.SetScenario(_weather.Current with { RealWeather = true });
        _weather.RequestRealWeather();
        if (!_weather.WaitForRealWeather(TimeSpan.FromSeconds(25)))
            Console.WriteLine("Real weather: still loading, starting with the fallback weather.");
        if (_weather.LastRealWeather is { } real)
        {
            var reports = new System.Text.StringBuilder();
            for (int i = 0; i < Math.Min(3, real.Stations.Count); i++)
                reports.Append(real.Stations[i].Metar.Raw).Append(" | ");
            Console.WriteLine($"Real weather ({real.Origin}): {reports}{real.Attribution}{(real.Message is null ? "" : "  [" + real.Message + "]")}");
        }
    }

    /// <summary>Advances weather transitions (and the scripted <c>--weather-change</c>) in simulation time.</summary>
    private void UpdateWeather()
    {
        if (!_weatherChanged && _options.WeatherChange is { } change && _clock.Time >= _options.WeatherChangeAt)
        {
            _weatherChanged = true;
            _weather.SetScenario(WeatherSetup.FromMetar(change, AirportReference.LatitudeDegrees, _utc), _options.WeatherChangeDuration);
        }
        _weather.Update(_clock.Time);
    }

    /// <summary>
    /// The renderer draws the same snapshot the aircraft flies in: haze extinction into the aerial perspective,
    /// fog and precipitation into the medium pass and the light sprites, the cloud layers into the clouds.
    /// </summary>
    private void ApplyWeatherVisuals()
    {
        var wx = _weather.Snapshot;
        _atmosphere.SunAboveWeather = WeatherVisuals.Apply(_render, wx.Medium);
        if (_clouds is { } clouds)
            clouds.Layers = wx.Clouds;
        _atmosphere.Medium = wx.Medium;
        _atmosphere.AmbientScale = AtmosphereRenderer.AmbientUnderClouds(wx.Clouds);
        _atmosphere.Time = _clock.Time;

        // Precipitation particles: the wind and fog at the camera, the aircraft's airspeed for the windscreen.
        var medium = wx.Medium;
        float alt = _render.CameraAltitude;
        _precipitation.Precipitation = medium.Precipitation;
        _precipitation.FogExtinction = (float)(medium.Fog?.ExtinctionAt(alt) ?? 0);
        var w = wx.Wind.VelocityNed(alt, Math.Max(alt - FieldElevation, 0));
        _precipitation.Wind = new Vector3((float)w.Y, (float)-w.Z, (float)-w.X);
        _precipitation.Time = _clock.Time;
        _precipitation.Cockpit = _cameras[_camera] is CockpitCamera;
        var bus = _aircraft.Instance.Variables;
        _precipitation.Airspeed = bus.TryResolve("airdata.tas_mps", out var tas) ? (float)bus[tas] : 0f;
        _precipitation.SunVisibility = AtmosphereRenderer.AmbientUnderClouds(wx.Clouds);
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
        float groundY = ctx.Relative(new Vec3d(cg.X, _terrain.SurfaceY(cg), cg.Z)).Y; // curved ground below the aircraft
        return new LightingFocus(center, radius, groundY);
    }

    /// <inheritdoc />
    public void BeginFrame(RenderContext ctx) => _modelRenderer.BeginFrame(ctx);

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
        _terrain.DrawPrepass(ctx);
        _pavement.DrawPrepass(ctx);
        _modelRenderer.Pass = ModelPass.DepthPrepass;
        _modelRenderer.DrawOpaque(_instance, _modelToRender);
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
        double localHours = (_utc.TimeOfDay.TotalHours + AirportReference.LongitudeDegrees / 15.0 + 24) % 24;
        t.Append(CultureInfo.InvariantCulture, $"Local time {(int)localHours:00}:{(int)(localHours % 1 * 60):00} (T/Shift+T +/-30 min)   sun {_skyLighting.SunElevation * MathUtil.RadToDeg:0.0}°   moon {_skyLighting.Moon.IlluminatedFraction * 100:0}%   EV100 {_render.EstimatedEv100:0.0}   ");
        var post = _frame.Settings;
        t.Append(CultureInfo.InvariantCulture, $"F3 AA {AntiAliasingModes.Label(post.AntiAliasing)}");
        if (post.RenderScale != 1f)
            t.Append(CultureInfo.InvariantCulture, $" x{post.RenderScale:0.##}");
        t.Append(CultureInfo.InvariantCulture, $"  F9 EV view  F10 {_frame.Settings.Tonemapper}  F11 VSync {(_graphics.SynchronizeWithVerticalRetrace ? "on" : "off")}  Ctrl+L airport lights {_airportLighting}\n");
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

    private void SaveScreenshot(string path)
    {
        int w = GraphicsDevice.PresentationParameters.BackBufferWidth;
        int h = GraphicsDevice.PresentationParameters.BackBufferHeight;
        var pixels = new Color[w * h];
        GraphicsDevice.GetBackBufferData(pixels);
        using var texture = new Texture2D(GraphicsDevice, w, h);
        texture.SetData(pixels);
        var full = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        using var stream = File.Create(full);
        texture.SaveAsPng(stream, w, h);
        Console.WriteLine($"Screenshot saved: {full}");
    }
}
