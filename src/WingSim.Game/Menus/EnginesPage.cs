using WingSim.Engine.Input;
using WingSim.Engine.UI.Core;
using WingSim.Engine.UI.Rendering;
using WingSim.Engine.UI.Text;
using WingSim.Sdk.Variables;
using WingSim.Simulation;

namespace WingSim.Game.Menus;

/// <summary>
/// Pause menu → Engines (research 14 A1 §2.4): per engine, the package's start and fuel controls
/// (<c>cockpit.engineControls</c>: start levers, start switches, condition levers, fire switches) with the engine's
/// state, its first HUD instrument and its thrust lever, so a cold start or a shutdown needs no memorised keys. The
/// controls write the bus; the simulation applies them when the flight resumes. Allocation free once the aircraft's
/// labels are cached.
/// </summary>
internal sealed class EnginesPage
{
    private static readonly string[] StateNames = ["OFF", "CRANKING", "STARTING", "RUNNING", "SHUTDOWN", "FLAME-OUT", "WINDMILLING", "RELIGHT", "SEIZED"];
    private static readonly int ScrollId = UiContext.Id("engines.scroll");

    private readonly ISimulatorShell _shell;
    private readonly UiContext _ui;
    private AircraftEntity? _aircraft;
    private string[] _titles = [];
    private VarHandle[] _state = [], _instrument = [], _lever = [], _reverser = [];
    private string _instrumentLabel = "", _instrumentUnit = "", _instrumentFormat = "0.0";
    private double _instrumentScale = 1;
    private VarHandle _selection;

    public EnginesPage(ISimulatorShell shell, UiContext ui)
    {
        _shell = shell;
        _ui = ui;
    }

    public void Draw(UiRect area)
    {
        var aircraft = _shell.SceneAircraft;
        var cockpit = _shell.Cockpit;
        if (aircraft is null || cockpit is null)
        {
            MenuChrome.PageHeader(_ui, area, "Engines");
            return;
        }
        if (!ReferenceEquals(aircraft, _aircraft))
            Cache(aircraft, cockpit);
        var bus = aircraft.Instance.Variables;
        int selected = _selection.IsValid ? (int)bus[_selection] : 0;
        var body = MenuChrome.PageHeader(_ui, area, "Engines", selected == 0 ? "Keys move every lever · E, then 1–4 selects" : SelectionCaption(selected));

        _ui.BeginScroll(ScrollId, body);
        float x = body.X, w = body.W - 12, y = body.Y;
        int engines = cockpit.Engines;
        for (int e = 0; e < engines; e++)
        {
            int rows = 0;
            foreach (var c in cockpit.EngineControlSpan)
                rows += c.PerEngine ? 1 : 0;
            var card = new UiRect(x, y, w, 58 + rows * 46);
            bool isSelected = selected == 0 || (selected & (1 << e)) != 0;
            _ui.Card(card, 12);
            if (selected != 0 && isSelected)
                _ui.Batch.StrokeRect(card, UiTheme.Fade(UiTheme.AccentBright, 0.6f), 12, 1.5f);
            DrawEngineHeader(new UiRect(card.X + 16, card.Y + 10, card.W - 32, 36), bus, e);
            float rowY = card.Y + 52;
            int index = 0;
            foreach (var c in cockpit.EngineControlSpan)
            {
                if (!c.PerEngine)
                    continue;
                DrawControl(new UiRect(card.X + 16, rowY, card.W - 32, 44), c, e, index++);
                rowY += 46;
            }
            y = card.Bottom + 10;
        }

        bool anyShared = false;
        foreach (var c in cockpit.EngineControlSpan)
            anyShared |= !c.PerEngine;
        if (anyShared)
        {
            _ui.SectionHeader(new UiRect(x, y + 4, w, 26), "Aircraft", Icons.Tune);
            y += 38;
            int index = 100;
            foreach (var c in cockpit.EngineControlSpan)
            {
                if (c.PerEngine)
                    continue;
                DrawControl(new UiRect(x, y, w, 44), c, 0, index++);
                y += 46;
            }
        }
        y += 6;
        _ui.Paragraph(new UiRect(x, y, w, 0),
            "Changes apply when the flight resumes. Keys: E, then 1–4 selects thrust levers (E, E all); Settings → Controls → Engines binds per-lever buttons.",
            UiTheme.Caption + 0.5f, UiTheme.TextMuted);
        y += 40;
        _ui.EndScroll(y - body.Y);
    }

    private void DrawEngineHeader(UiRect r, VariableBus bus, int engine)
    {
        _ui.Label(new UiRect(r.X, r.Y, 110, r.H), _titles[engine], UiTheme.Heading, UiTheme.Text, UiTheme.Strong);
        float x = r.X + 120;
        if (_state[engine].IsValid)
        {
            int state = (int)Math.Clamp(bus[_state[engine]], 0, StateNames.Length - 1);
            var color = state == 3 ? UiTheme.Success : state is 5 or 8 ? UiTheme.Danger : UiTheme.Warning;
            _ui.LabelFit(new UiRect(x, r.Y, 120, r.H), StateNames[state], UiTheme.Small + 0.5f, color, UiTheme.Medium);
        }
        x += 126;
        if (_instrument[engine].IsValid)
        {
            _ui.LabelFit(new UiRect(x, r.Y, 150, r.H),
                _ui.Text.Concat(_instrumentLabel, " ", _ui.Text.Number(bus[_instrument[engine]] * _instrumentScale, _instrumentFormat, _instrumentUnit)),
                UiTheme.Small + 0.5f, UiTheme.TextSecondary);
        }
        x += 156;
        if (_lever[engine].IsValid)
        {
            double reverse = _reverser[engine].IsValid ? bus[_reverser[engine]] : 0;
            var text = reverse > 0.01
                ? _ui.Text.Concat("REV ", _ui.Text.Number(reverse * 100, "0", "%"))
                : _ui.Text.Concat("lever ", _ui.Text.Number(bus[_lever[engine]] * 100, "0", "%"));
            _ui.LabelFit(new UiRect(x, r.Y, r.Right - x, r.H), text, UiTheme.Small + 0.5f, UiTheme.TextSecondary, UiTheme.Regular, TextAlign.End);
        }
    }

    private void DrawControl(UiRect row, EngineControl c, int engine, int index)
    {
        var bus = _shell.SceneAircraft!.Instance.Variables;
        var h = c.HandleFor(engine);
        string label = c.PerEngine ? c.Labels[Math.Min(engine, c.Labels.Count - 1)] : c.Labels[0];
        var control = _ui.FormRow(row, label, default, 0.6f);
        int id = UiContext.Id("engines.ctl", engine * 1000 + index);
        switch (c.Kind)
        {
            case EngineControlKind.Momentary:
                if (_ui.Button(id, control, c.Positions.Count > 0 ? c.Positions[0] : "PUSH", bus[h] >= 0.5 ? ButtonKind.Primary : ButtonKind.Secondary))
                    bus[h] = 1;
                break;
            default:
                int position = c.PositionOf(bus[h]);
                if (_ui.Segmented(id, control, c.PositionNames, ref position))
                    bus[h] = position;
                break;
        }
    }

    private ReadOnlySpan<char> SelectionCaption(int mask)
    {
        ReadOnlySpan<char> text = "Keys move ENG";
        for (int e = 0; e < 16; e++)
        {
            if ((mask & (1 << e)) != 0)
                text = _ui.Text.Concat(text, text.EndsWith("ENG") ? " " : "+", _ui.Text.Number(e + 1, "0"));
        }
        return _ui.Text.Concat(text, " · E, E selects all");
    }

    private void Cache(AircraftEntity aircraft, CockpitLayout cockpit)
    {
        _aircraft = aircraft;
        var bus = aircraft.Instance.Variables;
        int n = cockpit.Engines;
        _titles = Enumerable.Range(1, n).Select(i => $"ENGINE {i}").ToArray();
        VarHandle[] Resolve(string template) => Enumerable.Range(1, n)
            .Select(i => bus.TryResolve(CockpitLayout.EngineVariable(template, i), out var h) ? h : VarHandle.Invalid).ToArray();
        _state = Resolve("engines.{n}.state");
        _lever = Resolve("controls.throttle.{n}");
        _reverser = Resolve("controls.reverser.{n}");
        var first = cockpit.Hud.FirstOrDefault(i => !i.Total);
        _instrument = first is null ? Enumerable.Repeat(VarHandle.Invalid, n).ToArray() : Resolve(first.Var);
        _instrumentLabel = first?.Label ?? "";
        _instrumentUnit = first?.Unit ?? "";
        _instrumentFormat = first?.Format ?? "0.0";
        _instrumentScale = first?.Scale ?? 1;
        _selection = bus.TryResolve(AircraftInstance.EngineSelectVariable, out var s) ? s : VarHandle.Invalid;
        _ui.ResetScroll(ScrollId);
    }
}
