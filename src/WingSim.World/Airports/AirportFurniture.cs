using System.Text.RegularExpressions;
using WingSim.World.Airports.Geometry;

namespace WingSim.World.Airports;

/// <summary>ICAO taxiway guidance sign classes (Annex 14 Vol I 5.4).</summary>
public enum SignKind
{
    /// <summary>Mandatory instruction: white inscription on red (runway-holding positions).</summary>
    Mandatory,

    /// <summary>Location: yellow inscription on black (the taxiway the aircraft is on).</summary>
    Location,

    /// <summary>Direction: black inscription and arrow on yellow (taxiways ahead).</summary>
    Direction,
}

/// <summary>One panel of a sign array: its class and inscription (arrows as <see cref="AirportFurniture.ArrowLeft"/> etc.).</summary>
public sealed record SignPanel(SignKind Kind, string Text);

/// <summary>
/// A sign array beside a taxiway: plan position of its centre, the true heading its face looks towards (towards
/// the pilots who read it) and its panels from left to right as they read them.
/// </summary>
public sealed record SignArray(PlanPoint Position, double Facing, IReadOnlyList<SignPanel> Panels);

/// <summary>An ILS localizer antenna array: centre on the extended centre line beyond the stop end, the runway's heading, its width, m.</summary>
public sealed record LocalizerArray(PlanPoint Centre, double Heading, double Width);

/// <summary>A glide-path antenna mast: its position and the true heading its antennas face (along the approach, away from the threshold).</summary>
public sealed record GlideSlopeMast(PlanPoint Position, double Facing);

/// <summary>A pole and crossbar of the approach lighting: the bar between <see cref="A"/> and <see cref="B"/> at the lamps' height above the field.</summary>
public sealed record ApproachBar(PlanPoint A, PlanPoint B, double Height);

/// <summary>
/// The aerodrome's 3D furniture, from OSM where mapped and from ICAO Annex 14 / Annex 10 placement rules where
/// not: taxiway guidance signs, wind direction indicators, ILS localizer arrays and glide-path masts, the poles
/// and crossbars of the approach lights, perimeter fences and boarding bridges. Plan positions; heights above the
/// local ground are the renderer's (it knows the terrain).
/// </summary>
public sealed class AirportFurniture
{
    /// <summary>Arrow glyphs of direction signs (private-use characters the sign atlas draws as arrows).</summary>
    public const char ArrowLeft = '', ArrowRight = '', ArrowAhead = '', ArrowAheadLeft = '', ArrowAheadRight = '';

    /// <summary>Distance of a sign's near edge from the taxiway edge, m (Annex 14 Table 5-5, code letter E: 11–21 m).</summary>
    public const double SignSetback = 12;

    /// <summary>How far before a junction its direction signs stand, m.</summary>
    public const double JunctionSignDistance = 45;

    /// <summary>On a short connector the signs stand 60 % of its length before the junction, but no closer than this, m.</summary>
    public const double MinimumJunctionSignDistance = 12;

    /// <summary>Length of a polyline, m.</summary>
    public static double Length(PlanPoint[] line)
    {
        ArgumentNullException.ThrowIfNull(line);
        double sum = 0;
        for (int i = 1; i < line.Length; i++)
            sum += PlanPoint.Distance(line[i - 1], line[i]);
        return sum;
    }

    /// <summary>Windsock placement: along the runway from the threshold, and to the left of the landing direction beyond the runway edge, m.</summary>
    public const double WindsockAlong = 300, WindsockBeyondEdge = 75;

    /// <summary>Localizer beyond the stop end, m (typically 300 m); its array width, m (12–24 elements).</summary>
    public const double LocalizerBeyondEnd = 300, LocalizerWidth = 30;

    /// <summary>Glide-path mast: along the runway from the threshold, and from the centre line, m (Annex 10: 250–450 m; 120–180 m).</summary>
    public const double GlideSlopeAlong = 300, GlideSlopeLateral = 150;

    public IReadOnlyList<SignArray> Signs { get; init; } = [];
    public IReadOnlyList<PlanPoint> Windsocks { get; init; } = [];
    public IReadOnlyList<LocalizerArray> Localizers { get; init; } = [];
    public IReadOnlyList<GlideSlopeMast> GlideSlopes { get; init; } = [];
    public IReadOnlyList<ApproachBar> ApproachBars { get; init; } = [];
    public IReadOnlyList<PlanPoint[]> Fences { get; init; } = [];
    public IReadOnlyList<PlanPoint[]> JetBridges { get; init; } = [];

    public static readonly AirportFurniture None = new();

    /// <summary>Generates the furniture of a layout (with its lights, for the approach light structures).</summary>
    public static AirportFurniture Generate(AirportLayout layout, IReadOnlyList<AirportLight> lights)
    {
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(lights);
        var f = layout.Features;
        return new AirportFurniture
        {
            Signs = PlaceSigns(layout),
            Windsocks = f.Windsocks.Count > 0 ? f.Windsocks : PlaceWindsocks(layout),
            Localizers = PlaceLocalizers(layout),
            GlideSlopes = PlaceGlideSlopes(layout),
            ApproachBars = BuildApproachBars(lights),
            Fences = PlaceFences(f),
            JetBridges = f.JetBridges,
        };
    }

    // ---- Fences --------------------------------------------------------------------------------------------------

    /// <summary>
    /// The mapped fences, plus the aerodrome boundary as the perimeter fence unless the mapped ones are at least half
    /// its length (most aerodromes map a few fences round equipment, not the perimeter).
    /// </summary>
    public static List<PlanPoint[]> PlaceFences(AirportFeatures features)
    {
        ArgumentNullException.ThrowIfNull(features);
        var fences = new List<PlanPoint[]>(features.Fences);
        double mapped = features.Fences.Sum(Length);
        var rings = features.Boundary.Where(r => r.Length > 2).Select(r => r[0] != r[^1] ? [.. r, r[0]] : r).ToList();
        if (mapped < 0.5 * rings.Sum(Length))
            fences.AddRange(rings);
        return fences;
    }

    // ---- Signs -------------------------------------------------------------------------------------------------

    private static readonly Regex RunwayText = new(@"^\d{1,2}[LRC]?(\s*[-/]\s*\d{1,2}[LRC]?)?$", RegexOptions.CultureInvariant);

    /// <summary>
    /// A taxiway designator (Annex 14 / ICAO Doc 9157: a letter or two, optionally a number and a side letter: A, BB,
    /// Y2, Y1E). Stand taxi lanes named after their stands ("113L", "202") are not signed.
    /// </summary>
    private static readonly Regex TaxiwayDesignator = new(@"^[A-Z]{1,2}\d{0,2}[A-Z]?$", RegexOptions.CultureInvariant);

    /// <summary>Whether a taxiway name is a designator that gets guidance signs.</summary>
    public static bool IsTaxiwayDesignator(string name) => TaxiwayDesignator.IsMatch((name ?? "").ToUpperInvariant());

    /// <summary>Generated signs keep this far from each other, and from mapped signs, m.</summary>
    public const double GeneratedSignSpacing = 20, MappedSignClearance = 30;

    /// <summary>
    /// OSM signs as mapped (runway designators on red, anything else as a location sign); at every runway-holding
    /// position a mandatory sign with the runway's designations (the end on the reader's left first) and the
    /// taxiway's location sign outboard of it, on the left of the taxiway facing the aircraft coming to hold; before
    /// every junction of named taxiways, on the left, the location sign of the taxiway and direction signs to the
    /// others with arrows. Generated signs keep clear of mapped ones (30 m) and of any pavement.
    /// </summary>
    private static List<SignArray> PlaceSigns(AirportLayout layout)
    {
        var result = new List<SignArray>();
        var surface = layout.Surface;
        foreach (var s in layout.Features.Signs)
        {
            var kind = RunwayText.IsMatch(s.Text) ? SignKind.Mandatory : SignKind.Location;
            double facing = double.IsNaN(s.Facing) ? FacingAwayFromPavement(layout, s.Position) : s.Facing;
            result.Add(new SignArray(s.Position, facing, [new SignPanel(kind, s.Text.ToUpperInvariant())]));
        }
        int mapped = result.Count;
        bool Clear(PlanPoint p)
        {
            for (int i = 0; i < result.Count; i++)
            {
                if (PlanPoint.Distance(result[i].Position, p) < (i < mapped ? MappedSignClearance : GeneratedSignSpacing))
                    return false;
            }
            return !surface.IsPaved(p) && !surface.IsPaved(p + new PlanPoint(1.5, 0)) && !surface.IsPaved(p - new PlanPoint(1.5, 0));
        }

        var named = Chain(layout.Features.Taxiways.Where(t => t.Kind != TaxiwayPathKind.LeadIn && IsTaxiwayDesignator(t.Name) && t.Points.Length >= 2));

        // Holding positions.
        foreach (var bar in surface.HoldingBars)
        {
            int rwy = NearestRunway(layout, bar.Position);
            if (rwy < 0)
                continue;
            var r = layout.Runways[rwy];
            var towardRunway = PlanPoint.FromHeading(bar.HeadingAwayFromRunway + Math.PI);
            var left = new PlanPoint(-towardRunway.North, towardRunway.East); // left of a pilot facing the runway
            // The runway end on the reader's left is written first.
            var primaryEnd = layout.ThresholdOf(r);
            bool primaryLeft = PlanPoint.Dot(primaryEnd - bar.Position, left) > 0;
            string text = primaryLeft ? $"{r.Primary.Designator}-{r.Reciprocal.Designator}" : $"{r.Reciprocal.Designator}-{r.Primary.Designator}";
            var at = bar.Position + left * (bar.Width * 0.5 + SignSetback);
            string? taxiway = NearestName(named, bar.Position, 20);
            var panels = new List<SignPanel>();
            if (taxiway is not null)
                panels.Add(new SignPanel(SignKind.Location, taxiway)); // outboard (left) of the mandatory sign
            panels.Add(new SignPanel(SignKind.Mandatory, text));
            if (Clear(at))
                result.Add(new SignArray(at, bar.HeadingAwayFromRunway, panels));
        }

        // Junctions of differently named taxiways.
        foreach (var branches in Junctions(named))
        {
            foreach (var (name, width, line) in branches)
            {
                // A pilot coming in along this branch reads the signs on the left, JunctionSignDistance before the junction.
                if (Walk(line, 0, 1, Math.Min(JunctionSignDistance, 0.6 * Length(line))) is not var (before, outward)
                    || PlanPoint.Distance(before, line[0]) < MinimumJunctionSignDistance)
                    continue;
                var heading = Unit(line[0] - line[1]); // direction of travel into the junction
                var left = new PlanPoint(outward.North, -outward.East); // left of the travel direction −outward
                var at = before + left * (width * 0.5 + SignSetback);
                var panels = JunctionPanels(name, heading, branches.Where(b => b.Name != name).Select(b => (b.Name, Unit(b.Line[1] - b.Line[0]))));
                if (panels.Count > 1 && Clear(at))
                    result.Add(new SignArray(at, Math.Atan2(outward.East, outward.North), panels));
            }
        }
        return result;
    }

    /// <summary>
    /// Junctions between taxiways of different names: shared vertices, and the ends of centre lines that stop on (within
    /// 3 m of) another's. Each junction lists its branches — name, width, and the centre line from the junction out
    /// (at least 1 m long) — with branches of one name in the same direction (within 10°) kept once.
    /// </summary>
    public static List<List<(string Name, double Width, PlanPoint[] Line)>> Junctions(IReadOnlyList<TaxiwayPath> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var junctions = new List<(PlanPoint At, List<(string Name, double Width, PlanPoint[] Line)> Branches)>();
        void AddBranches(PlanPoint at, TaxiwayPath path, int segment, PlanPoint foot)
        {
            // The two halves of the path split at the foot on segment (segment, segment + 1).
            var back = new List<PlanPoint> { foot };
            for (int i = segment; i >= 0; i--)
                back.Add(path.Points[i]);
            var ahead = new List<PlanPoint> { foot };
            for (int i = segment + 1; i < path.Points.Length; i++)
                ahead.Add(path.Points[i]);
            int j = junctions.FindIndex(x => PlanPoint.Distance(x.At, at) < 5);
            if (j < 0)
            {
                junctions.Add((at, []));
                j = junctions.Count - 1;
            }
            var list = junctions[j].Branches;
            foreach (var half in (List<PlanPoint>[])[back, ahead])
            {
                var line = Simplify(half);
                if (line.Length < 2 || Length(line) < 1)
                    continue;
                var d = Unit(line[1] - line[0]);
                if (!list.Any(b => b.Name == path.Name && PlanPoint.Dot(Unit(b.Line[1] - b.Line[0]), d) > Math.Cos(10 * Math.PI / 180)))
                    list.Add((path.Name, path.Width, line));
            }
        }

        // Shared vertices.
        var vertices = new Dictionary<(long, long), List<(TaxiwayPath Path, int Index)>>();
        foreach (var t in paths)
        {
            for (int i = 0; i < t.Points.Length; i++)
            {
                var key = ((long)Math.Round(t.Points[i].East * 10), (long)Math.Round(t.Points[i].North * 10));
                if (!vertices.TryGetValue(key, out var at))
                    vertices[key] = at = [];
                at.Add((t, i));
            }
        }
        foreach (var at in vertices.Values)
        {
            if (at.Select(a => a.Path.Name).Distinct().Count() < 2)
                continue;
            foreach (var (path, i) in at)
            {
                var p = path.Points[i];
                AddBranches(p, path, Math.Max(i - 1, 0), p); // split at the vertex: back to the start, on to the end
            }
        }

        // Ends on another centre line.
        foreach (var t in paths)
        {
            foreach (var end in (ReadOnlySpan<PlanPoint>)[t.Points[0], t.Points[^1]])
            {
                foreach (var q in paths)
                {
                    if (q.Name == t.Name)
                        continue;
                    for (int i = 1; i < q.Points.Length; i++)
                    {
                        var a = q.Points[i - 1];
                        var ab = q.Points[i] - a;
                        double l2 = PlanPoint.Dot(ab, ab);
                        if (l2 < 1e-9)
                            continue;
                        var foot = a + ab * Math.Clamp(PlanPoint.Dot(end - a, ab) / l2, 0, 1);
                        if (PlanPoint.Distance(foot, end) > 3)
                            continue;
                        AddBranches(foot, q, i - 1, foot);
                        int last = t.Points.Length - 1;
                        AddBranches(foot, t, end == t.Points[0] ? 0 : last - 1, end == t.Points[0] ? t.Points[0] : t.Points[last]);
                        break;
                    }
                }
            }
        }
        return [.. junctions.Where(j => j.Branches.Select(b => b.Name).Distinct().Count() >= 2).Select(j => j.Branches)];

        static PlanPoint[] Simplify(List<PlanPoint> line)
        {
            var result = new List<PlanPoint>(line.Count);
            foreach (var p in line)
            {
                if (result.Count == 0 || PlanPoint.Distance(result[^1], p) > 0.05)
                    result.Add(p);
            }
            return [.. result];
        }
    }

    /// <summary>
    /// Joins taxiway centre lines of the same name end to end where exactly two of them meet (OSM splits a taxiway
    /// into ways at every junction), so the signs can stand their full distance before a junction.
    /// </summary>
    public static List<TaxiwayPath> Chain(IEnumerable<TaxiwayPath> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var result = new List<TaxiwayPath>();
        foreach (var group in paths.GroupBy(p => p.Name))
        {
            var list = group.ToList();
            bool joined = true;
            while (joined)
            {
                joined = false;
                var ends = new Dictionary<(long, long), List<int>>();
                for (int i = 0; i < list.Count; i++)
                {
                    foreach (var e in (ReadOnlySpan<PlanPoint>)[list[i].Points[0], list[i].Points[^1]])
                    {
                        var key = Key(e);
                        if (!ends.TryGetValue(key, out var at))
                            ends[key] = at = [];
                        at.Add(i);
                    }
                }
                foreach (var at in ends.Values)
                {
                    if (at.Count != 2 || at[0] == at[1])
                        continue;
                    var a = list[at[0]];
                    var c = list[at[1]];
                    var ap = Key(a.Points[^1]) == Key(c.Points[0]) ? a.Points
                        : Key(a.Points[0]) == Key(c.Points[0]) ? [.. a.Points.Reverse()]
                        : Key(a.Points[^1]) == Key(c.Points[^1]) ? a.Points : [.. a.Points.Reverse()];
                    var cp = Key(ap[^1]) == Key(c.Points[0]) ? c.Points : [.. c.Points.Reverse()];
                    list[at[0]] = a with { Points = [.. ap, .. cp.Skip(1)] };
                    list.RemoveAt(at[1]);
                    joined = true;
                    break;
                }
            }
            result.AddRange(list);
        }
        return result;

        static (long, long) Key(PlanPoint p) => ((long)Math.Round(p.East * 10), (long)Math.Round(p.North * 10));
    }

    /// <summary>
    /// The sign array before a junction (Annex 14 Vol I 5.4.3, location and direction signs): the location sign of the taxiway the aircraft is on, the
    /// direction signs to the other taxiways with arrows towards them — those turning left (or straight ahead) to its
    /// left, ordered anticlockwise from the leftmost, those turning right to its right. Taxiways behind the reader
    /// (more than 150° off) get none.
    /// </summary>
    public static List<SignPanel> JunctionPanels(string here, PlanPoint heading, IEnumerable<(string Name, PlanPoint Direction)> others)
    {
        ArgumentNullException.ThrowIfNull(others);
        var turns = new List<(double Angle, string Text)>();
        foreach (var (name, dir) in others)
        {
            double angle = TurnAngle(heading, dir);
            string text = Arrowed(name, angle);
            if (Math.Abs(angle) <= 150 * Math.PI / 180 && !turns.Exists(t => t.Text == text))
                turns.Add((angle, text));
        }
        turns.Sort((a, b) => b.Angle.CompareTo(a.Angle)); // leftmost first
        var panels = new List<SignPanel>();
        bool located = false;
        foreach (var (angle, text) in turns)
        {
            if (!located && angle < -20 * Math.PI / 180)
            {
                panels.Add(new SignPanel(SignKind.Location, here));
                located = true;
            }
            panels.Add(new SignPanel(SignKind.Direction, text));
        }
        if (!located)
            panels.Add(new SignPanel(SignKind.Location, here));
        return panels;
    }

    /// <summary>Signed turn from a direction of travel to a branch, rad (+ = left).</summary>
    public static double TurnAngle(PlanPoint heading, PlanPoint branch) =>
        Math.Atan2(heading.East * branch.North - heading.North * branch.East, PlanPoint.Dot(heading, branch));

    /// <summary>A direction sign's inscription: the arrow on the side it points to (left arrows before the name).</summary>
    public static string Arrowed(string name, double turn)
    {
        double deg = turn * 180 / Math.PI;
        char arrow = deg > 60 ? ArrowLeft : deg > 20 ? ArrowAheadLeft : deg > -20 ? ArrowAhead : deg > -60 ? ArrowAheadRight : ArrowRight;
        return arrow is ArrowLeft or ArrowAheadLeft ? $"{arrow}{name}" : $"{name}{arrow}";
    }

    /// <summary>
    /// The point <paramref name="distance"/> along a polyline from vertex <paramref name="index"/> in the direction
    /// <paramref name="step"/> (±1) and the unit direction of the walk there; null when the line ends first.
    /// </summary>
    public static (PlanPoint Point, PlanPoint Direction)? Walk(PlanPoint[] points, int index, int step, double distance)
    {
        ArgumentNullException.ThrowIfNull(points);
        double left = distance;
        for (int i = index; i + step >= 0 && i + step < points.Length; i += step)
        {
            var a = points[i];
            var b = points[i + step];
            double l = PlanPoint.Distance(a, b);
            if (l >= left && l > 1e-9)
                return (a + (b - a) * (left / l), (b - a) * (1 / l));
            left -= l;
        }
        return null;
    }

    private static double FacingAwayFromPavement(AirportLayout layout, PlanPoint p)
    {
        // Untagged OSM sign: face the nearest taxiway centre line.
        double best = double.MaxValue, facing = 0;
        foreach (var t in layout.Features.Taxiways)
        {
            for (int i = 1; i < t.Points.Length; i++)
            {
                double d = Polygons.DistanceToSegment(p, t.Points[i - 1], t.Points[i]);
                if (d < best)
                {
                    best = d;
                    var ab = t.Points[i] - t.Points[i - 1];
                    double l2 = Math.Max(PlanPoint.Dot(ab, ab), 1e-9);
                    var foot = t.Points[i - 1] + ab * Math.Clamp(PlanPoint.Dot(p - t.Points[i - 1], ab) / l2, 0, 1);
                    facing = PlanPoint.Heading(p, foot);
                }
            }
        }
        return facing;
    }

    private static string? NearestName(List<TaxiwayPath> named, PlanPoint p, double within)
    {
        string? best = null;
        double bestD = within;
        foreach (var t in named)
        {
            double d = Polygons.DistanceToEdges(t.Points, p, closed: false);
            if (d < bestD)
            {
                bestD = d;
                best = t.Name;
            }
        }
        return best;
    }

    private static int NearestRunway(AirportLayout layout, PlanPoint p)
    {
        int best = -1;
        double bestD = 400;
        for (int i = 0; i < layout.Runways.Count; i++)
        {
            var r = layout.Runways[i];
            var t0 = layout.ThresholdOf(r);
            double d = Polygons.DistanceToSegment(p, t0, t0 + PlanPoint.FromHeading(r.Runway.Heading) * r.Runway.Length);
            if (d < bestD)
            {
                bestD = d;
                best = i;
            }
        }
        return best;
    }

    private static PlanPoint Unit(PlanPoint d)
    {
        double l = d.Length;
        return l > 1e-9 ? d * (1 / l) : new PlanPoint(0, 1);
    }

    // ---- Windsocks, ILS ------------------------------------------------------------------------------------------

    /// <summary>
    /// A wind direction indicator at each landing threshold (Annex 14 5.1.1: at each end of an instrument runway),
    /// <see cref="WindsockAlong"/> into the runway, <see cref="WindsockBeyondEdge"/> beyond its left edge (to the right
    /// when pavement is there; none when both sides are paved).
    /// </summary>
    private static List<PlanPoint> PlaceWindsocks(AirportLayout layout)
    {
        var list = new List<PlanPoint>();
        foreach (var r in layout.Runways)
        {
            foreach (bool reciprocal in (ReadOnlySpan<bool>)[false, true])
            {
                var end = reciprocal ? r.Reciprocal : r.Primary;
                if (!end.Arrivals)
                    continue;
                var (threshold, dir) = Threshold(layout, r, reciprocal);
                var left = new PlanPoint(-dir.North, dir.East);
                double off = r.Runway.Width * 0.5 + WindsockBeyondEdge;
                var a = threshold + dir * Math.Min(WindsockAlong, r.Runway.Length * 0.3) + left * off;
                var b = a - left * (2 * off);
                if (!NearPavement(layout, a))
                    list.Add(a);
                else if (!NearPavement(layout, b))
                    list.Add(b);
            }
        }
        return list;
    }

    /// <summary>
    /// ILS for every runway end with precision approach markings: the localizer array on the extended centre line
    /// <see cref="LocalizerBeyondEnd"/> beyond the stop end.
    /// </summary>
    private static List<LocalizerArray> PlaceLocalizers(AirportLayout layout)
    {
        var list = new List<LocalizerArray>();
        foreach (var r in layout.Runways)
        {
            foreach (bool reciprocal in (ReadOnlySpan<bool>)[false, true])
            {
                var end = reciprocal ? r.Reciprocal : r.Primary;
                if (end.Markings != RunwayMarkingClass.Precision || !r.Surface.IsPaved())
                    continue;
                var (threshold, dir) = Threshold(layout, r, reciprocal);
                double toStopEnd = r.Runway.Length - end.DisplacedThreshold;
                var centre = threshold + dir * (toStopEnd + LocalizerBeyondEnd);
                if (!layout.Surface.IsPaved(centre))
                    list.Add(new LocalizerArray(centre, Math.Atan2(dir.East, dir.North), LocalizerWidth));
            }
        }
        return list;
    }

    /// <summary>Glide-path mast of every precision runway end, beside its touchdown zone on the side free of pavement.</summary>
    private static List<GlideSlopeMast> PlaceGlideSlopes(AirportLayout layout)
    {
        var list = new List<GlideSlopeMast>();
        foreach (var r in layout.Runways)
        {
            foreach (bool reciprocal in (ReadOnlySpan<bool>)[false, true])
            {
                var end = reciprocal ? r.Reciprocal : r.Primary;
                if (end.Markings != RunwayMarkingClass.Precision || !r.Surface.IsPaved())
                    continue;
                var (threshold, dir) = Threshold(layout, r, reciprocal);
                double facing = Math.Atan2(-dir.East, -dir.North);
                var right = new PlanPoint(dir.North, -dir.East);
                var a = threshold + dir * GlideSlopeAlong + right * GlideSlopeLateral;
                var b = threshold + dir * GlideSlopeAlong - right * GlideSlopeLateral;
                if (!NearPavement(layout, a))
                    list.Add(new GlideSlopeMast(a, facing));
                else if (!NearPavement(layout, b))
                    list.Add(new GlideSlopeMast(b, facing));
            }
        }
        return list;
    }

    /// <summary>Landing threshold of a direction and the landing direction.</summary>
    private static (PlanPoint Threshold, PlanPoint Direction) Threshold(AirportLayout layout, RunwayLayout r, bool reciprocal)
    {
        var start = layout.ThresholdOf(r);
        var dir = PlanPoint.FromHeading(r.Runway.Heading);
        if (reciprocal)
        {
            start += dir * r.Runway.Length;
            dir *= -1;
        }
        double displaced = (reciprocal ? r.Reciprocal : r.Primary).DisplacedThreshold;
        return (start + dir * displaced, dir);
    }

    private static bool NearPavement(AirportLayout layout, PlanPoint p)
    {
        var s = layout.Surface;
        return s.IsPaved(p) || s.IsPaved(p + new PlanPoint(15, 0)) || s.IsPaved(p - new PlanPoint(15, 0))
               || s.IsPaved(p + new PlanPoint(0, 15)) || s.IsPaved(p - new PlanPoint(0, 15));
    }

    // ---- Approach lights ------------------------------------------------------------------------------------------

    /// <summary>
    /// Poles and crossbars under the approach lights: lamps of the approach functions within 4 m of each other form a
    /// barrette or crossbar (a bar spanning them on one pole per ≈ 8 m); single lamps get a pole of their own.
    /// </summary>
    public static List<ApproachBar> BuildApproachBars(IReadOnlyList<AirportLight> lights)
    {
        ArgumentNullException.ThrowIfNull(lights);
        var lamps = lights.Where(l => l.Function is LightFunction.Approach or LightFunction.ApproachSideRow or LightFunction.SequencedFlasher)
            .Select(l => (l.Position, l.Height)).Distinct().ToList();
        var parent = Enumerable.Range(0, lamps.Count).ToArray();
        int Find(int i)
        {
            while (parent[i] != i)
                i = parent[i] = parent[parent[i]];
            return i;
        }
        const double link = 4;
        var grid = new Dictionary<(int, int), List<int>>();
        for (int i = 0; i < lamps.Count; i++)
        {
            var key = ((int)Math.Floor(lamps[i].Position.East / link), (int)Math.Floor(lamps[i].Position.North / link));
            for (int dx = -1; dx <= 1; dx++)
            {
                for (int dy = -1; dy <= 1; dy++)
                {
                    if (!grid.TryGetValue((key.Item1 + dx, key.Item2 + dy), out var near))
                        continue;
                    foreach (int j in near)
                    {
                        if (PlanPoint.Distance(lamps[i].Position, lamps[j].Position) <= link)
                            parent[Find(i)] = Find(j);
                    }
                }
            }
            if (!grid.TryGetValue(key, out var cell))
                grid[key] = cell = [];
            cell.Add(i);
        }
        var bars = new List<ApproachBar>();
        foreach (var group in Enumerable.Range(0, lamps.Count).GroupBy(Find))
        {
            var members = group.Select(i => lamps[i]).ToList();
            // The bar spans the two lamps farthest apart.
            var (a, b) = (members[0].Position, members[0].Position);
            double far = -1;
            foreach (var m in members)
            {
                foreach (var n in members)
                {
                    double d = PlanPoint.Distance(m.Position, n.Position);
                    if (d > far)
                    {
                        far = d;
                        (a, b) = (m.Position, n.Position);
                    }
                }
            }
            bars.Add(new ApproachBar(a, b, members.Average(m => m.Height)));
        }
        return bars;
    }
}
