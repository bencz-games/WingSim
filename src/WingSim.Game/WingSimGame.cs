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

    private readonly GraphicsDeviceManager _graphics;
    private readonly CommandLineOptions _options;
    private readonly FixedStepClock _clock = new();
    private readonly RenderContext _render = new();
    private readonly Stopwatch _frameTimer = new();

    private AirportSession _airports = null!; // workstream W3: airport database, streaming, start position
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
    private AirportScenery _scenery = null!;
    private AirportLightingMode _airportLighting;
    private DebugHud _hud = null!;
    private FlightDataHud _flightHud = null!;
    private FlightInput _input = null!;
    private IAircraftCamera[] _cameras = [];
    private int _camera;

    private AircraftPose _pose;
    private MouseState _previousMouse;
    private bool _paused, _showHud = true;
    private int _frames;
    private double _fps, _frameMs;
    private CloudRenderer? _clouds;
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
        // ---- Airports (workstream W3): every airport from OurAirports + OSM, streamed; start at --airport. ----
        _airports = AirportSession.Create(_options, msg => Console.WriteLine(msg));
        _space = new RenderSpace(_airports.StartAirport.Layout.Frame);
        // ---- End of airports ----

        var package = AircraftPackage.Load(Path.Combine(AppContext.BaseDirectory, "data", "aircraft", _options.Aircraft));
        _aircraft = AircraftEntity.Create(package, _airports.World, new AtmosphereModel(), new WindModel(), msg => Console.WriteLine(msg));
        StartAt(_options.Start);
        foreach (var (name, value) in _options.Sets)
            _aircraft.Instance.Variables[name] = value;
        int steps = (int)(_options.SimSeconds / _clock.Step);
        for (int i = 0; i < steps; i++)
            _aircraft.Step(_clock.Step);

        _model = GltfModelLoader.Load(GraphicsDevice, _options.ModelPath ?? package.ModelPath);
        _instance = new ModelInstance(_model);
        if (_options.ModelPath is null)
        {
            _animator = new PackageAnimator(_instance, package.Animations, _aircraft.Instance.Variables);
            _exteriorLights = new ExteriorLights(package.Lights, _instance, _aircraft.Instance.Variables, msg => Console.WriteLine(msg));
            // Start between flashes: the exposure snaps to the first frame, which must not be a strobe flash.
            _lightsClock = _options.LightsClock ?? 0.5;
        }
        else
        {
            _viewerPose = ViewerPose();
        }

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
        double utcHours = _options.TimeOfDay - _airports.StartAirport.Layout.Reference.LongitudeDegrees / 15.0;
        _utc = (_options.Date ?? DateTime.UtcNow.Date).AddHours(utcHours);
        // Ground and airports (workstreams R3, W3): terrain, and the pavements, buildings and lights of every
        // loaded airport, streamed by the airport session.
        var startLayout = _airports.StartAirport.Layout;
        Texture2D GroundTexture(string name) => Content.Load<Texture2D>("Textures/Ground/" + name);
        _terrain = new TerrainRenderer(GraphicsDevice, Content.Load<Effect>("Shaders/Ground"), GroundTexture,
            _space.ToRender(startLayout.Frame.OriginEcef), startLayout.Curvature);
        _pavement = new PavementRenderer(GraphicsDevice, Content.Load<Effect>("Shaders/Pavement"), GroundTexture);
        _scenery = new AirportScenery(GraphicsDevice, _space, _pavement,
            new AirportLightRenderer(GraphicsDevice, Content.Load<Effect>("Shaders/AirportLights")), _modelRenderer);
        _airports.Attach(_scenery, _terrain);
        _airportLighting = _options.AirportLighting;
        _hud = new DebugHud(GraphicsDevice, Content.Load<SpriteFont>("Fonts/Hud"));
        _flightHud = new FlightDataHud(_aircraft.Instance.Variables);
        _input = new FlightInput(_aircraft.Instance.Variables);
        _showHud = !_options.NoHud;

        // Volumetric clouds (workstream E) through the frame's volumetrics hook.
        if (_options.Clouds is { } cloudSpec)
        {
            var atmosphere = _skyLighting.Atmosphere;
            _clouds = new CloudRenderer(GraphicsDevice, Content.Load<Effect>("Shaders/Clouds"))
            {
                Layers = CloudLayers.Parse(cloudSpec, _options.CloudSeed),
                GroundAltitude = (float)_airports.StartAirport.Layout.FieldElevation,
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

        var orbit = new AircraftOrbitCamera();
        if (_options.Orbit is { } o)
        {
            orbit.Orbit.Yaw = MathHelper.ToRadians(o.YawDeg);
            orbit.Orbit.Pitch = MathHelper.ToRadians(o.PitchDeg);
            orbit.Orbit.Distance = o.Distance;
        }
        if (_options.Target is { } target)
            orbit.TargetOffset = new Vec3d(target.X, target.Y, target.Z);
        _cameras = [new ChaseCamera(), new TailCamera(), new CockpitCamera(new Vec3d(-3.3, -0.55, -0.6)), orbit];
        _camera = _options.Orbit is not null || _viewerPose is not null ? Array.IndexOf(_cameras, orbit) : Array.FindIndex(_cameras, c => c.Name.Equals(_options.Camera, StringComparison.OrdinalIgnoreCase));
        if (_camera < 0) _camera = 0;
        UpdatePose();
    }

    private void StartAt(string start)
    {
        var v = _aircraft.Instance.Variables;
        double heading = _airports.StartHeading;
        if (start == "runway" && _airports.StartStand is not null)
            start = "gate";
        ApplyStartState(start);
        switch (start)
        {
            case "approach":
            {
                // 10 NM final of the start runway on a 3° glide path crossing the threshold at 50 ft, flaps 30,
                // gear down, 145 KCAS — trimmed hands-off.
                var p = _airports.OnCentreline(-18_520, 15 + Math.Tan(3 * Math.PI / 180) * 18_520);
                Report(_aircraft.PlaceInAir(p, heading, TrimSpeed.Kcas(145), -3 * Math.PI / 180, gearDown: true));
                ExteriorLightSwitches.ApplyDefaults(v, LightingPhase.Approach);
                break;
            }
            case "cruise":
                Report(_aircraft.PlaceInAir(_airports.ThresholdPosition() with { Height = 10_668 }, heading, TrimSpeed.FromMach(0.78)));
                ExteriorLightSwitches.ApplyDefaults(v, LightingPhase.Cruise);
                break;
            case "gate":
            {
                // At the stand: nose on the stop position, parked (engines running, parking brake set).
                var stand = _airports.StartStand!.Value;
                var back = PlanPoint.FromHeading(stand.Heading) * -GateSetback;
                _aircraft.PlaceOnGround(_airports.PlanToGeodetic(stand.Position + back), stand.Heading);
                v["controls.parking_brake"] = 1;
                ExteriorLightSwitches.ApplyDefaults(v, LightingPhase.Parked);
                break;
            }
            default:
                _aircraft.PlaceOnGround(_airports.TakeoffPosition(), heading);
                v["controls.parking_brake"] = 1;
                ExteriorLightSwitches.ApplyDefaults(v, LightingPhase.Runway);
                break;
        }
        ApplyStartState(start);
    }

    /// <summary>The package's cockpit set-up for this start (package.json <c>startStates</c>).</summary>
    private void ApplyStartState(string start)
    {
        if (!_aircraft.Package.Manifest.StartStates.TryGetValue(start is "approach" or "cruise" or "gate" ? start : "runway", out var state)
            && !_aircraft.Package.Manifest.StartStates.TryGetValue("runway", out state))
            return;
        var v = _aircraft.Instance.Variables;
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
        _terrain.Dispose();
        _scenery.Dispose();
        _airports.Dispose();
        _hud.Dispose();
        _skyLighting.Dispose();
        _frame.Dispose();
        _modelRenderer.Dispose();
        _clouds?.Dispose();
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
                StartAt(keyboard.IsKeyDown(Keys.LeftShift) ? "approach" : "runway");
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
        int steps = _clock.Accumulate(dt, _paused || crashed || _viewerPose is not null ? 0 : 1);
        for (int i = 0; i < steps; i++)
            _aircraft.Step(_clock.Step);
        _aircraft.Frame(dt);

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
        _render.SetProjection(MathHelper.ToRadians(55) * fovScale, pp.BackBufferWidth / (float)pp.BackBufferHeight, 0.1f, 200_000f);
        cam.Apply(_render);
        _render.Time = (float)gameTime.TotalGameTime.TotalSeconds;
        _skyLighting.Update(_render, _utc, _space);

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
        _scenery.DrawPavement(ctx); // first: it marks the stencil the terrain skips
        _terrain.Draw(ctx);
        _scenery.DrawBuildings(ctx);
        _modelRenderer.DrawOpaque(_instance, _modelToRender);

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
        _scenery.DrawPavementPrepass(ctx);
        _modelRenderer.Pass = ModelPass.DepthPrepass;
        _scenery.DrawBuildings(ctx);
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
        AppendGpuTiming(t);
        t.Append(CultureInfo.InvariantCulture, $"  sim {_clock.Time:0.0} s  cam {_cameras[_camera].Name}{(_paused ? "  [PAUSED]" : "")}\n");
        double localHours = (_utc.TimeOfDay.TotalHours + _airports.StartAirport.Layout.Reference.LongitudeDegrees / 15.0 + 24) % 24;
        t.Append(CultureInfo.InvariantCulture, $"Local time {(int)localHours:00}:{(int)(localHours % 1 * 60):00} (T/Shift+T +/-30 min)   sun {_skyLighting.SunElevation * MathUtil.RadToDeg:0.0}°   moon {_skyLighting.Moon.IlluminatedFraction * 100:0}%   EV100 {_render.EstimatedEv100:0.0}   ");
        var post = _frame.Settings;
        t.Append(CultureInfo.InvariantCulture, $"F3 AA {AntiAliasingModes.Label(post.AntiAliasing)}");
        if (post.RenderScale != 1f)
            t.Append(CultureInfo.InvariantCulture, $" x{post.RenderScale:0.##}");
        t.Append(CultureInfo.InvariantCulture, $"  F9 EV view  F10 {_frame.Settings.Tonemapper}  F11 VSync {(_graphics.SynchronizeWithVerticalRetrace ? "on" : "off")}  Ctrl+L airport lights {_airportLighting}\n");
        t.Append("Airport ").Append(_airports.Status(_aircraft.State.PositionEcef)).Append('\n');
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
