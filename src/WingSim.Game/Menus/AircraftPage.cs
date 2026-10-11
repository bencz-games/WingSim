using Microsoft.Xna.Framework;
using WingSim.Engine.Settings;
using WingSim.Engine.UI.Core;
using WingSim.Engine.UI.Rendering;
using WingSim.Engine.UI.Text;
using WingSim.Environment.Weather;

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
/// maker and category, then the selected aircraft's description, livery and its payload and fuel from the mass
/// model, with the resulting weights and CG.
/// </summary>
internal sealed class AircraftPage(ISimulatorShell shell, UiContext ui)
{
    private static readonly int ScrollId = UiContext.Id("aircraft.scroll");
    private readonly Dictionary<string, string> _titles = new(StringComparer.Ordinal);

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
                setup.Payload.Clear();
                setup.FuelFraction = null;
                shell.AircraftSelectionChanged();
            }
            DrawEntry(entry, r);
            y += r.H + 10;
        }

        var selected = AircraftCatalog.Find(list, setup.AircraftId);
        if (selected is { Flyable: true })
            y = DrawDetails(selected, new UiRect(view.X, y + 8, view.W - 8, 0));
        ui.EndScroll(y - view.Y + 8);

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

        if (entry.Mass is not { } mass)
            return y;
        ui.SectionHeader(new UiRect(r.X, y, r.W, 26), "Payload & fuel", Icons.Scale);
        y += 36;

        // Fuel: one slider over the total capacity; the tanks fill mains first, like a load sheet.
        double capacity = entry.FuelCapacity;
        double fraction = setup.FuelFraction ?? (capacity > 0 ? entry.DefaultFuel / capacity : 0);
        var weightUnit = units.Symbol(Quantity.Weight);
        if (SliderRow(UiContext.Id("aircraft.fuel"), new UiRect(r.X, y, r.W, 46), "Fuel", Icons.Fuel, ref fraction, 0, 1, 0.01,
                text.Concat(text.Number(units.ToDisplay(Quantity.Weight, fraction * capacity), "#,0", weightUnit), "  ·  ", text.Number(fraction * 100, "0", "%"))))
            setup.FuelFraction = fraction;
        y += 52;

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

        var (gross, fuel, cgX, cgY) = entry.Loading(setup.FuelFraction, setup.Payload);
        float tw = (r.W - 3 * 8) / 4;
        var tile = new UiRect(r.X, y + 4, tw, 62);
        MenuChrome.Stat(ui, tile, "Zero fuel", text.Number(units.ToDisplay(Quantity.Weight, gross - fuel) / 1000, "0.0", units.Settings.Weight == WeightUnit.Pounds ? "klb" : "t"));
        MenuChrome.Stat(ui, tile.Offset(tw + 8, 0), "Fuel", text.Number(units.ToDisplay(Quantity.Weight, fuel) / 1000, "0.0", units.Settings.Weight == WeightUnit.Pounds ? "klb" : "t"));
        MenuChrome.Stat(ui, tile.Offset(2 * (tw + 8), 0), "Gross weight", text.Number(units.ToDisplay(Quantity.Weight, gross) / 1000, "0.0", units.Settings.Weight == WeightUnit.Pounds ? "klb" : "t"), UiTheme.AccentBright);
        MenuChrome.Stat(ui, tile.Offset(3 * (tw + 8), 0), "CG aft of nose", text.Number(-cgX, "0.00", "m"));
        y += 76;
        if (Math.Abs(cgY) > 0.02)
        {
            ui.Batch.Icon(Icons.Warning, new Vector2(r.X + 9, y + 9), 16, UiTheme.Warning);
            ui.Label(new UiRect(r.X + 24, y, r.W - 24, 18), text.Concat("Lateral imbalance ", text.Number(cgY, "+0.00;-0.00", "m")), UiTheme.Small, UiTheme.Warning);
            y += 26;
        }
        if (ui.Button(UiContext.Id("aircraft.resetload"), new UiRect(r.X, y + 4, 220, 34), "Package default load", ButtonKind.Ghost, Icons.Undo, true, UiTheme.Small + 0.5f))
        {
            setup.Payload.Clear();
            setup.FuelFraction = null;
        }
        return y + 44;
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
