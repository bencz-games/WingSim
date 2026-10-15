using Microsoft.Xna.Framework;
using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;
using WingSim.Engine.Globe;
using WingSim.Engine.Settings;
using WingSim.Engine.UI.Core;
using WingSim.Engine.UI.Rendering;
using WingSim.Engine.UI.Text;
using WingSim.World.Airports;

namespace WingSim.Game.Menus;

/// <summary>
/// Location tab: the globe (<see cref="LocationGlobe"/>: every airport of the catalog on the Earth, picked with the mouse,
/// keys or gamepad) or the 3D view on the runway, the airport search (ICAO, IATA, name or city through
/// <see cref="IAirportCatalog"/>, on a worker thread as the user types), the airport card with a to-scale diagram, its
/// runways and frequencies, and the start position: runway, gate/stand, approach (distance, glide path) or cruise
/// (altitude). A search result and a marker on the globe select through the same <see cref="SelectAirport"/>, so they
/// start the same flight.
/// </summary>
internal sealed class LocationPage
{
    private static readonly string[] StartNames = ["Runway", "Gate / stand", "Approach", "Cruise"];
    private static readonly string[] ViewNames = ["Globe", "View on the runway"];
    private static readonly int ScrollId = UiContext.Id("location.scroll");

    private readonly ISimulatorShell _shell;
    private readonly UiContext _ui;
    private readonly LocationGlobe _globe;
    private readonly TextBuffer _search = new(48);

    // The airport's frequencies for the card, ordered for a crew (ATIS, delivery, ground, tower, approach, others, ILS).
    private AirportInfo? _frequencyAirport;
    private (string Type, string Description, string Mhz)[] _frequencies = [];

    // Selection: the runway follows the runway in use until the user picks one.
    private bool _autoRunway;

    // The globe's close-up, refreshed when its inputs change.
    private AirportInfo? _sceneAirport;
    private string? _sceneRunway;
    private StartKind _sceneStart;
    private string? _sceneParking;
    private double _sceneApproachNm = double.NaN, _sceneWindFrom = double.NaN, _sceneWindKt = double.NaN;
    private Simulation.Performance.TakeoffWeatherSource _sceneWindSource;
    private double? _sceneCruiseFt;
    private string? _sceneInUse;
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
        _globe = new LocationGlobe(shell, ui);
    }

    /// <summary>When set, an Apply button repositions the flight (pause menu).</summary>
    public bool ShowApplyButton { get; set; }

    /// <summary>The page may show the globe (the flight setup; not the pause menu's reposition page).</summary>
    public bool GlobeAllowed { get; set; }

    /// <summary>The globe is chosen over the 3D view on the runway.</summary>
    public bool GlobeMode { get; set; } = true;

    /// <summary>The globe is on screen: the game renders it instead of the 3D preview.</summary>
    public bool GlobeVisible => GlobeAllowed && GlobeMode;

    /// <summary>The globe (camera, markers, overlay).</summary>
    public LocationGlobe Globe => _globe;

    public void SetSearch(string text) => _search.Set(text);

    /// <summary>
    /// Selects an airport, from the search or the globe alike: the set-up takes it with its runways and stands (the runway
    /// into the wind when a wind is set by hand), the world is rebuilt, and the globe flies to its close-up.
    /// </summary>
    public void SelectAirport(AirportInfo airport)
    {
        ArgumentNullException.ThrowIfNull(airport);
        var setup = _shell.Setup;
        setup.SetAirport(_shell.Airports, airport, SelectionWind(setup));
        _autoRunway = true;
        _shell.LocationChanged();
        _globe.FlyToAirport(airport, setup.Runways);
    }

    /// <summary>
    /// The wind that picks the runway at selection: a wind set by hand. A preset's wind is defined relative to the runway
    /// (it follows whatever runway is chosen), and real weather is known only once the airport's report arrives, when
    /// <see cref="FollowRunwayInUse"/> takes over.
    /// </summary>
    private static Environment.Weather.SurfaceWindSpec? SelectionWind(FlightSetup setup) =>
        setup.WeatherCustomised && !setup.Weather.RealWeather ? setup.Weather.SurfaceWind : null;

    /// <summary>
    /// The runway in use for the weather in force: the real report's wind (METAR or the global field) or a wind set by hand;
    /// with a preset, the selected runway (the preset's wind is relative to it).
    /// </summary>
    private string? RunwayInUse(out Simulation.Performance.TakeoffWeather wind)
    {
        var setup = _shell.Setup;
        wind = _shell.TakeoffWeather;
        bool fromReport = wind.Source is Simulation.Performance.TakeoffWeatherSource.Metar or Simulation.Performance.TakeoffWeatherSource.Field;
        if (!fromReport && !setup.WeatherCustomised)
            return setup.Runway?.Designator;
        return RunwayInUseFor(setup.Runways, wind.WindFromDeg, wind.WindKt)?.Designator;
    }

    private static RunwayEndInfo? RunwayInUseFor(IReadOnlyList<RunwayEndInfo> runways, double fromDeg, double kt) =>
        World.Airports.RunwayInUse.ForDeparture(runways, fromDeg, kt);

    /// <summary>After a selection, the start runway follows the runway in use once the airport's real weather is known (until the user picks a runway).</summary>
    private void FollowRunwayInUse()
    {
        if (!_autoRunway)
            return;
        var setup = _shell.Setup;
        var inUse = RunwayInUse(out var wind);
        bool fromReport = wind.Source is Simulation.Performance.TakeoffWeatherSource.Metar or Simulation.Performance.TakeoffWeatherSource.Field;
        if (!fromReport || inUse is null || setup.Start is StartKind.Parking)
            return;
        _autoRunway = false;
        if (!string.Equals(inUse, setup.RunwayDesignator, StringComparison.OrdinalIgnoreCase))
        {
            setup.RunwayDesignator = inUse;
            _shell.LocationChanged();
        }
    }

    /// <summary>Refreshes the globe's close-up when the airport, the runway, the start or the wind changed (strings only then).</summary>
    private void RefreshScene()
    {
        var setup = _shell.Setup;
        string? inUse = RunwayInUse(out var wind);
        var start = setup.Start;
        var runway = start == StartKind.Approach ? setup.ApproachRunway : setup.Runway;
        if (ReferenceEquals(setup.Airport, _sceneAirport) && string.Equals(runway?.Designator, _sceneRunway, StringComparison.Ordinal) && start == _sceneStart
            && string.Equals(setup.ParkingName, _sceneParking, StringComparison.Ordinal) && setup.ApproachDistanceNm == _sceneApproachNm
            && wind.WindFromDeg == _sceneWindFrom && wind.WindKt == _sceneWindKt && wind.Source == _sceneWindSource && setup.CruiseAltitudeFt == _sceneCruiseFt
            && string.Equals(inUse, _sceneInUse, StringComparison.Ordinal))
            return;
        _sceneAirport = setup.Airport;
        _sceneRunway = runway?.Designator;
        _sceneStart = start;
        _sceneParking = setup.ParkingName;
        _sceneApproachNm = setup.ApproachDistanceNm;
        _sceneWindFrom = wind.WindFromDeg;
        _sceneWindKt = wind.WindKt;
        _sceneWindSource = wind.Source;
        _sceneCruiseFt = setup.CruiseAltitudeFt;
        _sceneInUse = inUse;

        var scene = _globe.Scene;
        scene.Marker = _shell.Airports.MarkerOf(setup.Airport.Ident);
        scene.Reference = setup.Airport.Reference;
        scene.Runways = setup.Runways;
        scene.RunwayInUse = inUse;
        scene.StartRunway = start == StartKind.Parking ? null : runway?.Designator;
        scene.HasWind = wind.Source != Simulation.Performance.TakeoffWeatherSource.MetarPending;
        scene.WindFromDeg = wind.WindFromDeg;
        scene.WindKt = wind.WindKt;
        scene.WindSource = wind.Source switch
        {
            Simulation.Performance.TakeoffWeatherSource.Metar => "METAR",
            Simulation.Performance.TakeoffWeatherSource.Field => "Weather field",
            _ => setup.WeatherCustomised ? "Manual" : "Preset",
        };
        switch (start)
        {
            case StartKind.Parking when setup.Parking is { } stand:
                scene.Start = GlobeStartKind.Parking;
                scene.StartPoint = stand.Position;
                scene.StartHeading = stand.Heading;
                scene.StartLabel = stand.Name;
                break;
            case StartKind.Approach when runway is not null:
                scene.Start = GlobeStartKind.Approach;
                scene.StartPoint = runway.Threshold;
                scene.StartHeading = runway.Heading;
                scene.PathFrom = Along(runway.Threshold, runway.Heading, -setup.ApproachDistanceNm * 1852);
                scene.StartLabel = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"Final {setup.ApproachDistanceNm:0.#} NM");
                break;
            case StartKind.Cruise when runway is not null:
                scene.Start = GlobeStartKind.Cruise;
                scene.StartPoint = runway.Threshold;
                scene.StartHeading = runway.Heading;
                scene.StartLabel = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"Cruise FL{(setup.CruiseAltitudeFt ?? 35_000) / 100:000}");
                break;
            default:
                scene.Start = GlobeStartKind.Runway;
                if (runway is not null)
                {
                    // The line-up point: TakeoffPlanning.LineUpDistance from the runway end, on the centre line.
                    scene.StartPoint = Along(runway.Threshold, runway.Heading, Simulation.Performance.TakeoffPlanning.LineUpDistance);
                    scene.StartHeading = runway.Heading;
                    scene.StartLabel = "Line-up " + runway.Designator;
                }
                break;
        }
    }

    /// <summary>The point <paramref name="metres"/> along a true heading (rad) from <paramref name="from"/>, on its local plane.</summary>
    private static GeodeticPosition Along(GeodeticPosition from, double heading, double metres)
    {
        var frame = new LocalTangentFrame(from);
        var p = Wgs84.EcefToGeodetic(frame.LocalToEcef(new Vec3d(Math.Sin(heading) * metres, Math.Cos(heading) * metres, 0)));
        return p with { Height = from.Height };
    }

    /// <summary>
    /// The globe's input and 2D layer, under the panels (SetupScreen draws it first). A marker picked there is selected as a
    /// search result would be.
    /// </summary>
    public void DrawGlobe(Vector2 size, ReadOnlySpan<UiRect> blocked)
    {
        RefreshScene();
        int picked = _globe.Draw(size, blocked);
        if (picked >= 0)
        {
            var airport = _shell.Airports.MarkerInfo(picked);
            if (!string.Equals(airport.Ident, _shell.Setup.Airport.Ident, StringComparison.OrdinalIgnoreCase))
                SelectAirport(airport);
            else
                _globe.FlyToAirport(airport, _shell.Setup.Runways);
        }
    }

    public void Draw(UiRect area)
    {
        var rest = MenuChrome.PageHeader(_ui, area, "Location", _shell.Setup.Airport.Ident);
        if (GlobeAllowed)
        {
            FollowRunwayInUse();
            int mode = GlobeMode ? 0 : 1;
            var (toggle, below) = rest.CutTop(UiTheme.ControlHeight, 12);
            if (_ui.Segmented(UiContext.Id("location.view"), toggle, ViewNames, ref mode))
                GlobeMode = mode == 0;
            rest = below;
        }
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
                SelectAirport(a);
                _search.Clear();
                _results = [];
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
            return DrawFrequencies(r, DrawStands(new UiRect(r.X, y, r.W, 0)) + 8);

        string? inUse = RunwayInUse(out var wind);
        _ui.Caption(new UiRect(r.X, y, r.W, 18), setup.Start == StartKind.Runway ? "Departure runway" : "Runway");
        if (wind.Source != Simulation.Performance.TakeoffWeatherSource.MetarPending)
        {
            var source = wind.Source switch
            {
                Simulation.Performance.TakeoffWeatherSource.Metar => "METAR",
                Simulation.Performance.TakeoffWeatherSource.Field => "weather field",
                _ => setup.WeatherCustomised ? "manual weather" : "preset",
            };
            _ui.Caption(new UiRect(r.X, y, r.W, 18), wind.WindKt < 0.5
                ? text.Concat("Wind calm  ·  ", source)
                : text.Concat(text.Concat("Wind ", text.Number(wind.WindFromDeg, "000", "°"), text.Number(wind.WindKt, " 0", " kt")), "  ·  ", source), UiTheme.TextMuted, TextAlign.End);
        }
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
                _autoRunway = false;
                _shell.LocationChanged();
            }
            if (string.Equals(end.Designator, inUse, StringComparison.OrdinalIgnoreCase))
            {
                float titleW = _ui.Batch.Measure(text.Concat("RWY ", end.Designator), UiTheme.Strong, UiTheme.Heading);
                var badge = new UiRect(chip.X + 14 + titleW + 8, chip.Y + 13, 54, 16);
                _ui.Batch.FillRect(badge, UiTheme.Fade(UiTheme.Success, 0.2f), 4);
                _ui.Label(badge, "IN USE", UiTheme.Caption - 1.5f, UiTheme.Success, UiTheme.Strong, TextAlign.Center);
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
        return DrawFrequencies(r, y);

        UiContext ui() => _ui;
    }

    /// <summary>The airport's published frequencies, two columns (service and description, MHz).</summary>
    private float DrawFrequencies(UiRect r, float y)
    {
        var airport = _shell.Setup.Airport;
        if (!ReferenceEquals(airport, _frequencyAirport))
            LoadFrequencies(airport);
        if (_frequencies.Length == 0)
            return y;
        _ui.SectionHeader(new UiRect(r.X, y + 6, r.W, 26), "Frequencies", Icons.Radar);
        y += 42;
        float cw = (r.W - 12) / 2;
        for (int i = 0; i < _frequencies.Length; i++)
        {
            var (type, description, mhz) = _frequencies[i];
            var cell = new UiRect(r.X + (i % 2) * (cw + 12), y + (i / 2) * 24, cw, 22);
            _ui.Label(new UiRect(cell.X, cell.Y, 48, cell.H), type, UiTheme.Caption + 0.5f, UiTheme.AccentBright, UiTheme.Strong);
            _ui.LabelFit(new UiRect(cell.X + 50, cell.Y, cell.W - 50 - 64, cell.H), description, UiTheme.Caption + 0.5f, UiTheme.TextSecondary);
            _ui.Label(new UiRect(cell.Right - 62, cell.Y, 62, cell.H), mhz, UiTheme.Small, UiTheme.Text, UiTheme.Medium, TextAlign.End);
        }
        return y + (_frequencies.Length + 1) / 2 * 24 + 8;
    }

    /// <summary>Reads and orders the airport's frequencies once per selection (the menu draws them every frame).</summary>
    private void LoadFrequencies(AirportInfo airport)
    {
        _frequencyAirport = airport;
        var list = _shell.Airports.GetFrequencies(airport.Ident);
        _frequencies = [.. list
            .OrderBy(f => FrequencyOrder(f.Type)).ThenBy(f => f.Mhz)
            .Select(f => (f.Type.Length > 5 ? f.Type[..5] : f.Type, f.Description, f.Mhz.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture)))];
    }

    /// <summary>A crew's order: ATIS, delivery, ground, tower, approach and departure, the common frequencies, then the navaids.</summary>
    private static int FrequencyOrder(string type) => type switch
    {
        "ATIS" or "AWOS" or "ASOS" => 0,
        "CLD" or "DEL" or "CLNC" => 1,
        "GND" or "RMP" or "APRON" => 2,
        "TWR" => 3,
        "APP" or "DEP" or "A/D" or "RDR" => 4,
        "CTAF" or "UNIC" or "AFIS" or "INFO" or "MULTICOM" => 5,
        "ILS" or "LOC" or "VOR" or "NDB" or "DME" => 7,
        _ => 6,
    };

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
