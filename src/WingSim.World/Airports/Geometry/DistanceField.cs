namespace WingSim.World.Airports.Geometry;

/// <summary>
/// A square raster on the airport plan holding the signed distance to a region (negative inside, metres),
/// computed from a rasterised coverage mask with the exact Euclidean distance transform of Felzenszwalb
/// &amp; Huttenlocher (2012, "Distance Transforms of Sampled Functions"): O(n) per row and column, so a
/// 1024² field over an airport takes a few tens of milliseconds whatever the number of shapes, unlike an
/// exact per-shape distance (cells × shapes). Bilinear sampling gives sub-cell accuracy along edges.
/// </summary>
public sealed class DistanceField
{
    private readonly float[] _distance;

    private DistanceField(float[] distance, int size, PlanPoint minCorner, double cellSize)
    {
        _distance = distance;
        Size = size;
        MinCorner = minCorner;
        CellSize = cellSize;
    }

    public int Size { get; }

    /// <summary>South-west corner of the raster on the plan.</summary>
    public PlanPoint MinCorner { get; }

    public double CellSize { get; }

    public double Extent => Size * CellSize;

    /// <summary>Signed distances, row-major, row 0 = south edge (cell centres at MinCorner + (i + ½)·CellSize).</summary>
    public ReadOnlySpan<float> Values => _distance;

    /// <summary>
    /// Builds the field of the region covered by <paramref name="rasterise"/>, which marks covered cells in
    /// the mask it receives (see <see cref="Coverage"/>).
    /// </summary>
    public static DistanceField Build(PlanPoint minCorner, double cellSize, int size, Action<Coverage> rasterise)
    {
        ArgumentNullException.ThrowIfNull(rasterise);
        var mask = new bool[size * size];
        rasterise(new Coverage(mask, size, minCorner, cellSize));
        return FromMask(minCorner, cellSize, size, mask);
    }

    /// <summary>The field of a coverage mask given cell by cell (row-major, row 0 = south edge).</summary>
    public static DistanceField FromMask(PlanPoint minCorner, double cellSize, int size, bool[] mask)
    {
        ArgumentNullException.ThrowIfNull(mask);
        if (mask.Length != size * size)
            throw new ArgumentException("The mask must hold size² cells.", nameof(mask));
        var outside = Transform(mask, size, inside: true);   // distance from outside cells to the region
        var inside = Transform(mask, size, inside: false);   // distance from inside cells to the outside
        var d = new float[size * size];
        for (int i = 0; i < d.Length; i++)
            d[i] = (float)(mask[i] ? -(Math.Sqrt(inside[i]) - 0.5) * cellSize : (Math.Sqrt(outside[i]) - 0.5) * cellSize);
        return new DistanceField(d, size, minCorner, cellSize);
    }

    /// <summary>Bilinearly interpolated signed distance at a plan point (clamped to the raster edge).</summary>
    public double Sample(PlanPoint p)
    {
        double x = (p.East - MinCorner.East) / CellSize - 0.5;
        double y = (p.North - MinCorner.North) / CellSize - 0.5;
        x = Math.Clamp(x, 0, Size - 1);
        y = Math.Clamp(y, 0, Size - 1);
        int x0 = Math.Min((int)x, Size - 2), y0 = Math.Min((int)y, Size - 2);
        double fx = x - x0, fy = y - y0;
        int i = y0 * Size + x0;
        double a = _distance[i] + (_distance[i + 1] - _distance[i]) * fx;
        double b = _distance[i + Size] + (_distance[i + Size + 1] - _distance[i + Size]) * fx;
        return a + (b - a) * fy;
    }

    /// <summary>True when the plan point lies inside the raster.</summary>
    public bool Covers(PlanPoint p) =>
        p.East >= MinCorner.East && p.North >= MinCorner.North && p.East <= MinCorner.East + Extent && p.North <= MinCorner.North + Extent;

    /// <summary>Squared distance (cells²) from every cell to the nearest cell whose mask equals <paramref name="inside"/>.</summary>
    private static double[] Transform(bool[] mask, int n, bool inside)
    {
        const double Inf = 1e20;
        var g = new double[n * n];
        for (int i = 0; i < g.Length; i++)
            g[i] = mask[i] == inside ? 0 : Inf;
        // Columns, then rows (the 2D transform is separable).
        Parallel.For(0, n, () => new Scratch(n), (x, _, s) =>
        {
            for (int y = 0; y < n; y++)
                s.F[y] = g[y * n + x];
            Edt1D(s, n);
            for (int y = 0; y < n; y++)
                g[y * n + x] = s.D[y];
            return s;
        }, _ => { });
        Parallel.For(0, n, () => new Scratch(n), (y, _, s) =>
        {
            Array.Copy(g, y * n, s.F, 0, n);
            Edt1D(s, n);
            Array.Copy(s.D, 0, g, y * n, n);
            return s;
        }, _ => { });
        return g;
    }

    private sealed class Scratch(int n)
    {
        public readonly double[] F = new double[n], D = new double[n], Z = new double[n + 1];
        public readonly int[] V = new int[n];
    }

    /// <summary>1D squared distance transform of sampled function f (lower envelope of parabolas).</summary>
    private static void Edt1D(Scratch s, int n)
    {
        var f = s.F;
        var v = s.V;
        var z = s.Z;
        int k = 0;
        v[0] = 0;
        z[0] = double.NegativeInfinity;
        z[1] = double.PositiveInfinity;
        for (int q = 1; q < n; q++)
        {
            // z[0] = −∞ ends the loop at k = 0 at the latest.
            double sq = Intersection(f, q, v[k]);
            while (sq <= z[k])
            {
                k--;
                sq = Intersection(f, q, v[k]);
            }
            k++;
            v[k] = q;
            z[k] = sq;
            z[k + 1] = double.PositiveInfinity;
        }
        k = 0;
        for (int q = 0; q < n; q++)
        {
            while (z[k + 1] < q)
                k++;
            int p = v[k];
            s.D[q] = (q - p) * (q - p) + f[p];
        }
    }

    /// <summary>Abscissa where the parabolas rooted at q and p intersect.</summary>
    private static double Intersection(double[] f, int q, int p) => (f[q] + (double)q * q - (f[p] + (double)p * p)) / (2.0 * q - 2.0 * p);

    /// <summary>Coverage mask under construction: rasterises triangles, polygons and oriented rectangles.</summary>
    public readonly struct Coverage
    {
        private readonly bool[] _mask;
        private readonly int _size;
        private readonly PlanPoint _min;
        private readonly double _cell;

        internal Coverage(bool[] mask, int size, PlanPoint min, double cell)
        {
            _mask = mask;
            _size = size;
            _min = min;
            _cell = cell;
        }

        /// <summary>Marks the cells whose centre lies in the triangle.</summary>
        public void Triangle(PlanPoint a, PlanPoint b, PlanPoint c)
        {
            double minE = Math.Min(a.East, Math.Min(b.East, c.East)), maxE = Math.Max(a.East, Math.Max(b.East, c.East));
            double minN = Math.Min(a.North, Math.Min(b.North, c.North)), maxN = Math.Max(a.North, Math.Max(b.North, c.North));
            int x0 = Math.Max(0, (int)Math.Floor((minE - _min.East) / _cell - 0.5));
            int x1 = Math.Min(_size - 1, (int)Math.Ceiling((maxE - _min.East) / _cell - 0.5));
            int y0 = Math.Max(0, (int)Math.Floor((minN - _min.North) / _cell - 0.5));
            int y1 = Math.Min(_size - 1, (int)Math.Ceiling((maxN - _min.North) / _cell - 0.5));
            for (int y = y0; y <= y1; y++)
            {
                double n = _min.North + (y + 0.5) * _cell;
                for (int x = x0; x <= x1; x++)
                {
                    var p = new PlanPoint(_min.East + (x + 0.5) * _cell, n);
                    if (Polygons.InTriangle(a, b, c, p))
                        _mask[y * _size + x] = true;
                }
            }
        }

        /// <summary>Marks an oriented rectangle (an element's axis, along [start, end], ±half width about offset).</summary>
        public void Rectangle(PavementElement e)
        {
            var p0 = e.ToPlan(e.Start, e.Offset - e.HalfWidth);
            var p1 = e.ToPlan(e.End, e.Offset - e.HalfWidth);
            var p2 = e.ToPlan(e.End, e.Offset + e.HalfWidth);
            var p3 = e.ToPlan(e.Start, e.Offset + e.HalfWidth);
            Triangle(p0, p1, p2);
            Triangle(p0, p2, p3);
        }

        /// <summary>
        /// Marks the cells whose centre lies inside a set of rings by the even-odd rule, scanline by scanline: holes are
        /// simply more rings, and a self-intersecting or degenerate outline (OSM footprints) cannot spill beyond its edges
        /// as a failed triangulation can.
        /// </summary>
        public void Rings(IEnumerable<PlanPoint[]> rings)
        {
            ArgumentNullException.ThrowIfNull(rings);
            var list = rings.Where(r => r.Length >= 3).ToList();
            if (list.Count == 0)
                return;
            double minN = list.Min(r => r.Min(p => p.North)), maxN = list.Max(r => r.Max(p => p.North));
            int y0 = Math.Max(0, (int)Math.Floor((minN - _min.North) / _cell - 0.5));
            int y1 = Math.Min(_size - 1, (int)Math.Ceiling((maxN - _min.North) / _cell - 0.5));
            var crossings = new List<double>();
            for (int y = y0; y <= y1; y++)
            {
                double n = _min.North + (y + 0.5) * _cell;
                crossings.Clear();
                foreach (var ring in list)
                {
                    for (int i = 0; i < ring.Length; i++)
                    {
                        var a = ring[i];
                        var b = ring[(i + 1) % ring.Length];
                        if ((a.North > n) != (b.North > n))
                            crossings.Add(a.East + (n - a.North) / (b.North - a.North) * (b.East - a.East));
                    }
                }
                crossings.Sort();
                for (int k = 0; k + 1 < crossings.Count; k += 2)
                {
                    int x0 = Math.Max(0, (int)Math.Ceiling((crossings[k] - _min.East) / _cell - 0.5));
                    int x1 = Math.Min(_size - 1, (int)Math.Floor((crossings[k + 1] - _min.East) / _cell - 0.5));
                    for (int x = x0; x <= x1; x++)
                        _mask[y * _size + x] = true;
                }
            }
        }

        /// <summary>Marks a polygon (even-odd rule) with holes.</summary>
        public void Polygon(PlanPoint[] outer, IReadOnlyList<PlanPoint[]>? holes = null)
        {
            var (v, t) = Polygons.Triangulate(outer, holes);
            for (int i = 0; i < t.Length; i += 3)
                Triangle(v[t[i]], v[t[i + 1]], v[t[i + 2]]);
        }
    }
}
