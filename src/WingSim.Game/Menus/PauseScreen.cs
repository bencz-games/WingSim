using Microsoft.Xna.Framework;
using WingSim.Engine.UI.Core;
using WingSim.Engine.UI.Rendering;
using WingSim.Engine.UI.Text;

namespace WingSim.Game.Menus;

/// <summary>
/// In-flight menu (Esc): resume, live time and weather (applied smoothly), reposition to a runway, approach or
/// stand, change aircraft, the engines' start controls, the instructor's failures and fuel &amp; load, the scenarios, settings, back to
/// the flight setup, quit. The simulation is frozen while it is open.
/// </summary>
internal sealed class PauseScreen
{
    private static readonly string[] SectionNames = ["Time", "Weather"];

    private readonly ISimulatorShell _shell;
    private readonly UiContext _ui;
    private readonly MenuSystem _menus;
    private readonly SetupScreen _pages;
    private readonly EnginesPage _engines;
    private readonly FailuresPage _failures;
    private readonly FuelPage _fuel;
    private readonly ScenariosPage _scenarios;
    private int _page = -1; // −1 none, 0 time, 1 weather, 2 reposition, 3 aircraft, 4 engines, 5 failures, 6 fuel & load, 7 scenarios
    private int _timeWeather;
    private float _pageAnim;

    public PauseScreen(ISimulatorShell shell, UiContext ui, MenuSystem menus, SetupScreen pages)
    {
        _shell = shell;
        _ui = ui;
        _menus = menus;
        _pages = pages;
        _engines = new EnginesPage(shell, ui);
        _failures = new FailuresPage(shell, ui);
        _fuel = new FuelPage(shell, ui);
        _scenarios = new ScenariosPage(shell, ui);
    }

    /// <summary>The Scenarios page (screenshots select a scenario or save the flight in it).</summary>
    public ScenariosPage Scenarios => _scenarios;

    /// <summary>The fuel &amp; load page (screenshots scroll it).</summary>
    public FuelPage Fuel => _fuel;

    /// <summary>The instructor station page (screenshots select a failure in it).</summary>
    public FailuresPage Failures => _failures;

    public void Opened()
    {
        _page = -1;
        _pageAnim = 0;
    }

    /// <summary>Opens a sub-page (screenshots): −1 none, 0 time, 1 weather, 2 reposition, 3 aircraft, 4 engines, 5 failures, 6 fuel &amp; load, 7 scenarios.</summary>
    public void Select(int page)
    {
        _page = page;
        if (page is 0 or 1)
        {
            _timeWeather = page;
            _page = 0;
        }
    }

    public void Draw(bool interactive)
    {
        var b = _ui.Batch;
        var size = b.Size;
        b.FillRect(new UiRect(0, 0, size.X, size.Y), new Color(3, 6, 12, 70));
        MenuChrome.Scrims(b);
        MenuChrome.Logo(_ui, "Paused");

        // Left: what is flying and the actions.
        var nav = new UiRect(MenuChrome.Margin, MenuChrome.TopBarHeight + 14, 330, size.Y - MenuChrome.TopBarHeight - 14 - MenuChrome.HintBarHeight - 10);
        _ui.Panel(nav);
        var inner = nav.Inset(UiTheme.Padding);
        var setup = _shell.Setup;
        var entry = AircraftCatalog.Find(_shell.Aircraft, _shell.SceneAircraftId);
        var text = _ui.Text;
        _ui.Label(new UiRect(inner.X, inner.Y, inner.W, 34), "Paused", UiTheme.Title, UiTheme.Text, UiTheme.Strong);
        _ui.LabelFit(new UiRect(inner.X, inner.Y + 38, inner.W, 22), entry?.Name ?? "", UiTheme.Body, UiTheme.TextSecondary, UiTheme.Medium);
        _ui.LabelFit(new UiRect(inner.X, inner.Y + 60, inner.W, 20),
            text.Concat(setup.Airport.Ident, "  ·  ", text.Date(setup.Local, "HH:mm"), " local"), UiTheme.Small, UiTheme.TextMuted);
        float y = inner.Y + 100;
        _ui.Divider(inner.X, y - 10, inner.W);

        if (Item(0, y, "Resume flight", Icons.Play, ButtonKind.Primary) || (interactive && _ui.BackPressed && _page < 0))
        {
            _ui.ConsumeBack();
            _shell.ResumeFlight();
        }
        y += 58;
        if (Item(1, y, "Time & weather", Icons.Schedule, _page == 0 ? ButtonKind.Secondary : ButtonKind.Ghost))
            Open(0);
        y += 52;
        if (Item(2, y, "Reposition", Icons.MyLocation, _page == 2 ? ButtonKind.Secondary : ButtonKind.Ghost))
            Open(2);
        y += 52;
        if (Item(3, y, "Change aircraft", Icons.Flight, _page == 3 ? ButtonKind.Secondary : ButtonKind.Ghost))
            Open(3);
        y += 52;
        if (Item(6, y, "Engines", Icons.Bolt, _page == 4 ? ButtonKind.Secondary : ButtonKind.Ghost))
            Open(4);
        y += 52;
        if (Item(7, y, "Failures (instructor)", Icons.Warning, _page == 5 ? ButtonKind.Secondary : ButtonKind.Ghost))
            Open(5);
        y += 52;
        if (Item(8, y, "Fuel & load (instructor)", Icons.Fuel, _page == 6 ? ButtonKind.Secondary : ButtonKind.Ghost))
            Open(6);
        y += 52;
        if (Item(9, y, "Scenarios (instructor)", Icons.Schedule, _page == 7 ? ButtonKind.Secondary : ButtonKind.Ghost))
            Open(7);
        y += 52;
        if (Item(4, y, "Settings", Icons.Settings, ButtonKind.Ghost))
            _menus.OpenSettings();
        y += 52;
        if (Item(5, y, "Flight setup", Icons.Tune, ButtonKind.Ghost))
            _shell.OpenFlightSetup();
        if (_ui.Button(UiContext.Id("pause.quit"), new UiRect(inner.X, inner.Bottom - 46, inner.W, 46), "Quit to desktop", ButtonKind.Danger, Icons.Power))
            _menus.OpenQuit();

        if (_ui.FocusedId == 0 && _ui.KeyboardNavigation)
            _ui.SetFocus(UiContext.Id("pause.item", 0));

        // Right: the selected page.
        _pageAnim = _ui.Animate(UiContext.Id("pause.page.anim"), _page >= 0 ? 1 : 0, 14);
        if (_page >= 0 && _pageAnim > 0.01f)
        {
            var panel = SetupScreen.PanelRect(size, nav.Right + 16);
            b.PushOpacity(_pageAnim);
            b.PushOffset(new Vector2((1 - _pageAnim) * -20, 0));
            _ui.Panel(panel);
            var area = panel.Inset(UiTheme.Padding);
            switch (_page)
            {
                case 0:
                {
                    var (tabs, rest) = area.CutTop(UiTheme.ControlHeight, 14);
                    _ui.Segmented(UiContext.Id("pause.tw"), new UiRect(tabs.X, tabs.Y, 260, tabs.H), SectionNames, ref _timeWeather);
                    _ui.Caption(new UiRect(tabs.X + 270, tabs.Y, tabs.W - 270, tabs.H), "Applied live, smoothly", UiTheme.TextMuted, TextAlign.End);
                    if (_timeWeather == 0)
                        _pages.Time.Draw(rest);
                    else
                        _pages.Weather.Draw(rest);
                    break;
                }
                case 2:
                    _pages.Location.ShowApplyButton = true;
                    _pages.Location.GlobeAllowed = false; // the paused flight stays behind the reposition page
                    _pages.Location.Draw(area);
                    _pages.Location.ShowApplyButton = false;
                    break;
                case 3:
                    _pages.Aircraft.ShowLoadButton = true;
                    _pages.Aircraft.Draw(area);
                    _pages.Aircraft.ShowLoadButton = false;
                    break;
                case 4:
                    _engines.Draw(area);
                    break;
                case 5:
                    _failures.Draw(area);
                    break;
                case 6:
                    _fuel.Draw(area);
                    break;
                case 7:
                    _scenarios.Draw(area);
                    break;
            }
            b.PopOffset();
            b.PopOpacity();
            if (interactive && _ui.BackPressed)
            {
                _ui.ConsumeBack();
                _page = -1;
            }
        }

        if (interactive)
            MenuChrome.HintBar(_ui, tabs: false, _page >= 0 ? "Close" : "Resume", "Simulation paused");
    }

    private void Open(int page) => _page = _page == page ? -1 : page;

    private bool Item(int index, float y, ReadOnlySpan<char> label, char icon, ButtonKind kind)
    {
        var size = _ui.Batch.Size;
        _ = size;
        float x = MenuChrome.Margin + UiTheme.Padding;
        float w = 330 - 2 * UiTheme.Padding;
        return ItemButton(UiContext.Id("pause.item", index), new UiRect(x, y, w, index == 0 ? 50 : 44), label, icon, kind);
    }

    /// <summary>A left-aligned menu entry with an icon (the pause menu's list style).</summary>
    private bool ItemButton(int id, UiRect r, ReadOnlySpan<char> label, char icon, ButtonKind kind)
    {
        if (kind == ButtonKind.Primary)
            return _ui.Button(id, r, label, kind, icon, true, UiTheme.Heading);
        var it = _ui.Selectable(id, r, kind == ButtonKind.Secondary, UiTheme.ControlRadius);
        _ui.Batch.Icon(icon, new Vector2(r.X + 22, r.Center.Y), 20, kind == ButtonKind.Secondary ? UiTheme.AccentBright : UiTheme.Mix(UiTheme.TextSecondary, UiTheme.Text, it.Hover));
        _ui.Label(new UiRect(r.X + 46, r.Y, r.W - 56, r.H), label, UiTheme.Body, UiTheme.Text, UiTheme.Medium);
        _ui.Batch.Icon(Icons.ChevronRight, new Vector2(r.Right - 16, r.Center.Y), 18, UiTheme.Fade(UiTheme.TextMuted, 0.6f + 0.4f * it.Hover));
        return it.Clicked;
    }
}
