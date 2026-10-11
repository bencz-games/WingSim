namespace WingSim.World.Airports.Geometry;

/// <summary>
/// Plane polygon utilities on the airport plan: signed area, containment, and triangulation of polygons
/// with holes by ear clipping (holes are first joined to the outer ring by bridges to a visible vertex,
/// after D. Eberly, "Triangulation by Ear Clipping", 2002). O(n²), which is ample for aprons of a few
/// hundred vertices, and it never gives up on the self-touching rings that real OSM data contains: when no
/// proper ear is left, the most convex vertex is clipped anyway.
/// </summary>
public static class Polygons
{
    /// <summary>Signed area (positive when counter-clockwise: east = x, north = y), m².</summary>
    public static double SignedArea(ReadOnlySpan<PlanPoint> ring)
    {
        double a = 0;
        for (int i = 0, j = ring.Length - 1; i < ring.Length; j = i++)
            a += (ring[j].East - ring[i].East) * (ring[j].North + ring[i].North);
        return a * 0.5;
    }

    /// <summary>Even-odd point-in-polygon test.</summary>
    public static bool Contains(ReadOnlySpan<PlanPoint> ring, PlanPoint p)
    {
        bool inside = false;
        for (int i = 0, j = ring.Length - 1; i < ring.Length; j = i++)
        {
            var a = ring[i];
            var b = ring[j];
            if ((a.North > p.North) != (b.North > p.North)
                && p.East < (b.East - a.East) * (p.North - a.North) / (b.North - a.North) + a.East)
                inside = !inside;
        }
        return inside;
    }

    /// <summary>Containment in a polygon with holes.</summary>
    public static bool Contains(PlanPoint[] outer, PlanPoint[][] holes, PlanPoint p)
    {
        if (!Contains(outer, p))
            return false;
        foreach (var h in holes)
        {
            if (Contains(h, p))
                return false;
        }
        return true;
    }

    /// <summary>Distance from a point to a polyline or ring's edges, m.</summary>
    public static double DistanceToEdges(ReadOnlySpan<PlanPoint> ring, PlanPoint p, bool closed = true)
    {
        double best = double.MaxValue;
        int n = ring.Length;
        for (int i = closed ? 0 : 1; i < n; i++)
        {
            var a = ring[i == 0 ? n - 1 : i - 1];
            var b = ring[i];
            best = Math.Min(best, DistanceToSegment(p, a, b));
        }
        return best;
    }

    /// <summary>Distance from <paramref name="p"/> to the segment <paramref name="a"/>–<paramref name="b"/>.</summary>
    public static double DistanceToSegment(PlanPoint p, PlanPoint a, PlanPoint b)
    {
        var ab = b - a;
        double len2 = PlanPoint.Dot(ab, ab);
        double h = len2 > 1e-12 ? Math.Clamp(PlanPoint.Dot(p - a, ab) / len2, 0, 1) : 0;
        return PlanPoint.Distance(p, a + ab * h);
    }

    /// <summary>Removes consecutive duplicates and a closing point equal to the first.</summary>
    public static PlanPoint[] Clean(IReadOnlyList<PlanPoint> ring, double tolerance = 0.01)
    {
        var list = new List<PlanPoint>(ring.Count);
        foreach (var p in ring)
        {
            if (list.Count == 0 || PlanPoint.Distance(list[^1], p) > tolerance)
                list.Add(p);
        }
        while (list.Count > 1 && PlanPoint.Distance(list[0], list[^1]) <= tolerance)
            list.RemoveAt(list.Count - 1);
        return [.. list];
    }

    /// <summary>
    /// Triangulates a polygon with holes. Returns the vertex list (outer then holes, as given but with the
    /// outer ring made counter-clockwise and holes clockwise) and triangle indices into it (counter-clockwise).
    /// </summary>
    public static (PlanPoint[] Vertices, int[] Triangles) Triangulate(PlanPoint[] outer, IReadOnlyList<PlanPoint[]>? holes = null)
    {
        var vertices = new List<PlanPoint>();
        var ring = new List<int>();
        var o = Clean(outer);
        if (o.Length < 3)
            return ([], []);
        if (SignedArea(o) < 0)
            Array.Reverse(o);
        foreach (var p in o)
        {
            ring.Add(vertices.Count);
            vertices.Add(p);
        }

        if (holes is { Count: > 0 })
        {
            var prepared = new List<int[]>();
            foreach (var hole in holes)
            {
                var h = Clean(hole);
                if (h.Length < 3)
                    continue;
                if (SignedArea(h) > 0)
                    Array.Reverse(h);
                var idx = new int[h.Length];
                for (int i = 0; i < h.Length; i++)
                {
                    idx[i] = vertices.Count;
                    vertices.Add(h[i]);
                }
                prepared.Add(idx);
            }
            // Join the holes from the one reaching farthest east (its bridge cannot cross the later ones).
            prepared.Sort((a, b) => MaxEast(vertices, b).CompareTo(MaxEast(vertices, a)));
            foreach (var hole in prepared)
                Bridge(vertices, ring, hole);
        }

        var triangles = new List<int>((ring.Count - 2) * 3);
        EarClip(vertices, ring, triangles);
        return ([.. vertices], [.. triangles]);
    }

    private static double MaxEast(List<PlanPoint> v, int[] ring)
    {
        double m = double.MinValue;
        foreach (int i in ring)
            m = Math.Max(m, v[i].East);
        return m;
    }

    /// <summary>Splices a hole into the outer ring through a mutually visible pair of vertices.</summary>
    private static void Bridge(List<PlanPoint> v, List<int> ring, int[] hole)
    {
        // Hole vertex farthest east.
        int hm = 0;
        for (int i = 1; i < hole.Length; i++)
        {
            if (v[hole[i]].East > v[hole[hm]].East)
                hm = i;
        }
        var m = v[hole[hm]];

        // Nearest intersection of the ray east from m with the ring.
        double bestX = double.MaxValue;
        int edge = -1;
        for (int i = 0; i < ring.Count; i++)
        {
            var a = v[ring[i]];
            var b = v[ring[(i + 1) % ring.Count]];
            if ((a.North > m.North) == (b.North > m.North) && a.North != m.North)
                continue;
            if (Math.Abs(b.North - a.North) < 1e-12)
                continue;
            double t = (m.North - a.North) / (b.North - a.North);
            if (t < 0 || t > 1)
                continue;
            double x = a.East + t * (b.East - a.East);
            if (x >= m.East && x < bestX)
            {
                bestX = x;
                edge = i;
            }
        }
        int target;
        if (edge < 0)
        {
            // Degenerate (hole outside the outer ring): bridge to the nearest ring vertex.
            target = 0;
            double best = double.MaxValue;
            for (int i = 0; i < ring.Count; i++)
            {
                double d = PlanPoint.Distance(v[ring[i]], m);
                if (d < best)
                {
                    best = d;
                    target = i;
                }
            }
        }
        else
        {
            int i0 = edge, i1 = (edge + 1) % ring.Count;
            target = v[ring[i0]].East > v[ring[i1]].East ? i0 : i1;
            var p = v[ring[target]];
            var hit = new PlanPoint(bestX, m.North);
            // A reflex vertex inside the triangle (m, hit, p) would block the bridge: take the one closest
            // in angle to the ray instead.
            double bestAngle = double.MaxValue;
            for (int i = 0; i < ring.Count; i++)
            {
                var q = v[ring[i]];
                if (i == target || !IsReflex(v, ring, i))
                    continue;
                if (!InTriangle(m, hit, p, q))
                    continue;
                double angle = Math.Abs(Math.Atan2(q.North - m.North, q.East - m.East));
                if (angle < bestAngle)
                {
                    bestAngle = angle;
                    target = i;
                }
            }
        }

        // ring: … target, hole[hm], hole[hm+1] … hole[hm], target, …
        var splice = new List<int>(hole.Length + 2);
        for (int k = 0; k <= hole.Length; k++)
            splice.Add(hole[(hm + k) % hole.Length]);
        splice.Add(ring[target]);
        ring.InsertRange(target + 1, splice);
    }

    private static bool IsReflex(List<PlanPoint> v, List<int> ring, int i)
    {
        int n = ring.Count;
        var a = v[ring[(i + n - 1) % n]];
        var b = v[ring[i]];
        var c = v[ring[(i + 1) % n]];
        return Cross(a, b, c) <= 0;
    }

    private static void EarClip(List<PlanPoint> v, List<int> ring, List<int> triangles)
    {
        var r = new List<int>(ring);
        int guard = r.Count * r.Count + 10;
        int i = 0;
        while (r.Count > 3 && guard-- > 0)
        {
            int n = r.Count;
            bool clipped = false;
            for (int k = 0; k < n; k++)
            {
                int ia = (i + k) % n, ib = (ia + 1) % n, ic = (ia + 2) % n;
                var a = v[r[ia]];
                var b = v[r[ib]];
                var c = v[r[ic]];
                if (Cross(a, b, c) <= 1e-9)
                    continue;
                bool ear = true;
                for (int j = 0; j < n && ear; j++)
                {
                    if (j == ia || j == ib || j == ic)
                        continue;
                    int vj = r[j];
                    // Bridged rings repeat vertices: a copy of a corner is not inside its own ear.
                    if (vj == r[ia] || vj == r[ib] || vj == r[ic])
                        continue;
                    var p = v[vj];
                    if (InTriangle(a, b, c, p))
                        ear = false;
                }
                if (!ear)
                    continue;
                triangles.Add(r[ia]);
                triangles.Add(r[ib]);
                triangles.Add(r[ic]);
                r.RemoveAt(ib);
                i = ia % r.Count;
                clipped = true;
                break;
            }
            if (!clipped)
            {
                // Self-touching or self-intersecting ring: clip the most convex corner to make progress.
                int best = 0;
                double bestCross = double.MinValue;
                for (int k = 0; k < n; k++)
                {
                    double c = Cross(v[r[k]], v[r[(k + 1) % n]], v[r[(k + 2) % n]]);
                    if (c > bestCross)
                    {
                        bestCross = c;
                        best = k;
                    }
                }
                int ib = (best + 1) % n;
                if (bestCross > 0)
                {
                    triangles.Add(r[best]);
                    triangles.Add(r[ib]);
                    triangles.Add(r[(best + 2) % n]);
                }
                r.RemoveAt(ib);
            }
        }
        if (r.Count == 3 && Cross(v[r[0]], v[r[1]], v[r[2]]) > 0)
        {
            triangles.Add(r[0]);
            triangles.Add(r[1]);
            triangles.Add(r[2]);
        }
    }

    /// <summary>Twice the signed area of the triangle (a, b, c): positive when counter-clockwise.</summary>
    public static double Cross(PlanPoint a, PlanPoint b, PlanPoint c) =>
        (b.East - a.East) * (c.North - a.North) - (b.North - a.North) * (c.East - a.East);

    /// <summary>True when <paramref name="p"/> lies inside or on the triangle (any winding).</summary>
    public static bool InTriangle(PlanPoint a, PlanPoint b, PlanPoint c, PlanPoint p)
    {
        double d1 = Cross(a, b, p), d2 = Cross(b, c, p), d3 = Cross(c, a, p);
        bool neg = d1 < 0 || d2 < 0 || d3 < 0;
        bool pos = d1 > 0 || d2 > 0 || d3 > 0;
        return !(neg && pos);
    }

    /// <summary>
    /// Splits triangles until every edge is at most <paramref name="maxEdge"/> metres (each split cuts the
    /// longest edge at its midpoint), so the curvature of the Earth and the height field are interpolated
    /// finely enough over large aprons.
    /// </summary>
    public static (PlanPoint[] Vertices, int[] Triangles) Refine(PlanPoint[] vertices, int[] triangles, double maxEdge)
    {
        var v = new List<PlanPoint>(vertices);
        var midpoints = new Dictionary<(int, int), int>();
        var stack = new Stack<(int, int, int)>();
        for (int t = triangles.Length - 3; t >= 0; t -= 3)
            stack.Push((triangles[t], triangles[t + 1], triangles[t + 2]));
        var result = new List<int>(triangles.Length * 2);
        double max2 = maxEdge * maxEdge;
        while (stack.Count > 0)
        {
            var (a, b, c) = stack.Pop();
            double ab = Len2(v[a], v[b]), bc = Len2(v[b], v[c]), ca = Len2(v[c], v[a]);
            double longest = Math.Max(ab, Math.Max(bc, ca));
            if (longest <= max2)
            {
                result.Add(a);
                result.Add(b);
                result.Add(c);
                continue;
            }
            if (longest == ab)
            {
                int m = Midpoint(v, midpoints, a, b);
                stack.Push((a, m, c));
                stack.Push((m, b, c));
            }
            else if (longest == bc)
            {
                int m = Midpoint(v, midpoints, b, c);
                stack.Push((a, b, m));
                stack.Push((a, m, c));
            }
            else
            {
                int m = Midpoint(v, midpoints, c, a);
                stack.Push((a, b, m));
                stack.Push((m, b, c));
            }
        }
        return ([.. v], [.. result]);
    }

    private static double Len2(PlanPoint a, PlanPoint b) => PlanPoint.Dot(b - a, b - a);

    private static int Midpoint(List<PlanPoint> v, Dictionary<(int, int), int> cache, int a, int b)
    {
        var key = a < b ? (a, b) : (b, a);
        if (cache.TryGetValue(key, out int m))
            return m;
        m = v.Count;
        v.Add((v[a] + v[b]) * 0.5);
        cache[key] = m;
        return m;
    }
}
