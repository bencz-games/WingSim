using WingSim.World.Airports;
using WingSim.World.Airports.Geometry;

namespace WingSim.Engine.Graphics.Airport;

/// <summary>
/// A small plan-aligned raster of an airport for the terrain shader (Ground.fx), so it can shape the grass
/// around any layout with one texture read instead of looping over every paved surface:
/// <list type="bullet">
/// <item>R: signed distance to the nearest pavement edge (negative on pavement), + 8 m, / 40 m — worn verges,
/// and the terrain shader's early out under the pavement;</item>
/// <item>G: signed distance to the airport grounds (the OSM aerodrome boundary, else the pavement's bounding
/// box + 150 m), + 64 m, / 128 m — mown grass;</item>
/// <item>B: signed distance to the runway strips (140 m either side, 60 m beyond the ends), same encoding — mowing stripes;</item>
/// <item>A: signed distance to unpaved runways (grass, gravel, dirt), same encoding — mown or bare surface.</item>
/// </list>
/// plus <see cref="Heights"/>, the flattened terrain's height above the field elevation (vertex texture of
/// the interim flat terrain, so grass and pavement follow the same runway profiles).
/// <para>
/// The pavement distance comes from a Euclidean distance transform of the rasterised surfaces, refined to
/// the exact distance to the pieces' boundary edges within the verge range (distance fields interpolate
/// exactly across straight edges, so bilinear sampling then gives metre-sharp verges); the strips and
/// unpaved runways are rectangles, evaluated exactly.
/// </para>
/// </summary>
public sealed class AirportGroundMap
{
    public const int Size = 1024, HeightSize = 256;
    public const double EdgeRange = 40, EdgeInside = 8, SignedRange = 128;
    private const double Margin = 600, GroundsMargin = 150;

    private AirportGroundMap(byte[] rgba, float[] heights, PlanPoint minCorner, double extent, PlanPoint runwayPoint, double runwayHeading, float unpavedKind)
    {
        Rgba = rgba;
        Heights = heights;
        MinCorner = minCorner;
        Extent = extent;
        RunwayPoint = runwayPoint;
        RunwayHeading = runwayHeading;
        UnpavedKind = unpavedKind;
    }

    /// <summary>RGBA8 texels, row 0 = north edge, column 0 = west edge.</summary>
    public byte[] Rgba { get; }

    /// <summary><see cref="HeightSize"/>² terrain heights above the field elevation (m), row 0 = north edge.</summary>
    public float[] Heights { get; }

    /// <summary>South-west corner of the map on the plan.</summary>
    public PlanPoint MinCorner { get; }

    /// <summary>Side length of the (square) map, m.</summary>
    public double Extent { get; }

    /// <summary>A point on the main runway's centre line (mowing stripes run along it) and its heading.</summary>
    public PlanPoint RunwayPoint { get; }

    public double RunwayHeading { get; }

    /// <summary>Terrain palette index painted on the unpaved runways: 6 (dry, closely mown grass) or 8 (gravel, dirt).</summary>
    public float UnpavedKind { get; }

    public PlanPoint Centre => MinCorner + new PlanPoint(Extent * 0.5, Extent * 0.5);

    public static AirportGroundMap Build(LoadedAirport airport)
    {
        var layout = airport.Layout;
        var surface = layout.Surface;
        var main = layout.Runways.OrderByDescending(r => r.Priority).ThenByDescending(r => r.Runway.Length).FirstOrDefault();

        // Extent: every surface and runway plus a margin.
        var (min, max) = surface.Bounds;
        foreach (var r in layout.Runways)
        {
            var t = layout.ThresholdOf(r);
            var e = t + PlanPoint.FromHeading(r.Runway.Heading) * r.Runway.Length;
            min = new PlanPoint(Math.Min(min.East, Math.Min(t.East, e.East)), Math.Min(min.North, Math.Min(t.North, e.North)));
            max = new PlanPoint(Math.Max(max.East, Math.Max(t.East, e.East)), Math.Max(max.North, Math.Max(t.North, e.North)));
        }
        double extent = Math.Max(max.East - min.East, max.North - min.North) + 2 * Margin;
        var centre = (min + max) * 0.5;
        var minCorner = new PlanPoint(centre.East - extent * 0.5, centre.North - extent * 0.5);
        double cell = extent / Size;

        // Pavement: EDT of the visible surfaces, refined near the edges.
        var pavement = DistanceField.Build(minCorner, cell, Size, cover =>
        {
            var v = surface.Vertices;
            var idx = surface.Indices;
            foreach (var piece in surface.Pieces)
            {
                if (!piece.Visible)
                    continue;
                for (int i = piece.FirstIndex; i < piece.FirstIndex + piece.IndexCount; i += 3)
                    cover.Triangle(v[idx[i]].Position, v[idx[i + 1]].Position, v[idx[i + 2]].Position);
            }
        });
        var edges = BoundaryEdges(surface);

        // Grounds: the aerodrome boundary, else the pavement box in the main runway's axes + a margin.
        DistanceField? boundary = null;
        PavementElement grounds = default;
        if (layout.Features.Boundary.Count > 0)
        {
            boundary = DistanceField.Build(minCorner, cell, Size, cover =>
            {
                foreach (var ring in layout.Features.Boundary)
                    cover.Polygon(ring);
            });
        }
        else if (main is not null)
        {
            var axes = new PavementElement(PavementKind.Runway, layout.ThresholdOf(main), main.Runway.Heading, 0, 0, 0, 0);
            double minA = double.MaxValue, maxA = double.MinValue, minC = double.MaxValue, maxC = double.MinValue;
            foreach (var v in surface.Vertices)
            {
                var (a, c) = axes.ToLocal(v.Position);
                minA = Math.Min(minA, a); maxA = Math.Max(maxA, a);
                minC = Math.Min(minC, c); maxC = Math.Max(maxC, c);
            }
            grounds = new PavementElement(PavementKind.Runway, axes.ToPlan(0, (minC + maxC) * 0.5), main.Runway.Heading,
                minA - GroundsMargin, maxA + GroundsMargin, (maxC - minC) * 0.5 + GroundsMargin, 0);
        }

        var strips = new List<PavementElement>();
        var unpaved = new List<PavementElement>();
        float unpavedKind = 6; // terrain palette index: 6 dry grass, 8 dirt track
        for (int i = 0; i < layout.Runways.Count; i++)
        {
            var r = layout.Runways[i];
            var t = layout.ThresholdOf(r);
            strips.Add(new PavementElement(PavementKind.Runway, t, r.Runway.Heading, -60, r.Runway.Length + 60, r.Runway.Length >= 1200 ? 140 : 75, i));
            if (!r.Surface.IsPaved())
            {
                unpaved.Add(new PavementElement(PavementKind.Runway, t, r.Runway.Heading, 0, r.Runway.Length, r.Runway.Width * 0.5, i));
                if (r.Surface != PavementMaterial.Grass)
                    unpavedKind = 8;
            }
        }

        var rgba = new byte[Size * Size * 4];
        var pd = pavement.Values;
        var pdArray = pd.ToArray();
        float[]? bd = boundary?.Values.ToArray();
        Parallel.For(0, Size, row =>
        {
            int y = Size - 1 - row; // distance fields run south → north
            double north = minCorner.North + cell * (y + 0.5);
            for (int col = 0; col < Size; col++)
            {
                double east = minCorner.East + cell * (col + 0.5);
                var p = new PlanPoint(east, north);
                // The rasterised mask classifies the cell centre exactly; the magnitude near the edge is refined
                // to the exact distance to the surfaces' boundary edges.
                double edge = pdArray[y * Size + col];
                if (edge >= 0 && edge < EdgeRange - EdgeInside + 2 * cell)
                    edge = edges.Distance(p, edge + 2 * cell);
                else if (edge < 0 && edge > -2 * cell)
                    edge = -edges.Distance(p, -edge + cell);
                double g = bd is not null ? bd[y * Size + col] : main is not null ? SignedDistance(grounds, p) : 1e6;
                double s = 1e6, u = 1e6;
                foreach (var e in strips)
                    s = Math.Min(s, SignedDistance(e, p));
                foreach (var e in unpaved)
                    u = Math.Min(u, SignedDistance(e, p));
                int i = (row * Size + col) * 4;
                rgba[i] = Encode((edge + EdgeInside) / EdgeRange);
                rgba[i + 1] = Encode((g + SignedRange * 0.5) / SignedRange);
                rgba[i + 2] = Encode((s + SignedRange * 0.5) / SignedRange);
                rgba[i + 3] = Encode((u + SignedRange * 0.5) / SignedRange);
            }
        });

        // Terrain heights over the same square (flattened airport over a level base at field elevation).
        var heights = new float[HeightSize * HeightSize];
        double hcell = extent / HeightSize;
        double field = layout.FieldElevation;
        for (int row = 0; row < HeightSize; row++)
        {
            double north = minCorner.North + extent - hcell * (row + 0.5);
            for (int col = 0; col < HeightSize; col++)
            {
                var p = new PlanPoint(minCorner.East + hcell * (col + 0.5), north);
                heights[row * HeightSize + col] = airport.TryFlatten(p, field, out double h) ? (float)(h - field) : 0f;
            }
        }

        var runwayPoint = main is not null ? layout.ThresholdOf(main) : centre;
        return new AirportGroundMap(rgba, heights, minCorner, extent, runwayPoint, main?.Runway.Heading ?? 0, unpavedKind);
    }

    /// <summary>Signed distance from a plan point to an element's rectangle (negative inside), m.</summary>
    public static double SignedDistance(PavementElement e, PlanPoint p)
    {
        var (a, c) = e.ToLocal(p);
        double mid = (e.Start + e.End) * 0.5, half = (e.End - e.Start) * 0.5;
        double qx = Math.Abs(a - mid) - half, qy = Math.Abs(c - e.Offset) - e.HalfWidth;
        double outside = Math.Sqrt(Math.Pow(Math.Max(qx, 0), 2) + Math.Pow(Math.Max(qy, 0), 2));
        return outside + Math.Min(Math.Max(qx, qy), 0);
    }

    private static byte Encode(double x) => (byte)Math.Round(Math.Clamp(x, 0, 1) * 255);

    /// <summary>
    /// Edges of the outline of the paved area, hashed for distance queries: the boundary edges of every visible
    /// piece (edges used by one triangle of that piece) that are not covered on their outer side by another
    /// piece. The seams where pieces overlap (runway/shoulder, a taxiway strip over an apron) lie inside the
    /// pavement; counting them made the signed distance ≈ 0 along them, so the terrain was not dropped there
    /// and poked through the pavement as grey verge-coloured blobs.
    /// </summary>
    public static IReadOnlyList<(PlanPoint A, PlanPoint B)> OutlineEdges(PavementGeometry surface)
    {
        ArgumentNullException.ThrowIfNull(surface);
        var list = new List<(PlanPoint, PlanPoint)>();
        var count = new Dictionary<(int, int), (int N, int Third)>();
        var v = surface.Vertices;
        var idx = surface.Indices;
        foreach (var piece in surface.Pieces)
        {
            if (!piece.Visible)
                continue;
            count.Clear();
            for (int i = piece.FirstIndex; i < piece.FirstIndex + piece.IndexCount; i += 3)
            {
                for (int k = 0; k < 3; k++)
                {
                    int a = idx[i + k], b = idx[i + (k + 1) % 3], c = idx[i + (k + 2) % 3];
                    var key = a < b ? (a, b) : (b, a);
                    count[key] = (count.GetValueOrDefault(key).N + 1, c);
                }
            }
            foreach (var (key, (n, third)) in count)
            {
                if (n != 1)
                    continue;
                PlanPoint pa = v[key.Item1].Position, pb = v[key.Item2].Position, pc = v[third].Position;
                double len = PlanPoint.Distance(pa, pb);
                if (len < 1e-6)
                    continue;
                var dir = (pb - pa) * (1 / len);
                var normal = new PlanPoint(-dir.North, dir.East);
                if (PlanPoint.Dot(normal, pc - pa) > 0)
                    normal *= -1; // away from the triangle
                bool covered = true;
                foreach (double f in (ReadOnlySpan<double>)[0.1, 0.5, 0.9])
                {
                    if (!surface.IsPaved(pa + (pb - pa) * f + normal * 0.3))
                    {
                        covered = false;
                        break;
                    }
                }
                if (!covered)
                    list.Add((pa, pb));
            }
        }
        return list;
    }

    private static SegmentIndex BoundaryEdges(PavementGeometry surface)
    {
        var index = new SegmentIndex(16);
        foreach (var (a, b) in OutlineEdges(surface))
            index.Add(a, b);
        return index;
    }

    /// <summary>Segments in a uniform hash grid: distance from a point to the nearest one within a search radius.</summary>
    private sealed class SegmentIndex(double cell)
    {
        private readonly Dictionary<(int, int), List<(PlanPoint A, PlanPoint B)>> _cells = [];

        public void Add(PlanPoint a, PlanPoint b)
        {
            int x0 = (int)Math.Floor(Math.Min(a.East, b.East) / cell), x1 = (int)Math.Floor(Math.Max(a.East, b.East) / cell);
            int y0 = (int)Math.Floor(Math.Min(a.North, b.North) / cell), y1 = (int)Math.Floor(Math.Max(a.North, b.North) / cell);
            for (int y = y0; y <= y1; y++)
            {
                for (int x = x0; x <= x1; x++)
                {
                    if (!_cells.TryGetValue((x, y), out var list))
                        _cells[(x, y)] = list = [];
                    list.Add((a, b));
                }
            }
        }

        public double Distance(PlanPoint p, double radius)
        {
            int r = (int)Math.Ceiling(radius / cell);
            int cx = (int)Math.Floor(p.East / cell), cy = (int)Math.Floor(p.North / cell);
            double best = radius;
            for (int y = cy - r; y <= cy + r; y++)
            {
                for (int x = cx - r; x <= cx + r; x++)
                {
                    if (!_cells.TryGetValue((x, y), out var list))
                        continue;
                    foreach (var (a, b) in list)
                        best = Math.Min(best, Polygons.DistanceToSegment(p, a, b));
                }
            }
            return best;
        }
    }
}
