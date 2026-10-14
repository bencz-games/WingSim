using Microsoft.Xna.Framework;
using WingSim.Engine.UI.Core;
using WingSim.Engine.UI.Rendering;
using WingSim.Engine.UI.Text;
using WingSim.Sdk.Variables;
using WingSim.Simulation;

namespace WingSim.Game.Menus;

/// <summary>
/// Pause menu → Fuel &amp; load (the instructor station): the flying aircraft's payload and every tank, live from its bus,
/// edited in place (refuel or defuel a tank, unbalance the wings, move the payload), with the load sheet of the flight
/// setup (weights, CG in % MAC against the envelope, imbalance against the manufacturer's limit) and the package's fuel
/// alerts that are on. Writes go to <c>fuel.&lt;tank&gt;.kg</c> and <c>payload.&lt;station&gt;.kg</c>; the mass model takes
/// them at the next simulation step, so they apply when the flight resumes. Allocation free once the aircraft's
/// handles are cached.
/// </summary>
internal sealed class FuelPage(ISimulatorShell shell, UiContext ui)
{
    private static readonly int ScrollId = UiContext.Id("fuelpage.scroll");

    private readonly FuelLoadView _view = new(ui, "fuelpage");
    private AircraftEntity? _aircraft;
    private AircraftEntry? _entry;
    private VarHandle[] _tanks = [], _payload = [], _alerts = [];
    private string[] _payloadTitles = [], _alertTitles = [];
    private double[] _fill = [], _load = [];
    private int _scrollToSheet;

    /// <summary>Scrolls to the load sheet over the next frames (UI screenshots).</summary>
    public void ScrollToLoadSheet() => _scrollToSheet = 30;

    public void Draw(UiRect area)
    {
        var aircraft = shell.SceneAircraft;
        var entry = aircraft is null ? null : AircraftCatalog.Find(shell.Aircraft, aircraft.Package.Id);
        if (aircraft is null || entry?.Sheet is not { } sheet)
        {
            var rest = MenuChrome.PageHeader(ui, area, "Fuel & load");
            ui.Label(new UiRect(rest.X + 4, rest.Y, rest.W - 8, 20), "This aircraft has no mass model.", UiTheme.Small, UiTheme.TextSecondary);
            return;
        }
        if (!ReferenceEquals(aircraft, _aircraft) || !ReferenceEquals(entry, _entry))
            Cache(aircraft, entry);
        var bus = aircraft.Instance.Variables;
        var units = shell.Units;
        var text = ui.Text;
        for (int i = 0; i < _tanks.Length; i++)
            _fill[i] = _tanks[i].IsValid ? bus[_tanks[i]] : 0;
        for (int i = 0; i < _payload.Length; i++)
            _load[i] = _payload[i].IsValid ? bus[_payload[i]] : 0;

        var body = MenuChrome.PageHeader(ui, area, "Fuel & load", "Instructor · applied when the flight resumes");
        ui.BeginScroll(ScrollId, body);
        float x = body.X, w = body.W - 12, y = body.Y;
        var r = new UiRect(x, y, w, 0);

        ui.SectionHeader(new UiRect(x, y, w, 26), "Payload", Icons.Person);
        y += 34;
        for (int i = 0; i < _payload.Length; i++)
        {
            double kg = _load[i];
            double max = Math.Max(500, Math.Ceiling(sheet.Definition.Payload[i].Mass * 1.6 / 500) * 500);
            var row = new UiRect(x, y, w, 40);
            ui.LabelFit(new UiRect(row.X + 10, row.Y, 150, row.H), _payloadTitles[i], UiTheme.Small + 0.5f, UiTheme.Text, UiTheme.Medium);
            const float valueW = 230;
            if (FuelLoadView.Slide(ui, UiContext.Id("fuelpage.payload", i), new UiRect(row.X + 166, row.Y + 3, row.W - 166 - valueW - 8, row.H - 6), ref kg, 0, max, 50))
            {
                if (_payload[i].IsValid)
                    bus[_payload[i]] = kg;
                _load[i] = kg;
            }
            ui.LabelFit(new UiRect(row.Right - valueW, row.Y, valueW, row.H),
                text.Number(units.ToDisplay(Engine.Settings.Quantity.Weight, kg), "#,0", units.Symbol(Engine.Settings.Quantity.Weight)),
                UiTheme.Small + 0.5f, UiTheme.TextSecondary, UiTheme.Regular, TextAlign.End);
            y += 42;
        }

        y += 8;
        ui.SectionHeader(new UiRect(x, y, w, 26), "Fuel", Icons.Fuel);
        y += 34;
        if (_view.DrawFuel(r, entry, _fill, units, ref y))
        {
            for (int i = 0; i < _tanks.Length; i++)
            {
                if (_tanks[i].IsValid)
                    bus[_tanks[i]] = _fill[i];
            }
        }
        double usable = 0;
        for (int i = 0; i < _fill.Length; i++)
            usable += Math.Max(0, _fill[i] - sheet.Definition.Tanks[i].Unusable);
        double trip = entry.TripFuel(shell.Setup.TripFuel, _fill);
        if (_view.DrawTrip(r, ref trip, usable, units, ref y))
            shell.Setup.TripFuel = trip;

        y += 8;
        if (_scrollToSheet > 0)
        {
            _scrollToSheet--;
            ui.SetScroll(ScrollId, y - body.Y);
        }
        ui.SectionHeader(new UiRect(x, y, w, 26), "Load sheet", Icons.Balance);
        y += 34;
        _view.DrawSummary(r, entry, _load, _fill, trip, units, ref y);

        // The package's fuel alerts (warnings.fuel*) that are on now.
        bool any = false;
        for (int i = 0; i < _alerts.Length; i++)
        {
            if (bus[_alerts[i]] < 0.5)
                continue;
            ui.Batch.Icon(Icons.Warning, new Vector2(x + 9, y + 10), 16, UiTheme.Warning);
            ui.Label(new UiRect(x + 24, y, w - 24, 20), _alertTitles[i], UiTheme.Small, UiTheme.Warning);
            y += 24;
            any = true;
        }
        if (!any && _alerts.Length > 0)
        {
            ui.Label(new UiRect(x + 4, y, w - 8, 20), "No fuel alert.", UiTheme.Small, UiTheme.TextMuted);
            y += 24;
        }
        y += 8;
        ui.EndScroll(y - body.Y);
    }

    private void Cache(AircraftEntity aircraft, AircraftEntry entry)
    {
        _aircraft = aircraft;
        _entry = entry;
        var bus = aircraft.Instance.Variables;
        var def = entry.Sheet!.Definition;
        VarHandle Resolve(string name) => bus.TryResolve(name, out var h) ? h : VarHandle.Invalid;
        _tanks = def.Tanks.Select(t => Resolve($"fuel.{t.Name}.kg")).ToArray();
        _payload = def.Payload.Select(p => Resolve($"payload.{p.Name}.kg")).ToArray();
        _payloadTitles = def.Payload.Select(p => MenuLookup.Title(p.Name)).ToArray();
        _fill = new double[_tanks.Length];
        _load = new double[_payload.Length];
        var alerts = bus.Variables.Where(v => v.Name.StartsWith("warnings.fuel", StringComparison.Ordinal)).ToArray();
        _alerts = alerts.Select(v => Resolve(v.Name)).ToArray();
        _alertTitles = alerts.Select(v => v.Description.Length > 0 ? v.Description : v.Name).ToArray();
        _view.Reset();
        ui.ResetScroll(ScrollId);
    }
}
