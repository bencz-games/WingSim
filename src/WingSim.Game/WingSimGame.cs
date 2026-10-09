using System.Diagnostics;
using System.Globalization;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using WingSim.Aircraft.Packages;
using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;
using WingSim.Core.Units;
using WingSim.Engine.Animation;
using WingSim.Engine.Cameras;
using WingSim.Engine.Graphics;
using WingSim.Engine.Graphics.Clouds;
using WingSim.Engine.Graphics.Models;
using WingSim.Engine.Input;
using WingSim.Engine.UI;
using WingSim.Environment.Atmosphere;
using WingSim.Environment.Celestial;
using WingSim.Environment.Weather;
using WingSim.Simulation;
using WingSim.World;

namespace WingSim.Game;

/// <summary>
/// Application: owns the MonoGame lifecycle and wires world, simulation, input and rendering.
/// Physics runs at a fixed 240 Hz; rendering interpolates between the last two simulated states.
/// </summary>
public sealed class WingSimGame : Microsoft.Xna.Framework.Game
{
    private static readonly GeodeticPosition AirportReference = GeodeticPosition.FromDegrees(-23.0, -47.0, 0);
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
    private PackageAnimator _animator = null!;
    private ModelRenderer _modelRenderer = null!;
    private SkyRenderer _sky = null!;
    private SkyLighting _skyLighting = null!;
    private DateTime _utc;
    private double _sunElevationDeg;
    private GroundPlane _ground = null!;
    private RunwayRenderer _runwayRenderer = null!;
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

    // ---- Clouds (workstream E): minimal hook for visual verification; the HDR pipeline integration
    // should call _clouds.Render before the scene and Composite(LinearHdr) after the opaques. ----------
    private CloudRenderer? _clouds;
    private double _cloudTime;
    private readonly Stopwatch _benchTimer = new();
    private int _benchFrames;

    public WingSimGame(CommandLineOptions options)
    {
        _options = options;
        _graphics = new GraphicsDeviceManager(this)
        {
            PreferredBackBufferWidth = options.Width,
            PreferredBackBufferHeight = options.Height,
            SynchronizeWithVerticalRetrace = options.ScreenshotPath is null,
            GraphicsProfile = GraphicsProfile.HiDef,
            PreferMultiSampling = true,
            PreferredDepthStencilFormat = DepthFormat.Depth24Stencil8,
        };
        _graphics.PreparingDeviceSettings += (_, e) => e.GraphicsDeviceInformation.PresentationParameters.MultiSampleCount = 4;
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
        _space = new RenderSpace(_world.Frame);

        var package = AircraftPackage.Load(Path.Combine(AppContext.BaseDirectory, "data", "aircraft", _options.Aircraft));
        _aircraft = AircraftEntity.Create(package, _world, new AtmosphereModel(), new WindModel(), msg => Console.WriteLine(msg));
        StartAt(_options.Start);
        foreach (var (name, value) in _options.Sets)
            _aircraft.Instance.Variables[name] = value;
        int steps = (int)(_options.SimSeconds / _clock.Step);
        for (int i = 0; i < steps; i++)
            _aircraft.Step(_clock.Step);

        _model = GltfModelLoader.Load(GraphicsDevice, package.ModelPath);
        _instance = new ModelInstance(_model);
        _animator = new PackageAnimator(_instance, package.Animations, _aircraft.Instance.Variables);

        _modelRenderer = new ModelRenderer(GraphicsDevice, Content.Load<Effect>("Shaders/Model"));
        _sky = new SkyRenderer(GraphicsDevice, Content.Load<Effect>("Shaders/Sky"));
        _skyLighting = new SkyLighting(GraphicsDevice);
        // Local mean solar time → UTC (longitude / 15° per hour), on today's date.
        double utcHours = _options.TimeOfDay - AirportReference.LongitudeDegrees / 15.0;
        _utc = DateTime.UtcNow.Date.AddHours(utcHours);
        _ground = new GroundPlane(GraphicsDevice, 60_000f);
        _runwayRenderer = new RunwayRenderer(GraphicsDevice, _runway, _world.Frame);
        _hud = new DebugHud(GraphicsDevice, Content.Load<SpriteFont>("Fonts/Hud"));
        _flightHud = new FlightDataHud(_aircraft.Instance.Variables);
        _input = new FlightInput(_aircraft.Instance.Variables);
        _showHud = !_options.NoHud;

        // ---- Clouds (workstream E hook) ----
        if (_options.Clouds is { } cloudSpec)
        {
            var atmosphere = _skyLighting.Atmosphere;
            _clouds = new CloudRenderer(GraphicsDevice, Content.Load<Effect>("Shaders/Clouds"))
            {
                Layers = CloudLayers.Parse(cloudSpec, _options.CloudSeed),
                GroundAltitude = (float)FieldElevation,
                SunIlluminance = (altitude, elevation) =>
                {
                    var t = atmosphere.SunTransmittance(altitude, new Vec3d(Math.Cos(elevation), 0, Math.Sin(elevation)))
                            * atmosphere.SunIntensity;
                    return new Vector3((float)t.R, (float)t.G, (float)t.B);
                },
            };
        }

        var orbit = new AircraftOrbitCamera();
        if (_options.Orbit is { } o)
        {
            orbit.Orbit.Yaw = MathHelper.ToRadians(o.YawDeg);
            orbit.Orbit.Pitch = MathHelper.ToRadians(o.PitchDeg);
            orbit.Orbit.Distance = o.Distance;
        }
        _cameras = [new ChaseCamera(), new CockpitCamera(new Vec3d(-3.3, -0.55, -0.6)), orbit];
        _camera = _options.Orbit is not null ? 2 : Array.FindIndex(_cameras, c => c.Name.Equals(_options.Camera, StringComparison.OrdinalIgnoreCase));
        if (_camera < 0) _camera = 0;
        UpdatePose();
    }

    private void StartAt(string start)
    {
        var v = _aircraft.Instance.Variables;
        var threshold = _runway.Threshold;
        switch (start)
        {
            case "approach":
            {
                // 10 NM final, 3° glide path, flaps 30, gear down, ~145 kt.
                var p = Offset(threshold, -18_520, 3 * Math.PI / 180 * 18_520 + FieldElevation);
                _aircraft.PlaceInAir(p, _runway.Heading, 145 * Units.KnotsToMps, -0.5 * Math.PI / 180, 55);
                v["controls.flaps.lever"] = 7;
                v["controls.gear.lever"] = 1;
                v["gear.position"] = 1;
                v["surfaces.flap.L.deg"] = v["surfaces.flap.R.deg"] = 30;
                v["surfaces.slat.L.pct"] = v["surfaces.slat.R.pct"] = 100;
                v["controls.stab_trim"] = 6.5;
                v["controls.throttle.1"] = v["controls.throttle.2"] = 0.55;
                break;
            }
            case "cruise":
                _aircraft.PlaceInAir(threshold with { Height = 10_668 }, _runway.Heading, 231, 2.2 * Math.PI / 180, 86);
                v["controls.stab_trim"] = 4.6;
                v["controls.throttle.1"] = v["controls.throttle.2"] = 0.84;
                break;
            default:
                _aircraft.PlaceOnGround(Offset(threshold, 120, 0), _runway.Heading);
                v["controls.parking_brake"] = 1;
                v["controls.stab_trim"] = 5.5;
                break;
        }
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
        _ground.Dispose();
        _runwayRenderer.Dispose();
        _hud.Dispose();
        _skyLighting.Dispose();
        _clouds?.Dispose();
    }

    protected override void Update(GameTime gameTime)
    {
        double dt = gameTime.ElapsedGameTime.TotalSeconds;
        var keyboard = Keyboard.GetState();
        if (keyboard.IsKeyDown(Keys.Escape))
            Exit();

        if (_options.ScreenshotPath is null)
        {
            _input.Update(keyboard, dt);
            if (_input.Pressed(keyboard, Keys.P)) _paused = !_paused;
            if (_input.Pressed(keyboard, Keys.H)) _showHud = !_showHud;
            if (_input.Pressed(keyboard, Keys.C)) _camera = (_camera + 1) % _cameras.Length;
            if (_input.Pressed(keyboard, Keys.R)) StartAt(keyboard.IsKeyDown(Keys.LeftShift) ? "approach" : "runway");
            if (_input.Pressed(keyboard, Keys.T)) _utc = _utc.AddMinutes(keyboard.IsKeyDown(Keys.LeftShift) ? -30 : 30);
            if (_input.Pressed(keyboard, Keys.F12)) SaveScreenshot(Path.Combine("screenshots", $"wingsim-{DateTime.Now:yyyyMMdd-HHmmss}.png"));
            _input.EndFrame(keyboard);
            UpdateMouse();
        }

        if (!_paused)
            _utc = _utc.AddSeconds(dt);
        int steps = _clock.Accumulate(dt, _paused ? 0 : 1);
        for (int i = 0; i < steps; i++)
            _aircraft.Step(_clock.Step);
        _aircraft.Frame(dt);

        UpdatePose();
        _cameras[_camera].Update(_pose, dt);
        _animator.Apply(_paused ? 0 : dt);
        _instance.UpdateTransforms();
        base.Update(gameTime);
    }

    private void UpdatePose()
    {
        // Interpolate between the last two physics states for smooth motion at any frame rate.
        double a = _clock.Alpha;
        var prev = _aircraft.PreviousState;
        var cur = _aircraft.State;
        var position = Vec3d.Lerp(prev.PositionEcef, cur.PositionEcef, a);
        var attitude = Quatd.Slerp(prev.BodyToEcef, cur.BodyToEcef, a);
        _pose = new AircraftPose(_space.ToRender(position), _space.BodyToRender(attitude), _aircraft.FlightModel.Mass.Cg);
    }

    private void UpdateSun(double dt)
    {
        // Sun seen from the camera position (render anchor frame → geodetic for the almanac).
        var camEcef = _space.Anchor.LocalToEcef(new Vec3d(_render.CameraPosition.X, -_render.CameraPosition.Z, _render.CameraPosition.Y));
        var geo = Wgs84.EcefToGeodetic(camEcef);
        var sun = SunPosition.Compute(_utc, geo.Latitude, geo.Longitude);
        _sunElevationDeg = sun.Elevation * MathUtil.RadToDeg;
        var sunEcef = Wgs84.NedToEcef(geo.Latitude, geo.Longitude).Rotate(sun.DirectionNed);
        var sunRender = Vector3.Normalize(_space.DirectionToRender(sunEcef));
        _skyLighting.Update(_render, sunRender, geo.Height, dt);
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
        var vp = GraphicsDevice.Viewport;
        var cam = _cameras[_camera];
        float fovScale = cam is CockpitCamera cockpit ? cockpit.FieldOfViewScale : 1f;
        _render.SetProjection(MathHelper.ToRadians(55) * fovScale, vp.AspectRatio, 0.1f, 200_000f);
        cam.Apply(_render);
        UpdateSun(gameTime.ElapsedGameTime.TotalSeconds);
        _cloudTime += _paused ? 0 : gameTime.ElapsedGameTime.TotalSeconds;
        _clouds?.Render(_render, _cloudTime); // workstream E hook: before the back buffer is drawn

        GraphicsDevice.Clear(ClearOptions.Target | ClearOptions.DepthBuffer | ClearOptions.Stencil, Color.Black, 1f, 0);
        _sky.Draw(_render);
        _modelRenderer.BeginFrame(_render);

        // Ground: world-anchored detail pattern; origin passed modulo the pattern period (double → float).
        var cp = _render.CameraPosition;
        var gridOrigin = new Vector3((float)(cp.X % 1000.0), 0, (float)(cp.Z % 1000.0));
        _modelRenderer.SetGroundDetail(1f, gridOrigin);
        _ground.Draw(_modelRenderer, _render.Relative(new Vec3d(cp.X, 0, cp.Z)));
        _modelRenderer.SetGroundDetail(0.35f, gridOrigin);
        _runwayRenderer.Draw(_modelRenderer, _render);
        _modelRenderer.SetGroundDetail(0f, Vector3.Zero);

        // ---- Clouds (workstream E hook): cloud shadow on the ground, then the clouds over the scene;
        // dense cloud writes depth so the aircraft behind it is hidden. ----
        if (_clouds is not null)
        {
            float sunOnGround = Luminance(_render.SunColor) * MathF.Max(_render.SunDirection.Y, 0f) / MathF.PI;
            // Light scattered by the clouds themselves keeps shadows from going black (not in SkyAmbient yet).
            _clouds.DrawGroundShadow(_render, MathF.Min(0.6f, sunOnGround / (sunOnGround + Luminance(_render.SkyAmbient) + 1e-6f)));
            _clouds.Composite(_render, CloudCompositeMode.ToneMappedLdr, writeDepth: true);
        }

        // Aircraft: model (glTF) → body (datum) → about the CG → render orientation → camera-relative.
        var cg = _pose.CgDatum;
        var modelToRender = Frames.ModelToBody
                            * Matrix.CreateTranslation(new Vector3((float)-cg.X, (float)-cg.Y, (float)-cg.Z))
                            * _pose.BodyToRender
                            * Matrix.CreateTranslation(_render.Relative(_pose.CgRender));
        float groundY = _render.Relative(new Vec3d(0, 0.08, 0)).Y;
        var shadow = Matrix.CreateShadow(_render.SunDirection, new Plane(Vector3.Up, -groundY));
        _modelRenderer.DrawShadow(_instance, modelToRender, shadow, new Vector4(0, 0, 0, 0.45f));
        _modelRenderer.Draw(_instance, modelToRender);

        _frameMs = _frameTimer.Elapsed.TotalMilliseconds;
        double dt = gameTime.ElapsedGameTime.TotalSeconds;
        if (dt > 0)
            _fps = _fps * 0.95 + 0.05 / dt;
        if (_showHud)
            DrawHud();

        base.Draw(gameTime);

        if (_options.ScreenshotPath is not null)
        {
            // Workstream E: average frame time of the second half of the run (GPU bound, vsync off).
            if (_frames == _options.ScreenshotFrames / 2) _benchTimer.Restart();
            else if (_frames > _options.ScreenshotFrames / 2) _benchFrames++;
        }

        if (_options.ScreenshotPath is { } path && ++_frames >= _options.ScreenshotFrames)
        {
            if (_benchFrames > 0)
                Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                    $"Average frame time over {_benchFrames} frames: {_benchTimer.Elapsed.TotalMilliseconds / _benchFrames:0.00} ms"));
            SaveScreenshot(path);
            Exit();
        }
    }

    private void DrawHud()
    {
        var t = _hud.Text;
        t.Append(CultureInfo.InvariantCulture,
            $"WingSim - {_aircraft.Package.Manifest.Name}   {_fps:0} fps  draw {_frameMs:0.0} ms  sim {_clock.Time:0.0} s  cam {_cameras[_camera].Name}{(_paused ? "  [PAUSED]" : "")}\n");
        double localHours = (_utc.TimeOfDay.TotalHours + AirportReference.LongitudeDegrees / 15.0 + 24) % 24;
        t.Append(CultureInfo.InvariantCulture, $"Local time {(int)localHours:00}:{(int)(localHours % 1 * 60):00} (T/Shift+T +/-30 min)   sun elevation {_sunElevationDeg:0.0}°   exposure {_render.Exposure:0.00}\n");
        t.Append(FlightInput.Help).Append("\n\n");
        _flightHud.Compose(t);
        _hud.Draw(new Vector2(16, 12));
    }

    private static float Luminance(Vector3 c) => 0.2126f * c.X + 0.7152f * c.Y + 0.0722f * c.Z;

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
