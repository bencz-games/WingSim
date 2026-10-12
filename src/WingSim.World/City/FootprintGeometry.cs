using WingSim.World.Airports;
using WingSim.World.Airports.Geometry;

namespace WingSim.World.City;

/// <summary>Minimum-area oriented bounding box of a footprint: centre, unit long axis, half lengths.</summary>
public readonly record struct OrientedBox(PlanPoint Centre, PlanPoint Axis, double HalfLong, double HalfShort)
{
    public PlanPoint Across => new(-Axis.North, Axis.East);
}

/// <summary>Plane geometry of footprints in local metres (east, north) about a reference point.</summary>
public static class FootprintGeometry
{
    private const double MetresPerDegree = 6_371_008.8 * Math.PI / 180;

    /// <summary>
    /// Local east/north metres of geodetic points about (<paramref name="lat0"/>, <paramref name="lon0"/>), by the
    /// local equirectangular projection: within a 2.5 km city tile its distortion is below 1e-4 (area and angles
    /// for the height rules and triangulation; the mesh places every vertex exactly through ECEF).
    /// </summary>
    public static PlanPoint ToLocal(double lat, double lon, double lat0, double lon0) =>
        new((lon - lon0) * MetresPerDegree * Math.Cos(lat0 * Math.PI / 180), (lat - lat0) * MetresPerDegree);

    /// <summary>Inverse of <see cref="ToLocal"/>.</summary>
    public static (double Lat, double Lon) ToGeodetic(PlanPoint p, double lat0, double lon0) =>
        (lat0 + p.North / MetresPerDegree, lon0 + p.East / (MetresPerDegree * Math.Cos(lat0 * Math.PI / 180)));

    /// <summary>Area of an outer ring minus its holes, m² (rings in any winding).</summary>
    public static double Area(PlanPoint[] outer, IReadOnlyList<PlanPoint[]>? holes = null)
    {
        ArgumentNullException.ThrowIfNull(outer);
        double a = Math.Abs(Polygons.SignedArea(outer));
        if (holes is not null)
        {
            foreach (var h in holes)
                a -= Math.Abs(Polygons.SignedArea(h));
        }
        return Math.Max(0, a);
    }

    /// <summary>Area centroid of a ring (vertex mean for degenerate rings).</summary>
    public static PlanPoint Centroid(ReadOnlySpan<PlanPoint> ring)
    {
        double a = 0, cx = 0, cy = 0;
        for (int i = 0, j = ring.Length - 1; i < ring.Length; j = i++)
        {
            double cross = ring[j].East * ring[i].North - ring[i].East * ring[j].North;
            a += cross;
            cx += (ring[j].East + ring[i].East) * cross;
            cy += (ring[j].North + ring[i].North) * cross;
        }
        if (Math.Abs(a) < 1e-9)
        {
            double sx = 0, sy = 0;
            foreach (var p in ring)
            {
                sx += p.East;
                sy += p.North;
            }
            return ring.Length == 0 ? default : new PlanPoint(sx / ring.Length, sy / ring.Length);
        }
        return new PlanPoint(cx / (3 * a), cy / (3 * a));
    }

    /// <summary>
    /// The minimum-area box aligned with one of the ring's edges (the minimum-area enclosing rectangle has a side
    /// collinear with a hull edge; trying every polygon edge finds it for the convex and nearly convex footprints
    /// that buildings are). O(n²), capped at 64 edge directions for large rings.
    /// </summary>
    public static OrientedBox MinimumBox(ReadOnlySpan<PlanPoint> ring)
    {
        var best = new OrientedBox(default, new PlanPoint(1, 0), 0, 0);
        double bestArea = double.MaxValue;
        int n = ring.Length;
        int step = Math.Max(1, n / 64);
        for (int i = 0; i < n; i += step)
        {
            var d = ring[(i + 1) % n] - ring[i];
            double len = d.Length;
            if (len < 1e-6)
                continue;
            var u = d * (1 / len);
            var v = new PlanPoint(-u.North, u.East);
            double u0 = double.MaxValue, u1 = double.MinValue, v0 = double.MaxValue, v1 = double.MinValue;
            foreach (var p in ring)
            {
                double pu = PlanPoint.Dot(p, u), pv = PlanPoint.Dot(p, v);
                u0 = Math.Min(u0, pu);
                u1 = Math.Max(u1, pu);
                v0 = Math.Min(v0, pv);
                v1 = Math.Max(v1, pv);
            }
            double area = (u1 - u0) * (v1 - v0);
            if (area < bestArea)
            {
                bestArea = area;
                var centre = u * (0.5 * (u0 + u1)) + v * (0.5 * (v0 + v1));
                double hu = 0.5 * (u1 - u0), hv = 0.5 * (v1 - v0);
                best = hu >= hv ? new OrientedBox(centre, u, hu, hv) : new OrientedBox(centre, v, hv, hu);
            }
        }
        return best;
    }

    /// <summary>Area, short and long side of a footprint.</summary>
    public static FootprintMetrics Metrics(PlanPoint[] outer, IReadOnlyList<PlanPoint[]>? holes = null)
    {
        var box = MinimumBox(outer);
        return new FootprintMetrics(Area(outer, holes), 2 * box.HalfShort, 2 * box.HalfLong);
    }

    /// <summary>True when every vertex turn has the same sign (collinear vertices allowed).</summary>
    public static bool IsConvex(ReadOnlySpan<PlanPoint> ring)
    {
        int n = ring.Length;
        int sign = 0;
        for (int i = 0; i < n; i++)
        {
            double c = Polygons.Cross(ring[i], ring[(i + 1) % n], ring[(i + 2) % n]);
            if (Math.Abs(c) < 1e-6)
                continue;
            int s = Math.Sign(c);
            if (sign != 0 && s != sign)
                return false;
            sign = s;
        }
        return true;
    }

    /// <summary>
    /// True when the footprint is close to its oriented box (area ≥ 85 % of it): pitched roofs are built on the box
    /// shape, which matches such footprints.
    /// </summary>
    public static bool IsNearlyRectangular(PlanPoint[] outer)
    {
        var box = MinimumBox(outer);
        double boxArea = 4 * box.HalfLong * box.HalfShort;
        return boxArea > 0 && Area(outer) >= 0.85 * boxArea;
    }

    /// <summary>
    /// Douglas–Peucker simplification of a closed ring to <paramref name="tolerance"/> metres (the two vertices
    /// farthest apart anchor it). Returns the ring itself when nothing can be removed; at least 3 vertices.
    /// </summary>
    public static PlanPoint[] Simplify(PlanPoint[] ring, double tolerance)
    {
        ArgumentNullException.ThrowIfNull(ring);
        int n = ring.Length;
        if (n <= 4)
            return ring;
        int far = 0;
        double best = -1;
        for (int i = 1; i < n; i++)
        {
            double d = (ring[i] - ring[0]).Length;
            if (d > best)
            {
                best = d;
                far = i;
            }
        }
        var keep = new bool[n];
        keep[0] = keep[far] = true;
        Mark(ring, 0, far, tolerance, keep);
        Mark(ring, far, n, tolerance, keep);
        int count = keep.Count(k => k);
        if (count == n)
            return ring;
        if (count < 3)
            return ring;
        var result = new PlanPoint[count];
        for (int i = 0, k = 0; i < n; i++)
        {
            if (keep[i])
                result[k++] = ring[i];
        }
        return result;

        static void Mark(PlanPoint[] r, int a, int b, double tol, bool[] keep)
        {
            // Indices modulo the ring length (b may equal n: the first vertex again).
            if (b - a < 2)
                return;
            var pa = r[a % r.Length];
            var pb = r[b % r.Length];
            int index = -1;
            double max = tol;
            for (int i = a + 1; i < b; i++)
            {
                double d = Polygons.DistanceToSegment(r[i], pa, pb);
                if (d > max)
                {
                    max = d;
                    index = i;
                }
            }
            if (index < 0)
                return;
            keep[index] = true;
            Mark(r, a, index, tol, keep);
            Mark(r, index, b, tol, keep);
        }
    }
}
