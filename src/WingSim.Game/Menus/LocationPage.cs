using Microsoft.Xna.Framework;
using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;
using WingSim.Engine.Settings;
using WingSim.Engine.UI.Core;
using WingSim.Engine.UI.Rendering;
using WingSim.Engine.UI.Text;
using WingSim.World.Airports;

namespace WingSim.Game.Menus;

/// <summary>
/// Location tab: airport search (ICAO, IATA, name or city through <see cref="IAirportCatalog"/>, on a worker
/// thread as the user types), the airport card with a to-scale diagram, and the start position: runway,
/// gate/stand, approach (distance, glide path) or cruise (altitude).
/// </summary>
internal sealed class LocationPage
{
    private static readonly string[] StartNames = ["Runway", "Gate / stand", "Approach", "Cruise"];
    private static readonly int ScrollId = UiContext.Id("location.scroll");

    private readonly ISimulatorShell _shell;
    private readonly UiContext _ui;
    private readonly TextBuffer _search = new(48);
    private int _searchVersion = -1;
    private float _searchDelay;
    private Task<IReadOnlyList<AirportInfo>>? _searchTask;
    private IReadOnlyList<AirportInfo> _results = [];

    // Airport diagram in plan coordinates (east, north; m) around the reference point.
    private AirportInfo? _diagramAirport;
    private (Vector2 A, Vector2 B, float Width)[] _runways = [];
    private (string Designator, Vector2 Threshold, Vector2 Direction)[] _ends = [];
    private (string Name, Vector2 Position)[] _stands = [];
    private (Vector2[] Points, float Width, DiagramPathKind Kind)[] _paths = [];
    private Vector2 _min, _max;

    public LocationPage(ISimulatorShell shell, UiContext ui)
    {
        _shell = shell;
        _ui = ui;
    }

    /// <summary>When set, an Apply button repositions the flight (pause menu).</summary>
    public bool ShowApplyButton { get; set; }

    public void SetSearch(string text) => _search.Set(text);

    public void Draw(UiRect area)
    {
        var rest = MenuChrome.PageHeader(_ui, area, "Location", _shell.Setup.Airport.Ident);
        var (searchRow, body) = rest.CutTop(UiTheme.ControlHeight + 4, 14);
        _ui.TextField(UiContext.Id("location.search"), searchRow, _search, "Search airports by ICAO, IATA, name or city", Icons.Search);
        UpdateSearch();

        float reserve = ShowApplyButton ? UiTheme.ControlHeight + 16 : 0;
        var view = body.Inset(0, 0, 0, reserve);
        _ui.BeginScroll(ScrollId, view);
        float y = view.Y;
        if (_search.Length > 0)
            y = DrawResults(new UiRect(view.X, y, view.W - 8, 0));
        else
            y = DrawAirport(new UiRect(view.X, y, view.W - 8, 0));
        _ui.EndScroll(y - view.Y + 8);

        if (ShowApplyButton)
        {
            var button = new UiRect(rest.X, rest.Bottom - UiTheme.ControlHeight - 2, rest.W, UiTheme.ControlHeight + 2);
            if (_ui.Button(UiContext.Id("location.apply"), button, "Reposition aircraft", ButtonKind.Primary, Icons.MyLocation))
                _shell.Fly();
        }
    }

    /// <summary>Runs the catalog search on a worker thread 150 ms after the last keystroke.</summary>
    private void UpdateSearch()
    {
        if (_search.Version != _searchVersion)
        {
            _searchVersion = _search.Version;
            _searchDelay = 0.15f;
        }
        if (_searchDelay > 0)
        {
            _searchDelay -= _ui.Dt;
            if (_searchDelay <= 0 && _search.Length > 0)
            {
                string query = _search.ToString();
                var catalog = _shell.Airports;
                _searchTask = Task.Run(() => catalog.Search(query, 30));
            }
        }
        if (_searchTask is { IsCompleted: true } done)
        {
            _results = done.IsCompletedSuccessfully ? done.Result : [];
            _searchTask = null;
        }
    }

    private float DrawResults(UiRect r)
    {
        float y = r.Y;
        if (_results.Count == 0)
        {
            _ui.Label(new UiRect(r.X, y, r.W, 40), _searchTask is null ? "No airport matches." : "Searching…", UiTheme.Body, UiTheme.TextSecondary);
            _ui.Paragraph(new UiRect(r.X, y + 40, r.W, 0),
                "Search by ICAO or IATA code, airport name or city. Without the airport database (offline on the first run) only the synthetic test field XWSF is available.",
                UiTheme.Small, UiTheme.TextMuted);
            return y + 110;
        }
        _ui.Caption(new UiRect(r.X, y, r.W, 18), _ui.Text.Concat(_ui.Text.Number(_results.Count, "0"), _results.Count == 1 ? " result" : " results"));
        y += 26;
        for (int i = 0; i < _results.Count; i++)
        {
            var a = _results[i];
            var row = new UiRect(r.X, y, r.W, 60);
            var it = _ui.Selectable(UiContext.Id("location.result", i), row, a.Ident == _shell.Setup.Airport.Ident, 10);
            if (it.Clicked)
            {
                _shell.Setup.SetAirport(_shell.Airports, a);
                _search.Clear();
                _results = [];
                _shell.LocationChanged();
            }
            var chip = new UiRect(row.X + 12, row.Y + 14, 72, 32);
            _ui.Batch.FillRect(chip, UiTheme.Fade(UiTheme.Accent, 0.18f), 7);
            _ui.Label(chip, a.Ident, UiTheme.Body, UiTheme.AccentBright, UiTheme.Strong, TextAlign.Center);
            float x = chip.Right + 14;
            _ui.LabelFit(new UiRect(x, row.Y + 9, row.Right - x - 90, 22), a.Name, UiTheme.Body, UiTheme.Text, UiTheme.Medium);
            _ui.LabelFit(new UiRect(x, row.Y + 31, row.Right - x - 90, 20),
                _ui.Text.Concat(a.City, ", ", a.Country, a.Iata is { } iata ? _ui.Text.Concat("  ·  IATA ", iata) : default), UiTheme.Small, UiTheme.TextSecondary);
            _ui.Label(new UiRect(row.Right - 100, row.Y, 88, row.H), Elevation(a.Elevation), UiTheme.Small, UiTheme.TextMuted, UiTheme.Regular, TextAlign.End);
            y += row.H + 6;
        }
        return y;
    }

    private ReadOnlySpan<char> Elevation(double metres)
    {
        var u = _shell.Units;
        return _ui.Text.Number(u.ToDisplay(Quantity.Altitude, metres), "#,0", u.Symbol(Quantity.Altitude));
    }

    private float DrawAirport(UiRect r)
    {
        var setup = _shell.Setup;
        var airport = setup.Airport;
        var text = _ui.Text;
        float y = r.Y;

        // Airport card: ident, name, place, elevation and time zone; the diagram on the right.
        var card = new UiRect(r.X, y, r.W, 196);
        _ui.Card(card, 12);
        var info = new UiRect(card.X + 18, card.Y + 16, card.W * 0.42f, card.H - 32);
        _ui.Label(new UiRect(info.X, info.Y, info.W, 40), airport.Ident, 32, UiTheme.Text, UiTheme.Strong);
        _ui.Paragraph(new UiRect(info.X, info.Y + 46, info.W, 0), airport.Name, UiTheme.Body, UiTheme.Text, 2);
        _ui.LabelFit(new UiRect(info.X, info.Y + 92, info.W, 20), text.Concat(airport.City, ", ", airport.Country), UiTheme.Small, UiTheme.TextSecondary);
        var offset = setup.UtcOffset;
        _ui.LabelFit(new UiRect(info.X, info.Y + 114, info.W, 20),
            text.Concat("Elevation ", Elevation(airport.Elevation), "  ·  UTC", text.Number(offset.TotalHours, "+0;−0;±0")), UiTheme.Small, UiTheme.TextSecondary);
        _ui.LabelFit(new UiRect(info.X, info.Y + 136, info.W, 20),
            text.Concat(text.Number(Math.Abs(airport.Reference.LatitudeDegrees), "0.0000", airport.Reference.Latitude >= 0 ? "N" : "S"), "  ",
                text.Number(Math.Abs(airport.Reference.LongitudeDegrees), "0.0000", airport.Reference.Longitude >= 0 ? "E" : "W")), UiTheme.Caption + 0.5f, UiTheme.TextMuted);
        DrawDiagram(new UiRect(info.Right + 10, card.Y + 10, card.Right - info.Right - 20, card.H - 20));
        y = card.Bottom + 18;

        ui().SectionHeader(new UiRect(r.X, y, r.W, 26), "Start position", Icons.MyLocation);
        y += 36;
        int start = (int)setup.Start;
        if (_ui.Segmented(UiContext.Id("location.start"), new UiRect(r.X, y, r.W, UiTheme.ControlHeight), StartNames, ref start))
        {
            if ((StartKind)start != StartKind.Parking || setup.ParkingSpots.Count > 0)
            {
                setup.Start = (StartKind)start;
                _shell.LocationChanged();
            }
        }
        y += UiTheme.ControlHeight + 16;

        if (setup.Start == StartKind.Parking)
            return DrawStands(new UiRect(r.X, y, r.W, 0));

        _ui.Caption(new UiRect(r.X, y, r.W, 18), setup.Start == StartKind.Runway ? "Departure runway" : "Runway");
        y += 24;
        float cw = (r.W - 10) / 2;
        for (int i = 0; i < setup.Runways.Count; i++)
        {
            var end = setup.Runways[i];
            var chip = new UiRect(r.X + (i % 2) * (cw + 10), y + (i / 2) * 70, cw, 62);
            var it = _ui.Selectable(UiContext.Id("location.runway", i), chip, end.Designator == setup.RunwayDesignator, 10);
            if (it.Clicked && end.Designator != setup.RunwayDesignator)
            {
                setup.RunwayDesignator = end.Designator;
                _shell.LocationChanged();
            }
            _ui.Label(new UiRect(chip.X + 14, chip.Y + 8, chip.W - 28, 26), text.Concat("RWY ", end.Designator), UiTheme.Heading, UiTheme.Text, UiTheme.Strong);
            // Magnetic heading first (as charted and flown), true heading as secondary text.
            _ui.Label(new UiRect(chip.X + 14, chip.Y + 8, chip.W - 28, 26), text.Number(setup.MagneticHeadingDeg(end), "000", "°M"), UiTheme.Small, UiTheme.TextSecondary, UiTheme.Regular, TextAlign.End);
            _ui.LabelFit(new UiRect(chip.X + 14, chip.Y + 34, chip.W - 28, 20),
                text.Concat(text.Number(end.Length, "#,0"), " × ", text.Number(end.Width, "0", "m"),
                    text.Concat("  ·  ", end.Surface, end.Lighted ? "  ·  lit" : "",
                        text.Concat(end.GlideSlopeDeg is { } gs ? text.Concat("  ·  GS ", text.Number(gs, "0.0", "°")) : default,
                            "  ·  ", text.Number(end.HeadingDeg, "000", "°T"), OperationNote(end)))),
                UiTheme.Caption + 0.5f, UiTheme.TextMuted);
        }
        y += (setup.Runways.Count + 1) / 2 * 70 + 8;

        var units = _shell.Units;
        if (setup.Start == StartKind.Approach)
        {
            var row = _ui.FormRow(new UiRect(r.X, y, r.W, 50), "Distance from threshold", "Final approach, trimmed at the package's approach speed", 230);
            double d = units.ToDisplay(Quantity.Distance, setup.ApproachDistanceNm * 1852);
            double max = units.ToDisplay(Quantity.Distance, 30 * 1852), min = units.ToDisplay(Quantity.Distance, 2 * 1852);
            if (_ui.NumberStepper(UiContext.Id("location.approach.distance"), row, ref d, Math.Round(min), Math.Round(max), 1, "0", units.Symbol(Quantity.Distance)))
                setup.ApproachDistanceNm = units.FromDisplay(Quantity.Distance, d) / 1852;
            y += 58;
            var gsRow = _ui.FormRow(new UiRect(r.X, y, r.W, 50), "Glide path", "Published ILS / PAPI angle by default", 230);
            double gpa = setup.GlidePathDeg ?? setup.Runway?.GlideSlopeDeg ?? 3.0;
            if (_ui.NumberStepper(UiContext.Id("location.approach.gs"), gsRow, ref gpa, 2.5, 4.5, 0.1, "0.0", "°"))
                setup.GlidePathDeg = gpa;
            y += 58;
        }
        else if (setup.Start == StartKind.Cruise)
        {
            var row = _ui.FormRow(new UiRect(r.X, y, r.W, 50), "Cruise altitude", "Trimmed at the package's cruise Mach on the runway heading", 230);
            double alt = units.ToDisplay(Quantity.Altitude, (setup.CruiseAltitudeFt ?? 35_000) * 0.3048);
            double step = units.Settings.Altitude == AltitudeUnit.Metres ? 300 : 1000;
            if (_ui.NumberStepper(UiContext.Id("location.cruise.alt"), row, ref alt, step * 2, units.ToDisplay(Quantity.Altitude, 13_000), step, "#,0", units.Symbol(Quantity.Altitude)))
                setup.CruiseAltitudeFt = units.FromDisplay(Quantity.Altitude, alt) / 0.3048;
            y += 58;
        }
        return y;

        UiContext ui() => _ui;
    }

    private float DrawStands(UiRect r)
    {
        var setup = _shell.Setup;
        float y = r.Y;
        _ui.Caption(new UiRect(r.X, y, r.W, 18), _ui.Text.Concat(_ui.Text.Number(setup.ParkingSpots.Count, "0"), " parking positions"));
        y += 24;
        const int columns = 3;
        float cw = (r.W - (columns - 1) * 10) / columns;
        for (int i = 0; i < setup.ParkingSpots.Count; i++)
        {
            var p = setup.ParkingSpots[i];
            var chip = new UiRect(r.X + (i % columns) * (cw + 10), y + (i / columns) * 62, cw, 54);
            var it = _ui.Selectable(UiContext.Id("location.stand", i), chip, p.Name == setup.ParkingName, 10);
            if (it.Clicked && p.Name != setup.ParkingName)
            {
                setup.ParkingName = p.Name;
                _shell.LocationChanged();
            }
            _ui.Label(new UiRect(chip.X + 12, chip.Y + 6, chip.W - 24, 24), p.Name, UiTheme.Body, UiTheme.Text, UiTheme.Medium);
            _ui.Label(new UiRect(chip.X + 12, chip.Y + 28, chip.W - 24, 18),
                p.MaxWingspan is { } span ? _ui.Text.Concat(KindName(p.Kind), "  ·  span ≤ ", _ui.Text.Number(span, "0", "m")) : KindName(p.Kind),
                UiTheme.Caption + 0.5f, UiTheme.TextMuted);
        }
        return y + (setup.ParkingSpots.Count + columns - 1) / columns * 62 + 8;
    }

    /// <summary>One-way runway ends (Lukla): which operation the end is limited to.</summary>
    private static string OperationNote(RunwayEndInfo end) =>
        !end.Departures && end.Arrivals ? "  ·  landing only" : end.Departures && !end.Arrivals ? "  ·  take-off only" : "";

    private static string KindName(ParkingKind k) => k switch
    {
        ParkingKind.Gate => "Gate",
        ParkingKind.Ramp => "Ramp",
        ParkingKind.Cargo => "Cargo",
        _ => "Stand",
    };

    // ---- Diagram ----------------------------------------------------------------------------------------------------

    private void PrepareDiagram()
    {
        // The check lives apart from the builder: the builder's lambdas capture locals, and C# allocates their
        // closure on entry to the method, even on an early return.
        if (!ReferenceEquals(_diagramAirport, _shell.Setup.Airport))
            BuildDiagram();
    }

    private void BuildDiagram()
    {
        var setup = _shell.Setup;
        _diagramAirport = setup.Airport;
        var frame = new LocalTangentFrame(setup.Airport.Reference);
        Vector2 Plan(GeodeticPosition p)
        {
            var enu = frame.EcefToLocal(Wgs84.GeodeticToEcef(p with { Height = setup.Airport.Elevation }));
            return new Vector2((float)enu.X, (float)enu.Y);
        }
        var runways = new List<(Vector2, Vector2, float)>();
        var ends = new List<(string, Vector2, Vector2)>();
        foreach (var e in setup.Runways)
        {
            var a = Plan(e.Threshold);
            var dir = new Vector2((float)Math.Sin(e.Heading), (float)Math.Cos(e.Heading));
            ends.Add((e.Designator, a, dir));
            if (string.CompareOrdinal(e.Designator, e.ReciprocalDesignator) < 0 || !setup.Runways.Any(o => o.Designator == e.ReciprocalDesignator))
                runways.Add((a, a + dir * (float)e.Length, (float)e.Width));
        }
        _runways = [.. runways];
        _ends = [.. ends];
        _stands = setup.ParkingSpots.Select(p => (p.Name, Plan(p.Position))).ToArray();
        _paths = setup.Diagram.Select(d => (d.Points.Select(Plan).ToArray(), (float)d.Width, d.Kind)).ToArray();
        _min = new Vector2(float.MaxValue);
        _max = new Vector2(float.MinValue);
        foreach (var (a, b, _) in _runways)
        {
            // Room beyond each end for the designator labels.
            var along = Vector2.Normalize(b - a) * 420;
            _min = Vector2.Min(_min, Vector2.Min(a - along, b + along));
            _max = Vector2.Max(_max, Vector2.Max(a - along, b + along));
        }
        foreach (var (_, p) in _stands)
        {
            _min = Vector2.Min(_min, p);
            _max = Vector2.Max(_max, p);
        }
        foreach (var (points, _, kind) in _paths)
        {
            if (kind == DiagramPathKind.Apron)
                continue; // aprons lie inside the taxiway network; large OSM apron areas would shrink the runways
            foreach (var p in points)
            {
                _min = Vector2.Min(_min, p);
                _max = Vector2.Max(_max, p);
            }
        }
        if (_runways.Length == 0)
        {
            _min = new Vector2(-1000);
            _max = new Vector2(1000);
        }
    }

    /// <summary>To-scale airport diagram: runways, stands, the chosen start and north up.</summary>
    private void DrawDiagram(UiRect r)
    {
        PrepareDiagram();
        var b = _ui.Batch;
        var setup = _shell.Setup;
        b.FillGradient(r, new Color(8, 14, 24, 200), new Color(4, 8, 14, 200), 10);
        b.StrokeRect(r, UiTheme.PanelBorder, 10, 1);
        var extent = _max - _min;
        var centre = (_min + _max) * 0.5f;
        float scale = Math.Min((r.W - 40) / Math.Max(extent.X, 1), (r.H - 40) / Math.Max(extent.Y, 1));
        Vector2 Screen(Vector2 p) => new(r.Center.X + (p.X - centre.X) * scale, r.Center.Y - (p.Y - centre.Y) * scale);

        b.PushClip(r.Inset(1));
        // Range rings every 500 m from the reference point.
        var origin = Screen(Vector2.Zero);
        for (int k = 1; k <= 4; k++)
            b.StrokeRect(new UiRect(origin.X - k * 500 * scale, origin.Y - k * 500 * scale, k * 1000 * scale, k * 1000 * scale), new Color(255, 255, 255, 10), k * 500 * scale, 1);

        // Aprons and taxiways under the runways (OSM layout, else the synthesised one).
        foreach (var (points, width, kind) in _paths)
        {
            var color = kind switch
            {
                DiagramPathKind.Apron => new Color(120, 136, 160, 70),
                DiagramPathKind.Taxilane => new Color(196, 170, 70, 70),
                _ => new Color(196, 170, 70, 150),
            };
            float w = kind == DiagramPathKind.Apron ? 1 : Math.Max(1.5f, width * scale);
            for (int i = 1; i < points.Length; i++)
                b.Line(Screen(points[i - 1]), Screen(points[i]), w, color);
            if (kind == DiagramPathKind.Apron && points.Length > 2)
                b.Line(Screen(points[^1]), Screen(points[0]), w, color);
        }
        foreach (var (a, c, width) in _runways)
        {
            var sa = Screen(a);
            var sc = Screen(c);
            float w = Math.Max(5, width * scale * 1.6f);
            b.Line(sa, sc, w + 2, new Color(160, 176, 200, 120));
            b.Line(sa, sc, w, new Color(54, 62, 76));
            // Centre-line dashes.
            var d = sc - sa;
            float len = d.Length();
            var u = d / Math.Max(len, 1);
            for (float s = 10; s < len - 10; s += 14)
                b.Line(sa + u * s, sa + u * Math.Min(s + 6, len - 10), 1, new Color(255, 255, 255, 120));
        }
        // Stands.
        for (int i = 0; i < _stands.Length; i++)
        {
            bool sel = setup.Start == StartKind.Parking && _stands[i].Name == setup.ParkingName;
            var p = Screen(_stands[i].Position);
            b.Circle(p, sel ? 5 : 2.5f, sel ? UiTheme.AccentBright : new Color(200, 210, 230, 160));
        }
        // Runway end labels and the start marker.
        foreach (var (designator, threshold, dir) in _ends)
        {
            var p = Screen(threshold - dir * 260);
            string? active = setup.Start == StartKind.Approach ? setup.ApproachRunway?.Designator : setup.RunwayDesignator;
            bool sel = setup.Start != StartKind.Parking && designator == active;
            b.Text(designator, new UiRect(p.X - 20, p.Y - 9, 40, 18), UiTheme.Medium, UiTheme.Caption, sel ? UiTheme.AccentBright : UiTheme.TextSecondary, TextAlign.Center);
            if (!sel)
                continue;
            var t = Screen(threshold);
            var fwd = new Vector2(dir.X, -dir.Y);
            if (setup.Start == StartKind.Approach)
            {
                // Final approach course, dashed outwards from the threshold.
                for (float s = 0; s < 400; s += 12)
                    b.Line(t - fwd * s, t - fwd * (s + 6), 1.5f, UiTheme.Fade(UiTheme.AccentBright, 1 - s / 400));
            }
            var tip = t + fwd * 22;
            var side = new Vector2(-fwd.Y, fwd.X);
            b.Line(t, tip, 3, UiTheme.AccentBright);
            b.Line(tip, tip - fwd * 8 + side * 6, 3, UiTheme.AccentBright);
            b.Line(tip, tip - fwd * 8 - side * 6, 3, UiTheme.AccentBright);
            b.Circle(t, 4.5f, UiTheme.AccentBright);
        }
        b.PopClip();

        // North arrow and scale bar.
        var n = new Vector2(r.Right - 18, r.Y + 22);
        b.Text("N", new UiRect(n.X - 8, n.Y - 18, 16, 14), UiTheme.Strong, UiTheme.Caption, UiTheme.TextSecondary, TextAlign.Center);
        b.Line(n + new Vector2(0, 8), n - new Vector2(0, 2), 2, UiTheme.TextSecondary);
        float bar = 500 * scale;
        var s0 = new Vector2(r.X + 14, r.Bottom - 14);
        b.Line(s0, s0 + new Vector2(bar, 0), 2, UiTheme.TextMuted);
        b.Text("500 m", new UiRect(s0.X + bar + 6, s0.Y - 8, 60, 16), UiTheme.Regular, UiTheme.Caption, UiTheme.TextMuted);
    }
}
