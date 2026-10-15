using Microsoft.Xna.Framework;
using WingSim.Engine.Settings;
using WingSim.Engine.UI.Core;
using WingSim.Engine.UI.Rendering;
using WingSim.Engine.UI.Text;
using WingSim.Environment.Weather;
using WingSim.Simulation.Performance;

namespace WingSim.Game.Menus;

/// <summary>Weather preset lookup without LINQ (menus run every frame).</summary>
internal static class MenuLookup
{
    public static WeatherPreset? Preset(IReadOnlyList<WeatherPreset> presets, string? id)
    {
        for (int i = 0; i < presets.Count; i++)
        {
            if (string.Equals(presets[i].Id, id, StringComparison.Ordinal))
                return presets[i];
        }
        return null;
    }

    /// <summary>"cabin" → "Cabin", "fwd_cargo" → "Fwd cargo" (cached by the caller).</summary>
    public static string Title(string name)
    {
        if (name.Length == 0)
            return name;
        string s = name.Replace('_', ' ').Replace('.', ' ');
        return char.ToUpperInvariant(s[0]) + s[1..];
    }
}

/// <summary>
/// Aircraft tab: every installed package (validated; broken ones listed with their error) with its thumbnail,
/// maker and category, then the selected aircraft's description, livery, payload, fuel tank by tank and the load sheet
/// (<see cref="FuelLoadView"/>: weights and CG against the package's limits and envelope, lateral imbalance), and the
/// take-off performance.
/// </summary>
internal sealed class AircraftPage(ISimulatorShell shell, UiContext ui)
{
    private static readonly int ScrollId = UiContext.Id("aircraft.scroll");

    /// <summary>"Stabilizer trim 4.25 units" (Boeing) or "THS 1.50° UP" (Airbus, <c>trimUnit</c> "deg").</summary>
    private static ReadOnlySpan<char> TrimText(UiText text, double trim, string unit) =>
        unit == "deg"
            ? text.Concat("THS ", text.Number(Math.Abs(trim), "0.00"), trim < 0 ? "° DN" : "° UP")
            : text.Concat("Stabilizer trim ", text.Number(trim, "0.00", "units"));
    private readonly Dictionary<string, string> _titles = new(StringComparer.Ordinal);

    private readonly FuelLoadView _fuel = new(ui, "aircraft.fuel");
    private int _scrollToEnd, _scrollToFuel, _scrollToSheet;
    private float _fuelSectionY, _sheetSectionY;

    /// <summary>Scrolls to the end of the page (the take-off performance) over the next frames (UI screenshots).</summary>
    public void ScrollToEnd() => _scrollToEnd = 30;

    /// <summary>Scrolls to the fuel and load sheet over the next frames (UI screenshots).</summary>
    public void ScrollToFuel() => _scrollToFuel = 30;

    /// <summary>Scrolls to the load sheet (weights, CG envelope, imbalance) over the next frames (UI screenshots).</summary>
    public void ScrollToLoadSheet() => _scrollToSheet = 30;

    /// <summary>When set, a Load button applies the selection (pause menu: change aircraft in flight).</summary>
    public bool ShowLoadButton { get; set; }

    public void Draw(UiRect area)
    {
        var list = shell.Aircraft;
        var rest = MenuChrome.PageHeader(ui, area, "Aircraft", ui.Text.Concat(ui.Text.Number(list.Count, "0"), " installed"));
        float bottomReserve = ShowLoadButton ? UiTheme.ControlHeight + 16 : 0;
        var view = rest.Inset(0, 0, 0, bottomReserve);
        ui.BeginScroll(ScrollId, view);
        float y = view.Y;
        var setup = shell.Setup;
        for (int i = 0; i < list.Count; i++)
        {
            var entry = list[i];
            var r = new UiRect(view.X, y, view.W - 8, 96);
            var it = ui.Selectable(UiContext.Id("aircraft.item", i), r, entry.Id == setup.AircraftId, 12, entry.Flyable);
            if (it.Clicked && entry.Flyable && entry.Id != setup.AircraftId)
            {
                setup.AircraftId = entry.Id;
                setup.ResetLoad();
                _fuel.Reset();
                shell.AircraftSelectionChanged();
            }
            DrawEntry(entry, r);
            y += r.H + 10;
        }

        var selected = AircraftCatalog.Find(list, setup.AircraftId);
        if (selected is { Flyable: true })
            y = DrawDetails(selected, new UiRect(view.X, y + 8, view.W - 8, 0));
        ui.EndScroll(y - view.Y + 8);
        if (_scrollToEnd > 0)
        {
            _scrollToEnd--;
            ui.SetScroll(ScrollId, 100_000);
        }
        if (_scrollToFuel > 0)
        {
            _scrollToFuel--;
            ui.SetScroll(ScrollId, _fuelSectionY - view.Y - 8);
        }
        if (_scrollToSheet > 0)
        {
            _scrollToSheet--;
            ui.SetScroll(ScrollId, _sheetSectionY - view.Y - 8);
        }

        if (ShowLoadButton)
        {
            bool loaded = shell.SceneAircraftId == setup.AircraftId;
            var button = new UiRect(rest.X, rest.Bottom - UiTheme.ControlHeight - 2, rest.W, UiTheme.ControlHeight + 2);
            if (ui.Button(UiContext.Id("aircraft.load"), button, loaded ? "Reload aircraft at the current start" : "Load aircraft",
                    ButtonKind.Primary, Icons.Refresh, selected is { Flyable: true }))
                shell.Fly();
        }
    }

    private void DrawEntry(AircraftEntry entry, UiRect r)
    {
        var b = ui.Batch;
        var thumbRect = new UiRect(r.X + 10, r.Y + 10, 136, 76);
        var thumb = entry.Flyable ? shell.ThumbnailOf(entry.Id) : null;
        if (thumb is not null)
        {
            b.Image(thumb.Value, thumbRect, Color.White, 8);
        }
        else
        {
            b.FillGradient(thumbRect, new Color(40, 62, 96), new Color(14, 22, 38), 8);
            b.Icon(entry.Flyable ? Icons.Flight : Icons.Warning, thumbRect.Center, 34, UiTheme.Fade(UiTheme.Text, entry.Flyable ? 0.5f : 0.4f));
            if (shell.PreviewLoading && entry.Id == shell.Setup.AircraftId)
            {
                float a = 0.5f + 0.5f * MathF.Sin(ui.Time * 5);
                b.FillRect(new UiRect(thumbRect.X, thumbRect.Bottom - 3, thumbRect.W * (0.3f + 0.7f * a), 3), UiTheme.AccentBright, 1.5f);
            }
        }
        b.StrokeRect(thumbRect, UiTheme.Fade(UiTheme.PanelBorder, 1.2f), 8, 1);
        float x = thumbRect.Right + 16, w = r.Right - x - 12;
        ui.LabelFit(new UiRect(x, r.Y + 12, w, 24), entry.Name, UiTheme.Heading, entry.Flyable ? UiTheme.Text : UiTheme.TextSecondary, UiTheme.Medium);
        if (entry.Flyable)
        {
            var maker = entry.Manufacturer is { } m ? ui.Text.Concat(m, "  ·  ", entry.CategoryLabel) : entry.CategoryLabel.AsSpan();
            ui.LabelFit(new UiRect(x, r.Y + 38, w, 20), maker, UiTheme.Small, UiTheme.TextSecondary);
            ui.LabelFit(new UiRect(x, r.Y + 60, w, 18),
                ui.Text.Concat("Version ", entry.Version, entry.Credits is { } c ? ui.Text.Concat("  ·  ", c) : default), UiTheme.Caption + 0.5f, UiTheme.TextMuted);
        }
        else
        {
            ui.Batch.Icon(Icons.Warning, new Vector2(x + 8, r.Y + 50), 16, UiTheme.Warning);
            ui.Paragraph(new UiRect(x + 22, r.Y + 40, w - 22, 50), entry.Error ?? "Invalid package", UiTheme.Caption + 0.5f, UiTheme.Warning, 2);
        }
    }

    /// <summary>Description, livery and the payload and fuel editor; returns the bottom.</summary>
    private float DrawDetails(AircraftEntry entry, UiRect r)
    {
        var setup = shell.Setup;
        var units = shell.Units;
        var text = ui.Text;
        float y = r.Y;
        if (entry.Description is { } description)
        {
            float h = ui.Paragraph(new UiRect(r.X + 2, y, r.W - 4, 0), description, UiTheme.Small + 0.5f, UiTheme.TextSecondary);
            y += h + 14;
        }

        ui.SectionHeader(new UiRect(r.X, y, r.W, 26), "Livery", Icons.Layers);
        y += 34;
        var livery = ui.FormRow(new UiRect(r.X, y, r.W, 48), "Paint scheme", "This package has no alternative liveries");
        ui.Stepper(UiContext.Id("aircraft.livery"), livery, "Default", enabled: false);
        y += 58;

        if (entry.Mass is not { } mass || entry.Sheet is not { } sheet)
            return y;
        ui.SectionHeader(new UiRect(r.X, y, r.W, 26), "Payload", Icons.Person);
        y += 36;
        var weightUnit = units.Symbol(Quantity.Weight);
        for (int i = 0; i < mass.Payload.Count; i++)
        {
            var station = mass.Payload[i];
            double kg = setup.Payload.TryGetValue(station.Name, out double v) ? v : station.Mass;
            double max = Math.Max(500, Math.Ceiling(station.Mass * 1.6 / 500) * 500);
            if (!_titles.TryGetValue(station.Name, out var title))
                _titles[station.Name] = title = MenuLookup.Title(station.Name);
            if (SliderRow(UiContext.Id("aircraft.payload", i), new UiRect(r.X, y, r.W, 46), title, i == 0 ? Icons.Person : Icons.Luggage,
                    ref kg, 0, max, 50, text.Number(units.ToDisplay(Quantity.Weight, kg), "#,0", weightUnit)))
                setup.Payload[station.Name] = kg;
            y += 52;
        }

        // Fuel, tank by tank: the manufacturer's standard order for a total, balanced or custom (the load sheet).
        y += 6;
        _fuelSectionY = y;
        ui.SectionHeader(new UiRect(r.X, y, r.W, 26), "Fuel", Icons.Fuel);
        y += 36;
        Span<double> fill = stackalloc double[sheet.TankCount];
        Span<double> payload = stackalloc double[mass.Payload.Count];
        entry.TankFill(setup, fill);
        entry.PayloadOf(setup, payload);
        if (_fuel.DrawFuel(r, entry, fill, units, ref y))
        {
            // Stored as the fraction (the standard order reproduces it) plus the tanks, so a custom load survives.
            double total = 0;
            for (int i = 0; i < fill.Length; i++)
                total += fill[i];
            setup.FuelFraction = entry.FuelCapacity > 0 ? total / entry.FuelCapacity : 0;
            setup.FuelTanks.Clear();
            for (int i = 0; i < fill.Length; i++)
                setup.FuelTanks[mass.Tanks[i].Name] = fill[i];
        }
        double usable = 0;
        for (int i = 0; i < fill.Length; i++)
            usable += Math.Max(0, fill[i] - mass.Tanks[i].Unusable);
        double trip = entry.TripFuel(setup.TripFuel, fill);
        if (_fuel.DrawTrip(r, ref trip, usable, units, ref y))
            setup.TripFuel = trip;

        y += 6;
        _sheetSectionY = y;
        ui.SectionHeader(new UiRect(r.X, y, r.W, 26), "Load sheet", Icons.Balance);
        y += 36;
        _fuel.DrawSummary(r, entry, payload, fill, trip, units, ref y);
        if (ui.Button(UiContext.Id("aircraft.resetload"), new UiRect(r.X, y + 4, 220, 34), "Package default load", ButtonKind.Ghost, Icons.Undo, true, UiTheme.Small + 0.5f))
        {
            setup.ResetLoad();
            _fuel.Reset();
        }
        y += 44;
        if (setup.Start == StartKind.Runway)
            y = DrawTakeoff(entry, new UiRect(r.X, y + 10, r.W, 0));
        return y;
    }

    /// <summary>
    /// Take-off performance for the runway start (the EFB page): flap setting (auto = the smallest the weight allows,
    /// or a chosen one), V1/VR/V2, required against available distance, the performance-limited weight and a
    /// warning with a fix when the take-off weight exceeds it. Returns the bottom.
    /// </summary>
    private float DrawTakeoff(AircraftEntry entry, UiRect r)
    {
        var setup = shell.Setup;
        var units = shell.Units;
        var text = ui.Text;
        float y = r.Y;
        ui.SectionHeader(new UiRect(r.X, y, r.W, 26), "Take-off performance", Icons.FlightTakeoff);
        y += 34;
        var plan = shell.TakeoffPlan;
        if (plan is null || setup.Runway is not { } runway)
        {
            ui.Label(new UiRect(r.X + 4, y, r.W - 8, 20), entry.Takeoff is null ? "This aircraft has no take-off performance data." : "Choose a runway start to compute the take-off.",
                UiTheme.Small, UiTheme.TextSecondary);
            return y + 28;
        }
        var input = plan.Input;
        var sel = plan.Selected;
        ui.LabelFit(new UiRect(r.X + 4, y, r.W - 8, 20), text.Concat(
            text.Concat("Runway ", runway.Designator, "  ·  ", text.Number(input.RunwayAvailable, "#,0", "m available")),
            text.Concat("  ·  PA ", text.Number(input.PressureAltitudeFt, "#,0", "ft"), "  ·  ", text.Number(input.OatC, "0", "°C")),
            text.Concat("  ·  wind ", text.Number(input.HeadwindKt, "+0;-0;0", "kt"), input.HeadwindKt < 0 ? " (tail)" : ""),
            text.Concat(Math.Abs(input.SlopePercent) >= 0.05 ? text.Concat("  ·  slope ", text.Number(input.SlopePercent, "+0.0;-0.0", "%")) : default,
                input.Rwycc < 6 ? text.Concat("  ·  RWYCC ", text.Number(input.Rwycc, "0")) : default)), UiTheme.Small, UiTheme.TextSecondary);
        y += 22;
        // Which weather the plan was computed with: the manual weather, the METAR as received or the global field.
        var wx = shell.TakeoffWeather;
        ReadOnlySpan<char> source = wx.Source switch
        {
            TakeoffWeatherSource.Metar => text.Concat("METAR ", wx.Report),
            TakeoffWeatherSource.Field => text.Concat("Weather field ", wx.Report),
            TakeoffWeatherSource.MetarPending => "Real weather: no report yet, manual values",
            _ => wx.Report is { } scripted ? text.Concat("METAR (set) ", scripted) : "Manual weather",
        };
        ui.LabelFit(new UiRect(r.X + 4, y, r.W - 8, 20), text.Concat(
            text.Concat(source, "  ·  QNH ", text.Number(units.ToDisplay(Quantity.Pressure, wx.QnhHpa), units.Decimals(Quantity.Pressure) == 2 ? "0.00" : "0", units.Symbol(Quantity.Pressure))),
            text.Concat("  ·  ", wx.WindKt < 0.5 ? "calm" : text.Concat(text.Number(wx.WindFromDeg, "000", "°"), text.Number(wx.WindKt, "/0", "kt")))),
            UiTheme.Caption + 0.5f, wx.Source == TakeoffWeatherSource.MetarPending ? UiTheme.Warning : UiTheme.TextMuted);
        y += 28;

        // Flap setting: Auto (the calculator's choice) or one of the package's take-off settings.
        var flaps = entry.Takeoff!.Definition.Flaps;
        int index = -1;
        for (int i = 0; i < flaps.Count && setup.TakeoffFlaps is not null; i++)
        {
            if (flaps[i].Name == setup.TakeoffFlaps)
                index = i;
        }
        var row = ui.FormRow(new UiRect(r.X, y, r.W, 48), "Take-off flaps", "Auto: the smallest setting the weight and runway allow");
        var display = index < 0 ? text.Concat("Auto (", plan.Recommended.Flap.Name, ")") : text.Concat("Flaps ", flaps[index].Name);
        int step = ui.Stepper(UiContext.Id("aircraft.toflaps"), row, display, true, index >= 0, index < flaps.Count - 1);
        if (step != 0)
        {
            int next = Math.Clamp(index + step, -1, flaps.Count - 1);
            setup.TakeoffFlaps = next < 0 ? null : flaps[next].Name;
        }
        y += 58;

        float tw = (r.W - 3 * 8) / 4;
        var tile = new UiRect(r.X, y, tw, 62);
        MenuChrome.Stat(ui, tile, "V1 · VR · V2", text.Concat(text.Number(sel.V1, "0"), " / ", text.Number(sel.Vr, "0"), text.Concat(" / ", text.Number(sel.V2, "0"))));
        bool fits = sel.Required <= input.RunwayAvailable;
        MenuChrome.Stat(ui, tile.Offset(tw + 8, 0), "Required", text.Number(sel.Required, "#,0", "m"), fits ? UiTheme.Text : UiTheme.Warning);
        string limitUnit = units.Settings.Weight == WeightUnit.Pounds ? "klb" : "t";
        MenuChrome.Stat(ui, tile.Offset(2 * (tw + 8), 0), sel.Limit == "field" ? "Runway limit" : "Climb limit",
            text.Number(units.ToDisplay(Quantity.Weight, Math.Min(sel.LimitMass, plan.MaximumMass)) / 1000, "0.0", limitUnit),
            plan.WithinLimits ? UiTheme.Success : UiTheme.Warning);
        MenuChrome.Stat(ui, tile.Offset(3 * (tw + 8), 0), "Assumed temp",
            plan.AssumedTemperatureC is { } assumed ? text.Number(assumed, "0", "°C") : "full thrust");
        y += 72;
        if (!double.IsNaN(sel.StabTrim))
        {
            ui.LabelFit(new UiRect(r.X + 4, y, r.W - 8, 20), text.Concat(
                TrimText(text, Math.Round(sel.StabTrim * 4) / 4, entry.Takeoff!.Definition.TrimUnit),
                double.IsNaN(plan.CgPercentMac) ? default : text.Concat("  for CG ", text.Number(plan.CgPercentMac, "0.0", "% MAC")),
                "  (set at the start)"), UiTheme.Small, UiTheme.TextSecondary);
            y += 26;
        }

        if (plan.Contaminated)
        {
            Notice(r, ref y, "Contaminated runway: no take-off data (dry-runway figures shown).", UiTheme.Warning, Icons.Warning);
        }
        else if (!plan.WithinLimits)
        {
            double excess = input.Mass - Math.Min(sel.LimitMass, plan.MaximumMass);
            Notice(r, ref y, text.Concat(text.Number(units.ToDisplay(Quantity.Weight, excess), "#,0", units.Symbol(Quantity.Weight)),
                " over the limit weight: the aircraft cannot meet FAR 25 take-off requirements from this runway.",
                index >= 0 && plan.Recommended.LimitMass > sel.LimitMass ? text.Concat(" Flaps ", plan.Recommended.Flap.Name, " allows more.") : default),
                UiTheme.Warning, Icons.Warning);
            if (ui.Button(UiContext.Id("aircraft.tofit"), new UiRect(r.X, y, 260, 34), "Reduce payload to the limit", ButtonKind.Ghost, Icons.Scale, true, UiTheme.Small + 0.5f))
                ReducePayload(entry, excess + 50);
            y += 44;
        }
        else
        {
            Notice(r, ref y, text.Concat("Within limits: ", text.Number(units.ToDisplay(Quantity.Weight, sel.LimitMass - input.Mass), "#,0", units.Symbol(Quantity.Weight)),
                " margin, climb gradient ", text.Number(sel.ClimbGradient * 100, "0.0", "%")), UiTheme.Success, Icons.CheckCircle);
        }
        return y;
    }

    private void Notice(UiRect r, ref float y, ReadOnlySpan<char> message, Color color, char icon)
    {
        ui.Batch.Icon(icon, new Vector2(r.X + 9, y + 10), 16, color);
        float h = ui.Paragraph(new UiRect(r.X + 24, y, r.W - 24, 0), message, UiTheme.Small, color);
        y += Math.Max(22, h) + 8;
    }

    /// <summary>Takes <paramref name="kg"/> off the payload stations, largest first (the load sheet's offload).</summary>
    private void ReducePayload(AircraftEntry entry, double kg)
    {
        if (entry.Mass is not { } mass)
            return;
        var setup = shell.Setup;
        var order = mass.Payload.OrderByDescending(p => setup.Payload.TryGetValue(p.Name, out double v) ? v : p.Mass);
        foreach (var station in order)
        {
            double current = setup.Payload.TryGetValue(station.Name, out double v) ? v : station.Mass;
            double take = Math.Min(current, kg);
            setup.Payload[station.Name] = Math.Floor((current - take) / 10) * 10;
            kg -= take;
            if (kg <= 0)
                break;
        }
    }

    /// <summary>Icon, label, slider and value on one row; returns true on change.</summary>
    private bool SliderRow(int id, UiRect row, ReadOnlySpan<char> label, char icon, ref double value, double min, double max, double step, ReadOnlySpan<char> display)
    {
        var b = ui.Batch;
        b.Icon(icon, new Vector2(row.X + 10, row.Center.Y), 19, UiTheme.TextSecondary);
        ui.Label(new UiRect(row.X + 30, row.Y, 120, row.H), label, UiTheme.Body, UiTheme.Text);
        const float valueW = 170;
        var slider = new UiRect(row.X + 150, row.Y + 4, row.W - 150 - valueW - 10, row.H - 8);
        bool changed = ui.Slider(id, slider, ref value, min, max, step);
        ui.Label(new UiRect(row.Right - valueW, row.Y, valueW, row.H), display, UiTheme.Body, UiTheme.Text, UiTheme.Medium, TextAlign.End);
        return changed;
    }
}
