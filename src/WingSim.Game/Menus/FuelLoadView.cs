using Microsoft.Xna.Framework;
using WingSim.Engine.Settings;
using WingSim.Engine.UI.Core;
using WingSim.Engine.UI.Rendering;
using WingSim.Engine.UI.Text;
using WingSim.FlightDynamics.MassBalance;

namespace WingSim.Game.Menus;

/// <summary>
/// The fuel and load sheet drawn by the flight setup's aircraft page and by the instructor's Fuel &amp; load page: every
/// tank the package declares (the manufacturer's name, capacity in kg and the user's unit, quantity), the presets
/// (the manufacturer's standard fill order, balanced, custom), the zero-fuel, take-off and landing weights with their CG
/// in % MAC against the certified limits and the approved envelope (drawn), and the lateral imbalance of each declared
/// tank pair against the manufacturer's limit. Everything aircraft-specific comes from the package (<see cref="LoadSheet"/>).
/// The caller owns the quantities (the set-up's or the live bus's); the view edits them in place. Allocation free
/// once an aircraft's strings are cached.
/// </summary>
internal sealed class FuelLoadView(UiContext ui, string idPrefix)
{
    private static readonly string[] PresetNames = ["Standard", "Balanced", "Custom"];
    private const int Standard = 0, Balanced = 1, Custom = 2;

    private readonly int _totalId = UiContext.Id(idPrefix + ".total");
    private readonly int _presetId = UiContext.Id(idPrefix + ".preset");
    private readonly int _tripId = UiContext.Id(idPrefix + ".trip");
    private readonly string _tankId = idPrefix + ".tank";
    private AircraftEntry? _entry;
    private string _fillOrder = "";
    private string[] _pairTitles = [];
    private bool _customSticky;

    /// <summary>Forget a custom choice (aircraft change, package default load).</summary>
    public void Reset() => _customSticky = false;

    /// <summary>
    /// Total fuel (filled in the standard order), the presets and one row per tank. <paramref name="fill"/> (kg per tank,
    /// <c>mass.tanks</c> order) is edited in place; returns true when it changed. <paramref name="y"/> advances.
    /// </summary>
    public bool DrawFuel(UiRect r, AircraftEntry entry, Span<double> fill, UnitSystem units, ref float y)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(units);
        if (entry.Sheet is not { } sheet)
            return false;
        Cache(entry, sheet);
        var text = ui.Text;
        var tanks = sheet.Definition.Tanks;
        bool changed = false;
        double total = 0;
        foreach (double f in fill)
            total += f;

        // Total: the manufacturer's order, as a refueller loads it.
        double capacity = entry.FuelCapacity;
        double totalEdit = total;
        if (SliderRow(_totalId, new UiRect(r.X, y, r.W, 46), "Total fuel", Icons.Fuel, ref totalEdit, 0, capacity, 100,
                text.Concat(Weight(units, totalEdit), "  ·  ", text.Number(capacity > 0 ? 100 * totalEdit / capacity : 0, "0", "%"))))
        {
            sheet.StandardFill(totalEdit, fill);
            _customSticky = false;
            changed = true;
        }
        y += 52;

        // Presets: the state the quantities are in, or the one just picked.
        int preset = _customSticky ? Custom : PresetOf(sheet, fill, total);
        var presetRow = ui.FormRow(new UiRect(r.X, y, r.W, 48), "Distribution", default, 0.62f);
        if (ui.Segmented(_presetId, presetRow, PresetNames, ref preset))
        {
            switch (preset)
            {
                case Standard:
                    sheet.StandardFill(total, fill);
                    _customSticky = false;
                    break;
                case Balanced:
                    sheet.Balance(fill);
                    _customSticky = false;
                    break;
                default:
                    _customSticky = true;
                    break;
            }
            changed = true;
        }
        y += 50;
        ui.LabelFit(new UiRect(r.X + 10, y, r.W - 20, 18), _fillOrder, UiTheme.Caption + 0.5f, UiTheme.TextMuted);
        y += 26;

        // One row per tank: the manufacturer's name, a slider over its capacity, quantity / capacity.
        for (int i = 0; i < tanks.Count; i++)
        {
            double kg = fill[i];
            var row = new UiRect(r.X, y, r.W, 40);
            ui.LabelFit(new UiRect(row.X + 10, row.Y, 150, row.H), entry.TankLabel(i), UiTheme.Small + 0.5f, UiTheme.Text, UiTheme.Medium);
            const float valueW = 180;
            var slider = new UiRect(row.X + 166, row.Y + 3, row.W - 166 - valueW - 8, row.H - 6);
            if (Slide(ui, UiContext.Id(_tankId, i), slider, ref kg, 0, tanks[i].Capacity, 10))
            {
                fill[i] = kg;
                _customSticky = true;
                changed = true;
            }
            var value = text.Concat(text.Number(kg, "#,0"), " / ", text.Number(tanks[i].Capacity, "#,0", "kg"));
            if (units.Settings.Weight == WeightUnit.Pounds)
                value = text.Concat(value, "  (", text.Number(units.ToDisplay(Quantity.Weight, kg), "#,0", "lb"), ")");
            ui.LabelFit(new UiRect(row.Right - valueW, row.Y, valueW, row.H), value, UiTheme.Small + 0.5f, UiTheme.TextSecondary,
                UiTheme.Regular, TextAlign.End);
            y += 42;
        }
        return changed;
    }

    /// <summary>The trip fuel row (for the landing weight); returns true when it changed.</summary>
    public bool DrawTrip(UiRect r, ref double trip, double usable, UnitSystem units, ref float y)
    {
        ArgumentNullException.ThrowIfNull(units);
        var text = ui.Text;
        bool changed = SliderRow(_tripId, new UiRect(r.X, y, r.W, 46), "Trip fuel", Icons.Route, ref trip, 0, Math.Max(usable, 1), 50,
            Weight(units, trip));
        y += 52;
        return changed;
    }

    /// <summary>
    /// Zero-fuel, take-off and landing weights with their CG against the limits, the CG envelope and the imbalance of
    /// each tank pair. <paramref name="y"/> advances.
    /// </summary>
    public void DrawSummary(UiRect r, AircraftEntry entry, ReadOnlySpan<double> payload, ReadOnlySpan<double> fill, double trip,
        UnitSystem units, ref float y)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(units);
        if (entry.Sheet is not { } sheet)
            return;
        Cache(entry, sheet);
        var def = sheet.Definition;
        Span<double> empty = stackalloc double[sheet.TankCount];
        Span<double> landing = stackalloc double[sheet.TankCount];
        fill.CopyTo(landing);
        sheet.Burn(landing, trip);
        var zfw = sheet.Condition(payload, empty);
        var tow = sheet.Condition(payload, fill);
        var lw = sheet.Condition(payload, landing);
        var limits = def.Limits;

        float tw = (r.W - 2 * 8) / 3;
        var tile = new UiRect(r.X, y, tw, 96);
        ConditionTile(tile, "Zero fuel weight", "MZFW", zfw, limits?.MaxZeroFuel ?? 0, sheet, units);
        ConditionTile(tile.Offset(tw + 8, 0), "Take-off weight", "MTOW", tow, limits?.MaxTakeoff ?? 0, sheet, units);
        ConditionTile(tile.Offset(2 * (tw + 8), 0), "Landing weight", "MLW", lw, limits?.MaxLanding ?? 0, sheet, units);
        y += 106;

        if (def.CgEnvelope is not null)
        {
            Envelope(new UiRect(r.X, y, r.W, 190), sheet, zfw, tow, lw);
            y += 200;
        }

        // Lateral balance: the CG offset and each declared pair against the manufacturer's limit.
        var text = ui.Text;
        ui.LabelFit(new UiRect(r.X + 4, y, r.W - 8, 20), text.Concat("Lateral CG ", text.Number(tow.CgY * 1000, "+0;-0;0", "mm"),
            Math.Abs(tow.CgY) < 0.0005 ? "  (balanced)" : tow.CgY > 0 ? "  (right wing heavy)" : "  (left wing heavy)"),
            UiTheme.Small, UiTheme.TextSecondary);
        y += 26;
        for (int k = 0; k < sheet.PairCount; k++)
        {
            ImbalanceRow(new UiRect(r.X, y, r.W, 40), _pairTitles[k], sheet.Imbalance(k, fill), units);
            y += 46;
        }
        if (sheet.PairCount == 0)
        {
            ui.Label(new UiRect(r.X + 4, y, r.W - 8, 20), "This package declares no fuel imbalance limit.", UiTheme.Small, UiTheme.TextMuted);
            y += 26;
        }
    }

    private void Cache(AircraftEntry entry, LoadSheet sheet)
    {
        // The strings are built in another method: its lambdas capture the parameters, and the compiler allocates their
        // closure at the entry of the method that declares them, before any early return (48 B every frame).
        if (!ReferenceEquals(entry, _entry))
            Build(entry, sheet);
    }

    private void Build(AircraftEntry entry, LoadSheet sheet)
    {
        _entry = entry;
        _customSticky = false;
        var def = sheet.Definition;
        // "Main tank 1 + Main tank 2, then Center tank": the fill order the Standard preset follows.
        var groups = def.FillOrder.Count > 0
            ? def.FillOrder.Select(g => string.Join(" + ", g.Select(n => entry.TankLabel(sheet.TankIndex(n)))))
            : def.Tanks.Select((t, i) => (t.Priority, i)).GroupBy(p => p.Priority).OrderByDescending(g => g.Key)
                .Select(g => string.Join(" + ", g.Select(p => entry.TankLabel(p.i))));
        _fillOrder = "Standard: " + string.Join(", then ", groups);
        _pairTitles = Enumerable.Range(0, sheet.PairCount).Select(k => MenuLookup.Title(sheet.PairName(k)) + " tanks").ToArray();
    }

    private static int PresetOf(LoadSheet sheet, ReadOnlySpan<double> fill, double total)
    {
        Span<double> standard = stackalloc double[sheet.TankCount];
        sheet.StandardFill(total, standard);
        bool isStandard = true;
        for (int i = 0; i < fill.Length; i++)
            isStandard &= Math.Abs(fill[i] - standard[i]) < 0.5;
        if (isStandard)
            return Standard;
        for (int k = 0; k < sheet.PairCount; k++)
        {
            if (Math.Abs(sheet.Imbalance(k, fill).Imbalance) >= 0.5)
                return Custom;
        }
        return Balanced;
    }

    private ReadOnlySpan<char> Weight(UnitSystem units, double kg) =>
        ui.Text.Number(units.ToDisplay(Quantity.Weight, kg), "#,0", units.Symbol(Quantity.Weight));

    private ReadOnlySpan<char> Tonnes(UnitSystem units, double kg) =>
        ui.Text.Number(units.ToDisplay(Quantity.Weight, kg) / 1000, "0.0", units.Settings.Weight == WeightUnit.Pounds ? "klb" : "t");

    /// <summary>A loading condition: mass against its limit, CG in % MAC against the envelope; red when outside.</summary>
    private void ConditionTile(UiRect r, ReadOnlySpan<char> caption, ReadOnlySpan<char> limitName, LoadCondition c, double limit,
        LoadSheet sheet, UnitSystem units)
    {
        var text = ui.Text;
        bool overweight = limit > 0 && c.Mass > limit + 0.5;
        bool outside = !sheet.WithinEnvelope(c);
        ui.Card(r, 8, UiTheme.Fade(UiTheme.Surface, 0.8f));
        if (overweight || outside)
            ui.Batch.StrokeRect(r, UiTheme.Fade(UiTheme.Danger, 0.8f), 8, 1.5f);
        ui.Caption(new UiRect(r.X + 12, r.Y + 8, r.W - 24, 18), caption);
        ui.LabelFit(new UiRect(r.X + 12, r.Y + 26, r.W - 24, 26), Tonnes(units, c.Mass), UiTheme.Heading,
            overweight ? UiTheme.Danger : UiTheme.Text, UiTheme.Medium);
        var cg = double.IsNaN(c.CgPercentMac) ? text.Concat("CG ", text.Number(-c.CgX, "0.00", "m aft")) : text.Concat("CG ", text.Number(c.CgPercentMac, "0.0", "% MAC"));
        ui.LabelFit(new UiRect(r.X + 12, r.Y + 54, r.W - 24, 18), cg, UiTheme.Caption + 0.5f, outside ? UiTheme.Danger : UiTheme.TextSecondary);
        if (limit > 0)
        {
            ui.LabelFit(new UiRect(r.X + 12, r.Y + 72, r.W - 24, 18), text.Concat(limitName, " ", Tonnes(units, limit)), UiTheme.Caption + 0.5f,
                overweight ? UiTheme.Danger : UiTheme.TextMuted);
        }
    }

    /// <summary>The approved CG envelope (mass up, % MAC across) with the ZFW, take-off and landing points.</summary>
    private void Envelope(UiRect r, LoadSheet sheet, LoadCondition zfw, LoadCondition tow, LoadCondition lw)
    {
        var e = sheet.Definition.CgEnvelope!;
        var b = ui.Batch;
        var text = ui.Text;
        ui.Card(r, 8, UiTheme.Fade(UiTheme.Surface, 0.6f));
        var plot = new UiRect(r.X + 56, r.Y + 14, r.W - 56 - 110, r.H - 38);

        double macMin = double.MaxValue, macMax = double.MinValue;
        foreach (var p in e.Forward)
            macMin = Math.Min(macMin, p[1]);
        foreach (var p in e.Aft)
            macMax = Math.Max(macMax, p[1]);
        // (Three calls, not a collection expression: that allocated a 96-byte array every frame.)
        Extend(zfw.CgPercentMac, ref macMin, ref macMax);
        Extend(tow.CgPercentMac, ref macMin, ref macMax);
        Extend(lw.CgPercentMac, ref macMin, ref macMax);
        macMin = Math.Floor((macMin - 2) / 5) * 5;
        macMax = Math.Ceiling((macMax + 2) / 5) * 5;
        double massMin = Math.Min(e.Forward[0][0], e.Aft[0][0]), massMax = Math.Max(e.Forward[^1][0], e.Aft[^1][0]);
        massMin = Math.Min(massMin, zfw.Mass);
        massMax = Math.Max(massMax, tow.Mass);
        massMin = Math.Floor(massMin / 10_000) * 10_000;
        massMax = Math.Ceiling(massMax / 10_000) * 10_000;

        Vector2 At(double mac, double mass) => new(
            plot.X + (float)((mac - macMin) / (macMax - macMin)) * plot.W,
            plot.Bottom - (float)((mass - massMin) / (massMax - massMin)) * plot.H);

        // Grid: every 5 % MAC and every 10 t.
        for (double m = macMin; m <= macMax + 1e-9; m += 5)
        {
            var a = At(m, massMin);
            b.Line(a, At(m, massMax), 1, UiTheme.Fade(UiTheme.Divider, 0.8f));
            ui.Label(new UiRect(a.X - 20, plot.Bottom + 2, 40, 16), text.Number(m, "0"), UiTheme.Caption, UiTheme.TextMuted, UiTheme.Regular, TextAlign.Center);
        }
        for (double m = massMin; m <= massMax + 1e-9; m += 10_000)
        {
            var a = At(macMin, m);
            b.Line(a, At(macMax, m), 1, UiTheme.Fade(UiTheme.Divider, 0.8f));
            ui.Label(new UiRect(r.X + 4, a.Y - 8, 48, 16), text.Number(m / 1000, "0", "t"), UiTheme.Caption, UiTheme.TextMuted, UiTheme.Regular, TextAlign.End);
        }
        ui.Label(new UiRect(plot.Right + 16, plot.Bottom - 8, 90, 16), "CG, % MAC →", UiTheme.Caption, UiTheme.TextMuted);

        // The envelope: forward limit up, top edge, aft limit down, bottom edge.
        var line = UiTheme.Fade(UiTheme.AccentBright, 0.9f);
        for (int i = 1; i < e.Forward.Length; i++)
            b.Line(At(e.Forward[i - 1][1], e.Forward[i - 1][0]), At(e.Forward[i][1], e.Forward[i][0]), 2, line);
        for (int i = 1; i < e.Aft.Length; i++)
            b.Line(At(e.Aft[i - 1][1], e.Aft[i - 1][0]), At(e.Aft[i][1], e.Aft[i][0]), 2, line);
        b.Line(At(e.Forward[0][1], e.Forward[0][0]), At(e.Aft[0][1], e.Aft[0][0]), 2, line);
        b.Line(At(e.Forward[^1][1], e.Forward[^1][0]), At(e.Aft[^1][1], e.Aft[^1][0]), 2, line);

        // The flight: ZFW → TOW (fuel loaded) → LW (trip burned).
        var pz = At(zfw.CgPercentMac, zfw.Mass);
        var pt = At(tow.CgPercentMac, tow.Mass);
        var pl = At(lw.CgPercentMac, lw.Mass);
        var path = UiTheme.Fade(UiTheme.Text, 0.6f);
        b.Line(pz, pt, 1.5f, path);
        b.Line(pt, pl, 1.5f, path);
        // Labels away from the path: ZFW to the left, TOW above, LW to the right.
        Point(pz, "ZFW", sheet.WithinEnvelope(zfw), new Vector2(-44, -8));
        Point(pt, "TOW", sheet.WithinEnvelope(tow), new Vector2(-14, -24));
        Point(pl, "LW", sheet.WithinEnvelope(lw), new Vector2(9, -2));

        // Legend.
        float lx = plot.Right + 16;
        ui.Label(new UiRect(lx, plot.Y, 100, 16), "Approved CG", UiTheme.Caption + 0.5f, UiTheme.AccentBright);
        ui.Label(new UiRect(lx, plot.Y + 18, 100, 16), "envelope", UiTheme.Caption + 0.5f, UiTheme.AccentBright);
        ui.Label(new UiRect(lx, plot.Y + 44, 100, 16), "ZFW → TOW: fuel", UiTheme.Caption, UiTheme.TextMuted);
        ui.Label(new UiRect(lx, plot.Y + 60, 100, 16), "TOW → LW: trip", UiTheme.Caption, UiTheme.TextMuted);
    }

    private static void Extend(double value, ref double min, ref double max)
    {
        if (double.IsNaN(value))
            return;
        min = Math.Min(min, value);
        max = Math.Max(max, value);
    }

    private void Point(Vector2 p, ReadOnlySpan<char> label, bool inside, Vector2 labelOffset)
    {
        var color = inside ? UiTheme.Success : UiTheme.Danger;
        ui.Batch.Circle(p, 5, color);
        ui.Label(new UiRect(p.X + labelOffset.X, p.Y + labelOffset.Y, 40, 16), label, UiTheme.Caption + 0.5f, color, UiTheme.Medium);
    }

    /// <summary>One tank pair: a bar from −limit to +limit with the imbalance on it, the figures, the take-off limit.</summary>
    private void ImbalanceRow(UiRect r, string title, ImbalanceStatus s, UnitSystem units)
    {
        var text = ui.Text;
        var b = ui.Batch;
        double magnitude = Math.Abs(s.Imbalance);
        var color = s.Exceeded ? UiTheme.Danger : s.ExceedsTakeoff ? UiTheme.Warning : UiTheme.Success;
        ui.LabelFit(new UiRect(r.X + 10, r.Y, 150, 20), title, UiTheme.Small + 0.5f, UiTheme.Text, UiTheme.Medium);
        var bar = new UiRect(r.X + 166, r.Y + 7, r.W - 166 - 300, 6);
        b.FillRect(bar, UiTheme.Fade(UiTheme.Text, 0.12f), 3);
        float centre = bar.X + bar.W / 2;
        b.FillRect(new UiRect(centre - 0.5f, bar.Y - 4, 1, bar.H + 8), UiTheme.Fade(UiTheme.Text, 0.4f));
        double full = Math.Max(s.Limit, 1) * 1.25;
        float x = centre + (float)(Math.Clamp(s.Imbalance / full, -1, 1) * bar.W / 2);
        float limitX = (float)(s.Limit / full * bar.W / 2);
        b.FillRect(new UiRect(centre - limitX - 1, bar.Y - 3, 2, bar.H + 6), UiTheme.Fade(UiTheme.Danger, 0.8f));
        b.FillRect(new UiRect(centre + limitX - 1, bar.Y - 3, 2, bar.H + 6), UiTheme.Fade(UiTheme.Danger, 0.8f));
        b.FillRect(new UiRect(Math.Min(centre, x), bar.Y, Math.Abs(x - centre), bar.H), color, 2);
        b.Circle(new Vector2(x, bar.Center.Y), 5, color);
        var side = magnitude < 0.5 ? "balanced" : s.Imbalance > 0 ? "right heavy" : "left heavy";
        ui.LabelFit(new UiRect(r.Right - 290, r.Y, 290, 20),
            text.Concat(Weight(units, magnitude), " ", side, text.Concat("  ·  limit ", Weight(units, s.Limit))),
            UiTheme.Small, color, UiTheme.Regular, TextAlign.End);
        if (Math.Abs(s.TakeoffLimit - s.Limit) > 0.5)
        {
            ui.LabelFit(new UiRect(r.Right - 290, r.Y + 18, 290, 18), text.Concat("take-off limit ", Weight(units, s.TakeoffLimit)),
                UiTheme.Caption, UiTheme.TextMuted, UiTheme.Regular, TextAlign.End);
        }
    }

    /// <summary>
    /// A slider edit: the widget snaps an off-grid value (a package's 3 620 kg on a 100 kg grid) to its step every frame
    /// and reports that as a change; only a move of at least half a step is the user's.
    /// </summary>
    public static bool Slide(UiContext ui, int id, UiRect r, ref double value, double min, double max, double step)
    {
        ArgumentNullException.ThrowIfNull(ui);
        double v = value;
        if (!ui.Slider(id, r, ref v, min, max, step) || Math.Abs(v - value) < 0.5 * step - 1e-9)
            return false;
        value = v;
        return true;
    }

    /// <summary>Icon, label, slider and value on one row; returns true on change.</summary>
    private bool SliderRow(int id, UiRect row, ReadOnlySpan<char> label, char icon, ref double value, double min, double max, double step, ReadOnlySpan<char> display)
    {
        ui.Batch.Icon(icon, new Vector2(row.X + 10, row.Center.Y), 19, UiTheme.TextSecondary);
        ui.Label(new UiRect(row.X + 30, row.Y, 130, row.H), label, UiTheme.Body, UiTheme.Text);
        const float valueW = 200;
        var slider = new UiRect(row.X + 166, row.Y + 4, row.W - 166 - valueW - 8, row.H - 8);
        bool changed = Slide(ui, id, slider, ref value, min, max, step);
        ui.LabelFit(new UiRect(row.Right - valueW, row.Y, valueW, row.H), display, UiTheme.Body, UiTheme.Text, UiTheme.Medium, TextAlign.End);
        return changed;
    }
}
