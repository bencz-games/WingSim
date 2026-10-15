using Microsoft.Xna.Framework;
using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;
using WingSim.World.Airports;

namespace WingSim.Engine.Globe;

/// <summary>
/// Which airport markers the globe shows and where: each class shows within its own camera distance
/// (<see cref="VisibleDistance"/>: the large airports from the whole-globe view, regional ones from 3 000 km, airfields
/// from 600 km, strips and seaplane bases from 200 km, heliports from 80 km), fading over the last quarter, and nothing
/// behind the horizon. Each frame <see cref="Update"/> gathers the candidates of the visible classes from the marker
/// set's grid around the camera's nadir, places them on the drawn surface (the relief included), projects them, and keeps
/// their positions, opacity and screen points: the renderer draws exactly these (one instanced draw), and the labels and
/// the picking use them, so the three agree by construction. Fixed buffers; no allocation per frame.
/// </summary>
public sealed class GlobeMarkerLayout
{
    /// <summary>Most markers handled in a frame: every airport of the visible hemisphere fits (about 36 000 with every class shown).</summary>
    public const int MaxVisible = 65_536;

    private readonly AirportMarkerSet _set;
    private readonly Vec3d[] _ecef;
    private readonly int[] _query = new int[MaxVisible];
    private readonly int[] _visible = new int[MaxVisible];
    private readonly Vector2[] _screen = new Vector2[MaxVisible];
    private readonly float[] _alpha = new float[MaxVisible];
    private readonly double[] _distance = new double[MaxVisible];
    private readonly Vec3d[] _positions = new Vec3d[MaxVisible];
    private int _count;

    /// <param name="markers">The catalog's airports (<see cref="IAirportCatalog.Markers"/>).</param>
    public GlobeMarkerLayout(AirportMarkerSet markers)
    {
        _set = markers ?? throw new ArgumentNullException(nameof(markers));
        _ecef = new Vec3d[markers.Count];
        var lat = markers.LatitudeDeg;
        var lon = markers.LongitudeDeg;
        // On the drawn surface: the ellipsoid, raised by the relief near the selected airport (Update). A marker at its
        // published elevation over a flat globe would drift off its airport on the imagery in a tilted view.
        for (int i = 0; i < _ecef.Length; i++)
            _ecef[i] = Wgs84.GeodeticToEcef(GeodeticPosition.FromDegrees(lat[i], lon[i], 0));
    }

    /// <summary>The marker set.</summary>
    public AirportMarkerSet Markers => _set;

    /// <summary>
    /// Stress measurement (<c>--globe-all-markers</c>): every class shows at any range, so every airport on the visible
    /// hemisphere is handled, labelled and drawn.
    /// </summary>
    public bool ShowEveryClass { get; set; }

    /// <summary>Marker positions, ECEF (m), on the ellipsoid (without relief).</summary>
    public ReadOnlySpan<Vec3d> Ecef => _ecef;

    /// <summary>The shown markers' positions on the drawn surface (relief included), ECEF, m.</summary>
    public ReadOnlySpan<Vec3d> Positions => _positions.AsSpan(0, _count);

    /// <summary>Markers shown in the last <see cref="Update"/>.</summary>
    public int VisibleCount => _count;

    /// <summary>The markers shown (marker indices), in no particular order.</summary>
    public ReadOnlySpan<int> Visible => _visible.AsSpan(0, _count);

    /// <summary>Their screen positions, pixels.</summary>
    public ReadOnlySpan<Vector2> Screen => _screen.AsSpan(0, _count);

    /// <summary>Their opacity (the distance fade).</summary>
    public ReadOnlySpan<float> Alpha => _alpha.AsSpan(0, _count);

    /// <summary>Their distance from the camera, m.</summary>
    public ReadOnlySpan<double> Distance => _distance.AsSpan(0, _count);

    /// <summary>Camera distance within which a class shows, m.</summary>
    public static double VisibleDistance(AirportMarkerClass c) => c switch
    {
        AirportMarkerClass.Large => 40_000_000,
        AirportMarkerClass.Medium => 3_000_000,
        AirportMarkerClass.Small => 600_000,
        AirportMarkerClass.Unpaved or AirportMarkerClass.Seaplane => 200_000,
        _ => 80_000,
    };

    /// <summary>Opacity of a marker of class <paramref name="c"/> at <paramref name="distance"/> m (the shader's fade).</summary>
    public static float Fade(AirportMarkerClass c, double distance)
    {
        double range = VisibleDistance(c);
        return (float)Math.Clamp((range - distance) / (0.25 * range), 0, 1);
    }

    /// <summary>True when a marker at <paramref name="ecef"/> faces the camera (the shader's horizon test, 1 m margin).</summary>
    public static bool FacesCamera(Vec3d ecef, in GlobeView view)
    {
        var relative = ecef - view.CameraEcef;
        return Vec3d.Dot(ecef, relative) < -ecef.Length;
    }

    /// <summary>
    /// Gathers, tests and projects the markers for <paramref name="view"/>, on the surface the globe draws (raised by
    /// <paramref name="relief"/> where it has some); the <paramref name="selected"/> marker shows whatever its class's range
    /// while it faces the camera.
    /// </summary>
    public void Update(in GlobeView view, GlobeRelief? relief = null, int selected = -1)
    {
        _count = 0;
        var lats = _set.LatitudeDeg;
        var lons = _set.LongitudeDeg;
        bool selectedShown = false;
        var camera = view.CameraEcef;
        var nadir = Wgs84.EcefToGeodetic(camera);
        double altitude = Math.Max(nadir.Height, 1);
        double lat0 = nadir.LatitudeDegrees, lon0 = nadir.LongitudeDegrees;
        const double R = Wgs84.SemiMajorAxis;
        double horizonAngle = Math.Acos(R / (R + altitude));
        var classes = _set.Classes;
        for (int c = 0; c < AirportMarkerSet.ClassCount; c++)
        {
            var cls = (AirportMarkerClass)c;
            double range = ShowEveryClass ? VisibleDistance(AirportMarkerClass.Large) : VisibleDistance(cls);
            if (altitude > range || _set.CountOf(cls) == 0)
                continue;
            // Ground within the class's distance: an angle about the nadir (plus a margin for elevation and the ellipsoid).
            double ground = Math.Sqrt(Math.Max(range * range - altitude * altitude, 0)) / R;
            double angle = Math.Min(horizonAngle, ground) * (180 / Math.PI) + 0.5;
            double south = lat0 - angle, north = lat0 + angle;
            double west, east;
            if (north >= 89.5 || south <= -89.5 || angle >= 89)
            {
                west = -180;
                east = 180;
                south = Math.Max(south, -90);
                north = Math.Min(north, 90);
            }
            else
            {
                double dLon = angle / Math.Max(Math.Cos(Math.Max(Math.Abs(south), Math.Abs(north)) * Math.PI / 180), 1e-3);
                if (dLon >= 180)
                {
                    west = -180;
                    east = 180;
                }
                else
                {
                    west = Wrap(lon0 - dLon);
                    east = Wrap(lon0 + dLon);
                }
            }
            int found = _set.Query(cls, south, north, west, east, _query, 0);
            for (int k = 0; k < found && _count < MaxVisible; k++)
            {
                int m = _query[k];
                if (classes[m] != cls)
                    continue;
                if (Add(view, m, relief, lats[m], lons[m], 0) && m == selected)
                    selectedShown = true;
            }
        }
        if (!selectedShown && selected >= 0 && selected < _ecef.Length && _count < MaxVisible)
            Add(view, selected, relief, lats[selected], lons[selected], 1);
    }

    /// <summary>Adds a marker when it faces the camera, is within its class's range (or <paramref name="minimumAlpha"/>) and on screen.</summary>
    private bool Add(in GlobeView view, int m, GlobeRelief? relief, double latDeg, double lonDeg, float minimumAlpha)
    {
        var p = _ecef[m];
        if (relief is not null && relief.Reaches(p))
        {
            double h = relief.HeightAt(latDeg, lonDeg);
            if (h != 0)
                p += Wgs84.UpEcef(latDeg * Math.PI / 180, lonDeg * Math.PI / 180) * h;
        }
        var relative = p - view.CameraEcef;
        if (Vec3d.Dot(p, relative) >= -p.Length)
            return false;
        double distance = relative.Length;
        float alpha = ShowEveryClass ? 1 : Math.Max(Fade(_set.Classes[m], distance), minimumAlpha);
        if (alpha <= 0)
            return false;
        if (!view.Project(p, out var screen, out _))
            return false;
        if (screen.X < -40 || screen.Y < -40 || screen.X > view.Width + 40 || screen.Y > view.Height + 40)
            return false;
        _visible[_count] = m;
        _screen[_count] = screen;
        _alpha[_count] = alpha;
        _distance[_count] = distance;
        _positions[_count] = p;
        _count++;
        return true;
    }

    /// <summary>
    /// The marker nearest <paramref name="screen"/> within <paramref name="radius"/> pixels among those shown (larger classes
    /// win near ties), or −1.
    /// </summary>
    public int Pick(Vector2 screen, float radius)
    {
        int best = -1;
        float bestScore = radius * radius;
        var classes = _set.Classes;
        for (int k = 0; k < _count; k++)
        {
            if (_alpha[k] < 0.35f)
                continue;
            float d2 = Vector2.DistanceSquared(_screen[k], screen);
            // A large airport's disc is bigger: favour it by a few pixels.
            float score = d2 - (AirportMarkerSet.ClassCount - (int)classes[_visible[k]]) * 6f;
            if (d2 <= radius * radius && score < bestScore)
            {
                bestScore = score;
                best = _visible[k];
            }
        }
        return best;
    }

    private static double Wrap(double lon) => lon < -180 ? lon + 360 : lon >= 180 ? lon - 360 : lon;
}
