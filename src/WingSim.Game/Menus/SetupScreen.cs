using Microsoft.Xna.Framework;
using WingSim.Engine.Settings;
using WingSim.Engine.UI.Core;
using WingSim.Engine.UI.Rendering;
using WingSim.Engine.UI.Text;
using WingSim.Environment.Celestial;

namespace WingSim.Game.Menus;

/// <summary>
/// The flight-setup screen, the default on launch: aircraft, location, time and weather tabs in a glass panel
/// on the left, the live preview of the aircraft at the chosen airport behind, and the flight summary with the
/// Fly button on the right.
/// </summary>
internal sealed class SetupScreen
{
    private static readonly string[] TabNames = ["Aircraft", "Location", "Time", "Weather"];
    private static readonly char[] TabIcons = [Icons.Flight, Icons.Place, Icons.Schedule, Icons.Cloud];

    private readonly ISimulatorShell _shell;
    private readonly UiContext _ui;
    private readonly MenuSystem _menus;
    private int _tab;
    private float _tabChange = 1;
    private readonly UiRect[] _blocked = new UiRect[4];

    public SetupScreen(ISimulatorShell shell, UiContext ui, MenuSystem menus)
    {
        _shell = shell;
        _ui = ui;
        _menus = menus;
        Aircraft = new AircraftPage(shell, ui);
        Location = new LocationPage(shell, ui);
        Time = new TimePage(shell, ui);
        Weather = new WeatherPage(shell, ui);
    }

    public AircraftPage Aircraft { get; }
    public LocationPage Location { get; }
    public TimePage Time { get; }
    public WeatherPage Weather { get; }

    public void SelectTab(int tab)
    {
        if (tab == _tab)
            return;
        _tab = (tab % TabNames.Length + TabNames.Length) % TabNames.Length;
        _tabChange = 0;
    }

    /// <summary>Content panel rectangle (shared with the pause screen's sub-pages).</summary>
    public static UiRect PanelRect(Vector2 size, float left = MenuChrome.Margin)
    {
        float w = Math.Clamp(size.X * 0.42f, 560, 700);
        float top = MenuChrome.TopBarHeight + 14;
        return new UiRect(left, top, w, size.Y - top - MenuChrome.HintBarHeight - 10);
    }

    /// <summary>The Location tab shows the globe: the game renders it instead of the 3D preview.</summary>
    public bool GlobeVisible => _tab == 1 && Location.GlobeVisible;

    public void Draw(bool interactive)
    {
        var b = _ui.Batch;
        var size = b.Size;
        Location.GlobeAllowed = true;
        bool globe = GlobeVisible;
        if (globe && interactive)
        {
            // Under everything else: the panels take the pointer where they are, and no label goes under them or the bars.
            _blocked[0] = new UiRect(0, 0, size.X, MenuChrome.TopBarHeight);
            _blocked[1] = PanelRect(size);
            _blocked[2] = SummaryRect(size);
            _blocked[3] = new UiRect(0, size.Y - MenuChrome.HintBarHeight, size.X, MenuChrome.HintBarHeight);
            Location.DrawGlobe(size, _blocked);
        }
        MenuChrome.Scrims(b);
        MenuChrome.Logo(_ui, _shell.InFlight ? "Flight setup · in flight" : "Flight setup");

        // Tabs, centred on the screen.
        const float tabW = 156;
        float tx = size.X * 0.5f - tabW * TabNames.Length * 0.5f;
        for (int i = 0; i < TabNames.Length; i++)
        {
            if (_ui.Tab(UiContext.Id("setup.tab", i), new UiRect(tx + i * tabW, 0, tabW, MenuChrome.TopBarHeight), TabNames[i], TabIcons[i], _tab == i))
                SelectTab(i);
        }
        if (interactive && _ui.TabDelta != 0)
        {
            SelectTab(_tab + _ui.TabDelta);
            _ui.ConsumeTab();
        }

        // Settings and quit.
        float ix = size.X - MenuChrome.Margin - 44;
        if (_ui.IconButton(UiContext.Id("setup.quit"), new UiRect(ix, 16, 44, 44), Icons.Power))
            _menus.OpenQuit();
        if (_ui.IconButton(UiContext.Id("setup.settings"), new UiRect(ix - 52, 16, 44, 44), Icons.Settings))
            _menus.OpenSettings();

        // Content panel with the selected page sliding in.
        var panel = PanelRect(size);
        _ui.Panel(panel);
        _tabChange = Math.Min(1, _tabChange + _ui.Dt / 0.22f);
        float t = 1 - (1 - _tabChange) * (1 - _tabChange);
        b.PushOpacity(t);
        b.PushOffset(new Vector2((1 - t) * 18, 0));
        var area = panel.Inset(UiTheme.Padding);
        switch (_tab)
        {
            case 0: Aircraft.Draw(area); break;
            case 1: Location.Draw(area); break;
            case 2: Time.Draw(area); break;
            default: Weather.Draw(area); break;
        }
        b.PopOffset();
        b.PopOpacity();

        DrawSummary(size);
        if (interactive)
            MenuChrome.HintBar(_ui, tabs: true, "Quit", globe
                ? "Drag to turn the globe · wheel to zoom · right-drag to tilt · WASD QE RF · X selects at the centre"
                : "Drag the scene to look around · scroll to zoom");

        if (interactive && _ui.BackPressed)
        {
            _ui.ConsumeBack();
            _menus.OpenQuit();
        }
    }

    /// <summary>The flight summary card's rectangle.</summary>
    private static UiRect SummaryRect(Vector2 size)
    {
        const float w = 400, h = 318;
        return new UiRect(size.X - MenuChrome.Margin - w, size.Y - MenuChrome.HintBarHeight - 10 - h, w, h);
    }

    /// <summary>The flight summary card and the Fly button.</summary>
    private void DrawSummary(Vector2 size)
    {
        var s = _shell.Setup;
        var units = _shell.Units;
        var text = _ui.Text;
        var card = SummaryRect(size);
        _ui.Panel(card);
        var inner = card.Inset(UiTheme.Padding);
        _ui.Caption(new UiRect(inner.X, inner.Y, inner.W, 16), "Your flight");
        float y = inner.Y + 28;

        var entry = AircraftCatalog.Find(_shell.Aircraft, s.AircraftId);
        var (gross, _, _, _) = entry?.Loading(s) ?? default;
        Row(Icons.Flight, entry?.Name ?? s.AircraftId,
            entry is null ? "" : text.Concat(entry.CategoryLabel, "  ·  ", text.Number(units.ToDisplay(Quantity.Weight, gross) / 1000, "0.0", units.Settings.Weight == WeightUnit.Pounds ? "klb" : "t")));
        var runway = s.Runway;
        ReadOnlySpan<char> where = s.Start switch
        {
            StartKind.Parking => text.Concat(s.ParkingName ?? "Stand", "  ·  engines running"),
            StartKind.Approach => text.Concat("Final RWY ", s.RunwayDesignator, "  ·  ", text.Number(s.ApproachDistanceNm, "0.#", "NM")),
            StartKind.Cruise => text.Concat("Cruise  ·  ", text.Number(units.ToDisplay(Quantity.Altitude, (s.CruiseAltitudeFt ?? 35000) * 0.3048), "#,0", units.Symbol(Quantity.Altitude))),
            _ => text.Concat("Runway ", s.RunwayDesignator, "  ·  ready for take-off"),
        };
        Row(Icons.Place, text.Concat(s.Airport.Ident, "  ", s.Airport.Name), where);
        var local = s.Local;
        Row(Icons.Schedule, text.Concat(text.Date(local, "ddd d MMM yyyy"), "  ·  ", text.Clock(local.TimeOfDay)),
            text.Concat(SeasonName(s.Season), "  ·  local time"));
        var preset = MenuLookup.Preset(_shell.WeatherPresets, s.WeatherPresetId);
        var wx = s.Weather;
        // With real weather, the values in force at the departure runway (the METAR or the weather field), not the fallback.
        var inForce = _shell.TakeoffWeather;
        bool reported = inForce.Source is Simulation.Performance.TakeoffWeatherSource.Metar or Simulation.Performance.TakeoffWeatherSource.Field;
        ReadOnlySpan<char> name = reported ? "Real weather" : wx.RealWeather ? "Real weather (waiting for the report)"
            : s.WeatherCustomised || preset is null ? "Custom weather" : preset.Name;
        double oat = reported ? inForce.OatC : wx.SurfaceTemperatureC, qnh = reported ? inForce.QnhHpa : wx.QnhHpa;
        Row(preset is null ? Icons.Cloud : Icons.ForWeather(preset.Icon), name,
            text.Concat(text.Number(units.ToDisplay(Quantity.Temperature, oat), "0", units.Symbol(Quantity.Temperature)), "  ·  ",
                reported ? Wind(inForce.WindFromDeg, inForce.WindKt, 0) : Wind(wx.SurfaceWind.FromDirectionDeg, wx.SurfaceWind.SpeedKt, wx.SurfaceWind.GustKt),
                text.Concat("  ·  ", text.Number(units.ToDisplay(Quantity.Pressure, qnh), units.Decimals(Quantity.Pressure) == 2 ? "0.00" : "0", units.Symbol(Quantity.Pressure)))));

        var fly = new UiRect(inner.X, inner.Bottom - 54, inner.W, 54);
        bool canFly = entry is { Flyable: true } && runway is not null;
        string? error = _shell.AircraftError ?? _shell.Progress.Error;
        if (error is not null)
        {
            b().Icon(Icons.Warning, new Vector2(inner.X + 9, fly.Y - 18), 16, UiTheme.Warning);
            _ui.LabelFit(new UiRect(inner.X + 24, fly.Y - 28, inner.W - 24, 20), error, UiTheme.Caption + 0.5f, UiTheme.Warning);
        }
        if (_ui.Button(UiContext.Id("setup.fly"), fly, _shell.InFlight ? "Fly with these settings" : "Fly", ButtonKind.Primary, Icons.Play, canFly, UiTheme.Heading))
            _shell.Fly();

        void Row(char icon, ReadOnlySpan<char> title, ReadOnlySpan<char> detail)
        {
            var bb = b();
            bb.FillRect(new UiRect(inner.X, y, 34, 34), UiTheme.Fade(UiTheme.Accent, 0.14f), 9);
            bb.Icon(icon, new Vector2(inner.X + 17, y + 17), 18, UiTheme.AccentBright);
            _ui.LabelFit(new UiRect(inner.X + 46, y - 1, inner.W - 46, 20), title, UiTheme.Body, UiTheme.Text, UiTheme.Medium);
            _ui.LabelFit(new UiRect(inner.X + 46, y + 18, inner.W - 46, 18), detail, UiTheme.Small, UiTheme.TextSecondary);
            y += 50;
        }

        UiBatch b() => _ui.Batch;
    }

    private ReadOnlySpan<char> Wind(double fromDeg, double kt, double gustKt)
    {
        var text = _ui.Text;
        var units = _shell.Units;
        if (kt < 0.5)
            return "Calm";
        var dir = text.Number(Math.Round(fromDeg / 10) * 10 % 360, "000", "°");
        var spd = text.Number(units.ToDisplay(Quantity.Speed, kt * 0.514444), "0", units.Symbol(Quantity.Speed));
        return gustKt > kt
            ? text.Concat(dir, " ", spd, text.Concat(" G", text.Number(units.ToDisplay(Quantity.Speed, gustKt * 0.514444), "0")))
            : text.Concat(dir, " ", spd);
    }

    public static string SeasonName(Season s) => s switch
    {
        Season.Spring => "Spring",
        Season.Summer => "Summer",
        Season.Autumn => "Autumn",
        _ => "Winter",
    };
}
