using Microsoft.Xna.Framework;
using WingSim.Engine.UI.Core;
using WingSim.Engine.UI.Rendering;
using WingSim.Engine.UI.Text;
using WingSim.Environment.Celestial;

namespace WingSim.Game.Menus;

/// <summary>
/// Time tab: date and time of day in local time or UTC, presets computed from the real sun at the airport
/// (dawn, morning, noon, afternoon, dusk, night), and the season and sun events that follow from the date.
/// The slider track is coloured by the sun's elevation over that day.
/// </summary>
internal sealed class TimePage(ISimulatorShell shell, UiContext ui)
{
    private static readonly string[] ZoneNames = ["Local time", "UTC"];
    private static readonly string[] MonthNames = ["January", "February", "March", "April", "May", "June", "July", "August", "September", "October", "November", "December"];
    private static readonly (DayTimePreset Preset, string Name, char Icon)[] Presets =
    [
        (DayTimePreset.Dawn, "Dawn", Icons.Twilight),
        (DayTimePreset.Morning, "Morning", Icons.Brightness),
        (DayTimePreset.Noon, "Noon", Icons.Sunny),
        (DayTimePreset.Afternoon, "Afternoon", Icons.Brightness),
        (DayTimePreset.Dusk, "Dusk", Icons.Twilight),
        (DayTimePreset.Night, "Night", Icons.NightsStay),
    ];
    private static readonly int ScrollId = UiContext.Id("time.scroll");

    private readonly Color[] _dayColors = new Color[96];
    private DateTime _dayKey;
    private object? _dayAirport;
    private SolarDay? _solarDay;

    public void Draw(UiRect area)
    {
        var setup = shell.Setup;
        var settings = shell.Settings.Interface;
        var text = ui.Text;
        var rest = MenuChrome.PageHeader(ui, area, "Time", text.Concat(SetupScreen.SeasonName(setup.Season), "  ·  ", Hemisphere()));
        ui.BeginScroll(ScrollId, rest);
        var r = new UiRect(rest.X, rest.Y, rest.W - 8, 0);
        float y = r.Y;

        var offset = setup.UtcOffset;
        bool local = settings.LocalTime;
        var shown = local ? setup.Local : setup.Utc;
        PrepareDay(shown, offset);

        // Big clock.
        var clock = new UiRect(r.X, y, r.W, 112);
        ui.Card(clock, 12);
        var b = ui.Batch;
        b.Text(text.Clock(shown.TimeOfDay), new Vector2(clock.X + 22, clock.Y + 66), UiTheme.Strong, 54, UiTheme.Text);
        b.Text(text.Concat(local ? "LOCAL  ·  UTC" : "UTC  ·  local UTC", text.Number(offset.TotalHours, "+0.#;−0.#;±0")),
            new Vector2(clock.X + 24, clock.Y + 94), UiTheme.Medium, UiTheme.Caption, UiTheme.TextMuted, UiTheme.CaptionTracking);
        var dateRect = new UiRect(clock.X + 230, clock.Y + 24, clock.W - 250, 26);
        ui.LabelFit(dateRect, text.Date(shown, "dddd, d MMMM yyyy"), UiTheme.Heading, UiTheme.Text, UiTheme.Medium, TextAlign.End);
        var sun = SunPosition.Compute(setup.Utc, setup.Airport.Reference.Latitude, setup.Airport.Reference.Longitude);
        ui.LabelFit(new UiRect(clock.X + 230, clock.Y + 52, clock.W - 250, 22),
            text.Concat("Sun ", text.Number(sun.Elevation * 180 / Math.PI, "0", "°"), " above the horizon"), UiTheme.Small,
            UiTheme.TextSecondary, UiTheme.Regular, TextAlign.End);
        int zone = local ? 0 : 1;
        if (ui.Segmented(UiContext.Id("time.zone"), new UiRect(clock.Right - 236, clock.Bottom - 40, 216, 30), ZoneNames, ref zone))
        {
            settings.LocalTime = zone == 0;
            shell.SettingsChanged(false);
        }
        y = clock.Bottom + 18;

        // Time-of-day slider over a day-colour track.
        ui.Caption(new UiRect(r.X, y, r.W, 18), "Time of day");
        y += 26;
        var track = new UiRect(r.X + 9, y, r.W - 18, 14);
        float seg = track.W / _dayColors.Length;
        for (int i = 0; i < _dayColors.Length; i++)
            b.FillRect(new UiRect(track.X + i * seg, track.Y, seg + 0.6f, track.H), _dayColors[i], i == 0 || i == _dayColors.Length - 1 ? 4 : 0);
        b.StrokeRect(track, UiTheme.PanelBorder, 4, 1);
        if (_solarDay is { Sunrise: { } rise, Sunset: { } set })
        {
            Tick(track, ((local ? rise + offset : rise).TimeOfDay.TotalHours) / 24, Icons.Sunny);
            Tick(track, ((local ? set + offset : set).TimeOfDay.TotalHours) / 24, Icons.NightsStay);
        }
        y += 22;
        double hours = shown.TimeOfDay.TotalHours;
        if (ui.Slider(UiContext.Id("time.slider"), new UiRect(r.X, y, r.W, 30), ref hours, 0, 24 - 1.0 / 12, 1.0 / 12))
        {
            SetTime(shown.Date.AddHours(hours), local, offset);
        }
        for (int h = 0; h <= 24; h += 6)
        {
            var align = h == 0 ? TextAlign.Start : h == 24 ? TextAlign.End : TextAlign.Center;
            float hx = r.X + 9 + (r.W - 18) * h / 24f;
            var label = new UiRect(align == TextAlign.Start ? hx - 9 : align == TextAlign.End ? hx - 51 : hx - 30, y + 30, 60, 16);
            b.Text(text.Concat(text.Number(h % 24, "00"), ":00"), label, UiTheme.Regular, UiTheme.Caption, UiTheme.TextMuted, align);
        }
        y += 58;

        // Presets from the real sun.
        float pw = (r.W - 5 * 8) / 6;
        for (int i = 0; i < Presets.Length; i++)
        {
            var (preset, name, icon) = Presets[i];
            var cell = new UiRect(r.X + i * (pw + 8), y, pw, 64);
            var target = _solarDay?.TimeOf(preset);
            bool current = target is { } tt && Math.Abs((tt - setup.Utc).TotalMinutes) < 1;
            var it = ui.Selectable(UiContext.Id("time.preset", i), cell, current, 10);
            if (it.Clicked && target is { } t)
            {
                setup.Utc = DateTime.SpecifyKind(new DateTime(t.Ticks - t.Ticks % TimeSpan.TicksPerMinute), DateTimeKind.Utc);
                shell.TimeChanged();
            }
            b.Icon(icon, new Vector2(cell.Center.X, cell.Y + 22), 22, current ? UiTheme.AccentBright : UiTheme.TextSecondary);
            ui.Label(new UiRect(cell.X, cell.Y + 38, cell.W, 18), name, UiTheme.Small, current ? UiTheme.Text : UiTheme.TextSecondary, UiTheme.Medium, TextAlign.Center);
        }
        y += 82;

        // Date.
        ui.SectionHeader(new UiRect(r.X, y, r.W, 26), "Date", Icons.CalendarMonth);
        y += 36;
        float cw = (r.W - 2 * 10) / 3;
        int dayDelta = ui.Stepper(UiContext.Id("time.day"), new UiRect(r.X, y, cw, UiTheme.ControlHeight), text.Number(shown.Day, "0"));
        int monthDelta = ui.Stepper(UiContext.Id("time.month"), new UiRect(r.X + cw + 10, y, cw, UiTheme.ControlHeight), MonthNames[shown.Month - 1]);
        int yearDelta = ui.Stepper(UiContext.Id("time.year"), new UiRect(r.X + 2 * (cw + 10), y, cw, UiTheme.ControlHeight), text.Number(shown.Year, "0"));
        if (dayDelta != 0 || monthDelta != 0 || yearDelta != 0)
        {
            var next = shown.AddDays(dayDelta).AddMonths(monthDelta).AddYears(yearDelta);
            SetTime(next, local, offset);
        }
        y += UiTheme.ControlHeight + 10;
        if (ui.Button(UiContext.Id("time.today"), new UiRect(r.X, y, 180, 34), "Today, now", ButtonKind.Ghost, Icons.Today, true, UiTheme.Small + 0.5f))
        {
            var now = DateTime.UtcNow;
            setup.Utc = DateTime.SpecifyKind(now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMinute)), DateTimeKind.Utc);
            shell.TimeChanged();
        }
        y += 50;

        // Sun events and season.
        float tw = (r.W - 3 * 8) / 4;
        var tile = new UiRect(r.X, y, tw, 62);
        var day = _solarDay;
        MenuChrome.Stat(ui, tile, "Sunrise", day?.Sunrise is { } sr ? text.Clock((local ? sr + offset : sr).TimeOfDay) : "—");
        MenuChrome.Stat(ui, tile.Offset(tw + 8, 0), "Sunset", day?.Sunset is { } ss ? text.Clock((local ? ss + offset : ss).TimeOfDay) : "—");
        MenuChrome.Stat(ui, tile.Offset(2 * (tw + 8), 0), "Day length",
            day is { Sunrise: { } a, Sunset: { } z } ? text.Concat(text.Number(Math.Floor((z - a).TotalHours), "0", "h"), " ", text.Number((z - a).Minutes, "00", "m"))
            : day is { NoonElevation: > 0 } ? "24 h" : "0 h");
        MenuChrome.Stat(ui, tile.Offset(3 * (tw + 8), 0), "Season", SetupScreen.SeasonName(setup.Season), UiTheme.AccentBright);
        y += 76;
        ui.Paragraph(new UiRect(r.X, y, r.W, 0),
            "The season follows from the date and the airport's hemisphere: it sets the sun's path today and, as the world data arrives, the vegetation.",
            UiTheme.Caption + 0.5f, UiTheme.TextMuted);
        y += 40;
        ui.EndScroll(y - rest.Y);
    }

    private void SetTime(DateTime shown, bool local, TimeSpan offset)
    {
        var utc = local ? shown - offset : shown;
        shell.Setup.Utc = DateTime.SpecifyKind(utc, DateTimeKind.Utc);
        shell.TimeChanged();
    }

    private void Tick(UiRect track, double fraction, char icon)
    {
        float x = track.X + track.W * (float)fraction;
        ui.Batch.FillRect(new UiRect(x - 0.75f, track.Y - 3, 1.5f, track.H + 6), UiTheme.Fade(UiTheme.Text, 0.7f));
        ui.Batch.Icon(icon, new Vector2(x, track.Y - 10), 12, UiTheme.TextSecondary);
    }

    private string Hemisphere() => shell.Setup.Airport.Reference.Latitude >= 0 ? "northern hemisphere" : "southern hemisphere";

    /// <summary>Sun events of the shown day and the colour of the sky every 15 minutes (recomputed when the day changes).</summary>
    private void PrepareDay(DateTime shown, TimeSpan offset)
    {
        var setup = shell.Setup;
        var key = shown.Date;
        if (key == _dayKey && ReferenceEquals(_dayAirport, setup.Airport) && _solarDay is not null)
            return;
        _dayKey = key;
        _dayAirport = setup.Airport;
        double lat = setup.Airport.Reference.Latitude, lon = setup.Airport.Reference.Longitude;
        bool local = shell.Settings.Interface.LocalTime;
        var startUtc = DateTime.SpecifyKind(local ? key - offset : key, DateTimeKind.Utc);
        _solarDay = SolarDay.Compute(startUtc.AddHours(12), lat, lon);
        for (int i = 0; i < _dayColors.Length; i++)
        {
            double elev = SunPosition.Compute(startUtc.AddMinutes(i * 15 + 7.5), lat, lon).Elevation * 180 / Math.PI;
            _dayColors[i] = SkyColor(elev);
        }
    }

    /// <summary>Illustrative sky colour for a sun elevation (degrees): night, blue hour, golden hour, day.</summary>
    private static Color SkyColor(double elevation)
    {
        var night = new Color(16, 22, 44);
        var blue = new Color(46, 64, 128);
        var golden = new Color(236, 150, 80);
        var day = new Color(92, 162, 232);
        if (elevation < -12) return night;
        if (elevation < -4) return Color.Lerp(night, blue, (float)((elevation + 12) / 8));
        if (elevation < 2) return Color.Lerp(blue, golden, (float)((elevation + 4) / 6));
        if (elevation < 12) return Color.Lerp(golden, day, (float)((elevation - 2) / 10));
        return day;
    }
}
