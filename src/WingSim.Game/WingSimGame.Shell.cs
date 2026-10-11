using System.Diagnostics;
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

/// <summary>The menus' view of the simulator (<see cref="ISimulatorShell"/>), settings, thumbnails and UI captures.</summary>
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
    private readonly Dictionary<string, Texture2D?> _thumbnails = new(StringComparer.Ordinal);
    private string? _thumbnailPending;
    private float _thumbnailDelay;
    private bool _cmdFly, _cmdResume, _cmdSetup, _cmdQuit, _cmdPreview, _cmdLocation, _cmdTime, _cmdWeather, _cmdGraphics, _cmdSave, _cmdBindings;
    private int _shotStage, _shotCounter;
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
        _menus = new MenuSystem(this, _ui);
    }

    private void DisposeMenus()
    {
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
        var pp = GraphicsDevice.PresentationParameters;
        GraphicsDevice.SetRenderTarget(null);
        _uiBatch.Begin(pp.BackBufferWidth, pp.BackBufferHeight, UiScale(pp.BackBufferHeight), _backdrop.Blurred);
        _ui.BeginFrame(dt, _input.Keyboard, IsActive);
        _menus.Draw();
        _ui.EndFrame();
        _uiBatch.End();
        double ms = _uiTimer.Elapsed.TotalMilliseconds;
        _uiMs = _uiMs <= 0 ? ms : _uiMs * 0.95 + ms * 0.05;
        _uiBytes = GC.GetAllocatedBytesForCurrentThread() - before;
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
                if (!WorldMatches(_setup.Airport))
                    BuildWorld(_setup.Airport, _setup.Runways);
                if (_aircraft is not null)
                    PlaceForPreview(_aircraft, _world);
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
                _weatherT = 1;
                _menus.Show(MenuScreen.Setup);
                if (_aircraft is not null && _aircraft.Package.Id == _setup.AircraftId)
                    PlaceForPreview(_aircraft, _world);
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

    /// <summary>
    /// Applies the graphics settings (command-line switches win in automation runs). Display mode and resolution
    /// changes go through <see cref="GraphicsDeviceManager.ApplyChanges"/>; everything else is live.
    /// </summary>
    private void ApplyGraphicsSettings(bool initial)
    {
        var g = _settings.Graphics;
        bool cli = _options.Automation;
        _frame.Settings.AntiAliasing = cli || _options.Given("--aa") ? _options.AntiAliasing : g.AntiAliasing;
        _frame.Settings.RenderScale = cli || _options.Given("--render-scale") ? _options.RenderScale : g.RenderScale;
        if (_options.Sharpen is { } sharpen)
            _frame.Settings.TaaSharpness = sharpen;

        var cloudQuality = cli ? CloudQuality.High : g.CloudQuality;
        (_cloudSettings.StepsPerLayer, _cloudSettings.NearSteps) = cloudQuality switch
        {
            CloudQuality.Low => (32f, 4f),
            CloudQuality.Medium => (48f, 6f),
            CloudQuality.Ultra => (96f, 12f),
            _ => (64f, 8f),
        };
        if (!_options.Lighting.Contains("noshadows", StringComparison.OrdinalIgnoreCase))
        {
            var shadows = cli ? ShadowQuality.High : g.ShadowQuality;
            _frame.Lighting.Shadows = shadows != ShadowQuality.Off;
            _frame.Lighting.FocusMapSize = shadows switch { ShadowQuality.Low => 1024, ShadowQuality.Medium => 1536, _ => 2048 };
        }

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
    IRealWeatherSource? ISimulatorShell.RealWeather => null; // the weather workstream provides the METAR source
    InputFrame ISimulatorShell.Input => _input;
    InputBindings ISimulatorShell.Bindings => _bindings;
    IReadOnlyList<DisplayResolution> ISimulatorShell.Resolutions => _resolutions;
    bool ISimulatorShell.InFlight => _mode is Mode.Paused or Mode.Flying || (_mode == Mode.Loading && _modeBeforeLoading == Mode.Paused);
    string? ISimulatorShell.SceneAircraftId => _aircraft?.Package.Id;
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

    // ---- Thumbnails ------------------------------------------------------------------------------------------------

    private static string ThumbnailCachePath(string id) => Path.Combine(CacheDirectory, "thumbnails", id + ".png");

    Texture2D? ISimulatorShell.ThumbnailOf(string aircraftId)
    {
        if (_thumbnails.TryGetValue(aircraftId, out var t))
            return t;
        Texture2D? texture = null;
        var entry = _aircraftList.FirstOrDefault(a => a.Id == aircraftId);
        foreach (var path in new[] { entry?.ThumbnailPath, ThumbnailCachePath(aircraftId) })
        {
            if (path is null || !File.Exists(path))
                continue;
            try
            {
                texture = Texture2D.FromFile(GraphicsDevice, path);
                break;
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or ArgumentException)
            {
                Console.WriteLine($"Thumbnail '{path}' unreadable: {ex.Message}");
            }
        }
        _thumbnails[aircraftId] = texture;
        return texture;
    }

    /// <summary>Asks for a capture of the preview when the aircraft has neither a package nor a cached thumbnail.</summary>
    private void RequestThumbnail()
    {
        if (_aircraft is null || _options.Automation)
            return;
        string id = _aircraft.Package.Id;
        if (((ISimulatorShell)this).ThumbnailOf(id) is not null)
            return;
        _thumbnailPending = id;
        _thumbnailDelay = 3f; // let the exposure, TAA and cloud history settle
    }

    /// <summary>Crops the preview aircraft out of the scene image (before the UI is drawn) and caches it.</summary>
    private void CaptureThumbnailIfDue()
    {
        if (_thumbnailPending is null || _mode != Mode.Setup || _aircraft is null || _model is null)
            return;
        if (_aircraft.Package.Id != _thumbnailPending)
        {
            _thumbnailPending = null;
            return;
        }
        _thumbnailDelay -= (float)TargetElapsedTime.TotalSeconds;
        if (_thumbnailDelay > 0 || _backdrop.SceneTarget(GraphicsDevice.PresentationParameters.BackBufferWidth, GraphicsDevice.PresentationParameters.BackBufferHeight) is not { } scene)
            return;
        string id = _thumbnailPending;
        _thumbnailPending = null;

        var rel = _render.Relative(_pose.CgRender);
        var clip = Vector4.Transform(new Vector4(rel, 1), _render.ViewProjection);
        if (clip.W <= 1)
            return;
        float sx = (clip.X / clip.W * 0.5f + 0.5f) * scene.Width;
        float sy = (0.5f - clip.Y / clip.W * 0.5f) * scene.Height;
        float radius = (_model.Bounds.Max - _model.Bounds.Min).Length() * 0.5f;
        float pixels = radius / clip.W * scene.Height * 0.5f / MathF.Tan(_render.FieldOfView * 0.5f);
        int w = (int)Math.Clamp(pixels * 1.9f, 64, scene.Width);
        int h = Math.Min(scene.Height, w * 9 / 16);
        int x = (int)Math.Clamp(sx - w * 0.5f, 0, scene.Width - w);
        int y = (int)Math.Clamp(sy - h * 0.5f, 0, scene.Height - h);
        var pixelsData = new Color[w * h];
        scene.GetData(0, new Rectangle(x, y, w, h), pixelsData, 0, pixelsData.Length);

        // Box-filter down to at most 400 pixels wide (no mipmaps on the UI path).
        int f = Math.Max(1, (int)Math.Ceiling(w / 400.0));
        int tw = w / f, th = h / f;
        var small = new Color[tw * th];
        for (int j = 0; j < th; j++)
        {
            for (int i = 0; i < tw; i++)
            {
                int r = 0, g = 0, b = 0;
                for (int v = 0; v < f; v++)
                {
                    for (int u = 0; u < f; u++)
                    {
                        var c = pixelsData[(j * f + v) * w + i * f + u];
                        r += c.R;
                        g += c.G;
                        b += c.B;
                    }
                }
                int n = f * f;
                small[j * tw + i] = new Color(r / n, g / n, b / n);
            }
        }
        var texture = new Texture2D(GraphicsDevice, tw, th);
        texture.SetData(small);
        if (_thumbnails.TryGetValue(id, out var old))
            old?.Dispose();
        _thumbnails[id] = texture;
        try
        {
            string path = ThumbnailCachePath(id);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var stream = File.Create(path);
            texture.SaveAsPng(stream, tw, th);
        }
        catch (IOException ex)
        {
            Console.WriteLine($"Thumbnail not cached: {ex.Message}");
        }
    }

    // ---- --ui-screenshot ---------------------------------------------------------------------------------------------

    private void PrepareUiScreenshot(string screen)
    {
        _menus.PrepareScreenshot(screen);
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
        switch (_shotStage)
        {
            case 0:
                if ((_aircraft is null || _previewTask is not null) && _aircraftError is null && _shotCounter < 1200)
                    return;
                if (screen.StartsWith("pause", StringComparison.Ordinal))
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
                OpenPauseMenu();
                _menus.PrepareScreenshot(screen);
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
        if (_shotCounter < 150)
            return;
        Console.WriteLine(FormattableString.Invariant($"UI: {_uiMs:0.000} ms/frame CPU, {_uiBytes} B allocated in the last frame, {_uiBatch.DrawCalls} draw calls"));
        SaveScreenshot(_options.ScreenshotPath ?? $"ui-{screen}.png");
        Exit();
    }
}
