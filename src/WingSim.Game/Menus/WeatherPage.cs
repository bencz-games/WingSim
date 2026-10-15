using Microsoft.Xna.Framework;
using WingSim.Engine.Settings;
using WingSim.Engine.UI.Core;
using WingSim.Engine.UI.Rendering;
using WingSim.Engine.UI.Text;
using WingSim.Environment.Atmosphere;
using WingSim.Environment.Surface;
using WingSim.Environment.Weather;

namespace WingSim.Game.Menus;

/// <summary>
/// Weather tab: real weather (METAR) toggle, the presets, the METAR summary of what is set, and the full editor
/// over the shared <see cref="WeatherScenario"/>: surface (temperature or ISA deviation, dew point, QNH, with the
/// resulting density altitude), wind (METAR wind, gusts, turbulence, winds aloft), cloud layers, visibility with
/// fog and precipitation, and the runway condition with its RWYCC.
/// </summary>
internal sealed class WeatherPage(ISimulatorShell shell, UiContext ui)
{
    private static readonly string[] EditorNames = ["Surface", "Wind", "Clouds", "Visibility", "Runway"];
    private static readonly string[] ModelNames = ["GFS (NOAA)", "ECMWF", "METAR only"];
    private static readonly string[] TurbulenceNames = ["None", "Light", "Moderate", "Severe"];
    private static readonly string[] PrecipitationNames = ["None", "Rain", "Drizzle", "Showers", "Snow", "Hail"];
    private static readonly PrecipitationType[] PrecipitationTypes = [PrecipitationType.Rain, PrecipitationType.Rain, PrecipitationType.Drizzle,
        PrecipitationType.Showers, PrecipitationType.Snow, PrecipitationType.Hail];
    private static readonly string[] IntensityNames = ["Light", "Moderate", "Heavy"];
    private static readonly CloudType[] CloudTypes = [CloudType.Cumulus, CloudType.Stratocumulus, CloudType.Stratus, CloudType.Altocumulus,
        CloudType.Altostratus, CloudType.Nimbostratus, CloudType.Cumulonimbus, CloudType.Cirrus];
    private static readonly string[] CloudNames = ["Cumulus", "Stratocumulus", "Stratus", "Altocumulus", "Altostratus", "Nimbostratus", "Cumulonimbus", "Cirrus"];
    private static readonly string[] OktaNames = ["Clear 0/8", "FEW 1/8", "FEW 2/8", "SCT 3/8", "SCT 4/8", "BKN 5/8", "BKN 6/8", "BKN 7/8", "OVC 8/8"];
    private static readonly double[] Visibilities = [100, 200, 300, 400, 500, 600, 800, 1000, 1200, 1500, 2000, 2500, 3000, 4000, 5000, 6000, 7000,
        8000, 10_000, 15_000, 20_000, 30_000, 40_000, 50_000];
    private static readonly RunwayContaminant[] Contaminants = Enum.GetValues<RunwayContaminant>();
    private static readonly string[] ContaminantNames = ["Dry", "Wet", "Slippery wet", "Frost", "Standing water", "Slush", "Dry snow", "Wet snow",
        "Compacted snow", "Snow on compacted snow", "Ice", "Wet ice", "Water on compacted snow", "Snow on ice"];
    private static readonly int ScrollId = UiContext.Id("weather.scroll");

    private WeatherScenario? _derivedFor;
    private double _densityAltitude, _pressureAltitude, _isaDeviation, _humidity;
    private string _metar = "";
    private RunwayConditionReport _runwayReport;
    private DateTime _metarTime;
    private string? _metarStation;

    /// <summary>Selected editor section (Surface, Wind, Clouds, Visibility, Runway).</summary>
    public int Editor { get; set; }

    private bool _scrollToEditor;

    /// <summary>Opens an editor section scrolled into view (screenshots, deep links).</summary>
    public void ShowEditor(int editor)
    {
        Editor = editor;
        _scrollToEditor = true;
    }

    public void Draw(UiRect area)
    {
        var setup = shell.Setup;
        var rest = MenuChrome.PageHeader(ui, area, "Weather", setup.WeatherCustomised ? "Custom" : MenuLookup.Preset(shell.WeatherPresets, setup.WeatherPresetId)?.Name ?? "Custom");
        ui.BeginScroll(ScrollId, rest);
        var r = new UiRect(rest.X, rest.Y, rest.W - 8, 0);
        float y = r.Y;
        Derive();

        // Real weather.
        var real = new UiRect(r.X, y, r.W, 58);
        ui.Card(real, 10);
        ui.Batch.Icon(Icons.SatelliteAlt, new Vector2(real.X + 26, real.Center.Y), 22, UiTheme.AccentBright);
        var source = shell.RealWeather;
        ui.Label(new UiRect(real.X + 50, real.Y + 8, real.W - 140, 22), "Real weather (METAR)", UiTheme.Body, UiTheme.Text, UiTheme.Medium);
        ui.LabelFit(new UiRect(real.X + 50, real.Y + 30, real.W - 140, 18),
            source is { Available: true } ? ui.Text.Concat("Live reports from ", source.Name, " for ", setup.Airport.Ident)
                : "No live weather source is installed yet — the scenario below is used", UiTheme.Caption + 0.5f, UiTheme.TextMuted);
        bool realWeather = setup.Weather.RealWeather;
        if (ui.Switch(UiContext.Id("weather.real"), new UiRect(real.Right - 70, real.Y, 58, real.H), ref realWeather, source is { Available: true }))
            Set(setup.Weather with { RealWeather = realWeather });
        y = real.Bottom + 8;
        if (realWeather)
        {
            // The global model behind real weather: its 4D field is what each aircraft flies through (research 14 B1).
            ui.Caption(new UiRect(r.X, y + 6, 130, 18), "Global model");
            int model = setup.WeatherModel switch
            {
                WingSim.Environment.Weather.Field.WeatherFieldSource.Gfs => 0,
                WingSim.Environment.Weather.Field.WeatherFieldSource.Ecmwf => 1,
                _ => 2,
            };
            if (ui.Segmented(UiContext.Id("weather.model"), new UiRect(r.X + 130, y, r.W - 130, UiTheme.ControlHeight), ModelNames, ref model))
            {
                setup.WeatherModel = model switch
                {
                    0 => WingSim.Environment.Weather.Field.WeatherFieldSource.Gfs,
                    1 => WingSim.Environment.Weather.Field.WeatherFieldSource.Ecmwf,
                    _ => WingSim.Environment.Weather.Field.WeatherFieldSource.Scenario,
                };
                shell.WeatherChanged();
            }
            y += UiTheme.ControlHeight + 4;
            ui.LabelFit(new UiRect(r.X, y, r.W, 18), shell.WeatherFieldStatus ?? (setup.WeatherModel == WingSim.Environment.Weather.Field.WeatherFieldSource.Ecmwf
                ? "ECMWF IFS Open Data 0.25° (© ECMWF, CC BY 4.0): ~40 MB per forecast step, cached"
                : setup.WeatherModel == WingSim.Environment.Weather.Field.WeatherFieldSource.Gfs
                    ? "NOAA/NCEP GFS 0.25° (public domain): a regional subset of ~150 kB per hour, cached"
                    : "The METAR column only (no horizontal variation)"), UiTheme.Caption + 0.5f, UiTheme.TextMuted);
            y += 22;
        }
        y += 8;

        // Presets.
        ui.Caption(new UiRect(r.X, y, r.W, 18), "Presets");
        y += 24;
        var presets = shell.WeatherPresets;
        const int columns = 3;
        float pw = (r.W - (columns - 1) * 8) / columns;
        for (int i = 0; i < presets.Count; i++)
        {
            var p = presets[i];
            var cell = new UiRect(r.X + (i % columns) * (pw + 8), y + (i / columns) * 50, pw, 44);
            bool selected = !setup.WeatherCustomised && p.Id == setup.WeatherPresetId;
            var it = ui.Selectable(UiContext.Id("weather.preset", i), cell, selected, 10);
            if (it.Clicked)
            {
                setup.WeatherPresetId = p.Id;
                setup.Weather = p.ScenarioFor(setup.RunwayHeadingDeg) with { RealWeather = setup.Weather.RealWeather };
                setup.WeatherWindFollowsRunway = p.RunwayRelativeWind;
                shell.WeatherChanged();
                setup.WeatherCustomised = false;
            }
            ui.Batch.Icon(Icons.ForWeather(p.Icon), new Vector2(cell.X + 24, cell.Center.Y), 22, selected ? UiTheme.AccentBright : UiTheme.TextSecondary);
            ui.LabelFit(new UiRect(cell.X + 44, cell.Y, cell.W - 50, cell.H), p.Name, UiTheme.Small + 0.5f, selected ? UiTheme.Text : UiTheme.TextSecondary, UiTheme.Medium);
        }
        y += (presets.Count + columns - 1) / columns * 50 + 12;

        // METAR line.
        var metar = new UiRect(r.X, y, r.W, 40);
        ui.Batch.FillRect(metar, UiTheme.Field, 8);
        ui.Batch.StrokeRect(metar, UiTheme.FieldBorder, 8, 1);
        ui.Label(new UiRect(metar.X + 12, metar.Y, 60, metar.H), "METAR", UiTheme.Caption, UiTheme.AccentBright, UiTheme.Strong);
        // Real weather: the report that was decoded and applied, as received; otherwise the scenario written as a METAR.
        string metarText = setup.Weather.RealWeather && shell.AppliedMetar is { } applied ? applied : _metar;
        ui.LabelFit(new UiRect(metar.X + 70, metar.Y, metar.W - 82, metar.H), metarText, UiTheme.Small + 0.5f, UiTheme.Text, UiTheme.Medium);
        y = metar.Bottom + 18;

        // Editor.
        int editor = Editor;
        if (_scrollToEditor)
        {
            ui.SetScroll(ScrollId, y - rest.Y - 12);
            _scrollToEditor = false;
        }
        if (ui.Segmented(UiContext.Id("weather.editor"), new UiRect(r.X, y, r.W, UiTheme.ControlHeight), EditorNames, ref editor))
            Editor = editor;
        y += UiTheme.ControlHeight + 16;
        y = Editor switch
        {
            0 => DrawSurface(r, y),
            1 => DrawWind(r, y),
            2 => DrawClouds(r, y),
            3 => DrawVisibility(r, y),
            _ => DrawRunway(r, y),
        };
        ui.EndScroll(y - rest.Y + 8);
    }

    private void Set(WeatherScenario next)
    {
        shell.Setup.Weather = next;
        shell.WeatherChanged();
    }

    /// <summary>Values derived from the scenario (column, METAR), recomputed only when the scenario changes.</summary>
    private void Derive()
    {
        var setup = shell.Setup;
        var wx = setup.Weather;
        var minute = new DateTime(setup.Utc.Ticks - setup.Utc.Ticks % TimeSpan.TicksPerMinute, DateTimeKind.Utc);
        if (ReferenceEquals(wx, _derivedFor) && minute == _metarTime && _metarStation == setup.Airport.Ident)
            return;
        _derivedFor = wx;
        _metarTime = minute;
        _metarStation = setup.Airport.Ident;
        double elevation = setup.Airport.Elevation;
        var sample = wx.BuildColumn(elevation).Sample(elevation);
        _densityAltitude = sample.DensityAltitude;
        _pressureAltitude = StandardAtmosphere.PressureAltitude(sample.Pressure);
        _isaDeviation = wx.IsaDeviationAt(elevation);
        _humidity = wx.RelativeHumidity;
        _metar = wx.ToMetar(setup.Airport.Ident, setup.Utc);
        _runwayReport = wx.BuildRunwayReport();
    }

    // ---- Surface -----------------------------------------------------------------------------------------------------

    private float DrawSurface(UiRect r, float y)
    {
        var wx = shell.Setup.Weather;
        var u = shell.Units;
        var text = ui.Text;
        string t = u.Symbol(Quantity.Temperature);
        double elevation = shell.Setup.Airport.Elevation;

        double temp = u.ToDisplay(Quantity.Temperature, wx.SurfaceTemperatureC);
        if (ui.NumberStepper(UiContext.Id("wx.temp"), Row(r, y, "Temperature", "Outside air temperature at the aerodrome"), ref temp,
                Math.Round(u.ToDisplay(Quantity.Temperature, -60)), Math.Round(u.ToDisplay(Quantity.Temperature, 55)), 1, "0", t))
        {
            double c = u.FromDisplay(Quantity.Temperature, temp);
            Set(wx with { SurfaceTemperatureC = c, DewPointC = Math.Min(wx.DewPointC, c) });
        }
        y += 56;
        double isa = u.ToDisplay(Quantity.TemperatureDelta, _isaDeviation);
        if (ui.NumberStepper(UiContext.Id("wx.isa"), Row(r, y, "ISA deviation", text.Concat("Standard day at this elevation is ", IsaText(elevation))), ref isa,
                -80, 80, 1, "+0;−0;0", t))
            Set(wx.WithIsaDeviation(u.FromDisplay(Quantity.TemperatureDelta, isa), elevation));
        y += 56;
        double dew = u.ToDisplay(Quantity.Temperature, wx.DewPointC);
        if (ui.NumberStepper(UiContext.Id("wx.dew"), Row(r, y, "Dew point", text.Concat("Relative humidity ", text.Number(_humidity * 100, "0", "%"))), ref dew,
                Math.Round(u.ToDisplay(Quantity.Temperature, -70)), Math.Round(temp), 1, "0", t))
            Set(wx with { DewPointC = Math.Min(u.FromDisplay(Quantity.Temperature, dew), wx.SurfaceTemperatureC) });
        y += 56;
        double qnh = u.ToDisplay(Quantity.Pressure, wx.QnhHpa);
        bool inHg = u.Settings.Pressure == PressureUnit.InchesOfMercury;
        if (ui.NumberStepper(UiContext.Id("wx.qnh"), Row(r, y, "QNH", "Altimeter setting: reads field elevation on the ground"), ref qnh,
                inHg ? 27.5 : 930, inHg ? 31.5 : 1070, inHg ? 0.01 : 1, inHg ? "0.00" : "0", u.Symbol(Quantity.Pressure)))
            Set(wx with { QnhHpa = u.FromDisplay(Quantity.Pressure, qnh) });
        y += 62;

        float tw = (r.W - 2 * 8) / 3;
        var tile = new UiRect(r.X, y, tw, 62);
        string alt = u.Symbol(Quantity.Altitude);
        MenuChrome.Stat(ui, tile, "Density altitude", text.Number(u.ToDisplay(Quantity.Altitude, _densityAltitude), "#,0", alt),
            _densityAltitude - elevation > 1500 ? UiTheme.Warning : UiTheme.AccentBright);
        MenuChrome.Stat(ui, tile.Offset(tw + 8, 0), "Pressure altitude", text.Number(u.ToDisplay(Quantity.Altitude, _pressureAltitude), "#,0", alt));
        double lcl = 125 * Math.Max(0, wx.SurfaceTemperatureC - wx.DewPointC);
        MenuChrome.Stat(ui, tile.Offset(2 * (tw + 8), 0), "Cumulus base ≈", text.Number(u.ToDisplay(Quantity.Altitude, lcl), "#,0", u.Symbol(Quantity.Altitude)));
        y += 74;
        ui.Paragraph(new UiRect(r.X, y, r.W, 0),
            "Density altitude sets engine thrust and wing lift: a hot or high field needs a longer take-off run. The cumulus base is the lifting condensation level, 125 m per °C of spread.",
            UiTheme.Caption + 0.5f, UiTheme.TextMuted);
        return y + 44;
    }

    private ReadOnlySpan<char> IsaText(double elevation) =>
        ui.Text.Number(shell.Units.ToDisplay(Quantity.Temperature, StandardAtmosphere.Temperature(elevation) - 273.15), "0", shell.Units.Symbol(Quantity.Temperature));

    private UiRect Row(UiRect r, float y, ReadOnlySpan<char> label, ReadOnlySpan<char> hint) =>
        ui.FormRow(new UiRect(r.X, y, r.W, 48), label, hint, 220);

    // ---- Wind ----------------------------------------------------------------------------------------------------------

    private float DrawWind(UiRect r, float y)
    {
        var setup = shell.Setup;
        var wx = setup.Weather;
        var u = shell.Units;
        var text = ui.Text;
        string spd = u.Symbol(Quantity.Speed);

        // Compass with the runway and the wind, beside the surface wind fields.
        var compass = new UiRect(r.Right - 150, y, 150, 150);
        DrawCompass(compass, wx.SurfaceWind, setup.RunwayHeadingDeg);
        var fields = new UiRect(r.X, y, r.W - 166, 0);
        double dir = wx.SurfaceWind.FromDirectionDeg;
        int d = ui.Stepper(UiContext.Id("wx.wind.dir"), ui.FormRow(new UiRect(fields.X, y, fields.W, 46), "Direction", default, 170),
            text.Number(Math.Round(dir / 10) * 10 % 360, "000", "°"));
        if (d != 0)
            Set(wx with { SurfaceWind = wx.SurfaceWind with { FromDirectionDeg = ((Math.Round(dir / 10) * 10 + d * 10) % 360 + 360) % 360 } });
        double speed = u.ToDisplay(Quantity.Speed, wx.SurfaceWind.SpeedKt * 0.514444);
        if (ui.NumberStepper(UiContext.Id("wx.wind.speed"), ui.FormRow(new UiRect(fields.X, y + 52, fields.W, 46), "Speed", default, 170), ref speed,
                0, Math.Round(u.ToDisplay(Quantity.Speed, 60 * 0.514444)), 1, "0", spd))
        {
            double kt = u.FromDisplay(Quantity.Speed, speed) / 0.514444;
            Set(wx with { SurfaceWind = wx.SurfaceWind with { SpeedKt = kt, GustKt = wx.SurfaceWind.GustKt > 0 ? Math.Max(wx.SurfaceWind.GustKt, kt) : 0 } });
        }
        double gust = u.ToDisplay(Quantity.Speed, Math.Max(wx.SurfaceWind.GustKt, 0) * 0.514444);
        if (ui.NumberStepper(UiContext.Id("wx.wind.gust"), ui.FormRow(new UiRect(fields.X, y + 104, fields.W, 46), "Gusts", default, 170), ref gust,
                0, Math.Round(u.ToDisplay(Quantity.Speed, 80 * 0.514444)), 1, "0", gust <= speed + 0.5 ? "(none)" : spd))
        {
            double kt = u.FromDisplay(Quantity.Speed, gust) / 0.514444;
            Set(wx with { SurfaceWind = wx.SurfaceWind with { GustKt = kt <= wx.SurfaceWind.SpeedKt ? 0 : kt } });
        }
        y += 162;
        var (head, cross) = setup.RunwayWind();
        ui.Batch.Icon(Icons.Navigation, new Vector2(r.X + 9, y + 10), 16, UiTheme.AccentBright);
        ui.LabelFit(new UiRect(r.X + 24, y, r.W - 24, 20),
            text.Concat(text.Concat("RWY ", setup.RunwayDesignator, ":  "),
                text.Concat(head >= 0 ? "headwind " : "tailwind ", text.Number(u.ToDisplay(Quantity.Speed, Math.Abs(head) * 0.514444), "0", spd)),
                text.Concat("  ·  crosswind ", text.Number(u.ToDisplay(Quantity.Speed, Math.Abs(cross) * 0.514444), "0", spd)),
                Math.Abs(cross) < 0.5 ? "" : cross > 0 ? " from the right" : " from the left"),
            UiTheme.Small, Math.Abs(cross) > 25 || head < -10 ? UiTheme.Warning : UiTheme.TextSecondary);
        y += 34;

        ui.SectionHeader(new UiRect(r.X, y, r.W, 26), "Turbulence", Icons.Air);
        y += 36;
        int turbulence = (int)wx.Turbulence;
        if (ui.Segmented(UiContext.Id("wx.turb"), new UiRect(r.X, y, r.W, UiTheme.ControlHeight), TurbulenceNames, ref turbulence))
            Set(wx with { Turbulence = (TurbulenceLevel)turbulence });
        y += UiTheme.ControlHeight + 8;
        ui.Paragraph(new UiRect(r.X, y, r.W, 0), "Dryden continuous turbulence above the boundary layer (MIL-F-8785C); gusts add mechanical turbulence near the ground.",
            UiTheme.Caption + 0.5f, UiTheme.TextMuted);
        y += 40;

        ui.SectionHeader(new UiRect(r.X, y, r.W, 26), "Winds aloft", Icons.Layers);
        y += 34;
        var layers = wx.WindsAloft;
        string alt = u.Symbol(Quantity.Altitude);
        for (int i = 0; i < layers.Count; i++)
        {
            var l = layers[i];
            float cw = (r.W - 44 - 2 * 8) / 3;
            var a = new UiRect(r.X, y, cw, UiTheme.ControlHeight);
            double altitude = u.ToDisplay(Quantity.Altitude, l.AltitudeFt * 0.3048);
            double step = u.Settings.Altitude == AltitudeUnit.Metres ? 300 : 1000;
            if (ui.NumberStepper(UiContext.Id("wx.aloft.alt", i), a, ref altitude, step, u.ToDisplay(Quantity.Altitude, 45_000 * 0.3048), step, "#,0", alt))
                SetAloft(i, l with { AltitudeFt = u.FromDisplay(Quantity.Altitude, altitude) / 0.3048 });
            int dd = ui.Stepper(UiContext.Id("wx.aloft.dir", i), a.Offset(cw + 8, 0), text.Number(l.FromDirectionDeg, "000", "°"));
            if (dd != 0)
                SetAloft(i, l with { FromDirectionDeg = ((l.FromDirectionDeg + dd * 10) % 360 + 360) % 360 });
            double s = u.ToDisplay(Quantity.Speed, l.SpeedKt * 0.514444);
            if (ui.NumberStepper(UiContext.Id("wx.aloft.spd", i), a.Offset(2 * (cw + 8), 0), ref s, 0, Math.Round(u.ToDisplay(Quantity.Speed, 200 * 0.514444)), 5, "0", spd))
                SetAloft(i, l with { SpeedKt = u.FromDisplay(Quantity.Speed, s) / 0.514444 });
            if (ui.IconButton(UiContext.Id("wx.aloft.del", i), new UiRect(r.Right - 38, y + 2, 34, 34), Icons.Delete, false, 18))
                Set(wx with { WindsAloft = Without(layers, i) });
            y += UiTheme.ControlHeight + 8;
        }
        if (layers.Count < 8 && ui.Button(UiContext.Id("wx.aloft.add"), new UiRect(r.X, y + 2, 170, 34), "Add wind layer", ButtonKind.Ghost, Icons.Add, true, UiTheme.Small + 0.5f))
        {
            var last = layers.Count > 0 ? layers.MaxBy(l => l.AltitudeFt)! : new WindLayerSpec(0, wx.SurfaceWind.FromDirectionDeg, wx.SurfaceWind.SpeedKt);
            Set(wx with { WindsAloft = [.. layers, new WindLayerSpec(last.AltitudeFt + 5000, last.FromDirectionDeg, last.SpeedKt + 10)] });
        }
        return y + 48;
    }

    /// <summary>A copy of a list without one element (no lambda: a captured loop index would allocate every frame).</summary>
    private static T[] Without<T>(IReadOnlyList<T> list, int index)
    {
        var copy = new List<T>(list);
        copy.RemoveAt(index);
        return [.. copy];
    }

    private void SetAloft(int index, WindLayerSpec layer)
    {
        var wx = shell.Setup.Weather;
        var list = wx.WindsAloft.ToArray();
        list[index] = layer;
        Set(wx with { WindsAloft = list });
    }

    private void DrawCompass(UiRect r, SurfaceWindSpec wind, double runwayDeg)
    {
        var b = ui.Batch;
        var c = r.Center;
        float radius = r.W * 0.5f - 8;
        b.Circle(c, radius + 6, UiTheme.Fade(UiTheme.Surface, 1.4f));
        b.StrokeRect(new UiRect(c.X - radius, c.Y - radius, radius * 2, radius * 2), UiTheme.FieldBorder, radius, 1);
        for (int i = 0; i < 36; i++)
        {
            float a = i * MathF.PI / 18;
            var dir = new Vector2(MathF.Sin(a), -MathF.Cos(a));
            float inner = i % 9 == 0 ? radius - 10 : radius - 5;
            b.Line(c + dir * inner, c + dir * radius, i % 9 == 0 ? 1.6f : 1, UiTheme.Fade(UiTheme.Text, i % 9 == 0 ? 0.6f : 0.25f));
        }
        b.Text("N", new UiRect(c.X - 8, c.Y - radius + 10, 16, 14), UiTheme.Strong, UiTheme.Caption, UiTheme.TextSecondary, TextAlign.Center);
        // Runway through the centre.
        float rw = (float)(runwayDeg * Math.PI / 180);
        var rd = new Vector2(MathF.Sin(rw), -MathF.Cos(rw));
        b.Line(c - rd * radius * 0.55f, c + rd * radius * 0.55f, 9, new Color(70, 78, 94));
        b.Line(c - rd * radius * 0.45f, c + rd * radius * 0.45f, 1, UiTheme.Fade(UiTheme.Text, 0.6f));
        // Wind arrow: from the direction the wind comes from, pointing to the centre.
        if (wind.SpeedKt >= 0.5)
        {
            float wd = (float)(wind.FromDirectionDeg * Math.PI / 180);
            var from = new Vector2(MathF.Sin(wd), -MathF.Cos(wd));
            var tail = c + from * (radius - 4);
            var tip = c + from * 12;
            b.Line(tail, tip, 3, UiTheme.AccentBright);
            var side = new Vector2(-from.Y, from.X);
            b.Line(tip, tip + from * 10 + side * 7, 3, UiTheme.AccentBright);
            b.Line(tip, tip + from * 10 - side * 7, 3, UiTheme.AccentBright);
        }
        else
        {
            b.Text("CALM", new UiRect(c.X - 30, c.Y + 14, 60, 16), UiTheme.Strong, UiTheme.Caption, UiTheme.TextSecondary, TextAlign.Center);
        }
    }

    // ---- Clouds ---------------------------------------------------------------------------------------------------------

    private float DrawClouds(UiRect r, float y)
    {
        var wx = shell.Setup.Weather;
        var u = shell.Units;
        var text = ui.Text;
        var layers = wx.Clouds;
        string alt = u.Symbol(Quantity.Altitude);
        double step = u.Settings.Altitude == AltitudeUnit.Metres ? 100 : 500;
        if (layers.Count == 0)
        {
            ui.Label(new UiRect(r.X, y, r.W, 30), "Sky clear — no cloud layers.", UiTheme.Body, UiTheme.TextSecondary);
            y += 40;
        }
        for (int i = 0; i < layers.Count; i++)
        {
            var l = layers[i];
            var card = new UiRect(r.X, y, r.W, 128);
            ui.Card(card, 10);
            float cw = (card.W - 24 - 44 - 8) / 2;
            int type = Array.IndexOf(CloudTypes, l.Type);
            int dt = ui.Stepper(UiContext.Id("wx.cloud.type", i), new UiRect(card.X + 12, card.Y + 12, cw, UiTheme.ControlHeight), CloudNames[Math.Max(0, type)]);
            if (dt != 0)
                SetCloud(i, l with { Type = CloudTypes[((type + dt) % CloudTypes.Length + CloudTypes.Length) % CloudTypes.Length] });
            int dc = ui.Stepper(UiContext.Id("wx.cloud.cover", i), new UiRect(card.X + 20 + cw, card.Y + 12, cw, UiTheme.ControlHeight),
                OktaNames[Math.Clamp(l.CoverageOktas, 0, 8)], true, l.CoverageOktas > 1, l.CoverageOktas < 8);
            if (dc != 0)
                SetCloud(i, l with { CoverageOktas = Math.Clamp(l.CoverageOktas + dc, 1, 8) });
            if (ui.IconButton(UiContext.Id("wx.cloud.del", i), new UiRect(card.Right - 46, card.Y + 14, 34, 34), Icons.Delete, false, 18))
                Set(wx with { Clouds = Without(layers, i) });
            double baseFt = u.ToDisplay(Quantity.Altitude, l.BaseFtAgl * 0.3048);
            double topFt = u.ToDisplay(Quantity.Altitude, l.TopFtAgl * 0.3048);
            var baseRect = new UiRect(card.X + 12, card.Y + 78, cw, UiTheme.ControlHeight);
            ui.Caption(new UiRect(baseRect.X + 2, baseRect.Y - 17, cw, 14), "Base AGL");
            ui.Caption(new UiRect(baseRect.X + cw + 10, baseRect.Y - 17, cw, 14), "Top AGL");
            if (ui.NumberStepper(UiContext.Id("wx.cloud.base", i), baseRect, ref baseFt, 0, topFt - step, step, "#,0", alt))
                SetCloud(i, l with { BaseFtAgl = u.FromDisplay(Quantity.Altitude, baseFt) / 0.3048 });
            if (ui.NumberStepper(UiContext.Id("wx.cloud.top", i), baseRect.Offset(cw + 8, 0), ref topFt, baseFt + step, u.ToDisplay(Quantity.Altitude, 50_000 * 0.3048), step, "#,0", alt))
                SetCloud(i, l with { TopFtAgl = u.FromDisplay(Quantity.Altitude, topFt) / 0.3048 });
            y += card.H + 10;
        }
        if (layers.Count < 5 && ui.Button(UiContext.Id("wx.cloud.add"), new UiRect(r.X, y, 170, 34), "Add cloud layer", ButtonKind.Ghost, Icons.Add, true, UiTheme.Small + 0.5f))
        {
            double top = layers.Count > 0 ? layers.Max(c => c.TopFtAgl) : 0;
            Set(wx with { Clouds = [.. layers, new CloudLayerSpec(top < 8000 ? CloudType.Altocumulus : CloudType.Cirrus, 3, top + 2000, top + 4000)] });
        }
        y += 44;
        ui.Paragraph(new UiRect(r.X, y, r.W, 0),
            text.Concat("Up to four volumetric layers and one cirrus sheet are drawn; overlapping layers are stacked. Heights are above the aerodrome (",
                text.Number(u.ToDisplay(Quantity.Altitude, shell.Setup.Airport.Elevation), "#,0", alt), " MSL)."),
            UiTheme.Caption + 0.5f, UiTheme.TextMuted);
        return y + 44;
    }

    private void SetCloud(int index, CloudLayerSpec layer)
    {
        var wx = shell.Setup.Weather;
        var list = wx.Clouds.ToArray();
        list[index] = layer;
        Set(wx with { Clouds = list });
    }

    // ---- Visibility, fog, precipitation -------------------------------------------------------------------------------

    private float DrawVisibility(UiRect r, float y)
    {
        var wx = shell.Setup.Weather;
        var u = shell.Units;
        var text = ui.Text;

        int vi = Nearest(Visibilities, wx.VisibilityM);
        int dv = ui.Stepper(UiContext.Id("wx.vis"), Row(r, y, "Visibility", "Prevailing horizontal visibility"), VisibilityText(wx.VisibilityM), true, vi > 0, vi < Visibilities.Length - 1);
        if (dv != 0)
            Set(wx with { VisibilityM = Visibilities[Math.Clamp(vi + dv, 0, Visibilities.Length - 1)] });
        y += 60;

        ui.SectionHeader(new UiRect(r.X, y, r.W, 26), "Fog", Icons.Foggy);
        y += 34;
        bool fog = wx.Fog is not null;
        if (ui.Switch(UiContext.Id("wx.fog"), new UiRect(r.X, y, r.W, 44), ref fog))
            Set(wx with { Fog = fog ? new FogSpec(Math.Min(400, wx.VisibilityM), 300) : null });
        ui.Label(new UiRect(r.X, y, r.W - 70, 44), "Ground fog layer", UiTheme.Body, UiTheme.Text);
        y += 52;
        if (wx.Fog is { } f)
        {
            int fi = Nearest(Visibilities, f.VisibilityM);
            int df = ui.Stepper(UiContext.Id("wx.fog.vis"), Row(r, y, "Visibility in fog", "Below 1000 m it is reported as FG, above as mist (BR)"), VisibilityText(f.VisibilityM), true, fi > 0, fi < 9);
            if (df != 0)
                Set(wx with { Fog = f with { VisibilityM = Visibilities[Math.Clamp(fi + df, 0, 9)] } });
            y += 56;
            double top = u.ToDisplay(Quantity.Altitude, f.TopFtAgl * 0.3048);
            double step = u.Settings.Altitude == AltitudeUnit.Metres ? 30 : 100;
            if (ui.NumberStepper(UiContext.Id("wx.fog.top"), Row(r, y, "Fog top", "Height of the fog layer above the aerodrome"), ref top, step, step * 20, step, "#,0", u.Symbol(Quantity.Altitude)))
                Set(wx with { Fog = f with { TopFtAgl = u.FromDisplay(Quantity.Altitude, top) / 0.3048 } });
            y += 60;
        }

        ui.SectionHeader(new UiRect(r.X, y, r.W, 26), "Precipitation", Icons.Umbrella);
        y += 36;
        int precip = wx.Precipitation is { } p ? Array.IndexOf(PrecipitationTypes, p.Type, 1) : 0;
        if (ui.Segmented(UiContext.Id("wx.precip"), new UiRect(r.X, y, r.W, UiTheme.ControlHeight), PrecipitationNames, ref precip))
        {
            Set(wx with
            {
                Precipitation = precip == 0 ? null
                    : new PrecipitationSpec(PrecipitationTypes[precip], wx.Precipitation?.Intensity ?? PrecipitationIntensity.Moderate),
            });
        }
        y += UiTheme.ControlHeight + 10;
        int intensity = (int)(wx.Precipitation?.Intensity ?? PrecipitationIntensity.Moderate);
        if (ui.Segmented(UiContext.Id("wx.precip.int"), new UiRect(r.X, y, r.W, UiTheme.ControlHeight), IntensityNames, ref intensity, wx.Precipitation is not null)
            && wx.Precipitation is { } pr)
            Set(wx with { Precipitation = pr with { Intensity = (PrecipitationIntensity)intensity } });
        y += UiTheme.ControlHeight + 12;
        ui.Paragraph(new UiRect(r.X, y, r.W, 0), "Rain and snow also set the runway: pick its condition on the Runway page.",
            UiTheme.Caption + 0.5f, UiTheme.TextMuted);
        return y + 30;
    }

    private ReadOnlySpan<char> VisibilityText(double metres)
    {
        var u = shell.Units;
        var text = ui.Text;
        if (u.Settings.Distance == DistanceUnit.NauticalMiles)
            return metres >= 9999 ? text.Concat(text.Number(metres / 1609.344, "0", "SM"), " (unrestricted)") : text.Number(metres / 1609.344, metres < 1609 ? "0.00" : "0.0", "SM");
        return metres >= 10_000 ? text.Number(metres / 1000, "0", "km") : text.Number(metres, "#,0", "m");
    }

    private static int Nearest(double[] values, double v)
    {
        int best = 0;
        for (int i = 1; i < values.Length; i++)
        {
            if (Math.Abs(values[i] - v) < Math.Abs(values[best] - v))
                best = i;
        }
        return best;
    }

    // ---- Runway ---------------------------------------------------------------------------------------------------------

    private float DrawRunway(UiRect r, float y)
    {
        var wx = shell.Setup.Weather;
        var rc = wx.RunwayCondition;
        var text = ui.Text;
        int ci = Array.IndexOf(Contaminants, rc.Contaminant);
        int dc = ui.Stepper(UiContext.Id("wx.rwy.cont"), Row(r, y, "Contaminant", "ICAO Global Reporting Format"), ContaminantNames[Math.Max(0, ci)]);
        if (dc != 0)
        {
            var next = Contaminants[((ci + dc) % Contaminants.Length + Contaminants.Length) % Contaminants.Length];
            Set(wx with { RunwayCondition = rc with { Contaminant = next, DepthMm = next is RunwayContaminant.Dry ? 0 : rc.DepthMm } });
        }
        y += 56;
        bool dry = rc.Contaminant == RunwayContaminant.Dry;
        double depth = rc.DepthMm;
        if (ui.NumberStepper(UiContext.Id("wx.rwy.depth"), Row(r, y, "Depth", "Above 3 mm water and slush cause aquaplaning risk"), ref depth, 0, 50, 1, "0", "mm", !dry))
            Set(wx with { RunwayCondition = rc with { DepthMm = depth } });
        y += 56;
        double coverage = rc.CoveragePct;
        if (ui.NumberStepper(UiContext.Id("wx.rwy.cover"), Row(r, y, "Coverage", "Of each runway third; 25 % or less is reported as dry"), ref coverage, 0, 100, 5, "0", "%", !dry))
            Set(wx with { RunwayCondition = rc with { CoveragePct = coverage } });
        y += 62;

        var report = _runwayReport;
        int code = report.Lowest.Rwycc;
        var card = new UiRect(r.X, y, r.W, 86);
        ui.Card(card, 12);
        var codeColor = code >= 5 ? UiTheme.Success : code >= 3 ? UiTheme.Warning : UiTheme.Danger;
        var badge = new UiRect(card.X + 14, card.Y + 14, 58, 58);
        ui.Batch.FillRect(badge, UiTheme.Fade(codeColor, 0.18f), 12);
        ui.Batch.StrokeRect(badge, UiTheme.Fade(codeColor, 0.7f), 12, 1.5f);
        ui.Label(badge, text.Number(code, "0"), 30, codeColor, UiTheme.Strong, TextAlign.Center);
        ui.Label(new UiRect(badge.Right + 16, card.Y + 14, card.W - 100, 24),
            text.Concat("RWYCC ", text.Number(report.Touchdown.Rwycc, "0"), text.Concat("/", text.Number(report.Midpoint.Rwycc, "0"), "/", text.Number(report.Rollout.Rwycc, "0"))),
            UiTheme.Heading, UiTheme.Text, UiTheme.Medium);
        ui.LabelFit(new UiRect(badge.Right + 16, card.Y + 42, card.W - 100, 20),
            text.Concat(BrakingText(code), "  ·  airplane braking μ ≈ ", text.Number(report.Lowest.IndicativeBrakingCoefficient, "0.00")), UiTheme.Small, UiTheme.TextSecondary);
        return card.Bottom + 16;
    }

    private static string BrakingText(int rwycc) => rwycc switch
    {
        6 => "Dry",
        5 => "Braking good",
        4 => "Braking good to medium",
        3 => "Braking medium",
        2 => "Braking medium to poor",
        1 => "Braking poor",
        _ => "Braking nil",
    };
}
