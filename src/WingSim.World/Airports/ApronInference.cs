using WingSim.World.Airports.Geometry;

namespace WingSim.World.Airports;

/// <summary>
/// The paved apron that OSM's apron polygons leave out. Around a terminal everything an aircraft or a ground vehicle
/// reaches is paved: the stands (the aircraft and its clearance, <see cref="StandEnvelope"/>), the gap between the
/// stand heads and the pier, the service lanes and equipment areas between stands. Mappers often draw only part of it
/// (SBGR: aprons hugging the piers, the stands themselves out in the "grass"), so the stands showed grass under and
/// around the parked aircraft.
/// <para>
/// Inference: per cluster of stands, the aprons, the buildings, the stand envelopes and the apron taxilanes (23 m wide)
/// are rasterised (2 m) and closed
/// morphologically — dilated, then eroded, by <see cref="ClosingRadius"/> through exact distance transforms — which
/// fills every hole and sliver narrower than twice the radius between them (stand to stand, stand to pier, apron to
/// apron) and nothing wider (the grass between a taxiway and the runway stays grass). The result, less the inside of
/// the buildings, is traced into polygons (cell boundaries, simplified to one cell, which straightens the raster staircase) and paved as
/// concrete at the lowest pavement layer, under everything mapped.
/// </para>
/// </summary>
public static class ApronInference
{
    /// <summary>Closing radius, m: gaps up to twice this wide are paved.</summary>
    public const double ClosingRadius = 20;

    /// <summary>Raster cell, m, and the largest raster side (a bigger cluster gets coarser cells).</summary>
    public const double Cell = 2;

    public const int MaxSize = 2048;

    /// <summary>Stands closer than this belong to one cluster (one raster), m.</summary>
    public const double ClusterLink = 400;

    /// <summary>Half width of the apron paved along a taxilane, m (code E taxiway, 23 m).</summary>
    public const double TaxilaneHalfWidth = 11.5;

    /// <summary>Tolerance of the outline simplification, m, and the smallest area kept, m².</summary>
    public const double Simplify = Cell, MinArea = 60;

    /// <summary>The inferred aprons (outer ring and holes, concrete), empty without stands.</summary>
    public static List<ApronArea> Infer(AirportFeatures features, IReadOnlyList<StandEnvelope> stands)
    {
        ArgumentNullException.ThrowIfNull(features);
        ArgumentNullException.ThrowIfNull(stands);
        var result = new List<ApronArea>();
        foreach (var cluster in Clusters(stands))
            result.AddRange(InferCluster(features, cluster));
        return result;
    }

    private static List<List<StandEnvelope>> Clusters(IReadOnlyList<StandEnvelope> stands)
    {
        var parent = Enumerable.Range(0, stands.Count).ToArray();
        int Find(int i)
        {
            while (parent[i] != i)
                i = parent[i] = parent[parent[i]];
            return i;
        }
        for (int i = 0; i < stands.Count; i++)
        {
            for (int j = i + 1; j < stands.Count; j++)
            {
                if (PlanPoint.Distance(stands[i].Stop, stands[j].Stop) < ClusterLink)
                    parent[Find(i)] = Find(j);
            }
        }
        return [.. Enumerable.Range(0, stands.Count).GroupBy(Find).Select(g => g.Select(i => stands[i]).ToList())];
    }

    private static List<ApronArea> InferCluster(AirportFeatures features, List<StandEnvelope> stands)
    {
        double minE = double.MaxValue, minN = double.MaxValue, maxE = double.MinValue, maxN = double.MinValue;
        foreach (var s in stands)
        {
            foreach (var p in s.Polygon)
            {
                minE = Math.Min(minE, p.East); maxE = Math.Max(maxE, p.East);
                minN = Math.Min(minN, p.North); maxN = Math.Max(maxN, p.North);
            }
        }
        double margin = 3 * ClosingRadius;
        minE -= margin; minN -= margin; maxE += margin; maxN += margin;
        double extent = Math.Max(maxE - minE, maxN - minN);
        double cell = Math.Max(Cell, extent / MaxSize);
        int n = (int)Math.Ceiling(extent / cell);
        var min = new PlanPoint(minE, minN);
        bool Near(PlanPoint[] ring) => ring.Any(p => p.East >= minE && p.East <= maxE && p.North >= minN && p.North <= maxN);
        var aprons = features.Aprons.Where(a => Near(a.Outer)).ToList();
        var buildings = features.Buildings.Where(b => b.Kind is not BuildingKind.JetBridge && b.Footprint.Length >= 3 && Near(b.Footprint)).ToList();
        var taxilanes = features.Taxiways.Where(t => t.Kind == TaxiwayPathKind.Taxilane && t.Points.Length >= 2 && Near(t.Points)).ToList();

        // Mapped surfaces and buildings (kept out of the fill, deep inside), then with the stands (what is closed).
        // Each outline rasterised on its own by the even-odd rule (aprons with their holes; robust to OSM's
        // self-intersecting footprints, which a triangulation spills beyond their edges). Only the inside of the
        // buildings is left out of the fill: under the mapped aprons it is hidden (and not shaded, see PavementRenderer),
        // and it covers the slits narrower than a cell that OSM outlines leave between apron pieces and along piers.
        void Mapped(DistanceField.Coverage c)
        {
            foreach (var a in aprons)
                c.Rings([a.Outer, .. a.Holes]);
            foreach (var b in buildings)
                c.Rings([b.Footprint]);
        }
        var hard = DistanceField.Build(min, cell, n, c =>
        {
            foreach (var b in buildings)
                c.Rings([b.Footprint]);
        });
        var union = DistanceField.Build(min, cell, n, c =>
        {
            Mapped(c);
            foreach (var s in stands)
                c.Rings([s.Polygon]);
            // Apron taxilanes run on apron by definition (OSM gives the painted line's width): code E taxiway width.
            foreach (var t in taxilanes)
            {
                for (int i = 1; i < t.Points.Length; i++)
                {
                    var a = t.Points[i - 1];
                    var b = t.Points[i];
                    double len = PlanPoint.Distance(a, b);
                    if (len < 1e-6)
                        continue;
                    var side = new PlanPoint(-(b - a).North, (b - a).East) * (TaxilaneHalfWidth / len);
                    c.Rings([[a - side, b - side, b + side, a + side]]);
                }
            }
        });
        var u = union.Values;
        var dilated = new bool[n * n];
        for (int i = 0; i < dilated.Length; i++)
            dilated[i] = u[i] <= ClosingRadius;
        var d2 = DistanceField.FromMask(min, cell, n, dilated).Values;
        var h = hard.Values;
        var fill = new bool[n * n];
        for (int i = 0; i < fill.Length; i++)
            fill[i] = d2[i] <= -(ClosingRadius - cell) && !(h[i] < -3);

        // Outlines → polygons with holes.
        var rings = Trace(fill, n).Select(r => Simplified(r.Select(q => new PlanPoint(min.East + q.X * cell, min.North + q.Y * cell)).ToList())).ToList();
        var outers = rings.Where(r => r.Length >= 3 && Polygons.SignedArea(r) >= MinArea).ToList();
        var holes = rings.Where(r => r.Length >= 3 && Polygons.SignedArea(r) < 0).ToList();
        // Each hole belongs to the smallest outline containing it: an island of fill in a courtyard (a hole of a larger
        // outline) has holes of its own, which the larger outline must not get as holes inside its hole.
        var mine = outers.Select(_ => new List<PlanPoint[]>()).ToList();
        var areas = outers.Select(o => Polygons.SignedArea(o)).ToList();
        foreach (var hole in holes)
        {
            int best = -1;
            for (int i = 0; i < outers.Count; i++)
            {
                if (Polygons.Contains(outers[i], hole[0]) && (best < 0 || areas[i] < areas[best]))
                    best = i;
            }
            if (best >= 0)
                mine[best].Add(hole);
        }
        return [.. outers.Select((outer, i) => new ApronArea(outer, [.. mine[i]], PavementMaterial.Concrete, "inferred"))];
    }

    /// <summary>
    /// The boundary loops of a mask (row-major, row 0 south) on the cell-corner lattice, with the filled cells on the
    /// left: outer boundaries counter-clockwise, holes clockwise. At a corner where two filled cells touch diagonally
    /// the loop turns left, so they part (4-connected regions) and no loop crosses itself.
    /// </summary>
    public static List<List<(int X, int Y)>> Trace(bool[] mask, int n)
    {
        ArgumentNullException.ThrowIfNull(mask);
        bool At(int x, int y) => x >= 0 && y >= 0 && x < n && y < n && mask[y * n + x];
        var from = new List<(int X, int Y)>();
        var to = new List<(int X, int Y)>();
        var outgoing = new Dictionary<(int, int), List<int>>();
        void Edge((int, int) a, (int, int) b)
        {
            int e = from.Count;
            from.Add(a);
            to.Add(b);
            if (!outgoing.TryGetValue(a, out var list))
                outgoing[a] = list = [];
            list.Add(e);
        }
        for (int y = 0; y < n; y++)
        {
            for (int x = 0; x < n; x++)
            {
                if (!mask[y * n + x])
                    continue;
                if (!At(x, y - 1))
                    Edge((x, y), (x + 1, y));
                if (!At(x + 1, y))
                    Edge((x + 1, y), (x + 1, y + 1));
                if (!At(x, y + 1))
                    Edge((x + 1, y + 1), (x, y + 1));
                if (!At(x - 1, y))
                    Edge((x, y + 1), (x, y));
            }
        }
        var used = new bool[from.Count];
        var loops = new List<List<(int, int)>>();
        for (int start = 0; start < from.Count; start++)
        {
            if (used[start])
                continue;
            var loop = new List<(int, int)>();
            int e = start;
            while (!used[e])
            {
                used[e] = true;
                loop.Add(from[e]);
                var v = to[e];
                int next = -1;
                (int dx, int dy) dir = (to[e].X - from[e].X, to[e].Y - from[e].Y);
                foreach (int c in outgoing[v])
                {
                    if (used[c] && c != start)
                        continue;
                    if (next < 0)
                    {
                        next = c;
                        continue;
                    }
                    // Two ways on: take the left turn.
                    (int dx, int dy) dc = (to[c].X - from[c].X, to[c].Y - from[c].Y);
                    if (dir.dx * dc.dy - dir.dy * dc.dx > 0)
                        next = c;
                }
                if (next < 0 || next == start)
                    break;
                e = next;
            }
            if (loop.Count >= 4)
                loops.Add(loop);
        }
        return loops;
    }

    /// <summary>A traced loop without its collinear points, then Douglas–Peucker to <see cref="Simplify"/>.</summary>
    private static PlanPoint[] Simplified(List<PlanPoint> ring)
    {
        var corners = new List<PlanPoint>();
        for (int i = 0; i < ring.Count; i++)
        {
            var a = ring[(i + ring.Count - 1) % ring.Count];
            var b = ring[i];
            var c = ring[(i + 1) % ring.Count];
            if (Math.Abs(Polygons.Cross(a, b, c)) > 1e-9)
                corners.Add(b);
        }
        if (corners.Count < 4)
            return [.. corners];
        // Split the closed ring at its two mutually farthest corners (from the first one), simplify both halves.
        int far = 0;
        for (int i = 1; i < corners.Count; i++)
        {
            if (PlanPoint.Distance(corners[0], corners[i]) > PlanPoint.Distance(corners[0], corners[far]))
                far = i;
        }
        var first = DouglasPeucker(corners.GetRange(0, far + 1));
        var second = DouglasPeucker([.. corners.GetRange(far, corners.Count - far), corners[0]]);
        return [.. first.Take(first.Count - 1), .. second.Take(second.Count - 1)];
    }

    private static List<PlanPoint> DouglasPeucker(List<PlanPoint> line)
    {
        if (line.Count < 3)
            return line;
        double worst = 0;
        int index = 0;
        for (int i = 1; i < line.Count - 1; i++)
        {
            double d = Polygons.DistanceToSegment(line[i], line[0], line[^1]);
            if (d > worst)
            {
                worst = d;
                index = i;
            }
        }
        if (worst <= Simplify)
            return [line[0], line[^1]];
        var left = DouglasPeucker(line.GetRange(0, index + 1));
        var right = DouglasPeucker(line.GetRange(index, line.Count - index));
        return [.. left.Take(left.Count - 1), .. right];
    }
}
