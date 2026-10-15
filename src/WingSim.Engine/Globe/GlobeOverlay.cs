using Microsoft.Xna.Framework;
using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;
using WingSim.Engine.UI.Core;
using WingSim.Engine.UI.Rendering;
using WingSim.World.Airports;

namespace WingSim.Engine.Globe;

/// <summary>Where the flight starts, for the globe's airport close-up.</summary>
public enum GlobeStartKind
{
    /// <summary>Lined up on a runway.</summary>
    Runway,

    /// <summary>At a stand.</summary>
    Parking,

    /// <summary>On final approach to a runway.</summary>
    Approach,

    /// <summary>In cruise above the airport.</summary>
    Cruise,
}

/// <summary>
/// What the globe's close-up of the selected airport shows: its runways (the catalog's), the runway in use for the wind,
/// the wind itself, and the chosen start. Filled by the menu whenever the selection or the start changes; reused.
/// </summary>
public sealed class GlobeAirportScene
{
    /// <summary>The airport's marker, or −1.</summary>
    public int Marker { get; set; } = -1;

    /// <summary>The aerodrome reference point.</summary>
    public GeodeticPosition Reference { get; set; }

    /// <summary>Every runway direction.</summary>
    public IReadOnlyList<RunwayEndInfo> Runways { get; set; } = [];

    /// <summary>The runway end the flight starts on (or flies its approach to), or null.</summary>
    public string? StartRunway { get; set; }

    /// <summary>The departure end in use for the wind, or null.</summary>
    public string? RunwayInUse { get; set; }

    /// <summary>The kind of start.</summary>
    public GlobeStartKind Start { get; set; }

    /// <summary>The start point: the line-up point, the stand, or the threshold of an approach or cruise start.</summary>
    public GeodeticPosition StartPoint { get; set; }

    /// <summary>Heading at the start point, rad true.</summary>
    public double StartHeading { get; set; }

    /// <summary>Approach starts: where the final begins (the path runs from here to the threshold).</summary>
    public GeodeticPosition PathFrom { get; set; }

    /// <summary>A label for the start ("Line-up RWY 10L", "Gate 12", "Final 10 NM", "Cruise FL350").</summary>
    public string StartLabel { get; set; } = "";

    /// <summary>A wind is known (manual weather, or the airport's METAR).</summary>
    public bool HasWind { get; set; }

    /// <summary>Surface wind direction, degrees true (from).</summary>
    public double WindFromDeg { get; set; }

    /// <summary>Surface wind speed, kt.</summary>
    public double WindKt { get; set; }

    /// <summary>The relief the globe is drawn with (null: the ellipsoid): the close-up lies on the same surface.</summary>
    public GlobeRelief? Relief { get; set; }

    /// <summary>Where the wind comes from ("METAR", "Manual").</summary>
    public string WindSource { get; set; } = "";
}

/// <summary>
/// The 2D layer of the globe, drawn with the menu's <see cref="UiBatch"/> through the same <see cref="GlobeView"/> as the
/// 3D globe: the airport labels, decluttered (the markers shown, by class and label priority, placed greedily on a grid of
/// 8-pixel cells so no two overlap, at most <see cref="MaxLabels"/>); the hovered airport's card; and the close-up of the
/// selected airport — its runways to scale with their threshold numbers, the runway in use from the wind, the wind arrow,
/// and the start point. Fixed buffers; no allocation per frame.
/// </summary>
public sealed class GlobeOverlay
{
    private const int Cell = 8;
    private const int GridColumns = 512, GridRows = 288; // 4096 × 2304 pixels
    private readonly GlobeMarkerLayout _layout;
    // Label order as packed keys (class, inverted priority, index into the visible list), sorted as plain longs: a sort with
    // a comparison delegate allocated 140 kB a frame in .NET 10.
    private readonly long[] _order = new long[GlobeMarkerLayout.MaxVisible];
    private readonly ulong[] _occupied = new ulong[GridColumns * GridRows / 64];

    /// <param name="layout">The markers and their screen positions (updated by the caller for the frame's view).</param>
    public GlobeOverlay(GlobeMarkerLayout layout)
    {
        _layout = layout ?? throw new ArgumentNullException(nameof(layout));
    }

    /// <summary>Most labels drawn at once.</summary>
    public int MaxLabels { get; set; } = 140;

    /// <summary>Label candidates considered at most (whole classes, larger first).</summary>
    public const int MaxCandidates = 4096;

    /// <summary>Labels drawn in the last frame.</summary>
    public int LabelsDrawn { get; private set; }

    /// <summary>Range (m) below which the selected airport's close-up shows; it fades in over the last third.</summary>
    public const double CloseUpRange = 90_000;

    /// <summary>
    /// Draws the airport labels: the selected one always (unless <paramref name="closeUp"/>: its runways show it), the
    /// others by priority where they fit, never over <paramref name="blocked"/> (the menu's panels and bars, design units).
    /// </summary>
    public void DrawLabels(UiBatch b, UiText text, in GlobeView view, int selected, int hovered, ReadOnlySpan<UiRect> blocked, bool closeUp)
    {
        ArgumentNullException.ThrowIfNull(b);
        ArgumentNullException.ThrowIfNull(text);
        Array.Clear(_occupied);
        float scale = b.Scale;
        foreach (var r in blocked)
            Occupy(r, scale);
        if (closeUp)
            selected = int.MinValue;
        var screen = _layout.Screen;
        var alpha = _layout.Alpha;
        var visible = _layout.Visible;
        var markers = _layout.Markers;
        var classes = markers.Classes;
        var rank = markers.Rank;
        // Candidates: the classes in order of size until MaxCandidates are in hand (a crowded screen never reaches the
        // smaller classes' labels anyway), and the selected marker whatever its class.
        Span<int> perClass = stackalloc int[AirportMarkerSet.ClassCount];
        for (int k = 0; k < visible.Length; k++)
        {
            if (alpha[k] > 0.4f)
                perClass[(int)classes[visible[k]]]++;
        }
        int lastClass = 0;
        for (int c = 0, total = 0; c < AirportMarkerSet.ClassCount; c++)
        {
            total += perClass[c];
            lastClass = c;
            if (total >= MaxCandidates)
                break;
        }
        int n = 0;
        for (int k = 0; k < visible.Length; k++)
        {
            int m = visible[k];
            if (alpha[k] > 0.4f && ((int)classes[m] <= lastClass || m == selected))
            {
                // Larger classes first, then the label priority (descending), then the list order.
                long priority = 0xFFFF - Math.Clamp((long)(rank[m] * 0.5f), 0, 0xFFFF);
                _order[n++] = ((long)classes[m] << 40) | (priority << 20) | (uint)k;
            }
        }
        _order.AsSpan(0, n).Sort();

        // The selected airport first, so nothing covers it.
        int drawn = 0;
        for (int i = 0; i < n; i++)
        {
            int k = (int)(_order[i] & 0xFFFFF);
            if (visible[k] == selected)
                Label(b, text, k, screen[k] / scale, 1f, true);
        }
        for (int i = 0; i < n && drawn < MaxLabels; i++)
        {
            int k = (int)(_order[i] & 0xFFFFF);
            int m = visible[k];
            if (m == selected)
                continue;
            var p = screen[k] / scale;
            // The cheap test first (the pill's start: every label is at least ~3 characters wide), then the measured one.
            if (m != hovered && !Free(new UiRect(p.X + 7, p.Y - 8, 26, 16), scale))
                continue;
            float w = b.Measure(markers.Code(m), UiTheme.Medium, UiTheme.Caption) + 10;
            var rect = new UiRect(p.X + 7, p.Y - 8, w, 16);
            if (!Free(rect, scale) && m != hovered)
                continue;
            Occupy(rect, scale);
            Label(b, text, k, p, Math.Min(1, alpha[k] * 1.5f), false);
            drawn++;
        }
        LabelsDrawn = drawn;
    }

    private void Label(UiBatch b, UiText text, int k, Vector2 p, float opacity, bool selected)
    {
        var markers = _layout.Markers;
        int m = _layout.Visible[k];
        string code = markers.Code(m);
        if (selected)
        {
            string name = markers.Name(m);
            float w = Math.Max(b.Measure(code, UiTheme.Strong, UiTheme.Small + 1), b.Measure(name, UiTheme.Regular, UiTheme.Caption)) + 16;
            var rect = new UiRect(p.X + 12, p.Y - 18, Math.Min(w, 320), 36);
            Occupy(rect, b.Scale);
            b.FillRect(rect, new Color(6, 12, 22, 215), 7);
            b.StrokeRect(rect, UiTheme.Fade(UiTheme.AccentBright, 0.7f), 7, 1);
            b.Text(code, new Vector2(rect.X + 8, rect.Y + 15), UiTheme.Strong, UiTheme.Small + 1, UiTheme.Text);
            b.PushClip(rect.Inset(6, 0, 6, 0));
            b.Text(name, new Vector2(rect.X + 8, rect.Y + 30), UiTheme.Regular, UiTheme.Caption, UiTheme.TextSecondary);
            b.PopClip();
            return;
        }
        float tw = b.Measure(code, UiTheme.Medium, UiTheme.Caption);
        var pill = new UiRect(p.X + 7, p.Y - 8, tw + 10, 16);
        b.FillRect(pill, new Color((byte)6, (byte)12, (byte)22, (byte)(170 * opacity)), 5);
        b.Text(code, new Vector2(pill.X + 5, pill.Y + 12), UiTheme.Medium, UiTheme.Caption, UiTheme.Fade(UiTheme.Text, opacity));
    }

    /// <summary>The hovered airport's card at <paramref name="at"/> (the pointer, design units): code, name and class.</summary>
    public void DrawHover(UiBatch b, UiText text, int marker, Vector2 at)
    {
        ArgumentNullException.ThrowIfNull(b);
        ArgumentNullException.ThrowIfNull(text);
        if (marker < 0)
            return;
        var markers = _layout.Markers;
        string name = markers.Name(marker);
        var kind = ClassName(markers.Classes[marker]);
        float w = Math.Max(b.Measure(name, UiTheme.Medium, UiTheme.Small), b.Measure(kind, UiTheme.Regular, UiTheme.Caption) + 60) + 20;
        w = Math.Min(w, 340);
        var size = b.Size;
        float x = Math.Min(at.X + 16, size.X - w - 8), y = Math.Max(at.Y - 52, 8);
        var r = new UiRect(x, y, w, 44);
        b.Shadow(r.Offset(0, 3), UiTheme.Shadow, 8, 10);
        b.FillRect(r, new Color(8, 14, 26, 235), 8);
        b.StrokeRect(r, UiTheme.PanelBorder, 8, 1);
        b.PushClip(r.Inset(8, 0, 8, 0));
        b.Text(name, new Vector2(r.X + 10, r.Y + 18), UiTheme.Medium, UiTheme.Small, UiTheme.Text);
        b.PopClip();
        float cw = b.Text(markers.Code(marker), new Vector2(r.X + 10, r.Y + 35), UiTheme.Strong, UiTheme.Caption, UiTheme.AccentBright);
        b.Text(text.Concat("  ·  ", kind), new Vector2(r.X + 10 + cw, r.Y + 35), UiTheme.Regular, UiTheme.Caption, UiTheme.TextSecondary);
    }

    /// <summary>The name of a marker class for the menus.</summary>
    public static string ClassName(AirportMarkerClass c) => c switch
    {
        AirportMarkerClass.Large => "Large airport",
        AirportMarkerClass.Medium => "Regional airport",
        AirportMarkerClass.Small => "Airfield",
        AirportMarkerClass.Unpaved => "Grass / gravel strip",
        AirportMarkerClass.Seaplane => "Seaplane base",
        _ => "Heliport",
    };

    // ---- The selected airport's close-up -------------------------------------------------------------------------------

    /// <summary>
    /// Draws the selected airport's runways to scale with their numbers, the runway in use, the wind and the start, with
    /// <paramref name="opacity"/> (the caller fades it in below <see cref="CloseUpRange"/>).
    /// </summary>
    public static void DrawAirport(UiBatch b, UiText text, in GlobeView view, GlobeAirportScene scene, float opacity)
    {
        ArgumentNullException.ThrowIfNull(b);
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(scene);
        if (opacity <= 0.01f || scene.Runways.Count == 0 && scene.Start != GlobeStartKind.Parking)
            return;
        float s = b.Scale;
        var runways = scene.Runways;
        // Pavement first, then the markings and labels on top.
        for (int pass = 0; pass < 2; pass++)
        {
            for (int i = 0; i < runways.Count; i++)
            {
                var end = runways[i];
                if (!Primary(runways, end))
                    continue;
                bool start = string.Equals(end.Designator, scene.StartRunway, StringComparison.OrdinalIgnoreCase)
                             || string.Equals(end.ReciprocalDesignator, scene.StartRunway, StringComparison.OrdinalIgnoreCase);
                bool inUse = string.Equals(end.Designator, scene.RunwayInUse, StringComparison.OrdinalIgnoreCase)
                             || string.Equals(end.ReciprocalDesignator, scene.RunwayInUse, StringComparison.OrdinalIgnoreCase);
                if (!Corners(view, scene.Relief, end, out var a, out var bb, out var c, out var d, s))
                    continue;
                if (pass == 0)
                {
                    var fill = start ? new Color(44, 64, 96) : new Color(46, 50, 58);
                    b.Quad(a, bb, c, d, UiTheme.Fade(fill, 0.92f * opacity));
                    var edge = start ? UiTheme.AccentBright : inUse ? UiTheme.Success : new Color(210, 218, 230);
                    float width = start || inUse ? 1.8f : 1.1f;
                    var ec = UiTheme.Fade(edge, 0.9f * opacity);
                    b.Line(a, bb, width, ec);
                    b.Line(bb, c, width, ec);
                    b.Line(c, d, width, ec);
                    b.Line(d, a, width, ec);
                    // Centre line, dashed every 60 m.
                    var m0 = (a + d) * 0.5f;
                    var m1 = (bb + c) * 0.5f;
                    float len = Vector2.Distance(m0, m1);
                    int dashes = (int)Math.Clamp(end.Length / 60, 2, 120);
                    if (len > 30)
                    {
                        for (int k = 1; k < dashes - 1; k += 2)
                            b.Line(Vector2.Lerp(m0, m1, k / (float)dashes), Vector2.Lerp(m0, m1, (k + 0.6f) / dashes), 1, UiTheme.Fade(Color.White, 0.45f * opacity));
                    }
                }
            }
            if (pass == 1)
            {
                for (int i = 0; i < runways.Count; i++)
                    Designator(b, text, view, scene, runways[i], opacity);
            }
        }
        DrawStart(b, text, view, scene, opacity);
        if (scene.HasWind)
            DrawWind(b, text, view, scene, opacity);
    }

    /// <summary>One rectangle per physical runway: the end whose designator sorts first, or the only one listed.</summary>
    private static bool Primary(IReadOnlyList<RunwayEndInfo> runways, RunwayEndInfo end)
    {
        if (string.CompareOrdinal(end.Designator, end.ReciprocalDesignator) < 0)
            return true;
        for (int i = 0; i < runways.Count; i++)
        {
            if (string.Equals(runways[i].Designator, end.ReciprocalDesignator, StringComparison.OrdinalIgnoreCase))
                return false;
        }
        return true;
    }

    /// <summary>The four screen corners of a runway (design units), from its threshold along its heading.</summary>
    private static bool Corners(in GlobeView view, GlobeRelief? relief, RunwayEndInfo end, out Vector2 a, out Vector2 b, out Vector2 c, out Vector2 d, float scale)
    {
        double half = 0.5 * Math.Max(end.Width, 18);
        bool ok = Project(view, relief, end.Threshold, end.Heading, 0, -half, scale, out a)
                  & Project(view, relief, end.Threshold, end.Heading, end.Length, -half, scale, out b)
                  & Project(view, relief, end.Threshold, end.Heading, end.Length, half, scale, out c)
                  & Project(view, relief, end.Threshold, end.Heading, 0, half, scale, out d);
        return ok;
    }

    /// <summary>
    /// Projects the ground point <paramref name="along"/> m along <paramref name="heading"/> (rad true) and
    /// <paramref name="right"/> m to its right from <paramref name="origin"/>, on the drawn surface (the ellipsoid raised
    /// by <paramref name="relief"/>).
    /// </summary>
    private static bool Project(in GlobeView view, GlobeRelief? relief, GeodeticPosition origin, double heading, double along, double right, float scale, out Vector2 screen)
    {
        var ecef = OnSurface(Offset(origin, heading, along, right), relief);
        bool ok = view.Project(ecef, out var px, out _) && GlobeMarkerLayout.FacesCamera(ecef, view);
        screen = px / scale;
        return ok;
    }

    private static Vec3d Offset(GeodeticPosition origin, double heading, double along, double right)
    {
        double sinLat = Math.Sin(origin.Latitude), cosLat = Math.Cos(origin.Latitude);
        double sinLon = Math.Sin(origin.Longitude), cosLon = Math.Cos(origin.Longitude);
        var east = new Vec3d(-sinLon, cosLon, 0);
        var north = new Vec3d(-sinLat * cosLon, -sinLat * sinLon, cosLat);
        double e = along * Math.Sin(heading) + right * Math.Cos(heading);
        double n = along * Math.Cos(heading) - right * Math.Sin(heading);
        var p = Wgs84.GeodeticToEcef(origin with { Height = 0 }) + east * e + north * n;
        return p;
    }

    /// <summary>A point near the ellipsoid moved onto the drawn surface (raised by the relief where there is some).</summary>
    private static Vec3d OnSurface(Vec3d ecef, GlobeRelief? relief)
    {
        var g = Wgs84.EcefToGeodetic(ecef);
        double h = relief?.HeightAt(g.LatitudeDegrees, g.LongitudeDegrees) ?? 0;
        return Wgs84.GeodeticToEcef(g with { Height = h });
    }

    private static void Designator(UiBatch b, UiText text, in GlobeView view, GlobeAirportScene scene, RunwayEndInfo end, float opacity)
    {
        float s = b.Scale;
        // The number stands beyond the runway's end, as on an aerodrome chart, clear of the start point on the runway.
        if (!Project(view, scene.Relief, end.Threshold, end.Heading, 0, 0, s, out var threshold)
            || !Project(view, scene.Relief, end.Threshold, end.Heading, 0.25 * end.Length, 0, s, out var q))
            return;
        var along = q - threshold;
        // Numbers only once the runway is long enough on screen to carry them (a quarter of it over 15 → 25 design units).
        opacity *= Math.Clamp((along.Length() - 15) / 10, 0, 1);
        if (opacity <= 0.01f)
            return;
        along = Vector2.Normalize(along);
        bool start = string.Equals(end.Designator, scene.StartRunway, StringComparison.OrdinalIgnoreCase);
        bool inUse = string.Equals(end.Designator, scene.RunwayInUse, StringComparison.OrdinalIgnoreCase);
        if (inUse)
        {
            // The runway in use: the take-off direction, an arrow from the threshold down the runway.
            Arrow(b, threshold + along * 10, q, 2, UiTheme.Fade(UiTheme.Success, opacity));
        }
        float half = 14 + (Math.Abs(along.X) * 0.5f * (b.Measure(end.Designator, UiTheme.Strong, UiTheme.Small) + (inUse ? 52 : 10))) + Math.Abs(along.Y) * 9;
        var p = threshold - along * half;
        // The number, and "in use" beside it in the same pill.
        float w = b.Measure(end.Designator, UiTheme.Strong, UiTheme.Small) + 10;
        float extra = inUse ? b.Measure("IN USE", UiTheme.Strong, UiTheme.Caption - 1.5f, UiTheme.CaptionTracking) + 8 : 0;
        var r = new UiRect(p.X - (w + extra) * 0.5f, p.Y - 9, w + extra, 18);
        var fill = start ? UiTheme.AccentDeep : inUse ? new Color(20, 120, 80) : new Color(10, 16, 26);
        b.FillRect(r, UiTheme.Fade(fill, 0.9f * opacity), 5);
        if (start && inUse)
            b.StrokeRect(r, UiTheme.Fade(UiTheme.Success, opacity), 5, 1.5f);
        b.Text(end.Designator, new UiRect(r.X, r.Y, w, r.H), UiTheme.Strong, UiTheme.Small, UiTheme.Fade(UiTheme.Text, opacity), TextAlign.Center);
        if (inUse)
            b.Text("IN USE", new UiRect(r.X + w, r.Y, extra - 4, r.H), UiTheme.Strong, UiTheme.Caption - 1.5f,
                UiTheme.Fade(start ? new Color(150, 240, 200) : UiTheme.Text, opacity), TextAlign.Start, UiTheme.CaptionTracking);
        _ = text;
    }

    private static void DrawStart(UiBatch b, UiText text, in GlobeView view, GlobeAirportScene scene, float opacity)
    {
        float s = b.Scale;
        var accent = UiTheme.Fade(UiTheme.AccentBright, opacity);
        if (!Project(view, scene.Relief, scene.StartPoint, scene.StartHeading, 0, 0, s, out var p))
            return;
        if (scene.Start == GlobeStartKind.Approach)
        {
            // The final approach path over the ground, dashed, from its start to the threshold.
            const int segments = 40;
            var from = Wgs84.GeodeticToEcef(scene.PathFrom with { Height = 0 });
            var to = Wgs84.GeodeticToEcef(scene.StartPoint with { Height = 0 });
            var previous = Vector2.Zero;
            bool havePrevious = false;
            for (int k = 0; k <= segments; k++)
            {
                var point = OnSurface(Vec3d.Lerp(from, to, k / (double)segments), scene.Relief);
                bool ok = view.Project(point, out var px, out _);
                var sp = px / s;
                if (ok && havePrevious && k % 2 == 1)
                    b.Line(previous, sp, 2, accent);
                previous = sp;
                havePrevious = ok;
            }
            if (view.Project(OnSurface(from, scene.Relief), out var startPx, out _))
            {
                var sp = startPx / s;
                b.Circle(sp, 6, accent);
                b.Circle(sp, 3, new Color(8, 14, 26));
                StartLabel(b, scene.StartLabel, sp, opacity);
            }
            return;
        }
        // Heading tick.
        var away = new Vector2(0, 1);
        if (scene.Start != GlobeStartKind.Cruise && Project(view, scene.Relief, scene.StartPoint, scene.StartHeading, 120, 0, s, out var ahead))
        {
            Arrow(b, p, ahead, 2.5f, accent);
            if ((ahead - p).LengthSquared() > 1)
            {
                // The label goes to the side of the runway (the lower side on screen), clear of the runway number beyond the
                // end and of the runway ahead.
                var d = Vector2.Normalize(ahead - p);
                away = new Vector2(-d.Y, d.X);
                if (away.Y < 0)
                    away = -away;
            }
        }
        b.Circle(p, 7, UiTheme.Fade(new Color(8, 14, 26), 0.9f * opacity));
        b.Circle(p, 5, accent);
        if (scene.Start == GlobeStartKind.Cruise)
            b.Circle(p, 12, UiTheme.Fade(UiTheme.AccentBright, 0.25f * opacity));
        StartLabel(b, scene.StartLabel, p, opacity, away);
        _ = text;
    }

    private static void StartLabel(UiBatch b, string label, Vector2 p, float opacity, Vector2 away = default)
    {
        if (label.Length == 0)
            return;
        float w = b.Measure(label, UiTheme.Medium, UiTheme.Caption) + 12;
        if (away == default)
            away = new Vector2(0, 1);
        // Centred on a point 22 px out along the given direction, the box's edge facing the start point.
        var c = p + away * (22 + Math.Abs(away.X) * w * 0.5f);
        var r = new UiRect(c.X - w * 0.5f, c.Y - 8.5f, w, 17);
        b.FillRect(r, UiTheme.Fade(UiTheme.AccentDeep, 0.92f * opacity), 5);
        b.Text(label, r, UiTheme.Medium, UiTheme.Caption, UiTheme.Fade(UiTheme.TextOnAccent, opacity), TextAlign.Center);
    }

    private static void DrawWind(UiBatch b, UiText text, in GlobeView view, GlobeAirportScene scene, float opacity)
    {
        float s = b.Scale;
        // The arrow's direction on screen: the wind blows towards FromDeg + 180°.
        double towards = (scene.WindFromDeg + 180) * Math.PI / 180;
        if (!Project(view, scene.Relief, scene.Reference, towards, 0, 0, s, out var centre) || !Project(view, scene.Relief, scene.Reference, towards, 1000, 0, s, out var downwind))
            return;
        var dir = downwind - centre;
        if (dir.LengthSquared() < 1e-6f)
            return;
        dir = Vector2.Normalize(dir);
        // A compass card beside the airport, clear of the runways: above the reference point on screen.
        var anchor = centre + new Vector2(0, -150);
        var size = b.Size;
        anchor = new Vector2(Math.Clamp(anchor.X, 60, size.X - 60), Math.Clamp(anchor.Y, 90, size.Y - 90));
        var card = new UiRect(anchor.X - 44, anchor.Y - 44, 88, 106);
        b.FillRect(card, UiTheme.Fade(new Color(8, 14, 26), 0.82f * opacity), 10);
        b.StrokeRect(card, UiTheme.Fade(UiTheme.PanelBorder, opacity), 10, 1);
        var c = new Vector2(anchor.X, anchor.Y - 2);
        b.StrokeRect(new UiRect(c.X - 30, c.Y - 30, 60, 60), UiTheme.Fade(UiTheme.TextMuted, 0.5f * opacity), 30, 1);
        bool calm = scene.WindKt < 0.5;
        if (!calm)
        {
            float length = 26;
            var tail = c - dir * length;
            var head = c + dir * length;
            Arrow(b, tail, head, 3, UiTheme.Fade(UiTheme.Warning, opacity));
        }
        else
        {
            b.Circle(c, 4, UiTheme.Fade(UiTheme.Warning, opacity));
        }
        var label = calm ? (ReadOnlySpan<char>)"Calm" : text.Concat(text.Number(Math.Round(scene.WindFromDeg / 10) * 10 % 360, "000", "°"), text.Number(scene.WindKt, " 0", " kt"));
        b.Text(label, new UiRect(card.X, card.Y + 74, card.W, 14), UiTheme.Strong, UiTheme.Caption, UiTheme.Fade(UiTheme.Text, opacity), TextAlign.Center);
        b.Text(scene.WindSource, new UiRect(card.X, card.Y + 89, card.W, 12), UiTheme.Regular, UiTheme.Caption - 1.5f, UiTheme.Fade(UiTheme.TextMuted, opacity), TextAlign.Center);
    }

    private static void Arrow(UiBatch b, Vector2 from, Vector2 to, float width, Color color)
    {
        var d = to - from;
        float len = d.Length();
        if (len < 1e-3f)
            return;
        d /= len;
        var side = new Vector2(-d.Y, d.X);
        float head = Math.Min(9, len * 0.45f);
        b.Line(from, to - d * (head * 0.4f), width, color);
        b.Line(to, to - d * head + side * head * 0.6f, width, color);
        b.Line(to, to - d * head - side * head * 0.6f, width, color);
    }

    // ---- Label placement ------------------------------------------------------------------------------------------------

    private bool Free(UiRect r, float scale)
    {
        GridRange(r, scale, out int x0, out int y0, out int x1, out int y1);
        for (int y = y0; y <= y1; y++)
        {
            for (int x = x0; x <= x1; x++)
            {
                int bit = y * GridColumns + x;
                if ((_occupied[bit >> 6] & (1UL << (bit & 63))) != 0)
                    return false;
            }
        }
        return true;
    }

    private void Occupy(UiRect r, float scale)
    {
        GridRange(r, scale, out int x0, out int y0, out int x1, out int y1);
        for (int y = y0; y <= y1; y++)
        {
            for (int x = x0; x <= x1; x++)
            {
                int bit = y * GridColumns + x;
                _occupied[bit >> 6] |= 1UL << (bit & 63);
            }
        }
    }

    private static void GridRange(UiRect r, float scale, out int x0, out int y0, out int x1, out int y1)
    {
        x0 = Math.Clamp((int)(r.X * scale) / Cell, 0, GridColumns - 1);
        y0 = Math.Clamp((int)(r.Y * scale) / Cell, 0, GridRows - 1);
        x1 = Math.Clamp((int)(r.Right * scale) / Cell, 0, GridColumns - 1);
        y1 = Math.Clamp((int)(r.Bottom * scale) / Cell, 0, GridRows - 1);
    }
}
