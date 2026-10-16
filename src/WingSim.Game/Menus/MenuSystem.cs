using Microsoft.Xna.Framework;
using WingSim.Engine.UI.Core;
using WingSim.Engine.UI.Rendering;
using WingSim.Engine.UI.Text;

namespace WingSim.Game.Menus;

/// <summary>The full-screen menu shown, if any.</summary>
public enum MenuScreen
{
    None,
    Setup,
    Loading,
    Pause,
}

/// <summary>
/// Top level of the menus: which screen is up, the settings overlay and the quit confirmation, and the fades
/// between them. Everything is drawn immediate-mode each frame through <see cref="UiContext"/>.
/// </summary>
public sealed class MenuSystem
{
    private readonly ISimulatorShell _shell;
    private readonly UiContext _ui;
    private readonly SetupScreen _setup;
    private readonly PauseScreen _pause;
    private readonly LoadingScreen _loading;
    private readonly SettingsScreen _settings;
    private MenuScreen _screen = MenuScreen.None;
    private MenuScreen _fadingOut = MenuScreen.None;
    private float _fade, _fadeOut;
    private bool _settingsOpen, _quitOpen, _swallowBack;
    private float _settingsAnim, _quitAnim;

    public MenuSystem(ISimulatorShell shell, UiContext ui)
    {
        _shell = shell ?? throw new ArgumentNullException(nameof(shell));
        _ui = ui ?? throw new ArgumentNullException(nameof(ui));
        _setup = new SetupScreen(shell, ui, this);
        _pause = new PauseScreen(shell, ui, this, _setup);
        _loading = new LoadingScreen(shell, ui);
        _settings = new SettingsScreen(shell, ui, this);
    }

    /// <summary>Some menu is on screen (the scene renders behind it into the blur backdrop).</summary>
    public bool Visible => _screen != MenuScreen.None || _fadeOut > 0;

    public MenuScreen Screen => _screen;

    /// <summary>The flight setup's Location tab shows the globe: the game renders it instead of the 3D preview.</summary>
    public bool GlobeVisible => _screen == MenuScreen.Setup && _fadeOut <= 0 && _setup.GlobeVisible;

    /// <summary>The Location page's globe (camera, markers, overlay).</summary>
    internal LocationGlobe Globe => _setup.Location.Globe;

    /// <summary>The Location page (screenshots drive its globe).</summary>
    internal LocationPage Location => _setup.Location;

    public void Show(MenuScreen screen)
    {
        if (screen == _screen)
            return;
        if (screen == MenuScreen.None)
        {
            _fadingOut = _screen;
            _fadeOut = 1;
        }
        _screen = screen;
        _fade = 0;
        _settingsOpen = false;
        _quitOpen = false;
        _swallowBack = true; // the key that opened this screen must not also close it
        _ui.ClearFocus();
        if (screen == MenuScreen.Pause)
            _pause.Opened();
    }

    public void OpenSettings(int page = -1)
    {
        _settingsOpen = true;
        _settings.Opened(page);
        _ui.ClearFocus();
    }

    public void CloseSettings()
    {
        _settingsOpen = false;
        _ui.ClearFocus();
    }

    public void OpenQuit()
    {
        _quitOpen = true;
        _ui.ClearFocus();
    }

    public void Draw()
    {
        if (_swallowBack)
        {
            _ui.ConsumeBack();
            _swallowBack = false;
        }
        var b = _ui.Batch;
        float dt = _ui.Dt;
        _fade = Math.Min(1, _fade + dt / 0.28f);
        float ease = 1 - (1 - _fade) * (1 - _fade) * (1 - _fade);

        if (_fadeOut > 0 && _screen == MenuScreen.None)
        {
            _fadeOut = Math.Max(0, _fadeOut - dt / 0.22f);
            b.PushOpacity(_fadeOut);
            DrawScreen(_fadingOut, interactive: false);
            b.PopOpacity();
            return;
        }

        b.PushOpacity(ease);
        _ui.Layer = 0;
        DrawScreen(_screen, interactive: !_settingsOpen && !_quitOpen);
        b.PopOpacity();

        _settingsAnim = _ui.Animate(UiContext.Id("menu.settings.anim"), _settingsOpen ? 1 : 0, 16);
        if (_settingsAnim > 0.01f)
        {
            _ui.Layer = 1;
            b.PushOpacity(_settingsAnim);
            b.PushOffset(new Vector2(0, (1 - _settingsAnim) * 24));
            _settings.Draw(_settingsOpen);
            b.PopOffset();
            b.PopOpacity();
        }
        _quitAnim = _ui.Animate(UiContext.Id("menu.quit.anim"), _quitOpen ? 1 : 0, 18);
        if (_quitAnim > 0.01f)
        {
            _ui.Layer = 2;
            b.PushOpacity(_quitAnim);
            DrawQuitDialog();
            b.PopOpacity();
        }
    }

    private void DrawScreen(MenuScreen screen, bool interactive)
    {
        switch (screen)
        {
            case MenuScreen.Setup:
                _setup.Draw(interactive);
                break;
            case MenuScreen.Pause:
                _pause.Draw(interactive);
                break;
            case MenuScreen.Loading:
                _loading.Draw();
                break;
        }
    }

    private void DrawQuitDialog()
    {
        var b = _ui.Batch;
        var size = b.Size;
        b.FillRect(new UiRect(0, 0, size.X, size.Y), UiTheme.Scrim);
        _ui.Block(new UiRect(0, 0, size.X, size.Y));
        var r = new UiRect(size.X * 0.5f - 230, size.Y * 0.5f - 95, 460, 190);
        _ui.Panel(r, UiTheme.PanelRadius, deep: true);
        b.Circle(new Vector2(r.X + 50, r.Y + 58), 22, UiTheme.Fade(UiTheme.Danger, 0.16f));
        b.Icon(Icons.Power, new Vector2(r.X + 50, r.Y + 58), 24, UiTheme.Danger);
        _ui.Label(new UiRect(r.X + 88, r.Y + 36, r.W - 110, 28), "Quit WingSim?", UiTheme.Title, UiTheme.Text, UiTheme.Strong);
        _ui.Paragraph(new UiRect(r.X + 88, r.Y + 72, r.W - 110, 60),
            _shell.InFlight ? "The current flight ends. Your flight set-up and settings are saved." : "Your flight set-up and settings are saved for next time.");
        var (buttons, _) = r.Inset(24).CutBottom(UiTheme.ControlHeight + 4);
        float w = 140;
        if (_ui.Button(UiContext.Id("quit.cancel"), new UiRect(buttons.Right - 2 * w - 12, buttons.Y, w, buttons.H), "Cancel")
            || _ui.BackPressed)
        {
            _ui.ConsumeBack();
            _quitOpen = false;
        }
        if (_ui.Button(UiContext.Id("quit.ok"), new UiRect(buttons.Right - w, buttons.Y, w, buttons.H), "Quit", ButtonKind.Danger, Icons.Power))
            _shell.Quit();
        if (_ui.FocusedId == 0)
            _ui.SetFocus(UiContext.Id("quit.cancel"));
    }

    /// <summary>Opens the screen state a <c>--ui-screenshot</c> asks for.</summary>
    public void PrepareScreenshot(string screen, string? search = null)
    {
        switch (screen)
        {
            case "setup-aircraft": _setup.SelectTab(0); break;
            case "setup-takeoff" or "setup-takeoff-oat": _setup.SelectTab(0); _setup.Aircraft.ScrollToEnd(); break;
            case "setup-fuel": _setup.SelectTab(0); _setup.Aircraft.ScrollToFuel(); break;
            case "setup-loadsheet": _setup.SelectTab(0); _setup.Aircraft.ScrollToLoadSheet(); break;
            case "setup-location": _setup.SelectTab(1); break;
            case "setup-location-search": _setup.SelectTab(1); _setup.Location.SetSearch(search ?? "guarulhos"); break;
            case "setup-globe" or "setup-globe-pick" or "setup-globe-search": _setup.SelectTab(1); _setup.Location.Globe.ShowView("globe"); break;
            case "setup-globe-region": _setup.SelectTab(1); _setup.Location.Globe.ShowView("region"); break;
            case "setup-globe-close": _setup.SelectTab(1); _setup.Location.Globe.ShowView("close"); break;
            case "setup-globe-airport": _setup.SelectTab(1); _setup.Location.Globe.ShowView("airport"); break;
            case "setup-globe-terrain": _setup.SelectTab(1); _setup.Location.Globe.ShowView("terrain"); break;
            case "setup-globe-keys": _setup.SelectTab(1); _setup.Location.Globe.ShowView("keys"); break;
            case "setup-location-runway": _setup.SelectTab(1); _setup.Location.GlobeMode = false; break;
            case "setup-time" or "setup-time-change": _setup.SelectTab(2); break;
            case "setup-weather": _setup.SelectTab(3); break;
            case "setup-weather-clouds": _setup.SelectTab(3); _setup.Weather.ShowEditor(2); break;
            case "setup-weather-wind": _setup.SelectTab(3); _setup.Weather.ShowEditor(1); break;
            case "pause": _pause.Select(-1); break;
            case "pause-weather": _pause.Select(1); _setup.Weather.ShowEditor(0); break;
            case "pause-reposition": _pause.Select(2); break;
            case "pause-engines": _pause.Select(4); break;
            case "pause-failures": _pause.Select(5); _pause.Failures.Select(search ?? "failures.engine.2.fire"); break;
            case "pause-fuel": _pause.Select(6); break;
            case "pause-loadsheet": _pause.Select(6); _pause.Fuel.ScrollToLoadSheet(); break;
            case "pause-scenarios": _pause.Select(7); if (search is not null) _pause.Scenarios.Select(search); break;
            case "pause-scenarios-saved": _pause.Select(7); _pause.Scenarios.SaveFlight(); break;
            case "settings-graphics": OpenSettings(0); break;
            case "settings-controls": OpenSettings(1); _settings.ControlsTab = 0; break;
            case "settings-axes": OpenSettings(1); _settings.ControlsTab = 1; break;
            case "settings-keyboard": OpenSettings(1); _settings.ControlsTab = 2; break;
            case "settings-engine-keys": OpenSettings(1); _settings.ControlsTab = 0; _settings.ScrollToCategory(Engine.Input.Bindings.InputCategory.Engines); break;
            case "settings-lever-axes": OpenSettings(1); _settings.ControlsTab = 1; _settings.ScrollToAxis(Engine.Input.Bindings.FlightAxis.Throttle1); break;
            case "settings-units": OpenSettings(2); break;
            case "settings-sound": OpenSettings(3); break;
            case "settings-interface": OpenSettings(4); break;
            case "quit": OpenQuit(); break;
        }
        _fade = 1;
        _swallowBack = false;
    }
}

/// <summary>Drawing shared by the screens: scrims, the top bar, the hint bar.</summary>
internal static class MenuChrome
{
    public const float Margin = 40;
    public const float TopBarHeight = 76;
    public const float HintBarHeight = 56;

    /// <summary>Darkens the top and bottom of the live scene so the bars read on any sky.</summary>
    public static void Scrims(UiBatch b)
    {
        var s = b.Size;
        b.FillGradient(new UiRect(0, 0, s.X, 170), new Color(3, 6, 12, 160), new Color(3, 6, 12, 0));
        b.FillGradient(new UiRect(0, s.Y - 190, s.X, 190), new Color(3, 6, 12, 0), new Color(3, 6, 12, 170));
    }

    /// <summary>Logo and subtitle at the top left.</summary>
    public static void Logo(UiContext ui, ReadOnlySpan<char> subtitle)
    {
        var b = ui.Batch;
        float y = TopBarHeight * 0.5f;
        var badge = new UiRect(Margin, y - 18, 36, 36);
        b.FillGradient(badge, UiTheme.AccentBright, UiTheme.AccentDeep, 10);
        b.Icon(Icons.Flight, badge.Center, 22, UiTheme.TextOnAccent);
        b.Text("WINGSIM", new Vector2(badge.Right + 14, y - 2), UiTheme.Strong, 17, UiTheme.Text, 0.16f);
        b.Text(ui.Text.Upper(subtitle), new Vector2(badge.Right + 14, y + 15), UiTheme.Medium, UiTheme.Caption, UiTheme.TextMuted, UiTheme.CaptionTracking);
    }

    /// <summary>Key hints along the bottom edge; returns the bar's rectangle.</summary>
    public static UiRect HintBar(UiContext ui, bool tabs, ReadOnlySpan<char> backAction, ReadOnlySpan<char> rightText = default)
    {
        var b = ui.Batch;
        var s = b.Size;
        var bar = new UiRect(0, s.Y - HintBarHeight, s.X, HintBarHeight);
        float x = Margin;
        float cy = bar.Center.Y;
        if (tabs)
            x += ui.KeyCap(new Vector2(x, cy), "Ctrl+Tab", "Section");
        x += ui.KeyCap(new Vector2(x, cy), "↑↓←→", "Navigate");
        x += ui.KeyCap(new Vector2(x, cy), "Enter", "Select");
        if (backAction.Length > 0)
            ui.KeyCap(new Vector2(x, cy), "Esc", backAction);
        if (rightText.Length > 0)
            b.Text(rightText, new UiRect(s.X - Margin - 600, bar.Y, 600, bar.H), UiTheme.Regular, UiTheme.Small, UiTheme.TextMuted, TextAlign.End);
        return bar;
    }

    /// <summary>A page title with an optional right-aligned caption; returns the rest of the area.</summary>
    public static UiRect PageHeader(UiContext ui, UiRect area, ReadOnlySpan<char> title, ReadOnlySpan<char> caption = default)
    {
        var (head, rest) = area.CutTop(40, 12);
        ui.Label(head, title, UiTheme.Title, UiTheme.Text, UiTheme.Strong);
        if (caption.Length > 0)
            ui.Caption(head, caption, UiTheme.TextMuted, TextAlign.End);
        return rest;
    }

    /// <summary>A small statistic: caption above a value.</summary>
    public static void Stat(UiContext ui, UiRect r, ReadOnlySpan<char> caption, ReadOnlySpan<char> value, Color? valueColor = null)
    {
        ui.Card(r, 8, UiTheme.Fade(UiTheme.Surface, 0.8f));
        ui.Caption(new UiRect(r.X + 12, r.Y + 8, r.W - 24, 18), caption);
        ui.LabelFit(new UiRect(r.X + 12, r.Y + 26, r.W - 24, r.H - 32), value, UiTheme.Heading, valueColor ?? UiTheme.Text, UiTheme.Medium);
    }
}
