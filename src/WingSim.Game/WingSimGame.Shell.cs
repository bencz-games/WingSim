using System.Diagnostics;
using System.Globalization;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using WingSim.Core.Mathematics;
using WingSim.Engine.Graphics.Clouds;
using WingSim.Engine.Graphics.Post;
using WingSim.Engine.Input.Bindings;
using WingSim.Engine.Settings;
using WingSim.Engine.UI.Core;
using WingSim.Engine.UI.Rendering;
using WingSim.Engine.UI.Text;
using WingSim.Environment.Celestial;
using WingSim.Environment.Weather;
using WingSim.Game.Menus;
using WingSim.World.Airports;

namespace WingSim.Game;

/// <summary>The menus' view of the simulator (<see cref="ISimulatorShell"/>), settings and UI captures; thumbnails through <see cref="ThumbnailService"/>.</summary>
public sealed partial class WingSimGame : ISimulatorShell
{
    private SdfFontSet _fonts = null!;
    private UiBatch _uiBatch = null!;
    private UiContext? _ui;
    private UiBackdrop _backdrop = null!;
    private MenuSystem _menus = null!;
    private readonly Stopwatch _uiTimer = new();
    private double _uiMs;
    private long _uiBytes;
    private ThumbnailService _thumbnails = null!;
    private bool _cmdFly, _cmdResume, _cmdSetup, _cmdQuit, _cmdPreview, _cmdLocation, _cmdTime, _cmdWeather, _cmdGraphics, _cmdSave, _cmdBindings;
    private int _shotStage, _shotCounter;
    private int _menuDumpStart = -1;                    // --ui-screenshot --dump-frames: _shotCounter of the first recorded frame
    private readonly Stopwatch _menuSettleWatch = new(); // how long the recording has waited for the preview's terrain
    // The recorded frames' wall time (reported: the read-back and the PNG write take ~0.27 s a frame; the preview itself
    // advances 1/60 s per recorded frame, CaptureController.FrameStep).
    private readonly Stopwatch _menuRecordWatch = new();
    private DisplayResolution[] _resolutions = [];

    private void CreateMenus()
    {
        var watch = Stopwatch.StartNew();
        _fonts = SdfFontSet.Load(GraphicsDevice, Path.Combine(AppContext.BaseDirectory, "Content", "Fonts"), Icons.All,
            Path.Combine(CacheDirectory, "ui"), Console.WriteLine);
        Console.WriteLine($"UI fonts ready in {watch.ElapsedMilliseconds} ms");
        _uiBatch = new UiBatch(GraphicsDevice, Content.Load<Effect>("Shaders/Ui"), _fonts);
        _ui = new UiContext(_uiBatch);
        _backdrop = new UiBackdrop(GraphicsDevice, Content.Load<Effect>("Shaders/UiBlur"));
        _resolutions = GraphicsAdapter.DefaultAdapter.SupportedDisplayModes
            .Where(m => m.Width >= 1280 && m.Height >= 720)
            .Select(m => new DisplayResolution(m.Width, m.Height))
            .Distinct()
            .OrderBy(r => r.Width).ThenBy(r => r.Height)
            .ToArray();
        if (_resolutions.Length == 0)
            _resolutions = [new DisplayResolution(1600, 900), new DisplayResolution(1920, 1080)];
        _thumbnails = new ThumbnailService(GraphicsDevice, _aircraftList, CacheDirectory);
        _menus = new MenuSystem(this, _ui);
        foreach (var entry in _aircraftList)
        {
            if (entry.Flyable)
                _thumbnails.Load(entry.Id);
        }
    }

    private void DisposeMenus()
    {
        _thumbnails?.Dispose();
        _backdrop?.Dispose();
        _uiBatch?.Dispose();
        _fonts?.Dispose();
    }

    /// <summary>UI scale: the design is 900 units tall; the user's scale multiplies it.</summary>
    private float UiScale(int height) =>
        Math.Max(0.6f, height / 900f * (_options.Automation ? 1f : _settings.Interface.UiScale));

    private void DrawMenus(float dt)
    {
        if (!_menus.Visible || _ui is null)
            return;
        long before = GC.GetAllocatedBytesForCurrentThread();
        _uiTimer.Restart();
        GraphicsDevice.SetRenderTarget(_offscreen);
        _uiBatch.Begin(OutputWidth, OutputHeight, UiScale(OutputHeight), _backdrop.Blurred);
        _ui.BeginFrame(dt, _input.Keyboard, IsActive && !GlitchInputFrozen);
        long afterInput = GC.GetAllocatedBytesForCurrentThread();
        _menus.Draw();
        _ui.EndFrame();
        long afterBuild = GC.GetAllocatedBytesForCurrentThread();
        _uiBatch.End();
        double ms = _uiTimer.Elapsed.TotalMilliseconds;
        long after = GC.GetAllocatedBytesForCurrentThread();
        _uiBytes = after - before;
        _uiSamples[_uiSampleIndex] = ms;
        _uiAllocSamples[_uiSampleIndex] = (afterInput - before, afterBuild - afterInput, after - afterBuild);
        _uiSampleIndex = (_uiSampleIndex + 1) % _uiSamples.Length;
        _uiMs = Median(_uiSamples);
    }

    private readonly double[] _uiSamples = new double[120];
    private readonly double[] _uiSorted = new double[120];
    private readonly (long Input, long Build, long Submit)[] _uiAllocSamples = new (long, long, long)[120];
    private int _uiSampleIndex;

    /// <summary>Median of the last frames' UI times (robust against GC pauses and driver stalls).</summary>
    private double Median(double[] samples)
    {
        Array.Copy(samples, _uiSorted, samples.Length);
        Array.Sort(_uiSorted);
        return _uiSorted[_uiSorted.Length / 2];
    }

    private void OpenPauseMenu()
    {
        _mode = Mode.Paused;
        _setup.Utc = _utc;
        _menus.Show(MenuScreen.Pause);
    }

    /// <summary>Runs what the menus asked for during the last frame (between frames, on the main thread).</summary>
    private void ProcessMenuCommands()
    {
        if (_cmdQuit)
        {
            _cmdQuit = false;
            Exit();
            return;
        }
        if (_cmdGraphics)
        {
            _cmdGraphics = false;
            ApplyGraphicsSettings(initial: false);
        }
        if (_cmdBindings)
        {
            _cmdBindings = false;
            _input.Bindings = _bindings;
            _inputHelp = InputHelp.Compose(_bindings);
        }
        if (_cmdSave)
        {
            _cmdSave = false;
            SaveSettings();
        }
        if (_cmdLocation)
        {
            _cmdLocation = false;
            if (_mode == Mode.Setup)
            {
                // Another airport: its world builds in the background (layout, OSM, terrain) and is installed
                // when ready; meanwhile the preview stays where it is.
                if (!WorldMatches(_setup.Airport))
                    BuildWorldInBackground(_setup.Airport, _setup.Runways);
                else if (_aircraft is not null)
                    PlaceForPreview(_aircraft, _gameWorld);
                _frame.InvalidateHistory();
            }
        }
        if (_cmdPreview)
        {
            _cmdPreview = false;
            if (_mode == Mode.Setup)
                StartPreview();
        }
        if (_cmdTime)
        {
            _cmdTime = false;
            OnTimeEdited();
        }
        if (_cmdWeather)
        {
            _cmdWeather = false;
            OnWeatherEdited();
        }
        if (_cmdResume)
        {
            _cmdResume = false;
            if (_mode == Mode.Paused)
            {
                _mode = Mode.Flying;
                _menus.Show(MenuScreen.None);
                _input.Suppress();
            }
        }
        if (_cmdSetup)
        {
            _cmdSetup = false;
            if (_mode == Mode.Paused)
            {
                _mode = Mode.Setup;
                _setup.Utc = _utc;
                _menus.Show(MenuScreen.Setup);
                if (_aircraft is not null && _aircraft.Package.Id == _setup.AircraftId)
                    PlaceForPreview(_aircraft, _gameWorld);
                else
                    StartPreview();
                _frame.InvalidateHistory();
            }
        }
        if (_cmdFly)
        {
            _cmdFly = false;
            BeginFly();
        }
    }

    // ---- Settings ------------------------------------------------------------------------------------------------

    private void CreateCloudRenderer()
    {
        if (_options.Automation && _options.Clouds is null && _options.Weather is null)
            return; // --clouds none
        var atmosphere = _skyLighting.Atmosphere;
        _clouds = new CloudRenderer(GraphicsDevice, Content.Load<Effect>("Shaders/Clouds"), _cloudSettings)
        {
            // Direct sun (lux) at any altitude: lit cloud tops after ground sunset, pink sunsets.
            SunIlluminance = (altitude, elevation) =>
            {
                var t = atmosphere.SunTransmittance(altitude, new Vec3d(Math.Cos(elevation), 0, Math.Sin(elevation)))
                        * Photometry.SolarIlluminance;
                return new Vector3((float)t.R, (float)t.G, (float)t.B);
            },
        };
        _frame.Volumetrics = _clouds;
        if (_options.PipelineStatistics)
        {
            _clouds.PipelineStatistics = (technique, statistics) =>
            {
                foreach (var s in statistics)
                    Console.WriteLine($"Pipeline statistics: Clouds {technique}, {s.Executable}: {s.Name} = {s.Value}");
            };
        }
    }

    /// <summary>
    /// Applies the graphics settings (command-line switches win in automation runs). Display mode and resolution
    /// changes go through <see cref="GraphicsDeviceManager.ApplyChanges"/>; everything else is live.
    /// </summary>
    private void ApplyGraphicsSettings(bool initial)
    {
        var g = _settings.Graphics;
        bool cli = _options.Automation;
        // Automation runs ignore the user's settings: they use the --quality preset (High by default).
        var quality = g;
        if (cli || _options.Quality is not null)
        {
            quality = new GraphicsSettings();
            GraphicsPresets.Apply(quality, _options.Quality ?? QualityPreset.High);
        }
        _frame.Settings.AntiAliasing = cli || _options.Given("--aa") ? _options.AntiAliasing : g.AntiAliasing;
        _frame.Settings.Upscaler = cli || _options.Given("--upscaler") ? _options.Upscaler : g.Upscaler;
        // The pixel checks compare colour with the linear depth, so they force scale 1 over the preset.
        _frame.Settings.RenderScale = _options.Given("--render-scale") || _options.CheckHaze || _options.CheckGhosts is not null
            ? _options.RenderScale : quality.RenderScale;
        if (_options.Sharpen is { } sharpen)
            _frame.Settings.TaaSharpness = sharpen;
        // Display transform overrides (colour science): command line only.
        if (_options.Tonemap is { } tonemap)
            _frame.Settings.Tonemapper = tonemap;
        if (_options.Look is { } look)
            _frame.Settings.Look = look;
        if (_options.WhiteBalance is { } whiteBalance)
            _frame.Settings.WhiteBalance = whiteBalance;
        _frame.Settings.FixedEv100 = _options.FixedEv100;
        _frame.LightGlare = _options.Glare ?? (cli ? WingSim.Engine.Graphics.Lights.LightGlare.Camera : g.LightGlare);

        var cloudQuality = quality.CloudQuality;
        if (_options.CloudReferenceRows is { } referenceRows)
            (_cloudSettings.ResolutionDivisor, _cloudSettings.MarchBlockTexels, _cloudSettings.DetailRows, _cloudSettings.TemporalHistory) =
                (1, 1, referenceRows, _options.CloudReferenceHistory);
        _cloudSettings.StepsPerLayer = cloudQuality switch
        {
            CloudQuality.Low => 32f,
            CloudQuality.Medium => 48f,
            CloudQuality.Ultra => 96f,
            _ => 56f,
        };
        // Weather medium march (fog, shafts, crepuscular rays): its long-range march costs ~1.8 ms at 16 steps
        // (GTX 1050 Ti, 1600×900) in any weather with sunlit cloud gaps.
        (_atmosphereSettings.Steps, _atmosphereSettings.LongSteps, _atmosphereSettings.Divisor) = cloudQuality switch
        {
            CloudQuality.Low => (6, 8, 4),
            CloudQuality.Medium => (6, 10, 4),
            CloudQuality.Ultra => (8, 16, 2),
            _ => (8, 10, 4),
        };
        if (!_options.Lighting.Contains("noshadows", StringComparison.OrdinalIgnoreCase))
        {
            var shadows = quality.ShadowQuality;
            _frame.Lighting.Shadows = shadows != ShadowQuality.Off;
            _frame.Lighting.FocusMapSize = shadows switch { ShadowQuality.Low => 1024, ShadowQuality.Medium => 1536, _ => 2048 };
        }
        if (!_options.Lighting.Contains("nolocalshadows", StringComparison.OrdinalIgnoreCase))
        {
            // Shadow maps of the local lights on the aircraft (floodlights, its own landing/taxi lamps): one from Medium.
            _frame.Lighting.LocalShadowSlots = quality.ShadowQuality switch
            {
                ShadowQuality.Off or ShadowQuality.Low => 0,
                ShadowQuality.Medium => 1,
                _ => WingSim.Engine.Graphics.Lighting.LocalShadows.MaxSlots,
            };
            // The aircraft's own lamps too wherever there is a slot: without a map a lamp lights through the airframe.
            _lampShadows = _frame.Lighting.LocalShadowSlots > 0 || _options.Lighting.Contains("lampshadows", StringComparison.OrdinalIgnoreCase);
            _frame.Lighting.LampShadows = _lampShadows;
            _frame.Lighting.LocalShadowSize = quality.Preset == QualityPreset.Ultra ? 1024 : quality.ShadowQuality == ShadowQuality.Medium ? 512 : 768;
        }
        if (!_options.Lighting.Contains("noao", StringComparison.OrdinalIgnoreCase))
            _frame.Lighting.AmbientOcclusion = quality.AmbientOcclusion;
        _terrainPixelsPerCell = GraphicsPresets.TerrainPixelsPerCell(quality.TerrainDetail);
        _cityDetail = _options.City ?? quality.CityDetail;
        if (_gameWorld?.Globe is { } globe)
            globe.Lod.PixelsPerCell = _terrainPixelsPerCell;

        if (cli)
            return;
        bool vsync = _options.Given("--vsync") ? _options.VSync : g.VSync;
        var display = GraphicsAdapter.DefaultAdapter.CurrentDisplayMode;
        bool changed = _graphics.SynchronizeWithVerticalRetrace != vsync;
        _graphics.SynchronizeWithVerticalRetrace = vsync;
        switch (g.WindowMode)
        {
            case WindowMode.Fullscreen:
                changed |= !_graphics.IsFullScreen || !_graphics.HardwareModeSwitch;
                _graphics.HardwareModeSwitch = true;
                _graphics.IsFullScreen = true;
                SetSize(g.Width > 0 ? g.Width : display.Width, g.Height > 0 ? g.Height : display.Height);
                break;
            case WindowMode.Borderless:
                changed |= !_graphics.IsFullScreen || _graphics.HardwareModeSwitch;
                _graphics.HardwareModeSwitch = false;
                _graphics.IsFullScreen = true;
                SetSize(display.Width, display.Height);
                break;
            default:
                changed |= _graphics.IsFullScreen;
                _graphics.IsFullScreen = false;
                if (!_options.Given("--size"))
                    SetSize(g.Width > 0 ? g.Width : _options.Width, g.Height > 0 ? g.Height : _options.Height);
                break;
        }
        if (changed || !initial)
            _graphics.ApplyChanges();

        void SetSize(int w, int h)
        {
            changed |= _graphics.PreferredBackBufferWidth != w || _graphics.PreferredBackBufferHeight != h;
            _graphics.PreferredBackBufferWidth = w;
            _graphics.PreferredBackBufferHeight = h;
        }
    }

    private void SaveSettings()
    {
        if (_settingsPath is null)
            return;
        try
        {
            _settings.Controls.Bindings = _bindings.ToDocument();
            _settings.Save(_settingsPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.WriteLine($"Settings not saved: {ex.Message}");
        }
    }

    // ---- ISimulatorShell -----------------------------------------------------------------------------------------

    FlightSetup ISimulatorShell.Setup => _setup;
    UserSettings ISimulatorShell.Settings => _settings;
    UnitSystem ISimulatorShell.Units => _units;
    IReadOnlyList<AircraftEntry> ISimulatorShell.Aircraft => _aircraftList;
    IReadOnlyList<WeatherPreset> ISimulatorShell.WeatherPresets => _weatherPresets;
    IAirportCatalog ISimulatorShell.Airports => _airports;
    IRealWeatherSource? ISimulatorShell.RealWeather => RealWeatherSource;

    string? ISimulatorShell.AppliedMetar => AppliedMetar;
    string? ISimulatorShell.WeatherFieldStatus => WeatherFieldStatus;
    FlightDynamics.Performance.TakeoffResult? ISimulatorShell.TakeoffPlan => CurrentTakeoffPlan();
    Simulation.Performance.TakeoffWeather ISimulatorShell.TakeoffWeather => CurrentTakeoffWeather(_setup);
    InputFrame ISimulatorShell.Input => _input;
    InputBindings ISimulatorShell.Bindings => _bindings;
    IReadOnlyList<DisplayResolution> ISimulatorShell.Resolutions => _resolutions;
    bool ISimulatorShell.InFlight => _mode is Mode.Paused or Mode.Flying || (_mode == Mode.Loading && _modeBeforeLoading == Mode.Paused);
    string? ISimulatorShell.SceneAircraftId => _aircraft?.Package.Id;
    Simulation.AircraftEntity? ISimulatorShell.SceneAircraft => _aircraft;
    Engine.Input.CockpitLayout? ISimulatorShell.Cockpit => _flightInput?.Cockpit;
    bool ISimulatorShell.PreviewLoading => _previewTask is not null;
    string? ISimulatorShell.AircraftError => _aircraftError;
    LoadProgress ISimulatorShell.Progress => _progress;
    (double FrameMs, double UiMs, long UiBytes) ISimulatorShell.Diagnostics => (_frameMs, _uiMs, _uiBytes);

    void ISimulatorShell.AircraftSelectionChanged()
    {
        _aircraftError = null;
        _cmdPreview = true;
    }

    void ISimulatorShell.LocationChanged() => _cmdLocation = true;
    void ISimulatorShell.TimeChanged() => _cmdTime = true;

    void ISimulatorShell.WeatherChanged()
    {
        _cmdWeather = true;
        _setup.WeatherCustomised = true;
    }

    void ISimulatorShell.Fly() => _cmdFly = true;
    void ISimulatorShell.ResumeFlight() => _cmdResume = true;
    void ISimulatorShell.OpenFlightSetup() => _cmdSetup = true;
    void ISimulatorShell.Quit() => _cmdQuit = true;

    void ISimulatorShell.SettingsChanged(bool graphics)
    {
        _cmdGraphics |= graphics;
        _cmdSave = true;
    }

    void ISimulatorShell.BindingsChanged()
    {
        _cmdBindings = true;
        _cmdSave = true;
    }

    // ---- Thumbnails (ThumbnailService) -------------------------------------------------------------------------------

    UiImage? ISimulatorShell.ThumbnailOf(string aircraftId) => _thumbnails.Find(aircraftId);

    /// <summary>Thumbnail GPU work at the frame's work point (Update, before any drawing).</summary>
    private void ProcessThumbnailReadback() =>
        _thumbnails.ProcessPending(_thumbnails.ReadbackPending ? _backdrop.SceneTarget(OutputWidth, OutputHeight) : null);

    /// <summary>Asks for a capture of the preview when the aircraft has neither a package nor a cached thumbnail.</summary>
    private void RequestThumbnail()
    {
        if (_aircraft is null || (_options.Automation && _options.UiScreenshot is null))
            return;
        _thumbnails.Request(_aircraft.Package.Id);
    }

    /// <summary>Takes a requested preview capture once it is due (flight setup only).</summary>
    private void CaptureThumbnailIfDue()
    {
        if (_mode != Mode.Setup || _aircraft is null || _model is null)
            return;
        if (!_thumbnails.CaptureDue(_aircraft.Package.Id, (float)TargetElapsedTime.TotalSeconds))
            return;
        _thumbnails.Capture(_backdrop.SceneTarget(OutputWidth, OutputHeight), _render, _pose.CgRender,
            (_model.Bounds.Max - _model.Bounds.Min).Length() * 0.5f);
    }

    // ---- --ui-screenshot ---------------------------------------------------------------------------------------------

    private int _raceSaved, _raceUploadFrames;

    /// <summary>
    /// Regression run for loads racing each other (the user picks aircraft and presses Fly while previews are
    /// still streaming): selects other aircraft in quick succession, flies before the last preview finished,
    /// saves frames of the loading screen (<c>&lt;screenshot&gt;-loadN.png</c>) and the first flying frame, and
    /// reports the longest frame while loading.
    /// </summary>
    private void UpdateLoadRace(string screen)
    {
        string first = _setup.AircraftId;
        var others = _aircraftList.Where(a => a.Flyable && a.Id != first).Select(a => a.Id).ToArray();
        int[] picks = screen == "rapid-select-fly" ? [10, 14, 18, 22, 26] : [10];
        int flyAt = screen == "rapid-select-fly" ? 30 : 40;
        for (int i = 0; i < picks.Length; i++)
        {
            if (_shotCounter == picks[i] && others.Length > 0)
            {
                _setup.AircraftId = others[i % others.Length];
                ((ISimulatorShell)this).AircraftSelectionChanged();
                Console.WriteLine($"Selected {_setup.AircraftId} (preview loading: {_previewTask is not null})");
            }
        }
        if (_shotCounter == flyAt)
        {
            Console.WriteLine($"Fly with {_setup.AircraftId} while its preview is {(_previewTask is null ? "done" : "still loading")}");
            ((ISimulatorShell)this).Fly();
            _loadWatch.Restart();
            _shotWatch.Restart();
            _longestLoadingFrame = 0;
            return;
        }
        if (_shotCounter < flyAt)
            return;
        double frameMs = _shotWatch.Elapsed.TotalMilliseconds;
        _shotWatch.Restart();
        string stem = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(_options.ScreenshotPath ?? "ui.png"))!,
            Path.GetFileNameWithoutExtension(_options.ScreenshotPath ?? "ui"));
        if (_mode == Mode.Loading)
        {
            _longestLoadingFrame = Math.Max(_longestLoadingFrame, frameMs);
            // The frames right after a batch of GPU uploads are the ones a stale binding would corrupt.
            if (_uploadsThisFrame > 0 && ++_raceUploadFrames % 4 == 1 && _raceSaved < 8)
                _capture.SaveScreenshot(FormattableString.Invariant($"{stem}-load{_raceSaved++}.png"));
            if (_shotCounter < 20_000)
                return;
        }
        if (_mode == Mode.Setup && _shotCounter > flyAt + 5)
        {
            Console.WriteLine($"Load failed, back on the setup screen: {_progress.Error}");
            Exit();
            return;
        }
        if (_mode != Mode.Flying)
            return;
        if (_shotStage == 0)
        {
            Console.WriteLine(FormattableString.Invariant(
                $"Flying {_aircraft?.Package.Id} after {_loadWatch.Elapsed.TotalSeconds:0.0} s; longest frame while loading {_longestLoadingFrame:0} ms; {_raceSaved} loading frames saved"));
            _shotStage = 1;
            _shotCounter = 1_000_000;
        }
        if (_shotCounter < 1_000_060)
            return;
        _capture.SaveScreenshot(_options.ScreenshotPath ?? $"ui-{screen}.png");
        Console.WriteLine(LightReport());
        Exit();
    }

    private string[] _changeSequence = [];
    private int _sequenceIndex = -1, _sequenceLoadFrames;

    /// <summary>
    /// Regression run: in flight, changes aircraft through the pause menu to every other installed package in turn,
    /// saving three loading-screen frames of each change (the first, and right after upload batches) and a flying frame
    /// of each aircraft, with the load time and the longest frame of each change.
    /// </summary>
    private void UpdateChangeSequence()
    {
        string stem = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(_options.ScreenshotPath ?? "ui.png"))!,
            Path.GetFileNameWithoutExtension(_options.ScreenshotPath ?? "ui"));
        double frameMs = _shotWatch.Elapsed.TotalMilliseconds;
        _shotWatch.Restart();
        if (_sequenceIndex < 0)
        {
            // Wait for the preview, then fly the first aircraft.
            if (_aircraft is null || _previewTask is not null)
                return;
            string first = _setup.AircraftId;
            _changeSequence = _aircraftList.Where(a => a.Flyable && a.Id != first).Select(a => a.Id).ToArray();
            BeginFly();
            _sequenceIndex = 0;
            _shotCounter = 0;
            return;
        }
        if (_mode != Mode.Flying)
            _shotCounter = 0; // count the flying frames only
        if (_mode == Mode.Loading)
        {
            _longestLoadingFrame = Math.Max(_longestLoadingFrame, frameMs);
            if ((++_sequenceLoadFrames == 2 || (_uploadsThisFrame > 0 && _sequenceLoadFrames % 5 == 0)) && _raceSaved < 3)
                _capture.SaveScreenshot(FormattableString.Invariant($"{stem}-{_setup.AircraftId}-load{_raceSaved++}.png"));
            return;
        }
        if (_mode == Mode.Setup)
        {
            Console.WriteLine($"Load of {_setup.AircraftId} failed: {_progress.Error}");
            Exit();
            return;
        }
        if (_mode != Mode.Flying || _shotCounter < 90)
            return;
        if (_sequenceLoadFrames > 0)
            Console.WriteLine(FormattableString.Invariant(
                $"{_aircraft?.Package.Id}: loaded in {_loadWatch.Elapsed.TotalSeconds:0.0} s, longest frame while loading {_longestLoadingFrame:0} ms"));
        _capture.SaveScreenshot(FormattableString.Invariant($"{stem}-{_aircraft?.Package.Id}-flying.png"));
        if (_sequenceIndex >= _changeSequence.Length)
        {
            Exit();
            return;
        }
        // Pause, pick the next aircraft, load it in flight.
        OpenPauseMenu();
        _setup.AircraftId = _changeSequence[_sequenceIndex++];
        BeginFly();
        _loadWatch.Restart();
        _longestLoadingFrame = 0;
        _sequenceLoadFrames = 0;
        _raceSaved = 0;
        _shotCounter = 0;
    }

    private readonly Stopwatch _shotWatch = new(), _loadWatch = new();
    private double _longestLoadingFrame;

    /// <summary>
    /// <c>--ui-screenshot setup-takeoff-oat</c>: the take-off page as set up (<c>&lt;screenshot&gt;-before.png</c>), then the
    /// temperature raised to 35 °C (or <c>--ui-search</c> °C) through the weather page's own path, and the page again once the
    /// plan has followed (the final screenshot). Both plans and the preview aircraft's FMC entries are printed.
    /// Returns true while the sequence holds the final capture back.
    /// </summary>
    private bool UpdateTakeoffTemperatureShots()
    {
        if (_shotCounter == 240)
        {
            string stem = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(_options.ScreenshotPath ?? "ui.png"))!,
                Path.GetFileNameWithoutExtension(_options.ScreenshotPath ?? "ui-setup-takeoff-oat"));
            PrintTakeoffPlan("before");
            _capture.SaveScreenshot(stem + "-before.png");
            double oat = double.TryParse(_options.UiSearch, NumberStyles.Float, CultureInfo.InvariantCulture, out double c) ? c : 35;
            _setup.Weather = _setup.Weather with { SurfaceTemperatureC = oat, DewPointC = Math.Min(_setup.Weather.DewPointC, oat) };
            ((ISimulatorShell)this).WeatherChanged(); // as the weather page's temperature stepper does
            return true;
        }
        if (_shotCounter < 360)
            return true;
        if (_shotCounter == 360)
            PrintTakeoffPlan("after");
        return false;
    }

    private readonly List<(double T, Vector4 Meter, double SunDeg, int Sky)> _timeChange = [];
    private long _timeChangeStart;

    /// <summary>
    /// <c>--ui-screenshot setup-time-change</c>: the time page as set up (<c>&lt;screenshot&gt;-before.png</c>), then the time
    /// moved by <c>--ui-search</c> hours (default +4: early afternoon to dusk) through the time page's own path. For 12 s
    /// the sun's elevation and the exposure meter (adapted EV100 and the target it adapts to) are read back every frame;
    /// the console prints when the sun reached its final elevation (within 0.05°) and when the adapted exposure last
    /// trailed its target by more than 0.1 EV: what a user sees as the picture catching up with the edit. Returns true
    /// while the capture is held back.
    /// </summary>
    private bool UpdateTimeChangeShots()
    {
        if (_shotCounter < 600)
            return true;
        if (_shotCounter == 600)
        {
            string stem = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(_options.ScreenshotPath ?? "ui.png"))!,
                Path.GetFileNameWithoutExtension(_options.ScreenshotPath ?? "ui-setup-time-change"));
            _capture.SaveScreenshot(stem + "-before.png");
            double hours = double.TryParse(_options.UiSearch, NumberStyles.Float, CultureInfo.InvariantCulture, out double h) ? h : 4;
            _setup.Utc = _setup.Utc.AddHours(hours);
            ((ISimulatorShell)this).TimeChanged(); // as the time page's slider and buttons do
            _timeChangeStart = Stopwatch.GetTimestamp();
            _timeChange.Clear();
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"Time change: {hours:+0.0;-0.0} h, sun {_skyLighting.SunElevation * 180 / Math.PI:0.0}°, EV100 {_frame.ReadAdaptedEv():0.00}"));
            return true;
        }
        double t = Stopwatch.GetElapsedTime(_timeChangeStart).TotalSeconds;
        if (t < 12)
        {
            _timeChange.Add((t, _frame.ReadMeter(), _skyLighting.SunElevation * 180 / Math.PI, _render.SkyTableVersion));
            return true;
        }
        if (_timeChange.Count > 0)
        {
            double finalSun = _timeChange[^1].SunDeg, sunAt = 0, lagAt = 0;
            var trace = new System.Text.StringBuilder("Time change: t / sun / EV100 adapted→target");
            double next = 0;
            int sky = _timeChange[0].Sky;
            foreach (var (time, meter, sun, version) in _timeChange)
            {
                if (version != sky)
                {
                    trace.Append(CultureInfo.InvariantCulture, $" | sky table #{version} at {time:0.00}s");
                    sky = version;
                }
                if (Math.Abs(sun - finalSun) > 0.05)
                    sunAt = time;
                if (Math.Abs(meter.X - meter.W) > 0.1f)
                    lagAt = time;
                if (time >= next)
                {
                    trace.Append(CultureInfo.InvariantCulture, $" | {time:0.0}s {sun:0.0}° {meter.X:0.00}→{meter.W:0.00}");
                    next = time + 1;
                }
            }
            Console.WriteLine(trace.ToString());
            var bins = new System.Text.StringBuilder("Time change: adapted EV100 range per 0.5 s");
            for (double b0 = 0; b0 < 12; b0 += 0.5)
            {
                float lo = float.MaxValue, hi = float.MinValue;
                foreach (var (time, meter, _, _) in _timeChange)
                {
                    if (time >= b0 && time < b0 + 0.5)
                    {
                        lo = Math.Min(lo, meter.X);
                        hi = Math.Max(hi, meter.X);
                    }
                }
                if (hi >= lo)
                    bins.Append(CultureInfo.InvariantCulture, $" | {b0:0.0}s {hi - lo:0.00}");
            }
            Console.WriteLine(bins.ToString());
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"Time change: sun {finalSun:0.0}° reached {sunAt:0.00} s after the edit; exposure within 0.1 EV of its target from {lagAt:0.00} s ({_timeChange.Count} frames read)"));
            _timeChange.Clear();
        }
        return false;
    }

    private readonly long[] _globeFrameStamps = new long[121];
    private bool _globePicked;
    private int _globeHold;
    private long _globeMaxAllocated;

    /// <summary>
    /// <c>--ui-screenshot setup-globe…</c>: holds the frame count until the globe's imagery has settled (the first run builds
    /// the base map), measures the 120 frames before the capture (frame interval, and the GPU sections with
    /// <c>--gpu-timing</c>), and for <c>setup-globe-pick</c> selects <c>--ui-search</c>'s airport through the globe (the
    /// marker under its projected position, as a click would) and prints the start it gives next to the search's.
    /// Returns true while the capture is held back.
    /// </summary>
    private bool UpdateGlobeShots(string screen)
    {
        bool settled = _globeImagery is { BaseMapReady: true, Idle: true } && _menus.Globe.Layout is not null && !_menus.Globe.Camera.Flying
                       && (_globeRelief?.Idle ?? true) && WorldMatches(_setup.Airport)
                       && (!_options.RealWeather || CurrentTakeoffWeather(_setup).Source != Simulation.Performance.TakeoffWeatherSource.MetarPending);
        if (_shotCounter < 100)
            return true;
        if (!settled && _globeHold < 6000)
        {
            _globeHold++;
            _shotCounter = 100; // held until the imagery has settled (at most 6 000 frames)
            return true;
        }
        if (screen == "setup-globe-pick" && !_globePicked)
        {
            _globePicked = true;
            PickThroughGlobe();
            _shotCounter = 100;
            return true;
        }
        if (screen == "setup-globe-search" && !_globePicked)
        {
            // A search result chosen as the list's click does: the globe flies there (the capture waits for the flight).
            _globePicked = true;
            string query = _options.UiSearch ?? "innsbruck";
            var results = _airports.Search(query, 1);
            if (results.Count > 0)
            {
                _menus.Location.SelectAirport(results[0]);
                Console.WriteLine($"Search '{query}': {results[0].Ident} {results[0].Name}; start {_setup.Start} RWY {_setup.RunwayDesignator}");
            }
            _shotCounter = 100;
            return true;
        }
        int k = _shotCounter - 120;
        if (k == 0)
            _frame.Profiler?.ResetAverages();
        if (k is >= 0 and <= 120)
        {
            _globeFrameStamps[k] = Stopwatch.GetTimestamp();
            if (k > 0)
                _globeMaxAllocated = Math.Max(_globeMaxAllocated, GlobeAllocatedBytes);
        }

        if (_shotCounter < 240)
            return true;
        double mean = Stopwatch.GetElapsedTime(_globeFrameStamps[0], _globeFrameStamps[120]).TotalMilliseconds / 120;
        double worst = 0;
        for (int i = 1; i <= 120; i++)
            worst = Math.Max(worst, Stopwatch.GetElapsedTime(_globeFrameStamps[i - 1], _globeFrameStamps[i]).TotalMilliseconds);
        var g = _menus.Globe;
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"Globe: range {g.Camera.Range / 1000:0.0} km, tilt {g.Camera.Tilt * 180 / Math.PI:0}°, {g.Layout?.VisibleCount ?? 0} markers shown of {g.Layout?.Markers.Count ?? 0}, {g.LabelsDrawn} labels, {_globeRenderer?.DrawnPatches ?? 0} patches ({_globeRenderer?.PatchCount ?? 0} built), {_globeImagery?.TileCount ?? 0} imagery tiles, relief {(_globeRelief is null ? "none" : $"{g.Camera.TargetHeight:0} m at the target")}; frame {mean:0.00} ms mean ({1000 / mean:0} fps), worst {worst:0.00} ms; globe allocation per frame at most {_globeMaxAllocated} B"));
        if (_frame.Profiler is { } profiler)
            Console.WriteLine(profiler.Report());
        return false;
    }

    /// <summary>Selects <c>--ui-search</c>'s airport (default LOWI) through the globe, and prints the start next to the search's.</summary>
    private void PickThroughGlobe()
    {
        string ident = _options.UiSearch ?? "LOWI";
        var globe = _menus.Globe;
        int marker = _airports.MarkerOf(ident);
        if (marker < 0 || globe.Layout is not { } layout)
        {
            Console.WriteLine($"Globe pick: {ident} has no marker");
            return;
        }
        // Look at it from a regional range, find its marker on screen, and pick there.
        var target = _airports.MarkerInfo(marker);
        globe.Camera.LookAt(target.Reference.Latitude, target.Reference.Longitude, 400_000);
        float scale = UiScale(OutputHeight);
        var panel = SetupScreen.PanelRect(new Vector2(OutputWidth / scale, OutputHeight / scale));
        globe.Advance(0, OutputWidth, OutputHeight, panel.Right * scale);
        int picked = -1;
        if (globe.View.Project(layout.Ecef[marker], out var screen, out _))
            picked = layout.Pick(screen, 14 * scale);
        if (picked < 0)
        {
            Console.WriteLine($"Globe pick: nothing under {ident}'s marker");
            return;
        }
        var byGlobe = _airports.MarkerInfo(picked);
        _menus.Location.SelectAirport(byGlobe);
        var search = _airports.Search(ident, 1);
        string viaSearch = search.Count > 0 && search[0] == byGlobe ? "the same airport record as the search" : "a different record from the search";
        Console.WriteLine($"Globe pick: {byGlobe.Ident} {byGlobe.Name} ({viaSearch}); start {_setup.Start} RWY {_setup.RunwayDesignator}, {_setup.Runways.Count} runway ends, {_setup.ParkingSpots.Count} stands");
    }

    /// <summary>One line per capture of <c>setup-takeoff-oat</c>: the plan, its weather, and what the preview aircraft's FMC holds.</summary>
    private void PrintTakeoffPlan(string label)
    {
        var plan = CurrentTakeoffPlan();
        var wx = CurrentTakeoffWeather(_setup);
        string fmc = "";
        if (_aircraft is { } a)
        {
            var v = a.Instance.Variables;
            double Get(string name) => v.TryResolve(name, out var h) ? v[h] : double.NaN;
            fmc = string.Create(CultureInfo.InvariantCulture,
                $"; FMC V1/VR/V2 {Get("fmc.takeoff.v1_kt"):0}/{Get("fmc.takeoff.vr_kt"):0}/{Get("fmc.takeoff.v2_kt"):0}, assumed {Get("fmc.takeoff.assumed_temp_c"):0} °C, trim {Get("fmc.takeoff.stab_trim"):0.00}");
        }
        Console.WriteLine(plan is null
            ? $"Take-off plan ({label}): none"
            : string.Create(CultureInfo.InvariantCulture,
                $"Take-off plan ({label}): {wx.Source} OAT {wx.OatC:0.0} °C QNH {wx.QnhHpa:0.0} wind {wx.WindFromDeg:000}/{wx.WindKt:0} kt; flaps {plan.Selected.Flap.Name}, V1/VR/V2 {plan.Selected.V1:0.0}/{plan.Selected.Vr:0.0}/{plan.Selected.V2:0.0}, assumed {(plan.AssumedTemperatureC is { } t ? t.ToString("0", CultureInfo.InvariantCulture) + " °C" : "none")}, trim {plan.Selected.StabTrim:0.00}{fmc}"));
    }

    /// <summary>
    /// <c>--ui-screenshot</c> with <c>--dump-frames</c>: records <c>--frames</c> frames of the screen once the preview's
    /// terrain and city have streamed in (at most <c>--terrain-wait</c> s), as the owner sees the setup preview, and
    /// prints the flicker metric. Returns true while recording (the final screenshot follows).
    /// </summary>
    private bool RecordMenuFrames(string dumpDir)
    {
        if (_menuDumpStart < 0)
        {
            if (!_menuSettleWatch.IsRunning)
                _menuSettleWatch.Start();
            var globe = _gameWorld.Globe;
            var city = _gameWorld.City;
            bool settled = globe is not null && globe.IsSettled && (city?.IsSettled ?? true);
            if (!settled && _menuSettleWatch.Elapsed.TotalSeconds < _options.TerrainWait)
                return true;
            // Let the temporal filters converge on the settled scene before the first recorded frame.
            _menuDumpStart = _shotCounter + 120;
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"Preview settled after {_menuSettleWatch.Elapsed.TotalSeconds:0.0} s (frame {_shotCounter}){(settled ? "" : " (terrain wait exceeded)")}: terrain {(globe is null ? "none" : $"{globe.Meshes.ResidentCount} meshes, finest L{globe.FinestLevelDrawn}")}, city {(city is null ? "none" : city.IsSettled ? $"settled, {city.TilesSelected} tiles" : "streaming")}"));
        }
        int k = _shotCounter - _menuDumpStart;
        if (k < 0)
            return true;
        if (k < _options.ScreenshotFrames)
        {
            if (k == 0)
                _menuRecordWatch.Restart();
            _capture.RecordMenuFrame(Path.Combine(dumpDir, string.Create(CultureInfo.InvariantCulture, $"frame_{k:000}.png")));
            return true;
        }
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"Preview recorded {_options.ScreenshotFrames} frames in {_menuRecordWatch.Elapsed.TotalSeconds:0.000} s ({_menuRecordWatch.Elapsed.TotalMilliseconds / Math.Max(_options.ScreenshotFrames - 1, 1):0.0} ms of wall time per frame, read-back and PNG write included; the preview advances 1/60 s per frame)"));
        _capture.ReportStability();
        return false;
    }

    private void PrepareUiScreenshot(string screen)
    {
        _menus.PrepareScreenshot(screen, _options.UiSearch);
        _shotStage = 0;
        _shotCounter = 0;
    }

    /// <summary>
    /// Drives a <c>--ui-screenshot</c> run: waits for the preview aircraft, flies first for the pause screens, lets
    /// exposure and temporal filters settle, then saves the frame and exits. Prints the UI cost.
    /// </summary>
    private void UpdateUiScreenshot()
    {
        string screen = _options.UiScreenshot!;
        _shotCounter++;
        if (screen == "change-sequence")
        {
            UpdateChangeSequence();
            return;
        }
        if (screen is "fly-during-preview" or "rapid-select-fly")
        {
            UpdateLoadRace(screen);
            return;
        }
        switch (_shotStage)
        {
            case 0:
                if ((_aircraft is null || _previewTask is not null) && _aircraftError is null && _shotCounter < 12000)
                    return;
                if (screen.StartsWith("pause", StringComparison.Ordinal) || screen is "change-aircraft" or "reposition-airport")
                {
                    BeginFly();
                    _shotStage = 1;
                }
                else
                {
                    _shotStage = 2;
                }
                _shotCounter = 0;
                return;
            case 1:
                if (_mode != Mode.Flying)
                    return;
                foreach (var (name, value) in _options.Sets)
                    _aircraft!.Instance.Variables[name] = value; // --set: e.g. a failure to show on the instructor page
                OpenPauseMenu();
                _menus.PrepareScreenshot(screen, _options.UiSearch);
                _shotStage = 2;
                _shotCounter = 0;
                if (screen == "reposition-airport")
                {
                    // In flight: pause, pick another airport in the reposition page and fly there (a new world).
                    var target = _airports.GetAirport(_options.UiSearch ?? "LOWI")
                                 ?? throw new ArgumentException($"--ui-search: unknown airport '{_options.UiSearch}'.");
                    _setup.SetAirport(_airports, target);
                    ((ISimulatorShell)this).LocationChanged(); // as the reposition page does
                    BeginFly();
                    _shotStage = 3;
                    _shotWatch.Restart();
                    _loadWatch.Restart();
                    _longestLoadingFrame = 0;
                    return;
                }
                if (screen == "change-aircraft")
                {
                    // In flight: pause, pick the next installed aircraft, load it behind the loading screen.
                    var next = _aircraftList.Where(a => a.Flyable && a.Id != _setup.AircraftId).Select(a => a.Id).FirstOrDefault();
                    if (next is not null)
                        _setup.AircraftId = next;
                    BeginFly();
                    _shotStage = 3;
                    _shotWatch.Restart();
                    _loadWatch.Restart();
                    _longestLoadingFrame = 0;
                }
                return;
            case 3:
                double frameMs = _shotWatch.Elapsed.TotalMilliseconds;
                _shotWatch.Restart();
                if (_mode == Mode.Loading)
                {
                    _longestLoadingFrame = Math.Max(_longestLoadingFrame, frameMs);
                    // Loading frames (the first ones, then right after upload batches) for inspection.
                    if ((++_raceUploadFrames <= 3 || (_uploadsThisFrame > 0 && _raceUploadFrames % 4 == 1)) && _raceSaved < 8)
                    {
                        string stem = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(_options.ScreenshotPath ?? "ui.png"))!,
                            Path.GetFileNameWithoutExtension(_options.ScreenshotPath ?? "ui"));
                        _capture.SaveScreenshot(FormattableString.Invariant($"{stem}-load{_raceSaved++}.png"));
                    }
                    return;
                }
                if (screen == "reposition-airport")
                    _menus.Show(MenuScreen.None);
                Console.WriteLine(FormattableString.Invariant(
                    $"{(screen == "reposition-airport" ? "Reposition to " + _setup.Airport.Ident : "Aircraft change to " + _setup.AircraftId)}: loaded in {_loadWatch.Elapsed.TotalSeconds:0.0} s, longest frame while loading {_longestLoadingFrame:0} ms"));
                _shotStage = 2;
                _shotCounter = 0;
                return;
        }
        if (screen == "loading" && _shotCounter == 1)
        {
            // The loading screen as the user sees it mid-load (the preview made the real load too quick to catch).
            _modeBeforeLoading = _mode;
            _mode = Mode.Loading;
            _menus.Show(MenuScreen.Loading);
            _progress.Report("Loading 3D model and textures", 0.62);
        }
        if (screen == "setup-takeoff-oat" && UpdateTakeoffTemperatureShots())
            return;
        if (screen == "setup-time-change" && UpdateTimeChangeShots())
            return;
        if (screen.StartsWith("setup-globe", StringComparison.Ordinal) && UpdateGlobeShots(screen))
            return;
        if (_shotCounter < 240)
            return;
        if (_options.DumpFramesPath is { } dumpDir && RecordMenuFrames(dumpDir))
            return;
        long input = 0, build = 0, submit = 0;
        int allocating = 0;
        foreach (var (i, b, s) in _uiAllocSamples)
        {
            input = Math.Max(input, i);
            build = Math.Max(build, b);
            submit = Math.Max(submit, s);
            if (i + b + s > 0)
                allocating++;
        }
        Console.WriteLine(FormattableString.Invariant(
            $"UI: median {_uiMs:0.000} ms/frame CPU over 120 frames (max {_uiSamples.Max():0.000}), {_uiBatch.DrawCalls} draw calls, {_uiBatch.Quads} quads, submit {_uiBatch.SubmitMilliseconds:0.000} ms; max allocation per frame: input {input} B, build {build} B, submit {submit} B; {allocating} of 120 frames allocated"));
        _capture.SaveScreenshot(_options.ScreenshotPath ?? $"ui-{screen}.png");
        Console.WriteLine(LightReport());
        Exit();
    }
}
