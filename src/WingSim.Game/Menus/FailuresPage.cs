using System.Globalization;
using Microsoft.Xna.Framework;
using WingSim.Engine.UI.Core;
using WingSim.Engine.UI.Rendering;
using WingSim.Engine.UI.Text;
using WingSim.Packages.Failures;
using WingSim.Sdk.Variables;
using WingSim.Simulation;
using WingSim.Simulation.Failures;
using WingSim.Simulation.Scenarios;

namespace WingSim.Game.Menus;

/// <summary>
/// Pause menu → Failures, the instructor station (research 14 A1 §5): the package's failure catalogue
/// (<c>failures.json</c>) grouped by ATA chapter; for the selected failure its cockpit effects and the actions
/// <b>Fail now</b>, <b>Arm</b> (in N seconds, at an airspeed, above or below an altitude), <b>Random</b> (in a time
/// window) and <b>Repair</b>; the armed failures with their countdowns; "repair all"; the instructor's freezes of the
/// position, the altitude and the fuel. Everything goes through the aircraft's <see cref="InstructorStation"/> (logged
/// for "save as scenario", the Scenarios page) and its <see cref="FailureScheduler"/>, which writes the failure
/// variables on the fixed step: the components and scripts that own them do the rest. Steady-state drawing allocates
/// nothing; arming does (once per click).
/// </summary>
internal sealed class FailuresPage
{
    private static readonly string[] TriggerNames = ["Time", "IAS", "Alt ↑", "Alt ↓", "Random"];
    private static readonly (string Variable, string Label)[] Freezes =
    [
        (AircraftInstance.FreezePositionVariable, "Freeze position"),
        (AircraftInstance.FreezeAltitudeVariable, "Freeze altitude"),
        (AircraftInstance.FreezeFuelVariable, "Freeze fuel"),
    ];
    private const float FreezeHeight = 34 + 3 * 40;
    private static readonly int ListScroll = UiContext.Id("failures.list");
    private static readonly int ArmedScroll = UiContext.Id("failures.armed");

    private readonly ISimulatorShell _shell;
    private readonly UiContext _ui;
    private AircraftEntity? _aircraft;
    private FailureItem[] _items = [];
    private VarHandle[] _handles = [];
    private string[][] _valueLabels = [];
    private string[] _groupTitles = [];
    private int[] _groupOf = [];
    private int _selected, _value, _trigger, _valueFor = -1;
    private double _seconds = 60, _ias = 140, _altitude = 10000, _windowMin = 10;
    private string? _pendingSelection;

    public FailuresPage(ISimulatorShell shell, UiContext ui)
    {
        _shell = shell;
        _ui = ui;
    }

    /// <summary>Selects the catalogue entry of <paramref name="variable"/> (screenshots, tests).</summary>
    public void Select(string variable)
    {
        _pendingSelection = variable;
        int i = IndexOf(variable);
        if (i >= 0)
            _selected = i;
    }

    public void Draw(UiRect area)
    {
        var aircraft = _shell.SceneAircraft;
        if (aircraft is null)
        {
            MenuChrome.PageHeader(_ui, area, "Failures");
            return;
        }
        if (!ReferenceEquals(aircraft, _aircraft))
        {
            Cache(aircraft);
            if (_pendingSelection is { } pending && IndexOf(pending) is >= 0 and var index)
                _selected = index;
        }
        var scheduler = aircraft.Failures;
        var bus = aircraft.Instance.Variables;
        int active = 0;
        foreach (var h in _handles)
            active += bus[h] != 0 ? 1 : 0;
        var body = MenuChrome.PageHeader(_ui, area, "Failures",
            active == 0 ? "Instructor station · no failure active" : _ui.Text.Concat("Instructor station · ", _ui.Text.Number(active, "0"), " active"));
        if (_items.Length == 0)
        {
            _ui.Paragraph(body, "This aircraft has no failure catalogue (failures.json).", UiTheme.Small, UiTheme.TextMuted);
            return;
        }

        // Left: the catalogue. Right: the selected failure and the armed list.
        float listW = Math.Min(270, body.W * 0.42f);
        var list = new UiRect(body.X, body.Y, listW, body.H - FreezeHeight - 8);
        var freezes = new UiRect(body.X, list.Bottom + 8, listW, FreezeHeight);
        var detail = UiRect.FromEdges(list.Right + 16, body.Y, body.Right, body.Bottom);
        DrawCatalogue(list, bus, scheduler);
        DrawFreezes(freezes, bus, aircraft.Instructor);
        DrawDetail(detail, bus, scheduler, aircraft.Instructor);
    }

    /// <summary>The instructor's freezes: the aircraft flies on, its position, its height or its fuel held.</summary>
    private void DrawFreezes(UiRect r, VariableBus bus, InstructorStation instructor)
    {
        _ui.SectionHeader(new UiRect(r.X, r.Y, r.W, 26), "Freezes", Icons.Schedule);
        float y = r.Y + 34;
        for (int i = 0; i < Freezes.Length; i++)
        {
            bool on = bus[Freezes[i].Variable] >= 0.5;
            _ui.Label(new UiRect(r.X, y, r.W - 70, 34), Freezes[i].Label, UiTheme.Small + 0.5f, on ? UiTheme.Text : UiTheme.TextSecondary);
            if (_ui.Switch(UiContext.Id("failures.freeze", i), new UiRect(r.Right - 62, y + 3, 52, 28), ref on))
                instructor.SetFreeze(Freezes[i].Variable, on);
            y += 40;
        }
    }

    private void DrawCatalogue(UiRect r, VariableBus bus, FailureScheduler scheduler)
    {
        _ui.BeginScroll(ListScroll, r);
        float y = r.Y;
        int group = -1;
        for (int i = 0; i < _items.Length; i++)
        {
            if (_groupOf[i] != group)
            {
                group = _groupOf[i];
                _ui.SectionHeader(new UiRect(r.X, y, r.W - 12, 26), _groupTitles[group]);
                y += 32;
            }
            var row = new UiRect(r.X, y, r.W - 12, 38);
            var it = _ui.Selectable(UiContext.Id("failures.item", i), row, _selected == i);
            if (it.Clicked && _selected != i)
                _selected = i;
            bool failed = bus[_handles[i]] != 0;
            bool armed = IsArmed(scheduler, _items[i].Var);
            var dot = failed ? UiTheme.Danger : armed ? UiTheme.Warning : UiTheme.Fade(UiTheme.TextMuted, 0.5f);
            _ui.Batch.Circle(new Vector2(row.X + 14, row.Center.Y), 4.5f, dot);
            _ui.LabelFit(new UiRect(row.X + 28, row.Y, row.W - 36, row.H), _items[i].Label, UiTheme.Small + 0.5f,
                failed ? UiTheme.Text : UiTheme.TextSecondary, failed ? UiTheme.Medium : UiTheme.Regular);
            y += 40;
        }
        _ui.EndScroll(y - r.Y);
    }

    private void DrawDetail(UiRect r, VariableBus bus, FailureScheduler scheduler, InstructorStation instructor)
    {
        var item = _items[_selected];
        var h = _handles[_selected];
        double current = bus[h];
        float x = r.X, w = r.W, y = r.Y;
        _ui.LabelFit(new UiRect(x, y, w - 110, 28), item.Label, UiTheme.Heading, UiTheme.Text, UiTheme.Strong);
        var status = current != 0 ? "FAILED" : IsArmed(scheduler, item.Var) ? "ARMED" : "NORMAL";
        _ui.LabelFit(new UiRect(x + w - 110, y, 110, 28), status, UiTheme.Small + 0.5f,
            current != 0 ? UiTheme.Danger : status == "ARMED" ? UiTheme.Warning : UiTheme.Success, UiTheme.Medium, TextAlign.End);
        y += 30;
        _ui.LabelFit(new UiRect(x, y, w, 18), _ui.Text.Concat("ATA ", item.Ata, " · ", item.Var), UiTheme.Caption + 0.5f, UiTheme.TextMuted);
        y += 22;
        if (item.Cockpit.Length > 0)
            y += _ui.Paragraph(new UiRect(x, y, w, 0), item.Cockpit, UiTheme.Small, UiTheme.TextSecondary, 4) + 8;

        // The value to fail with (modes, severities): the one in force when the failure is active.
        if (_valueFor != _selected)
        {
            _valueFor = _selected;
            _value = 0;
            for (int v = 0; v < item.Values.Count; v++)
            {
                if (item.Values[v].Value == current)
                    _value = v;
            }
        }
        if (item.Values.Count > 1)
        {
            _value = Math.Clamp(_value, 0, item.Values.Count - 1);
            _ui.Segmented(UiContext.Id("failures.value", _selected), new UiRect(x, y, w, UiTheme.ControlHeight), _valueLabels[_selected], ref _value);
            y += UiTheme.ControlHeight + 10;
        }
        double value = item.Values[Math.Clamp(_value, 0, item.Values.Count - 1)].Value;
        float half = (w - 10) / 2;
        if (_ui.Button(UiContext.Id("failures.now"), new UiRect(x, y, half, UiTheme.ControlHeight), "Fail now", ButtonKind.Danger, Icons.Bolt))
            instructor.FailNow(item.Var, value);
        if (_ui.Button(UiContext.Id("failures.repair"), new UiRect(x + half + 10, y, half, UiTheme.ControlHeight), "Repair", ButtonKind.Secondary, Icons.Undo,
                current != 0 || IsArmed(scheduler, item.Var)))
            instructor.Repair(item.Var);
        y += UiTheme.ControlHeight + 16;

        // Arm with a trigger.
        _ui.SectionHeader(new UiRect(x, y, w, 26), "Arm", Icons.Schedule);
        y += 34;
        _ui.Segmented(UiContext.Id("failures.trigger"), new UiRect(x, y, w, UiTheme.ControlHeight), TriggerNames, ref _trigger);
        y += UiTheme.ControlHeight + 8;
        var stepper = new UiRect(x, y, w - 130, UiTheme.ControlHeight);
        switch (_trigger)
        {
            case 0:
                _ui.NumberStepper(UiContext.Id("failures.seconds"), stepper, ref _seconds, 0, 3600, 10, "0", " s from now");
                break;
            case 1:
                _ui.NumberStepper(UiContext.Id("failures.ias"), stepper, ref _ias, 40, 400, 5, "0", " KIAS");
                break;
            case 2:
            case 3:
                _ui.NumberStepper(UiContext.Id("failures.alt"), stepper, ref _altitude, 0, 45000, 500, "0", " ft");
                break;
            default:
                _ui.NumberStepper(UiContext.Id("failures.window"), stepper, ref _windowMin, 1, 180, 1, "0", " min window");
                break;
        }
        if (_ui.Button(UiContext.Id("failures.arm"), new UiRect(x + w - 120, y, 120, UiTheme.ControlHeight), "Arm", ButtonKind.Primary, Icons.Add))
            Arm(scheduler, instructor, bus, item, value);
        y += UiTheme.ControlHeight + 16;

        // The armed list.
        var (head, rest) = new UiRect(x, y, w, r.Bottom - y).CutTop(26, 8);
        _ui.SectionHeader(head, "Armed and fired", Icons.Warning);
        if (_ui.Button(UiContext.Id("failures.clear"), new UiRect(head.Right - 150, head.Y - 6, 150, 30), "Repair all", ButtonKind.Ghost, Icons.Refresh,
                true, UiTheme.Small))
        {
            instructor.RepairAll();
        }
        _ui.BeginScroll(ArmedScroll, rest);
        float ay = rest.Y;
        var armedList = scheduler.Armed;
        if (armedList.Count == 0)
        {
            _ui.Caption(new UiRect(rest.X, ay, rest.W, 22), "Nothing armed", UiTheme.TextMuted);
            ay += 24;
        }
        for (int i = armedList.Count - 1; i >= 0; i--)
        {
            var a = armedList[i];
            var row = new UiRect(rest.X, ay, rest.W - 12, 34);
            _ui.Card(row, 8, UiTheme.Fade(UiTheme.Surface, 0.8f));
            int index = IndexOf(a.Variable);
            _ui.LabelFit(new UiRect(row.X + 10, row.Y, row.W * 0.5f - 10, row.H), index >= 0 ? _items[index].Label : a.Variable, UiTheme.Small, UiTheme.Text);
            ReadOnlySpan<char> when = a.State switch
            {
                ArmedFailureState.Done => _ui.Text.Concat("fired at ", _ui.Text.Clock(TimeSpan.FromSeconds(a.FiredAt))),
                ArmedFailureState.Active => "active",
                _ when !double.IsNaN(a.FiresAt) && a.Trigger.Kind != FailureTriggerKind.RandomWithin =>
                    _ui.Text.Concat("in ", _ui.Text.Clock(TimeSpan.FromSeconds(Math.Max(0, a.FiresAt - scheduler.Time)))),
                _ when a.Trigger.Kind == FailureTriggerKind.RandomWithin => "random, hidden",
                _ => a.Trigger.Description,
            };
            _ui.LabelFit(new UiRect(row.X + row.W * 0.5f, row.Y, row.W * 0.5f - 46, row.H), when, UiTheme.Small,
                a.State == ArmedFailureState.Armed ? UiTheme.Warning : UiTheme.TextMuted, UiTheme.Regular, TextAlign.End);
            if (a.State == ArmedFailureState.Armed && _ui.IconButton(UiContext.Id("failures.disarm", a.Id), new UiRect(row.Right - 34, row.Y + 3, 28, 28), Icons.Close, false, 18))
                instructor.Disarm(a.Id);
            ay += 38;
        }
        _ui.EndScroll(ay - rest.Y);
    }

    private void Arm(FailureScheduler scheduler, InstructorStation instructor, VariableBus bus, FailureItem item, double value)
    {
        FailureTrigger trigger = _trigger switch
        {
            0 => FailureTrigger.At(scheduler.Time + _seconds),
            1 => FailureTrigger.On(ScenarioCondition.Compile(new ScenarioConditionDocument { Var = "airdata.ias_kt", Ge = _ias }, bus),
                string.Create(CultureInfo.InvariantCulture, $"IAS ≥ {_ias:0} kt")),
            2 => FailureTrigger.On(ScenarioCondition.Compile(new ScenarioConditionDocument { Var = "airdata.altitude_ft", Ge = _altitude }, bus),
                string.Create(CultureInfo.InvariantCulture, $"alt ≥ {_altitude:0} ft")),
            3 => FailureTrigger.On(ScenarioCondition.Compile(new ScenarioConditionDocument { Var = "airdata.altitude_ft", Le = _altitude }, bus),
                string.Create(CultureInfo.InvariantCulture, $"alt ≤ {_altitude:0} ft")),
            _ => FailureTrigger.Within(scheduler.Time, scheduler.Time + _windowMin * 60),
        };
        instructor.Arm(item.Var, value, trigger);
    }

    private int IndexOf(string variable)
    {
        for (int i = 0; i < _items.Length; i++)
        {
            if (string.Equals(_items[i].Var, variable, StringComparison.Ordinal))
                return i;
        }
        return -1;
    }

    private static bool IsArmed(FailureScheduler scheduler, string variable)
    {
        var armed = scheduler.Armed;
        for (int i = 0; i < armed.Count; i++) // indexed: a foreach over the interface would allocate every frame
        {
            if (armed[i].State == ArmedFailureState.Armed && string.Equals(armed[i].Variable, variable, StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    private void Cache(AircraftEntity aircraft)
    {
        _aircraft = aircraft;
        var bus = aircraft.Instance.Variables;
        _items = aircraft.Package.Failures.Items.Where(i => bus.TryResolve(i.Var, out _)).ToArray();
        _handles = _items.Select(i => bus.Resolve(i.Var)).ToArray();
        _valueLabels = _items.Select(i => i.Values.Select(v => v.Label).ToArray()).ToArray();
        var groups = _items.Select(i => (i.Ata, i.Group)).Distinct().ToList();
        _groupTitles = groups.Select(g => $"ATA {g.Ata} · {g.Group}").ToArray();
        _groupOf = _items.Select(i => groups.IndexOf((i.Ata, i.Group))).ToArray();
        _selected = 0;
        _valueFor = -1;
        _ui.ResetScroll(ListScroll);
        _ui.ResetScroll(ArmedScroll);
    }
}
