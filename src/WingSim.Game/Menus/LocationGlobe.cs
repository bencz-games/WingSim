using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;
using WingSim.Engine.Globe;
using WingSim.Engine.UI.Core;
using WingSim.Engine.UI.Rendering;
using WingSim.World.Airports;

namespace WingSim.Game.Menus;

/// <summary>
/// The globe of the Location page, the flight setup's airport selector: the orbit camera (<see cref="GlobeCamera"/>), the
/// airport markers of the catalog (<see cref="GlobeMarkerLayout"/>, built on a worker the first time), the input — mouse
/// (drag to turn the globe under the pointer, wheel to zoom about it, right-drag to turn and tilt, click a marker to select
/// it), keyboard (W/A/S/D pan, Q/E turn, R/F tilt, PgUp/PgDn or +/− zoom, X selects the airport at the centre) and gamepad
/// (right stick pans, the triggers zoom, the right stick's click levels the view, X selects at the centre) — and the 2D
/// layer (<see cref="GlobeOverlay"/>: labels, the hovered airport's card, the selected airport's close-up). The game
/// renders the 3D globe from <see cref="View"/> before the menus are drawn (WingSimGame.Draw); this class draws the
/// overlay underneath the panels.
/// </summary>
internal sealed class LocationGlobe
{
    private static readonly int GlobeId = UiContext.Id("location.globe");

    private readonly ISimulatorShell _shell;
    private readonly UiContext _ui;
    private readonly GlobeCamera _camera = new();
    private readonly GlobeAirportScene _scene = new();
    private Task<GlobeMarkerLayout>? _layoutTask;
    private GlobeMarkerLayout? _layout;
    private GlobeOverlay? _overlay;
    private GlobeView _view;
    private bool _hasView, _placed;
    private int _hovered = -1;
    private Vector2 _pressAt, _lastPointer;
    private bool _pressing, _turning, _moved;

    // Steering with keys or the gamepad: the centre reticle picks until the mouse is used again.
    private bool _steered;
    private float _idle;

    public LocationGlobe(ISimulatorShell shell, UiContext ui)
    {
        _shell = shell;
        _ui = ui;
    }

    /// <summary>The camera (the game and the screenshots set views through it).</summary>
    public GlobeCamera Camera => _camera;

    /// <summary>The markers, once built (null before).</summary>
    public GlobeMarkerLayout? Layout => _layout;

    /// <summary>The selected airport's close-up content (the Location page fills it).</summary>
    public GlobeAirportScene Scene => _scene;

    /// <summary>The view of this frame (valid after <see cref="Advance"/>).</summary>
    public GlobeView View => _view;

    /// <summary>The marker under the pointer (or at the centre with keys and gamepad), or −1.</summary>
    public int Hovered => _hovered;

    /// <summary>Airport labels drawn in the last frame.</summary>
    public int LabelsDrawn => _overlay?.LabelsDrawn ?? 0;

    /// <summary>
    /// Once per frame before the globe is rendered: the camera's animation and smoothing, the view for the output size,
    /// the markers on screen. <paramref name="freeLeft"/> is where the free part of the screen begins (the panel's right
    /// edge, pixels): the camera looks through its centre.
    /// </summary>
    public void Advance(float dt, int width, int height, float freeLeft)
    {
        EnsureLayout();
        // The "keys" view needs the markers: it waits for them (the globe view meanwhile).
        if (_shell.Setup.Airport is { } airport && (!_placed || _pendingView is not null) && !(_pendingView == "keys" && _layout is null && _placed))
        {
            // First view: the whole globe turned towards the departure airport; screenshots ask for others.
            var p = airport.Reference;
            string? pending = _pendingView == "keys" && _layout is null ? null : _pendingView;
            switch (pending)
            {
                case "region":
                    _camera.LookAt(p.Latitude, p.Longitude, 2_400_000);
                    break;
                case "close":
                    _camera.LookAt(p.Latitude, p.Longitude, 160_000, 0, 20 * Math.PI / 180);
                    break;
                case "airport":
                    _camera.LookAt(p.Latitude, p.Longitude, AirportRange(_shell.Setup.Runways), 0, 30 * Math.PI / 180);
                    break;
                case "terrain":
                    // Low and steep, looking north across the airport: the relief around it.
                    _camera.LookAt(p.Latitude, p.Longitude, 30_000, 0, 60 * Math.PI / 180);
                    break;
                case "keys":
                {
                    // As steered with the keys or a gamepad: the reticle on the nearest other airport, its card shown.
                    int other = NearestOtherAirport(p);
                    var set = _layout!.Markers;
                    _camera.LookAt(set.LatitudeDeg[other] * Math.PI / 180, set.LongitudeDeg[other] * Math.PI / 180, 250_000);
                    _steered = true;
                    break;
                }
                default:
                    _camera.LookAt(p.Latitude, p.Longitude, 17_000_000);
                    break;
            }
            if (pending is not null || _pendingView != "keys")
                _pendingView = null;
            _placed = true;
        }
        _camera.Update(dt);
        // The camera pivots on the drawn ground (the relief near the selected airport).
        _camera.TargetHeight = Relief?.HeightAt(_camera.TargetLatitude * 180 / Math.PI, _camera.TargetLongitude * 180 / Math.PI) ?? 0;
        _scene.Relief = Relief;
        double centre = 0.5 * (Math.Clamp(freeLeft, 0, width * 0.7f) + width);
        _view = _camera.View(width, height, centre / width * 2 - 1);
        _hasView = true;
        _layout?.Update(_view, Relief, _scene.Marker);
    }

    /// <summary>The relief the globe is drawn with near the selected airport (set by the game with the world), or null.</summary>
    public GlobeRelief? Relief { get; set; }

    /// <summary>The highlights for the renderer.</summary>
    public GlobeDrawState DrawState(Vec3d sunDirectionEcef, float time) =>
        new(sunDirectionEcef, _scene.Marker, _hovered, _ui.Batch.Scale * MarkerScale(_camera.Range), time);

    /// <summary>Smaller markers over the whole globe, where hundreds of airports crowd the coasts: ×0.7 beyond 6 000 km, full size below 1 500 km.</summary>
    private static float MarkerScale(double range) =>
        (float)(0.7 + 0.3 * Math.Clamp((Math.Log(6_000_000) - Math.Log(range)) / (Math.Log(6_000_000) - Math.Log(1_500_000)), 0, 1));

    private void EnsureLayout()
    {
        if (_layout is not null)
            return;
        if (_layoutTask is null)
        {
            var catalog = _shell.Airports;
            _layoutTask = Task.Run(() => new GlobeMarkerLayout(catalog.Markers));
            return;
        }
        if (_layoutTask.IsCompletedSuccessfully)
        {
            _layout = _layoutTask.Result;
            _overlay = new GlobeOverlay(_layout);
        }
    }

    /// <summary>Flies to an airport's close-up (its runways fill the view, tilted a little).</summary>
    public void FlyToAirport(AirportInfo airport, IReadOnlyList<RunwayEndInfo> runways)
    {
        ArgumentNullException.ThrowIfNull(airport);
        ArgumentNullException.ThrowIfNull(runways);
        _camera.FlyTo(airport.Reference.Latitude, airport.Reference.Longitude, AirportRange(runways), _camera.Heading, 30 * Math.PI / 180);
        _placed = true;
    }

    /// <summary>The range at which an airport's runways fill the free part of the screen.</summary>
    private double AirportRange(IReadOnlyList<RunwayEndInfo> runways)
    {
        double extent = 1500;
        for (int i = 0; i < runways.Count; i++)
            extent = Math.Max(extent, runways[i].Length);
        return extent * 1.15 / Math.Tan(0.5 * _camera.FieldOfView);
    }

    /// <summary>The large or regional airport nearest <paramref name="p"/> other than the departure airport (screenshots).</summary>
    private int NearestOtherAirport(GeodeticPosition p)
    {
        var set = _layout!.Markers;
        int best = -1;
        double bestDistance = double.MaxValue;
        for (int m = 0; m < set.Count; m++)
        {
            if (m == _scene.Marker || set.Classes[m] > AirportMarkerClass.Medium)
                continue;
            double d = World.Airports.Database.AirportDatabase.Distance(p.LatitudeDegrees, p.LongitudeDegrees, set.LatitudeDeg[m], set.LongitudeDeg[m]);
            if (d > 1000 && d < bestDistance)
            {
                bestDistance = d;
                best = m;
            }
        }
        return Math.Max(best, 0);
    }

    /// <summary>The next frame shows a view of the departure airport: "globe", "region", "close", "airport", "terrain" or "keys" (screenshots).</summary>
    public void ShowView(string view) => _pendingView = view;

    private string? _pendingView;

    /// <summary>Flies to a regional view of a point (the search's preview of a result).</summary>
    public void FlyToRegion(GeodeticPosition position, double range)
    {
        _camera.FlyTo(position.Latitude, position.Longitude, range, 0, 0);
        _placed = true;
    }

    /// <summary>
    /// Input and the 2D layer, drawn under the menu's panels. Returns the marker the user selected this frame (a click on
    /// it, or X at the centre), or −1.
    /// </summary>
    public int Draw(Vector2 size, ReadOnlySpan<UiRect> blocked)
    {
        if (!_hasView)
            return -1;
        var b = _ui.Batch;
        float scale = b.Scale;
        int selected = -1;
        var it = _ui.Interact(GlobeId, new UiRect(0, 0, size.X, size.Y), focusable: false);
        var pointer = _ui.Mouse * scale; // pixels
        float dt = _ui.Dt;
        _idle += dt;

        // Mouse: grab and turn, right-drag to turn and tilt, wheel to zoom about the pointer.
        if (it.Hovered && _ui.MousePressedLeft)
        {
            _camera.Hold();
            _pressing = true;
            _moved = false;
            _pressAt = pointer;
            _lastPointer = pointer;
        }
        if (_pressing)
        {
            if (it.Held)
            {
                if (Vector2.Distance(pointer, _pressAt) > 4 * scale)
                    _moved = true;
                if (_moved && pointer != _lastPointer)
                {
                    _camera.Drag(_view, _lastPointer, pointer, Math.Max(dt, 1e-3));
                    _idle = 0;
                }
                _lastPointer = pointer;
            }
            else
            {
                _pressing = false;
                if (!_moved && _layout?.Pick(pointer, 14 * scale) is int m && m >= 0)
                    selected = m;
                else if (_moved)
                    _camera.Release(_idle);
            }
        }
        if (it.Hovered && _ui.MousePressedRight)
        {
            _turning = true;
            _lastPointer = pointer;
        }
        if (_turning)
        {
            if (_ui.MouseDownRight)
            {
                var d = pointer - _lastPointer;
                _camera.Orbit(d.X * 0.006 / scale, -d.Y * 0.005 / scale);
                _lastPointer = pointer;
            }
            else
            {
                _turning = false;
            }
        }
        if (it.Hovered && _ui.Wheel != 0)
            _camera.ZoomAt(_view, pointer, Math.Pow(0.8, _ui.Wheel));

        // Keys and gamepad: continuous rates; the centre reticle stands in for the pointer.
        bool keys = !_ui.TextFocused;
        var pad = _ui.Pad;
        double fast = keys && (_ui.KeyDown(Keys.LeftShift) || _ui.KeyDown(Keys.RightShift)) ? 3 : 1;
        double panX = 0, panY = 0, turn = 0, tilt = 0, zoom = 0;
        if (keys)
        {
            panX += (_ui.KeyDown(Keys.D) ? 1 : 0) - (_ui.KeyDown(Keys.A) ? 1 : 0);
            panY += (_ui.KeyDown(Keys.W) ? 1 : 0) - (_ui.KeyDown(Keys.S) ? 1 : 0);
            turn += (_ui.KeyDown(Keys.E) ? 1 : 0) - (_ui.KeyDown(Keys.Q) ? 1 : 0);
            tilt += (_ui.KeyDown(Keys.R) ? 1 : 0) - (_ui.KeyDown(Keys.F) ? 1 : 0);
            zoom += (_ui.KeyDown(Keys.PageDown) || _ui.KeyDown(Keys.OemMinus) || _ui.KeyDown(Keys.Subtract) ? 1 : 0)
                    - (_ui.KeyDown(Keys.PageUp) || _ui.KeyDown(Keys.OemPlus) || _ui.KeyDown(Keys.Add) ? 1 : 0);
        }
        var stick = pad.ThumbSticks.Right;
        panX += Deadzone(stick.X);
        panY += Deadzone(stick.Y);
        zoom += pad.Triggers.Left - pad.Triggers.Right;
        bool padUsed = Math.Abs(stick.X) > 0.15f || Math.Abs(stick.Y) > 0.15f || pad.Triggers.Left > 0.05f || pad.Triggers.Right > 0.05f;
        if (_ui.PadPressed(Buttons.RightStick))
            _camera.Orbit(-_camera.Heading, -_camera.Tilt);
        _camera.Move(panX * fast, panY * fast, turn * 1.2, tilt * 0.8, zoom * 1.6 * fast, dt);
        if (padUsed || (keys && (panX != 0 || panY != 0 || zoom != 0 || turn != 0 || tilt != 0)))
            _steered = true;
        else if (_ui.MousePressedLeft || (it.Hovered && _ui.Wheel != 0))
            _steered = false;
        bool centred = _steered;

        // Hover: under the pointer, or at the centre reticle when steering with keys or the gamepad.
        var centre = _view.Centre;
        _hovered = -1;
        if (_layout is not null)
        {
            if (it.Hovered && !centred)
                _hovered = _layout.Pick(pointer, 14 * scale);
            else if (centred)
                _hovered = _layout.Pick(centre, 40 * scale);
        }
        if ((keys && _ui.KeyPressed(Keys.X)) || _ui.PadPressed(Buttons.X))
        {
            int m = _layout?.Pick(centre, 40 * scale) ?? -1;
            if (m >= 0)
                selected = m;
        }

        // The 2D layer: the close-up of the selected airport, the labels, the reticle, the hovered airport's card.
        if (_overlay is not null)
        {
            float closeUp = (float)Math.Clamp((GlobeOverlay.CloseUpRange - _camera.Range) / (GlobeOverlay.CloseUpRange / 3), 0, 1);
            if (_scene.Marker >= 0)
                GlobeOverlay.DrawAirport(b, _ui.Text, _view, _scene, closeUp);
            _overlay.DrawLabels(b, _ui.Text, _view, _scene.Marker, _hovered, blocked, closeUp > 0.5f && _scene.Marker >= 0);
            if (centred)
            {
                var c = centre / scale;
                b.StrokeRect(new UiRect(c.X - 10, c.Y - 10, 20, 20), UiTheme.Fade(UiTheme.Text, 0.7f), 10, 1.5f);
                b.Circle(c, 1.5f, UiTheme.Text);
            }
            if (_hovered >= 0 && _hovered != _scene.Marker)
                _overlay.DrawHover(b, _ui.Text, _hovered, centred ? centre / scale : _ui.Mouse);
        }
        else
        {
            b.Text("Loading the airports…", new Vector2(_view.Centre.X / scale - 60, size.Y - 90), UiTheme.Regular, UiTheme.Small, UiTheme.TextSecondary);
        }
        return selected;
    }

    private static double Deadzone(float v) => Math.Abs(v) < 0.15f ? 0 : (v - Math.Sign(v) * 0.15f) / 0.85f;
}
