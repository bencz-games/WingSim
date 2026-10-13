using WingSim.World.Airports.Geometry;

namespace WingSim.World.Airports;

/// <summary>
/// A vertex of the airport surface mesh: plan position plus the coordinates the pavement shader paints
/// markings with (<see cref="S"/> along the piece's axis, <see cref="T"/> across it, right positive) and the
/// local axis heading (for the pixel footprint of the markings).
/// </summary>
public readonly record struct SurfaceVertex(PlanPoint Position, float S, float T, float Heading);

/// <summary>
/// One run of triangles of the surface mesh sharing kind, material, depth layer and marking parameters
/// (a runway, one taxiway strip, an apron, a fillet…).
/// </summary>
public sealed class SurfacePiece
{
    public required PavementKind Kind { get; init; }
    public required PavementMaterial Material { get; init; }

    /// <summary>
    /// Depth layer: where pieces overlap the higher layer is on top (it is lifted 4 mm per layer and biased
    /// in depth, see PavementMesh). Shoulders 1–2, blast pads 3, aprons 4, fillets 5, taxiways 6–10,
    /// painted lines 11–12, holding-position patches 13, runways 14 and up (most important highest).
    /// </summary>
    public required int Layer { get; init; }

    /// <summary>Runway index for runway kinds (marking atlas block), else the index of the source feature.</summary>
    public int Owner { get; init; }

    /// <summary>Marking length parameter (runway length, taxiway centre-line length).</summary>
    public float Length { get; init; }

    /// <summary>Half width the markings are fitted to.</summary>
    public float HalfWidth { get; init; }

    /// <summary>Kind parameter: taxiway holding position along s (−1 = none), apron stand spacing.</summary>
    public float Param { get; init; } = -1;

    /// <summary>Taxiway cross-line flags (bit 0 at s = 0, bit 1 at s = Length).</summary>
    public int Flags { get; init; }

    /// <summary>
    /// For strips: the centre line they buffer (densified); the strip with its round caps and joins is exactly
    /// the set of points within <see cref="HalfWidth"/> of it. Null for other pieces.
    /// </summary>
    public PlanPoint[]? Centreline { get; init; }

    /// <summary>First index of this piece's triangles in <see cref="PavementGeometry.Indices"/>.</summary>
    public int FirstIndex { get; internal set; }

    public int IndexCount { get; internal set; }

    /// <summary>Drawn by the pavement renderer (unpaved runways and grass are left to the terrain).</summary>
    public bool Visible => Material.IsPaved();
}

/// <summary>A fillet's outer arc (for taxiway edge lights): points and the centre on the grass side.</summary>
public sealed record FilletArc(PlanPoint[] Points, PlanPoint Centre);

/// <summary>A runway-holding position marking on a taxiway: centre, heading pointing away from the runway, width.</summary>
public readonly record struct HoldingBar(PlanPoint Position, double HeadingAwayFromRunway, double Width);

/// <summary>
/// The airport's paved (and unpaved runway) surfaces as one triangulated mesh on the plan: what the pavement
/// renderer draws and what the gear rolls on. Built from an <see cref="AirportLayout"/>:
/// <list type="bullet">
/// <item>the rectangular elements (runways with shoulders, blast pads and concrete end slabs, synthesised
/// taxiways and aprons), tessellated in ≤ 40 m cells;</item>
/// <item>OSM taxiway centre lines as strips with rounded bends (radius ≥ 2.5 half widths) and fillets at
/// junctions (an arc tangent to both edges between every pair of adjacent branches, runways included);</item>
/// <item>OSM aprons (polygons with holes, ear-clipped, refined to ≤ 50 m edges), with taxilanes and stand
/// lead-in lines painted on them as narrow strips;</item>
/// <item>runway-holding position markings at the OSM holding positions;</item>
/// <item>stand markings at the OSM parking positions on mapped aprons: stop line, stand identification
/// and, where OSM maps the stand as a node only, a lead-in line.</item>
/// </list>
/// A uniform grid (32 m cells) over the triangles answers "which surface is here" in O(1) for physics.
/// </summary>
public sealed class PavementGeometry
{
    public const double CellSize = 40;
    private const double GridCell = 32;

    private readonly List<SurfaceVertex> _vertices = [];
    private readonly List<int> _indices = [];
    private readonly List<SurfacePiece> _pieces = [];
    private readonly List<int> _trianglePiece = [];
    private readonly List<FilletArc> _fillets = [];
    private readonly List<HoldingBar> _holdingBars = [];
    private PlanPoint _gridMin;
    private int _gridW, _gridH;
    private int[] _cellStart = [];
    private int[] _cellTriangles = [];

    public IReadOnlyList<SurfaceVertex> Vertices => _vertices;
    public IReadOnlyList<int> Indices => _indices;
    public IReadOnlyList<SurfacePiece> Pieces => _pieces;
    public IReadOnlyList<FilletArc> Fillets => _fillets;
    public IReadOnlyList<HoldingBar> HoldingBars => _holdingBars;

    /// <summary>Plan bounding box of all surfaces.</summary>
    public (PlanPoint Min, PlanPoint Max) Bounds { get; private set; }

    /// <summary>Topmost surface piece at a plan point (highest layer), or false off the surfaces.</summary>
    public bool TryLocate(PlanPoint p, out SurfacePiece piece)
    {
        piece = null!;
        int best = -1;
        int cx = (int)Math.Floor((p.East - _gridMin.East) / GridCell), cy = (int)Math.Floor((p.North - _gridMin.North) / GridCell);
        if (cx < 0 || cy < 0 || cx >= _gridW || cy >= _gridH)
            return false;
        int cell = cy * _gridW + cx;
        for (int k = _cellStart[cell]; k < _cellStart[cell + 1]; k++)
        {
            int tri = _cellTriangles[k];
            int pi = _trianglePiece[tri];
            if (best >= 0 && _pieces[pi].Layer <= _pieces[best].Layer)
                continue;
            int i = tri * 3;
            if (Polygons.InTriangle(_vertices[_indices[i]].Position, _vertices[_indices[i + 1]].Position, _vertices[_indices[i + 2]].Position, p))
                best = pi;
        }
        if (best < 0)
            return false;
        piece = _pieces[best];
        return true;
    }

    /// <summary>True when a visible (paved) piece other than those rejected by <paramref name="ignore"/> covers the point.</summary>
    public bool IsPaved(PlanPoint p, Func<SurfacePiece, bool>? ignore = null)
    {
        int cx = (int)Math.Floor((p.East - _gridMin.East) / GridCell), cy = (int)Math.Floor((p.North - _gridMin.North) / GridCell);
        if (cx < 0 || cy < 0 || cx >= _gridW || cy >= _gridH)
            return false;
        int cell = cy * _gridW + cx;
        for (int k = _cellStart[cell]; k < _cellStart[cell + 1]; k++)
        {
            int tri = _cellTriangles[k];
            var piece = _pieces[_trianglePiece[tri]];
            if (!piece.Visible || (ignore is not null && ignore(piece)))
                continue;
            int i = tri * 3;
            if (Polygons.InTriangle(_vertices[_indices[i]].Position, _vertices[_indices[i + 1]].Position, _vertices[_indices[i + 2]].Position, p))
                return true;
        }
        return false;
    }

    // =====================================================================================================
    // Construction
    // =====================================================================================================

    /// <summary>
    /// Layers (see <see cref="SurfacePiece.Layer"/>). <see cref="LayerApronFill"/>: the inferred apron
    /// (<see cref="ApronInference"/>), under everything mapped.
    /// </summary>
    public const int LayerApronFill = 0, LayerRunwayShoulder = 1, LayerTaxiwayShoulder = 2, LayerBlastPad = 3, LayerApron = 4, LayerFillet = 5,
        LayerTaxiway = 6, TaxiwayLayers = 5, LayerLine = 11, LineLayers = 2, LayerHolding = 13, LayerRunway = 14;

    public static PavementGeometry Build(AirportLayout layout)
    {
        var g = new PavementGeometry();
        g.AddElements(layout);
        var features = layout.Features;
        var aprons = features.Aprons;
        foreach (var (apron, index) in aprons.Select((a, i) => (a, i)))
            g.AddApron(apron, index, LayerApron);
        foreach (var (fill, index) in ApronInference.Infer(features, StandEnvelope.Of(features)).Select((a, i) => (a, i)))
            g.AddApron(fill, aprons.Count + index, LayerApronFill);
        g.AddTaxiwayPaths(layout, features.Taxiways, aprons);
        g.AddHoldingPositions(layout, features);
        g.AddStandMarkings(features, aprons);
        g.AddServiceRoads(layout, features);
        g.Finish();
        return g;
    }

    private void AddTriangle(int a, int b, int c, int piece)
    {
        _indices.Add(a);
        _indices.Add(b);
        _indices.Add(c);
        _trianglePiece.Add(piece);
    }

    private int BeginPiece(SurfacePiece piece)
    {
        piece.FirstIndex = _indices.Count;
        _pieces.Add(piece);
        return _pieces.Count - 1;
    }

    private void EndPiece(int piece) => _pieces[piece].IndexCount = _indices.Count - _pieces[piece].FirstIndex;

    // ---- Rectangular elements ---------------------------------------------------------------------------

    private void AddElements(AirportLayout layout)
    {
        var runwayLayers = RunwayLayers(layout);
        foreach (var el in layout.Elements)
        {
            foreach (var (s0, s1, material) in MaterialRuns(layout, el))
            {
                var (kind, layer, length, halfWidth, param, flags, owner) = ElementParameters(layout, el, runwayLayers);
                int piece = BeginPiece(new SurfacePiece
                {
                    Kind = kind, Material = material, Layer = layer, Owner = owner, Length = (float)length, HalfWidth = (float)halfWidth,
                    Param = (float)param, Flags = flags,
                });
                AddRectangle(el, s0, s1, piece);
                EndPiece(piece);
            }
        }
    }

    /// <summary>Depth layer of each runway: the most important (precision, then longest) on top.</summary>
    private static int[] RunwayLayers(AirportLayout layout)
    {
        var order = Enumerable.Range(0, layout.Runways.Count)
            .OrderBy(i => layout.Runways[i].Priority).ThenBy(i => layout.Runways[i].Runway.Length).ThenByDescending(i => i).ToArray();
        var layers = new int[order.Length];
        for (int k = 0; k < order.Length; k++)
            layers[order[k]] = LayerRunway + k;
        return layers;
    }

    private static (PavementKind Kind, int Layer, double Length, double HalfWidth, double Param, int Flags, int Owner) ElementParameters(
        AirportLayout layout, PavementElement el, int[] runwayLayers)
    {
        switch (el.Kind)
        {
            case PavementKind.Runway:
                return (el.Kind, runwayLayers[el.Owner], layout.Runways[el.Owner].Runway.Length, el.OuterHalfWidth, 0, 0, el.Owner);
            case PavementKind.RunwayShoulder:
                return (el.Kind, LayerRunwayShoulder, layout.Runways[el.Owner].Runway.Length, el.OuterHalfWidth, 0, 0, el.Owner);
            case PavementKind.BlastPad:
                return (el.Kind, LayerBlastPad, layout.Runways[el.Owner].Runway.Length, el.OuterHalfWidth, 0, 0, el.Owner);
            case PavementKind.Taxiway or PavementKind.TaxiwayShoulder:
            {
                var t = layout.Taxiways[el.Owner];
                int flags = t.Role switch
                {
                    TaxiwayRole.Connector => 2,
                    TaxiwayRole.ApronLink => 3,
                    _ => 0,
                };
                int layer = el.Kind == PavementKind.TaxiwayShoulder ? LayerTaxiwayShoulder : t.Role == TaxiwayRole.Parallel ? LayerTaxiway : LayerTaxiway + 1;
                return (el.Kind, layer, t.Length, el.OuterHalfWidth, t.HoldingPosition ?? -1, flags, el.Owner);
            }
            default:
            {
                var a = layout.Aprons[el.Owner];
                return (el.Kind, LayerApron, a.Length, el.HalfWidth, a.StandSpacing, 0, el.Owner);
            }
        }
    }

    /// <summary>Material pieces of an element along its axis: concrete aprons and runway end slabs, asphalt elsewhere.</summary>
    private static IEnumerable<(double Start, double End, PavementMaterial Material)> MaterialRuns(AirportLayout layout, PavementElement el)
    {
        if (el.Kind == PavementKind.Apron)
        {
            yield return (el.Start, el.End, PavementMaterial.Concrete);
            yield break;
        }
        bool runwayKind = el.Kind is PavementKind.Runway or PavementKind.RunwayShoulder or PavementKind.BlastPad;
        var surface = runwayKind ? layout.Runways[el.Owner].Surface : PavementMaterial.Asphalt;
        if (!surface.IsPaved() || el.Kind != PavementKind.Runway)
        {
            yield return (el.Start, el.End, el.Kind == PavementKind.Runway || !surface.IsPaved() ? surface : PavementMaterial.Asphalt);
            yield break;
        }
        double c = surface == PavementMaterial.Asphalt ? layout.Runways[el.Owner].ConcreteEndLength : 0;
        if (c <= 0 || el.Length <= 2 * c)
        {
            yield return (el.Start, el.End, surface);
            yield break;
        }
        yield return (el.Start, el.Start + c, PavementMaterial.Concrete);
        yield return (el.Start + c, el.End - c, PavementMaterial.Asphalt);
        yield return (el.End - c, el.End, PavementMaterial.Concrete);
    }

    private void AddRectangle(PavementElement el, double s0, double s1, int piece)
    {
        double hw = el.HalfWidth;
        int na = Math.Max(1, (int)Math.Ceiling((s1 - s0) / CellSize));
        int nc = Math.Max(2, (int)Math.Ceiling(2 * hw / CellSize));
        int baseIndex = _vertices.Count;
        float heading = (float)el.Heading;
        for (int i = 0; i <= na; i++)
        {
            double s = s0 + (s1 - s0) * i / na;
            for (int j = 0; j <= nc; j++)
            {
                double t = el.Offset - hw + 2 * hw * j / nc;
                _vertices.Add(new SurfaceVertex(el.ToPlan(s, t), (float)s, (float)t, heading));
            }
        }
        for (int i = 0; i < na; i++)
        {
            for (int j = 0; j < nc; j++)
            {
                int a = baseIndex + i * (nc + 1) + j;
                int b = a + nc + 1;
                AddTriangle(a, b, b + 1, piece);
                AddTriangle(a, b + 1, a + 1, piece);
            }
        }
    }

    // ---- Aprons -----------------------------------------------------------------------------------------

    private void AddApron(ApronArea apron, int index, int layer)
    {
        var (v, t) = Polygons.Triangulate(apron.Outer, apron.Holes);
        if (t.Length == 0)
            return;
        (v, t) = Polygons.Refine(v, t, 25); // ≤ 25 m: the apron carries the floodlight pools per vertex
        // Slab axes along the apron's longest edge (concrete joints follow the apron, not the compass).
        double heading = DominantHeading(apron.Outer);
        var origin = apron.Outer[0];
        var axis = new PavementElement(PavementKind.Apron, origin, heading, 0, 0, 0, index);
        int piece = BeginPiece(new SurfacePiece
        {
            Kind = PavementKind.Plain, Material = apron.Material, Layer = layer, Owner = index, Length = 0, HalfWidth = 0, Param = 0,
        });
        int baseIndex = _vertices.Count;
        foreach (var p in v)
        {
            var (s, tt) = axis.ToLocal(p);
            _vertices.Add(new SurfaceVertex(p, (float)s, (float)tt, (float)heading));
        }
        for (int i = 0; i < t.Length; i += 3)
            AddTriangle(baseIndex + t[i], baseIndex + t[i + 1], baseIndex + t[i + 2], piece);
        EndPiece(piece);
    }

    private static double DominantHeading(PlanPoint[] ring)
    {
        double best = 0, heading = 0;
        for (int i = 0; i < ring.Length; i++)
        {
            var a = ring[i];
            var b = ring[(i + 1) % ring.Length];
            double d = PlanPoint.Distance(a, b);
            if (d > best)
            {
                best = d;
                heading = PlanPoint.Heading(a, b);
            }
        }
        return heading;
    }

    // ---- Taxiway paths ----------------------------------------------------------------------------------

    private sealed class Branch
    {
        public required PlanPoint Origin;
        public required PlanPoint Direction;
        public required double HalfWidth;
        public required double Available;
        public required bool IsRunway;
        public PavementMaterial Material = PavementMaterial.Asphalt;
        public double Angle => Math.Atan2(Direction.North, Direction.East);
    }

    private void AddTaxiwayPaths(AirportLayout layout, IReadOnlyList<TaxiwayPath> paths, IReadOnlyList<ApronArea> aprons)
    {
        if (paths.Count == 0)
            return;

        // 1. Split full taxiways where they cross aprons: on an apron a taxiway is a painted lane, not a strip.
        var strips = new List<(TaxiwayPath Path, PlanPoint[] Points, bool Line)>();
        foreach (var path in paths)
        {
            if (path.Points.Length < 2)
                continue;
            if (path.Kind != TaxiwayPathKind.Taxiway || aprons.Count == 0)
            {
                strips.Add((path, path.Points, path.Kind != TaxiwayPathKind.Taxiway));
                continue;
            }
            var dense = Densify(path.Points, 10);
            int start = 0;
            bool inside = OnApron(aprons, dense[0]);
            for (int i = 1; i <= dense.Length; i++)
            {
                bool now = i < dense.Length && OnApron(aprons, dense[i]);
                if (i == dense.Length || now != inside)
                {
                    int end = Math.Min(i, dense.Length - 1);
                    var part = dense[start..(end + 1)];
                    if (part.Length >= 2)
                        strips.Add((path, part, inside));
                    start = end;
                    inside = now;
                }
            }
        }

        // 2. Junctions between full strips (points shared by two or more strips), and with runways.
        var junctionKeys = new Dictionary<(long, long), List<Branch>>();
        var stripJunction = new List<(bool Start, bool End)>();
        var pointUse = new Dictionary<(long, long), int>();   // number of distinct strips through a point
        for (int k = 0; k < strips.Count; k++)
        {
            if (strips[k].Line)
                continue;
            foreach (var key in strips[k].Points.Select(Key).Distinct())
                pointUse[key] = pointUse.GetValueOrDefault(key) + 1;
        }
        bool RunwayJunction(PlanPoint[] pts, int i, out int rwy)
        {
            // A way crossing a runway has several vertices on it: only the one nearest the centre line counts.
            if (!OnRunway(layout, pts[i], out rwy))
                return false;
            double d = RunwayCrossTrack(layout, rwy, pts[i]);
            for (int j = i - 1; j <= i + 1; j += 2)
            {
                if (j >= 0 && j < pts.Length && OnRunway(layout, pts[j], out int other) && other == rwy && RunwayCrossTrack(layout, rwy, pts[j]) < d)
                    return false;
            }
            return true;
        }
        // A taxiway branch crossing a runway starts where its own centre line meets the runway's, not at the
        // perpendicular foot of its vertex: otherwise the fillet's side runs parallel to the taxiway edge but offset
        // from it, and a sliver of fillet lies in the grass on an oblique crossing.
        Branch AlongCentreline(Branch b, bool onRunway, int rwy, PlanPoint vertex)
        {
            if (!onRunway)
                return b;
            var r = layout.Runways[rwy];
            var t0 = layout.ThresholdOf(r);
            var n = PlanPoint.RightOf(r.Runway.Heading);
            double den = PlanPoint.Dot(b.Direction, n);
            if (Math.Abs(den) < 0.2)
                return b; // nearly parallel to the runway: keep the perpendicular foot
            double t = -PlanPoint.Dot(vertex - t0, n) / den;
            b.Origin = vertex + b.Direction * t;
            b.Available = Math.Max(0, b.Available - t);
            return b;
        }
        // Bends rounded first (junction vertices stay put), so the branches below see the centre lines the strips
        // are drawn along: a fillet's straight sides then lie on the strip edges instead of on a chord the curved
        // edge leaves, which left slivers of fillet in the grass.
        var rounded = new PlanPoint[strips.Count][];
        for (int k = 0; k < strips.Count; k++)
        {
            var (path, pts, line) = strips[k];
            if (line)
            {
                rounded[k] = pts;
                continue;
            }
            var fixedVertices = new bool[pts.Length];
            for (int i = 0; i < pts.Length; i++)
                fixedVertices[i] = pointUse[Key(pts[i])] > 1 || OnRunway(layout, pts[i], out _);
            rounded[k] = RoundCorners(pts, fixedVertices, Math.Max(2.5 * path.Width * 0.5, 25));
        }
        for (int k = 0; k < strips.Count; k++)
        {
            var (path, raw, line) = strips[k];
            if (line)
            {
                stripJunction.Add((false, false));
                continue;
            }
            stripJunction.Add((pointUse[Key(raw[0])] > 1 || OnRunway(layout, raw[0], out _), pointUse[Key(raw[^1])] > 1 || OnRunway(layout, raw[^1], out _)));
            double hw = path.Width * 0.5;
            var pts = rounded[k];
            for (int i = 0; i < pts.Length; i++)
            {
                var key = Key(pts[i]);
                bool runway = RunwayJunction(pts, i, out var rwy);
                if (pointUse.GetValueOrDefault(key) <= 1 && !runway)
                    continue; // interior vertex of a single path: a plain bend
                var origin = runway ? ProjectOnRunway(layout, rwy, pts[i]) : pts[i];
                if (runway)
                    key = (long.MinValue + rwy, Key(origin).Item2 ^ Key(origin).Item1);
                if (!junctionKeys.TryGetValue(key, out var branches))
                {
                    junctionKeys[key] = branches = [];
                    if (runway)
                    {
                        var r = layout.Runways[rwy];
                        var dir = PlanPoint.FromHeading(r.Runway.Heading);
                        var el = new PavementElement(PavementKind.Runway, layout.ThresholdOf(r), r.Runway.Heading, 0, r.Runway.Length, 0, rwy);
                        double along = el.ToLocal(origin).Along;
                        double rhw = r.Runway.Width * 0.5;
                        branches.Add(new Branch { Origin = origin, Direction = dir, HalfWidth = rhw, Available = r.Runway.Length - along, IsRunway = true, Material = r.Surface });
                        branches.Add(new Branch { Origin = origin, Direction = dir * -1, HalfWidth = rhw, Available = along, IsRunway = true, Material = r.Surface });
                    }
                }
                if (i > 0)
                    branches.Add(AlongCentreline(PathBranch(pts, i, -1, origin, hw, path.Material), runway, rwy, pts[i]));
                if (i < pts.Length - 1)
                    branches.Add(AlongCentreline(PathBranch(pts, i, +1, origin, hw, path.Material), runway, rwy, pts[i]));
            }
        }

        // 3. Strips: full taxiways (coloured into layers so overlapping strips never z-fight), painted lines.
        var fullIdx = Enumerable.Range(0, strips.Count).Where(i => !strips[i].Line).ToList();
        var lineIdx = Enumerable.Range(0, strips.Count).Where(i => strips[i].Line).ToList();
        var fullLayer = ColourLayers(strips, fullIdx, i => strips[i].Path.Width * 0.5, TaxiwayLayers);
        var lineLayer = ColourLayers(strips, lineIdx, _ => 1.0, LineLayers);
        for (int k = 0; k < strips.Count; k++)
        {
            var (path, pts, line) = strips[k];
            if (line)
            {
                var material = MaterialUnder(aprons, pts[pts.Length / 2]) ?? PavementMaterial.Concrete;
                AddStrip(pts, 0.25, 0, 0, PavementKind.Taxiway, material, LayerLine + lineLayer[k], k, 0);
            }
            else
            {
                double hw = path.Width * 0.5;
                var (startJ, endJ) = stripJunction[k];
                AddStrip(rounded[k], hw, startJ ? hw : 0, endJ ? hw : 0, PavementKind.Taxiway, path.Material, LayerTaxiway + fullLayer[k], k, 0);
            }
        }

        // 4. Fillets between adjacent branches at every junction.
        foreach (var branches in junctionKeys.Values)
            AddFillets(branches);
    }

    /// <summary>
    /// A junction branch along a (rounded) centre line: the direction of its first segment and how far the line
    /// stays straight (within 0.25 m of that direction), which bounds the fillets' tangent length so a fillet never
    /// runs past the point where the strip starts to curve away.
    /// </summary>
    private static Branch PathBranch(PlanPoint[] pts, int i, int step, PlanPoint origin, double hw, PavementMaterial material)
    {
        var dir = Unit(pts[i + step] - pts[i]);
        var normal = new PlanPoint(-dir.North, dir.East);
        double straight = 0;
        for (int j = i + step; j >= 0 && j < pts.Length; j += step)
        {
            var d = pts[j] - pts[i];
            if (Math.Abs(PlanPoint.Dot(d, normal)) > 0.25)
                break;
            straight = Math.Max(straight, PlanPoint.Dot(d, dir));
        }
        return new Branch { Origin = origin, Direction = dir, HalfWidth = hw, Available = straight, IsRunway = false, Material = material };
    }

    private void AddFillets(List<Branch> branches)
    {
        if (branches.Count < 2)
            return;
        branches.Sort((a, b) => a.Angle.CompareTo(b.Angle));
        for (int k = 0; k < branches.Count; k++)
        {
            var a = branches[k];
            var b = branches[(k + 1) % branches.Count];
            if (a.IsRunway && b.IsRunway)
                continue;
            if (!a.Material.IsPaved() || !b.Material.IsPaved())
                continue; // a grass or gravel taxiway meets the terrain, not an asphalt fillet
            double theta = b.Angle - a.Angle;
            if (theta <= 0)
                theta += 2 * Math.PI;
            if (branches.Count == 2 && theta > Math.PI)
                continue; // the outside of a bend between two ways
            if (theta < 10 * Math.PI / 180 || theta > 170 * Math.PI / 180)
                continue;
            // Edges facing each other: a's left edge, b's right edge.
            var na = new PlanPoint(-a.Direction.North, a.Direction.East);
            var nb = new PlanPoint(b.Direction.North, -b.Direction.East);
            var pa = a.Origin + na * a.HalfWidth;
            var pb = b.Origin + nb * b.HalfWidth;
            if (!Intersect(pa, a.Direction, pb, b.Direction, out var corner))
                continue;
            double taxiwayWidth = 2 * Math.Min(a.IsRunway ? double.MaxValue : a.HalfWidth, b.IsRunway ? double.MaxValue : b.HalfWidth);
            double radius = Math.Max(15, 1.3 * taxiwayWidth);
            double tanHalf = Math.Tan(theta / 2);
            double lt = radius / tanHalf;
            // Tangent points must stay on the branches (measured from the corner, which sits beyond the origin).
            double ca = PlanPoint.Dot(corner - a.Origin, a.Direction), cb = PlanPoint.Dot(corner - b.Origin, b.Direction);
            double maxA = Math.Min(a.Available - ca, 150) * 0.8, maxB = Math.Min(b.Available - cb, 150) * 0.8;
            lt = Math.Min(lt, Math.Min(maxA, maxB));
            if (lt < 1)
                continue;
            radius = lt * tanHalf;
            var bis = a.Direction + b.Direction;
            double bisLen = bis.Length;
            if (bisLen < 1e-6)
                continue;
            bis *= 1 / bisLen;
            var centre = corner + bis * (radius / Math.Sin(theta / 2));
            var ta = corner + a.Direction * lt;
            var tb = corner + b.Direction * lt;
            double angA = Math.Atan2(ta.North - centre.North, ta.East - centre.East);
            double angB = Math.Atan2(tb.North - centre.North, tb.East - centre.East);
            double sweep = angB - angA;
            while (sweep > Math.PI) sweep -= 2 * Math.PI;
            while (sweep < -Math.PI) sweep += 2 * Math.PI;
            int steps = Math.Max(2, (int)Math.Ceiling(Math.Abs(sweep) / (7.5 * Math.PI / 180)));
            var arc = new PlanPoint[steps + 1];
            for (int i = 0; i <= steps; i++)
            {
                double ang = angA + sweep * i / steps;
                arc[i] = centre + new PlanPoint(Math.Cos(ang), Math.Sin(ang)) * radius;
            }
            _fillets.Add(new FilletArc(arc, centre));
            var filletMaterial = a.Material == PavementMaterial.Concrete && b.Material == PavementMaterial.Concrete ? PavementMaterial.Concrete : PavementMaterial.Asphalt;
            int piece = BeginPiece(new SurfacePiece { Kind = PavementKind.Plain, Material = filletMaterial, Layer = LayerFillet });
            int c0 = _vertices.Count;
            _vertices.Add(new SurfaceVertex(corner, (float)corner.East, (float)corner.North, 0));
            foreach (var p in arc)
                _vertices.Add(new SurfaceVertex(p, (float)p.East, (float)p.North, 0));
            for (int i = 0; i < steps; i++)
            {
                // Counter-clockwise when seen from above.
                if (Polygons.Cross(corner, arc[i], arc[i + 1]) >= 0)
                    AddTriangle(c0, c0 + 1 + i, c0 + 2 + i, piece);
                else
                    AddTriangle(c0, c0 + 2 + i, c0 + 1 + i, piece);
            }
            EndPiece(piece);
        }
    }

    private static bool Intersect(PlanPoint p, PlanPoint d, PlanPoint q, PlanPoint e, out PlanPoint x)
    {
        double den = d.East * e.North - d.North * e.East;
        if (Math.Abs(den) < 1e-9)
        {
            x = default;
            return false;
        }
        var w = q - p;
        double a = (w.East * e.North - w.North * e.East) / den;
        x = p + d * a;
        return true;
    }

    /// <summary>
    /// Strip along a polyline: s = distance along it from the first point, t = ±<paramref name="hw"/>. Junction
    /// ends (<paramref name="extendStart"/>, <paramref name="extendEnd"/> &gt; 0) get a round cap of radius
    /// <paramref name="hw"/> and sharp bends (&gt; 30°, at junction nodes RoundCorners leaves alone) a round join, so
    /// the strip is exactly the buffer of its centre line. A square extension or a long miter stuck out of the
    /// other taxiway's edge as a grey shard into the grass wherever branches met at an angle; a disc of radius
    /// hw centred on another taxiway's centre line stays inside it whenever that taxiway is at least as wide.
    /// </summary>
    private void AddStrip(PlanPoint[] pts, double hw, double extendStart, double extendEnd, PavementKind kind, PavementMaterial material,
        int layer, int owner, double cross)
    {
        var dense = Densify(pts, 20);
        int n = dense.Length;
        if (n < 2)
            return;
        var s = new double[n];
        for (int i = 1; i < n; i++)
            s[i] = s[i - 1] + PlanPoint.Distance(dense[i - 1], dense[i]);
        double length = s[^1];
        if (length < 0.5)
            return;
        int piece = BeginPiece(new SurfacePiece
        {
            Kind = kind, Material = material, Layer = layer, Owner = owner, Length = (float)length, HalfWidth = (float)hw, Param = -1,
            Flags = cross > 0 ? 2 : 0, Centreline = dense,
        });
        int baseIndex = _vertices.Count;
        int rows = 0;
        var discs = new List<(PlanPoint Centre, PlanPoint Dir, double S, bool HalfBack, bool HalfForward)>();
        void Row(PlanPoint p, PlanPoint dir, double sv, double miter)
        {
            var right = new PlanPoint(dir.North, -dir.East);
            float heading = (float)Math.Atan2(dir.East, dir.North);
            _vertices.Add(new SurfaceVertex(p - right * (hw * miter), (float)sv, (float)-hw, heading));
            _vertices.Add(new SurfaceVertex(p + right * (hw * miter), (float)sv, (float)hw, heading));
            rows++;
        }
        var first = Unit(dense[1] - dense[0]);
        if (extendStart > 0)
            discs.Add((dense[0], first, 0, true, false));
        var breaks = new List<int>(); // rows after which the quad strip is interrupted (sharp bends)
        for (int i = 0; i < n; i++)
        {
            var din = i > 0 ? Unit(dense[i] - dense[i - 1]) : Unit(dense[1] - dense[0]);
            var dout = i < n - 1 ? Unit(dense[i + 1] - dense[i]) : din;
            if (PlanPoint.Dot(din, dout) < SharpBendCos)
            {
                // Sharp bend: end the incoming run square, start the outgoing one square, round join between.
                Row(dense[i], din, s[i], 1);
                breaks.Add(rows - 1);
                Row(dense[i], dout, s[i], 1);
                discs.Add((dense[i], dout, s[i], false, false));
                continue;
            }
            var tangent = Unit(din + dout);
            if (tangent.Length < 0.5)
                tangent = dout;
            double miter = 1 / Math.Max(SharpBendCos, PlanPoint.Dot(tangent, dout));
            Row(dense[i], tangent, s[i], miter);
        }
        var last = Unit(dense[^1] - dense[^2]);
        if (extendEnd > 0)
            discs.Add((dense[^1], last, length, false, true));
        for (int r = 0; r < rows - 1; r++)
        {
            if (breaks.Contains(r))
                continue;
            int a = baseIndex + 2 * r;
            AddTriangle(a, a + 2, a + 3, piece);
            AddTriangle(a, a + 3, a + 1, piece);
        }
        foreach (var (centre, dir, sv, halfBack, halfForward) in discs)
            AddDisc(centre, dir, sv, hw, halfBack, halfForward, piece);
        EndPiece(piece);
    }

    /// <summary>Cosine of the bend above which a strip gets a round join instead of a miter (30°).</summary>
    private static readonly double SharpBendCos = Math.Cos(30 * Math.PI / 180);

    /// <summary>
    /// A disc (or the half behind/ahead of <paramref name="dir"/>) of radius <paramref name="r"/> as a triangle fan,
    /// with the strip's (s, t) coordinates so markings continue across it.
    /// </summary>
    private void AddDisc(PlanPoint centre, PlanPoint dir, double s0, double r, bool halfBack, bool halfForward, int piece)
    {
        const int Segments = 16;
        var right = new PlanPoint(dir.North, -dir.East);
        float heading = (float)Math.Atan2(dir.East, dir.North);
        int c = _vertices.Count;
        _vertices.Add(new SurfaceVertex(centre, (float)s0, 0, heading));
        // φ measured from +dir towards +right: a full disc, the half behind (cos φ ≤ 0) or the half ahead.
        double from = halfBack ? Math.PI / 2 : halfForward ? -Math.PI / 2 : 0;
        double sweep = halfBack || halfForward ? Math.PI : 2 * Math.PI;
        int count = halfBack || halfForward ? Segments / 2 : Segments;
        for (int k = 0; k <= count; k++)
        {
            double phi = from + sweep * k / count;
            double along = Math.Cos(phi) * r, across = Math.Sin(phi) * r;
            _vertices.Add(new SurfaceVertex(centre + dir * along + right * across, (float)(s0 + along), (float)across, heading));
        }
        for (int k = 0; k < count; k++)
            AddTriangle(c, c + 1 + k, c + 2 + k, piece);
    }

    private static PlanPoint Unit(PlanPoint d)
    {
        double l = d.Length;
        return l > 1e-9 ? d * (1 / l) : new PlanPoint(0, 1);
    }

    /// <summary>Inserts points so no segment is longer than <paramref name="maxSegment"/> metres.</summary>
    public static PlanPoint[] Densify(PlanPoint[] pts, double maxSegment)
    {
        var list = new List<PlanPoint>(pts.Length * 2) { pts[0] };
        for (int i = 1; i < pts.Length; i++)
        {
            double d = PlanPoint.Distance(pts[i - 1], pts[i]);
            if (d < 1e-3)
                continue;
            int k = (int)Math.Ceiling(d / maxSegment);
            for (int j = 1; j <= k; j++)
                list.Add(pts[i - 1] + (pts[i] - pts[i - 1]) * ((double)j / k));
        }
        return [.. list];
    }

    /// <summary>
    /// Replaces the bends of a polyline by circular arcs of radius <paramref name="radius"/> (smaller where
    /// the segments are too short), leaving the <paramref name="fixedVertex"/> points (junctions) in place.
    /// </summary>
    public static PlanPoint[] RoundCorners(PlanPoint[] pts, bool[] fixedVertex, double radius)
    {
        if (pts.Length < 3)
            return pts;
        var result = new List<PlanPoint>(pts.Length * 2) { pts[0] };
        for (int i = 1; i < pts.Length - 1; i++)
        {
            var u = pts[i] - pts[i - 1];
            var w = pts[i + 1] - pts[i];
            double lu = u.Length, lw = w.Length;
            if (fixedVertex[i] || lu < 1e-3 || lw < 1e-3)
            {
                result.Add(pts[i]);
                continue;
            }
            u *= 1 / lu;
            w *= 1 / lw;
            double cross = u.East * w.North - u.North * w.East;
            double phi = Math.Acos(Math.Clamp(PlanPoint.Dot(u, w), -1, 1));
            if (phi < 3 * Math.PI / 180 || phi > 170 * Math.PI / 180)
            {
                result.Add(pts[i]);
                continue;
            }
            double tanHalf = Math.Tan(phi / 2);
            double lt = Math.Min(radius * tanHalf, 0.45 * Math.Min(lu, lw));
            double r = lt / tanHalf;
            var t1 = pts[i] - u * lt;
            var t2 = pts[i] + w * lt;
            var normal = cross > 0 ? new PlanPoint(-u.North, u.East) : new PlanPoint(u.North, -u.East);
            var centre = t1 + normal * r;
            double a1 = Math.Atan2(t1.North - centre.North, t1.East - centre.East);
            double a2 = Math.Atan2(t2.North - centre.North, t2.East - centre.East);
            double sweep = a2 - a1;
            while (sweep > Math.PI) sweep -= 2 * Math.PI;
            while (sweep < -Math.PI) sweep += 2 * Math.PI;
            int steps = Math.Max(1, (int)Math.Ceiling(Math.Abs(sweep) / (7.5 * Math.PI / 180)));
            for (int k = 0; k <= steps; k++)
            {
                double a = a1 + sweep * k / steps;
                result.Add(centre + new PlanPoint(Math.Cos(a), Math.Sin(a)) * r);
            }
        }
        result.Add(pts[^1]);
        return [.. result];
    }

    /// <summary>
    /// Greedy colouring of strips into <paramref name="layers"/> depth layers so that strips that overlap get
    /// different layers (longest first). Overlap is tested on sample points every 5 m.
    /// </summary>
    private static int[] ColourLayers(List<(TaxiwayPath Path, PlanPoint[] Points, bool Line)> strips, List<int> members, Func<int, double> halfWidth, int layers)
    {
        var colour = new int[strips.Count];
        if (members.Count == 0)
            return colour;
        const double Cell = 30;
        var hash = new Dictionary<(int, int), List<int>>();
        var samples = new Dictionary<int, PlanPoint[]>();
        foreach (int m in members)
        {
            var dense = Densify(strips[m].Points, 5);
            samples[m] = dense;
            foreach (var p in dense)
            {
                var key = ((int)Math.Floor(p.East / Cell), (int)Math.Floor(p.North / Cell));
                if (!hash.TryGetValue(key, out var list))
                    hash[key] = list = [];
                if (list.Count == 0 || list[^1] != m)
                    list.Add(m);
            }
        }
        var order = members.OrderByDescending(m => samples[m].Length).ToList();
        var assigned = new Dictionary<int, int>();
        foreach (int m in order)
        {
            var used = new HashSet<int>();
            double hw = halfWidth(m);
            foreach (var p in samples[m])
            {
                int cx = (int)Math.Floor(p.East / Cell), cy = (int)Math.Floor(p.North / Cell);
                for (int dy = -1; dy <= 1; dy++)
                {
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        if (!hash.TryGetValue((cx + dx, cy + dy), out var list))
                            continue;
                        foreach (int o in list)
                        {
                            if (o == m || !assigned.TryGetValue(o, out int c) || used.Contains(c))
                                continue;
                            double reach = hw + halfWidth(o) + 1;
                            if (Polygons.DistanceToEdges(strips[o].Points, p, closed: false) < reach)
                                used.Add(c);
                        }
                    }
                }
            }
            int pick = 0;
            while (pick < layers - 1 && used.Contains(pick))
                pick++;
            assigned[m] = pick;
            colour[m] = pick;
        }
        return colour;
    }

    private static (long, long) Key(PlanPoint p) => ((long)Math.Round(p.East * 4), (long)Math.Round(p.North * 4));

    private static bool OnApron(IReadOnlyList<ApronArea> aprons, PlanPoint p)
    {
        foreach (var a in aprons)
        {
            if (Polygons.Contains(a.Outer, a.Holes, p))
                return true;
        }
        return false;
    }

    // ---- Service roads -------------------------------------------------------------------------------------

    /// <summary>
    /// Service roads inside the aerodrome (OSM <c>highway=service</c>): plain asphalt at the apron layer, the stretches
    /// that run across aprons (marked lanes there, not asphalt strips) or over runways and their shoulders left out.
    /// </summary>
    private void AddServiceRoads(AirportLayout layout, AirportFeatures features)
    {
        var runways = layout.Runways.Select(r =>
        {
            var t = layout.ThresholdOf(r);
            return (A: t, B: t + PlanPoint.FromHeading(r.Runway.Heading) * r.Runway.Length, Half: r.Runway.Width * 0.5 + r.ShoulderWidth + 3);
        }).ToArray();
        bool Covered(PlanPoint p)
        {
            foreach (var (a, b, half) in runways)
            {
                if (Polygons.DistanceToSegment(p, a, b) < half)
                    return true;
            }
            foreach (var apron in features.Aprons)
            {
                if (Polygons.Contains(apron.Outer, apron.Holes, p))
                    return true;
            }
            return false;
        }
        int index = 0;
        foreach (var road in features.ServiceRoads)
        {
            // Probed every 5 m for the stretches to leave out; each stretch keeps only the road's own vertices and its
            // two ends (a 5 m polyline made 22 000 triangles of round joins at SBGR, all shaded as pavement).
            var run = new List<PlanPoint>();
            void Flush()
            {
                if (run.Count >= 2 && Length(run) >= 2 * road.Width)
                    AddStrip([.. run], road.Width * 0.5, 0, 0, PavementKind.Plain, PavementMaterial.Asphalt, LayerApron, index++, 0);
                run.Clear();
            }
            for (int i = 0; i < road.Points.Length; i++)
            {
                if (i > 0)
                {
                    var a = road.Points[i - 1];
                    var b = road.Points[i];
                    int steps = Math.Max(1, (int)Math.Ceiling(PlanPoint.Distance(a, b) / 5));
                    for (int k = 1; k < steps; k++)
                    {
                        var p = a + (b - a) * ((double)k / steps);
                        bool covered = Covered(p);
                        if (covered && run.Count > 0)
                        {
                            run.Add(p);
                            Flush();
                        }
                        else if (!covered && run.Count == 0)
                            run.Add(p);
                    }
                }
                var v = road.Points[i];
                if (!Covered(v))
                    run.Add(v);
                else if (run.Count > 0)
                    Flush();
            }
            Flush();
        }

        static double Length(List<PlanPoint> line)
        {
            double sum = 0;
            for (int i = 1; i < line.Count; i++)
                sum += PlanPoint.Distance(line[i - 1], line[i]);
            return sum;
        }
    }

    // ---- Stand markings ------------------------------------------------------------------------------------

    /// <summary>Stop line length across the lead-in, m (Annex 14 5.2.13: across the lead-in, ≥ 6 m for nose-wheel stops; 3 m each side).</summary>
    public const double StopLineHalfLength = 3;

    /// <summary>Stand identification: character height and the distance of the text from the stop line, m.</summary>
    public const double StandTextHeight = 2.4, StandTextSetback = 9;

    /// <summary>Length of a lead-in line drawn for stands OSM maps as a node only, m.</summary>
    public const double SynthesisedLeadIn = 50;

    /// <summary>
    /// Stand markings (ICAO Annex 14 Vol I 5.2.13; Aerodrome Design Manual Part 4) at every OSM parking position
    /// with a reference on a mapped apron: a yellow stop line across the lead-in at the nose-wheel stop, the stand
    /// identification painted on the lead-in short of it (read by the pilot taxiing in), and a lead-in line where
    /// OSM gives the stand as a node without one. Strokes are 0.3 m wide (two painted 0.15 m lines side by side).
    /// </summary>
    private void AddStandMarkings(AirportFeatures features, IReadOnlyList<ApronArea> aprons)
    {
        if (aprons.Count == 0)
            return;
        var leadInEnds = features.Taxiways.Where(t => t.Kind == TaxiwayPathKind.LeadIn && t.Points.Length >= 2)
            .SelectMany(t => new[] { t.Points[0], t.Points[^1] }).ToList();
        int index = 0;
        foreach (var s in features.Stands)
        {
            index++;
            if (s.Kind != StandKind.ParkingPosition)
                continue;
            var material = MaterialUnder(aprons, s.Position);
            if (material is not { } m || !m.IsPaved())
                continue;
            var fwd = PlanPoint.FromHeading(s.Heading);
            var right = PlanPoint.RightOf(s.Heading);
            Stroke(s.Position - right * StopLineHalfLength, s.Position + right * StopLineHalfLength, m, index);
            if (!leadInEnds.Any(e => PlanPoint.Distance(e, s.Position) < 6))
                AddStrip([s.Position - fwd * SynthesisedLeadIn, s.Position], 0.25, 0, 0, PavementKind.Taxiway, m, LayerLine + 1, index, 0);
            var text = s.Ref.Trim().ToUpperInvariant();
            if (text.Length is > 0 and <= 5)
                AddText(text, s.Position - fwd * StandTextSetback, fwd, right, StandTextHeight, m, index);
        }
    }

    /// <summary>Paints <paramref name="text"/> with the stroke font, centred on <paramref name="baseCentre"/> (bottom of the line), reading along <paramref name="up"/>.</summary>
    private void AddText(string text, PlanPoint baseCentre, PlanPoint up, PlanPoint right, double height, PavementMaterial material, int owner)
    {
        double unit = height / 2;                 // glyph box 1 × 2 units
        double advance = 1.5 * unit;
        double width = text.Length * advance - 0.5 * unit;
        double x0 = -width / 2;
        for (int c = 0; c < text.Length; c++)
        {
            if (!StrokeFont.Glyphs.TryGetValue(text[c], out var strokes))
                continue;
            foreach (var stroke in strokes)
            {
                for (int i = 1; i < stroke.Length; i++)
                {
                    PlanPoint P((double X, double Y) g) => baseCentre + right * (x0 + c * advance + g.X * unit) + up * (g.Y * unit);
                    Stroke(P(stroke[i - 1]), P(stroke[i]), material, owner);
                }
            }
        }
    }

    /// <summary>One 0.3 m wide painted segment (two adjacent 0.15 m lines), extended by half a width at both ends so corners close.</summary>
    private void Stroke(PlanPoint a, PlanPoint b, PavementMaterial material, int owner)
    {
        double len = PlanPoint.Distance(a, b);
        if (len < 1e-3)
            return;
        var dir = (b - a) * (1 / len);
        var n = new PlanPoint(dir.North, -dir.East) * 0.075;
        a -= dir * 0.15;
        b += dir * 0.15;
        AddStrip([a + n, b + n], 0.25, 0, 0, PavementKind.Taxiway, material, LayerLine + 1, owner, 0);
        AddStrip([a - n, b - n], 0.25, 0, 0, PavementKind.Taxiway, material, LayerLine + 1, owner, 0);
    }

    private static PavementMaterial? MaterialUnder(IReadOnlyList<ApronArea> aprons, PlanPoint p)
    {
        foreach (var a in aprons)
        {
            if (Polygons.Contains(a.Outer, a.Holes, p))
                return a.Material;
        }
        return null;
    }

    /// <summary>True when a point lies on a runway's paved width (index of the runway in <paramref name="runway"/>).</summary>
    private static bool OnRunway(AirportLayout layout, PlanPoint p, out int runway)
    {
        for (int i = 0; i < layout.Runways.Count; i++)
        {
            var r = layout.Runways[i];
            if (!r.Surface.IsPaved())
                continue;
            var el = new PavementElement(PavementKind.Runway, layout.ThresholdOf(r), r.Runway.Heading, 0, r.Runway.Length, r.Runway.Width * 0.5, i);
            if (el.Contains(p, 1.0))
            {
                runway = i;
                return true;
            }
        }
        runway = -1;
        return false;
    }

    private static double RunwayCrossTrack(AirportLayout layout, int runway, PlanPoint p)
    {
        var r = layout.Runways[runway];
        var el = new PavementElement(PavementKind.Runway, layout.ThresholdOf(r), r.Runway.Heading, 0, r.Runway.Length, 0, runway);
        return Math.Abs(el.ToLocal(p).Across);
    }

    private static PlanPoint ProjectOnRunway(AirportLayout layout, int runway, PlanPoint p)
    {
        var r = layout.Runways[runway];
        var el = new PavementElement(PavementKind.Runway, layout.ThresholdOf(r), r.Runway.Heading, 0, r.Runway.Length, 0, runway);
        return el.ToPlan(el.ToLocal(p).Along, 0);
    }

    // ---- Holding positions ------------------------------------------------------------------------------

    private void AddHoldingPositions(AirportLayout layout, AirportFeatures features)
    {
        foreach (var hp in features.HoldingPoints)
        {
            if (string.Equals(hp.Type, "intermediate", StringComparison.OrdinalIgnoreCase))
                continue;
            // The taxiway the holding position is on: nearest full taxiway centre line within 15 m.
            TaxiwayPath? best = null;
            double bestD = 15;
            foreach (var path in features.Taxiways)
            {
                if (path.Kind != TaxiwayPathKind.Taxiway)
                    continue;
                double d = Polygons.DistanceToEdges(path.Points, hp.Position, closed: false);
                if (d < bestD)
                {
                    bestD = d;
                    best = path;
                }
            }
            if (best is null || layout.Runways.Count == 0)
                continue;
            var (point, tangent) = ClosestOnPolyline(best.Points, hp.Position);
            // Orient away from the nearest runway centre line.
            double dPlus = NearestRunwayDistance(layout, point + tangent * 10);
            double dMinus = NearestRunwayDistance(layout, point - tangent * 10);
            if (double.IsInfinity(dPlus) || dPlus > 400)
                continue;
            var away = dPlus >= dMinus ? tangent : tangent * -1;
            double heading = Math.Atan2(away.East, away.North);
            double hw = best.Width * 0.5;
            _holdingBars.Add(new HoldingBar(point, heading, best.Width));
            // A 4 m patch on top of the taxiway: lines at 1.5–2.55 m of its local s, runway at s < 0.
            var el = new PavementElement(PavementKind.Taxiway, point - away * 1.5, heading, 0, 4, hw, 0);
            int piece = BeginPiece(new SurfacePiece
            {
                Kind = PavementKind.Taxiway, Material = best.Material, Layer = LayerHolding, Owner = 0, Length = 4, HalfWidth = (float)hw, Param = 1.5f,
            });
            AddRectangle(el, 0, 4, piece);
            EndPiece(piece);
        }
    }

    private static double NearestRunwayDistance(AirportLayout layout, PlanPoint p)
    {
        double best = double.PositiveInfinity;
        foreach (var r in layout.Runways)
        {
            var a = layout.ThresholdOf(r);
            var b = a + PlanPoint.FromHeading(r.Runway.Heading) * r.Runway.Length;
            best = Math.Min(best, Polygons.DistanceToSegment(p, a, b));
        }
        return best;
    }

    /// <summary>Closest point of a polyline to <paramref name="p"/> and the unit tangent there.</summary>
    public static (PlanPoint Point, PlanPoint Tangent) ClosestOnPolyline(PlanPoint[] pts, PlanPoint p)
    {
        double best = double.MaxValue;
        var point = pts[0];
        var tangent = new PlanPoint(0, 1);
        for (int i = 1; i < pts.Length; i++)
        {
            var a = pts[i - 1];
            var ab = pts[i] - a;
            double len2 = PlanPoint.Dot(ab, ab);
            if (len2 < 1e-9)
                continue;
            double h = Math.Clamp(PlanPoint.Dot(p - a, ab) / len2, 0, 1);
            var q = a + ab * h;
            double d = PlanPoint.Distance(p, q);
            if (d < best)
            {
                best = d;
                point = q;
                tangent = ab * (1 / Math.Sqrt(len2));
            }
        }
        return (point, tangent);
    }

    // ---- Spatial index ----------------------------------------------------------------------------------

    private void Finish()
    {
        if (_vertices.Count == 0)
        {
            _gridW = _gridH = 1;
            _cellStart = new int[2];
            Bounds = (default, default);
            return;
        }
        double minE = double.MaxValue, minN = double.MaxValue, maxE = double.MinValue, maxN = double.MinValue;
        foreach (var v in _vertices)
        {
            minE = Math.Min(minE, v.Position.East);
            minN = Math.Min(minN, v.Position.North);
            maxE = Math.Max(maxE, v.Position.East);
            maxN = Math.Max(maxN, v.Position.North);
        }
        Bounds = (new PlanPoint(minE, minN), new PlanPoint(maxE, maxN));
        _gridMin = new PlanPoint(minE - 1, minN - 1);
        _gridW = Math.Max(1, (int)Math.Ceiling((maxE - minE + 2) / GridCell));
        _gridH = Math.Max(1, (int)Math.Ceiling((maxN - minN + 2) / GridCell));
        var counts = new int[_gridW * _gridH + 1];
        int triangles = _indices.Count / 3;
        // Two passes: count, then fill (bounding-box binning; the exact test happens at query time).
        for (int pass = 0; pass < 2; pass++)
        {
            int[]? cursor = pass == 1 ? (int[])_cellStart.Clone() : null;
            for (int t = 0; t < triangles; t++)
            {
                var a = _vertices[_indices[3 * t]].Position;
                var b = _vertices[_indices[3 * t + 1]].Position;
                var c = _vertices[_indices[3 * t + 2]].Position;
                int x0 = Cell(Math.Min(a.East, Math.Min(b.East, c.East)) - _gridMin.East, _gridW);
                int x1 = Cell(Math.Max(a.East, Math.Max(b.East, c.East)) - _gridMin.East, _gridW);
                int y0 = Cell(Math.Min(a.North, Math.Min(b.North, c.North)) - _gridMin.North, _gridH);
                int y1 = Cell(Math.Max(a.North, Math.Max(b.North, c.North)) - _gridMin.North, _gridH);
                for (int y = y0; y <= y1; y++)
                {
                    for (int x = x0; x <= x1; x++)
                    {
                        int cell = y * _gridW + x;
                        if (pass == 0)
                            counts[cell + 1]++;
                        else
                            _cellTriangles[cursor![cell]++] = t;
                    }
                }
            }
            if (pass == 0)
            {
                for (int i = 0; i < _gridW * _gridH; i++)
                    counts[i + 1] += counts[i];
                _cellStart = counts;
                _cellTriangles = new int[counts[^1]];
            }
        }
    }

    private static int Cell(double offset, int count) => Math.Clamp((int)Math.Floor(offset / GridCell), 0, count - 1);
}
