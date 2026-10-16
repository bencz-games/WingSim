using System.Globalization;
using WingSim.Engine.UI.Core;
using WingSim.Engine.UI.Rendering;
using WingSim.Engine.UI.Text;
using WingSim.Simulation.Scenarios;

namespace WingSim.Game.Menus;

/// <summary>
/// Pause menu → Scenarios (research 14 A1 §4–§5, FECHA 3.2): the scenario files of the installation
/// (<c>data/scenarios</c>) and of the user (the ones saved here), the selected one's start, weather, load and events,
/// <b>Fly this scenario</b> (its start, time, weather and load become the flight setup, then the flight starts with the
/// scenario running), the running scenario's state (time, end, expectations) and <b>Save this flight as a scenario</b>:
/// the flight's setup and every instructor action since the placement, which flown again from the same start replays the
/// flight's failures, freezes and weather bit for bit. Steady-state drawing allocates nothing (the detail lines are built
/// when the selection changes).
/// </summary>
internal sealed class ScenariosPage
{
    private static readonly int ListScroll = UiContext.Id("scenarios.list");

    private readonly ISimulatorShell _shell;
    private readonly UiContext _ui;
    private int _selected;
    private string? _status;
    private bool _statusError;

    // The selected file's detail lines and the running scenario's expectations, built once.
    private ScenarioFile? _detailFor;
    private string _start = "", _time = "", _weather = "", _load = "", _events = "";
    private ScenarioRunner? _expectationsFor;
    private string _expectations = "";

    public ScenariosPage(ISimulatorShell shell, UiContext ui)
    {
        _shell = shell;
        _ui = ui;
    }

    /// <summary>Selects the scenario whose path contains <paramref name="name"/> (screenshots, a fresh save).</summary>
    public void Select(string name)
    {
        var files = _shell.Scenarios;
        for (int i = 0; i < files.Count; i++)
        {
            if (files[i].Path.Contains(name, StringComparison.OrdinalIgnoreCase))
                _selected = i;
        }
    }

    /// <summary>Saves the flight as a scenario, as the button does (screenshots).</summary>
    public void SaveFlight() => Save();

    public void Draw(UiRect area)
    {
        var files = _shell.Scenarios;
        var body = MenuChrome.PageHeader(_ui, area, "Scenarios",
            _shell.SceneAircraft?.Scenario is { } running ? _ui.Text.Concat("Running · ", running.Document.Name) : "Failures, freezes and weather on a timeline");
        var (actions, rest) = body.CutBottom(UiTheme.ControlHeight + 34, 0);
        float listW = Math.Min(300, rest.W * 0.42f);
        var list = new UiRect(rest.X, rest.Y, listW, rest.H - 8);
        var detail = UiRect.FromEdges(list.Right + 16, rest.Y, rest.Right, rest.Bottom - 8);
        DrawList(list, files);
        int index = Math.Clamp(_selected, 0, Math.Max(0, files.Count - 1));
        if (files.Count > 0)
            DrawDetail(detail, files[index]);
        else
            _ui.Paragraph(detail, "No scenario installed (data/scenarios) or saved yet.", UiTheme.Small, UiTheme.TextMuted);

        // Bottom: fly the selected one, save this flight, and what the last action did.
        float half = (actions.W - 10) / 2;
        bool canFly = files.Count > 0 && files[index].Document is not null;
        if (_ui.Button(UiContext.Id("scenarios.fly"), new UiRect(actions.X, actions.Y, half, UiTheme.ControlHeight), "Fly this scenario", ButtonKind.Primary,
                Icons.Play, canFly))
        {
            string? error = _shell.FlyScenario(files[index]);
            _status = error ?? "Loading the scenario…";
            _statusError = error is not null;
        }
        if (_ui.Button(UiContext.Id("scenarios.save"), new UiRect(actions.X + half + 10, actions.Y, half, UiTheme.ControlHeight), "Save this flight as a scenario",
                ButtonKind.Secondary, Icons.Add, _shell.SceneAircraft is not null))
        {
            Save();
        }
        if (_status is not null)
            _ui.LabelFit(new UiRect(actions.X, actions.Y + UiTheme.ControlHeight + 8, actions.W, 20), _status, UiTheme.Caption + 0.5f,
                _statusError ? UiTheme.Danger : UiTheme.TextMuted);
    }

    private void Save()
    {
        string? path = _shell.SaveScenario(out string? failure);
        _status = failure ?? "Saved " + path;
        _statusError = failure is not null;
        if (path is not null)
            Select(Path.GetFileName(path));
    }

    private void DrawList(UiRect r, IReadOnlyList<ScenarioFile> files)
    {
        _ui.BeginScroll(ListScroll, r);
        float y = r.Y;
        bool userHeader = false;
        for (int i = 0; i < files.Count; i++)
        {
            var f = files[i];
            if (i == 0 || (f.User && !userHeader))
            {
                userHeader |= f.User;
                _ui.SectionHeader(new UiRect(r.X, y, r.W - 12, 26), f.User ? "Saved by you" : "Installed");
                y += 32;
            }
            var row = new UiRect(r.X, y, r.W - 12, 46);
            if (_ui.Selectable(UiContext.Id("scenarios.item", i), row, _selected == i).Clicked)
                _selected = i;
            _ui.LabelFit(new UiRect(row.X + 12, row.Y + 3, row.W - 20, 22), f.Name, UiTheme.Small + 0.5f, f.Document is null ? UiTheme.Danger : UiTheme.Text,
                UiTheme.Medium);
            _ui.LabelFit(new UiRect(row.X + 12, row.Y + 23, row.W - 20, 18), f.Summary, UiTheme.Caption, UiTheme.TextMuted);
            y += 50;
        }
        _ui.EndScroll(y - r.Y);
    }

    private void Describe(ScenarioDocument d)
    {
        var s = d.Start;
        string where = s?.Airport is { } ident ? (s.Runway is { } rwy ? ident + " " + rwy : ident) : "the setup's airport";
        _start = where + " · " + (s?.State ?? s?.Position ?? "runway");
        _time = s?.Utc ?? "the setup's";
        var wx = d.Weather;
        _weather = wx is null ? "the setup's" : wx.Metar ?? (wx.Preset is { } p ? "preset " + p : "edited weather");
        var load = d.Loadsheet;
        double payload = 0, fuel = load?.FuelKg ?? 0;
        if (load?.Payload is { } stations)
        {
            foreach (var kg in stations.Values)
                payload += kg;
        }
        if (load?.FuelTanks is { } tanks)
        {
            fuel = 0;
            foreach (var kg in tanks.Values)
                fuel += kg;
        }
        _load = load is null
            ? "the setup's"
            : load.GrossMassKg is { } gross
                ? string.Create(CultureInfo.InvariantCulture, $"{gross / 1000:0.0} t at {load.CgPctMac ?? double.NaN:0.0} % MAC")
                : string.Create(CultureInfo.InvariantCulture, $"{payload:0} kg payload, {fuel:0} kg fuel");
        _events = string.Create(CultureInfo.InvariantCulture, $"{d.Events.Count}{(d.Seed != 0 ? " · seeded" : "")}");
    }

    private void DrawDetail(UiRect r, ScenarioFile file)
    {
        float x = r.X, w = r.W, y = r.Y;
        _ui.LabelFit(new UiRect(x, y, w, 28), file.Name, UiTheme.Heading, UiTheme.Text, UiTheme.Strong);
        y += 30;
        _ui.LabelFit(new UiRect(x, y, w, 18), file.Location, UiTheme.Caption + 0.5f, UiTheme.TextMuted);
        y += 24;
        if (file.Document is not { } d)
        {
            _ui.Paragraph(new UiRect(x, y, w, 0), file.Error ?? "", UiTheme.Small, UiTheme.Danger, 6);
            return;
        }
        if (!ReferenceEquals(_detailFor, file))
        {
            _detailFor = file;
            Describe(d);
        }
        if (d.Description is { Length: > 0 } description)
            y += _ui.Paragraph(new UiRect(x, y, w, 0), description, UiTheme.Small, UiTheme.TextSecondary, 4) + 8;
        y = Row(x, y, w, "Aircraft", d.Aircraft);
        y = Row(x, y, w, "Start", _start);
        y = Row(x, y, w, "Time (UTC)", _time);
        y = Row(x, y, w, "Weather", _weather);
        y = Row(x, y, w, "Load", _load);
        y = Row(x, y, w, "Events", _events);

        // The running scenario.
        if (_shell.SceneAircraft?.Scenario is { } runner && _shell.RunningScenarioPath == file.Path)
        {
            y += 10;
            _ui.SectionHeader(new UiRect(x, y, w, 26), "Running", Icons.Schedule);
            y += 32;
            y = Row(x, y, w, "Scenario time", _ui.Text.Clock(TimeSpan.FromSeconds(runner.Time)));
            y = Row(x, y, w, "State", runner.Finished ? "ended" : "running");
            if (runner.Finished && d.Expect.Count > 0)
            {
                if (!ReferenceEquals(_expectationsFor, runner))
                {
                    _expectationsFor = runner;
                    var failed = runner.CheckExpectations();
                    _expectations = failed.Count == 0 ? "all met" : string.Join("; ", failed);
                }
                Row(x, y, w, "Expectations", _expectations);
            }
        }
    }

    private float Row(float x, float y, float w, ReadOnlySpan<char> label, ReadOnlySpan<char> value)
    {
        _ui.Label(new UiRect(x, y, 130, 24), label, UiTheme.Small, UiTheme.TextMuted);
        _ui.LabelFit(new UiRect(x + 136, y, w - 136, 24), value, UiTheme.Small, UiTheme.Text);
        return y + 26;
    }
}

/// <summary>A scenario file the Scenarios page offers: installed (<c>data/scenarios</c>) or saved by the user.</summary>
/// <param name="Path">The file.</param>
/// <param name="Name">The scenario's title (the file name when it cannot be read).</param>
/// <param name="Document">The parsed scenario, or null.</param>
/// <param name="Error">Why it cannot be read, or null.</param>
/// <param name="User">Saved by the user (the user's scenarios folder).</param>
public sealed record ScenarioFile(string Path, string Name, ScenarioDocument? Document, string? Error, bool User)
{
    /// <summary>The list line under the name: aircraft, airport and runway, number of events (built once, drawn every frame).</summary>
    public string Summary { get; } = Document is { } d
        ? string.Create(CultureInfo.InvariantCulture, $"{d.Aircraft} · {d.Start?.Airport ?? "any airport"} {d.Start?.Runway} · {d.Events.Count} events")
        : "unreadable";

    /// <summary>Where the file is, as shown: <c>data/scenarios/…</c> for an installed one, the full path for the user's.</summary>
    public string Location { get; } = User ? Path : "data/scenarios/" + System.IO.Path.GetFileName(Path);

    /// <summary>Reads a file; a malformed one is listed with its error.</summary>
    public static ScenarioFile Read(string path, bool user)
    {
        try
        {
            var doc = ScenarioDocument.Load(path);
            return new ScenarioFile(path, string.IsNullOrEmpty(doc.Name) ? System.IO.Path.GetFileName(path) : doc.Name, doc, null, user);
        }
        catch (Exception ex) when (ex is Packages.PackageException or IOException or UnauthorizedAccessException)
        {
            return new ScenarioFile(path, System.IO.Path.GetFileName(path), null, ex.Message, user);
        }
    }
}
