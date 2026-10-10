using WingSim.World.Airports;

namespace WingSim.Engine.Graphics.Airport;

/// <summary>
/// A small plan-aligned raster of an <see cref="AirportLayout"/> for the terrain shader, so it can shape
/// the grass around any layout with one texture read instead of looping over every paved element:
/// <list type="bullet">
/// <item>R: signed distance to the nearest pavement edge (negative on pavement), + 8 m, / 40 m — worn verges,
/// and the terrain shader's early out under the pavement;</item>
/// <item>G: signed distance to the airport grounds (pavement bounding box + 150 m), + 64 m, / 128 m — mown grass;</item>
/// <item>B: signed distance to the runway strip (ICAO code 4 instrument: 140 m either side, 60 m beyond the ends), same encoding — mowing stripes.</item>
/// </list>
/// Distance fields interpolate exactly across straight edges, so 1024² texels over a few kilometres are
/// enough for metre-sharp transitions.
/// </summary>
public sealed class AirportGroundMap
{
    public const int Size = 1024;
    public const double EdgeRange = 40, EdgeInside = 8, SignedRange = 128;
    private const double Margin = 600, GroundsMargin = 150;

    private AirportGroundMap(byte[] rgba, PlanPoint minCorner, double extent, PavementElement grounds, PavementElement strip)
    {
        Rgba = rgba;
        MinCorner = minCorner;
        Extent = extent;
        Grounds = grounds;
        Strip = strip;
    }

    /// <summary>RGBA8 texels, row 0 = north edge, column 0 = west edge.</summary>
    public byte[] Rgba { get; }

    /// <summary>South-west corner of the map on the plan.</summary>
    public PlanPoint MinCorner { get; }

    /// <summary>Side length of the (square) map, m.</summary>
    public double Extent { get; }

    /// <summary>Airport grounds (mown grass) as a rectangle in the main runway's axes.</summary>
    public PavementElement Grounds { get; }

    /// <summary>Runway strip of the main runway.</summary>
    public PavementElement Strip { get; }

    public static AirportGroundMap Build(AirportLayout layout)
    {
        var main = layout.Runways[0];
        var threshold = layout.ThresholdOf(main);
        double h = main.Runway.Heading, length = main.Runway.Length;

        // Grounds: the pavements' bounding box in the main runway's axes, plus a margin.
        var axes = new PavementElement(PavementKind.Runway, threshold, h, 0, 0, 0, 0);
        double minA = double.MaxValue, maxA = double.MinValue, minC = double.MaxValue, maxC = double.MinValue;
        double minE = double.MaxValue, maxE = double.MinValue, minN = double.MaxValue, maxN = double.MinValue;
        foreach (var e in layout.Elements)
        {
            double lo = e.Offset - e.HalfWidth, hi = e.Offset + e.HalfWidth;
            foreach (var (s, t) in new[] { (e.Start, lo), (e.Start, hi), (e.End, lo), (e.End, hi) })
            {
                var p = e.ToPlan(s, t);
                var (a, c) = axes.ToLocal(p);
                minA = Math.Min(minA, a); maxA = Math.Max(maxA, a);
                minC = Math.Min(minC, c); maxC = Math.Max(maxC, c);
                minE = Math.Min(minE, p.East); maxE = Math.Max(maxE, p.East);
                minN = Math.Min(minN, p.North); maxN = Math.Max(maxN, p.North);
            }
        }
        var groundsOrigin = axes.ToPlan(0, (minC + maxC) * 0.5);
        var grounds = new PavementElement(PavementKind.Runway, groundsOrigin, h, minA - GroundsMargin, maxA + GroundsMargin, (maxC - minC) * 0.5 + GroundsMargin, 0);
        var strip = new PavementElement(PavementKind.Runway, threshold, h, -60, length + 60, 140, 0);

        double extent = Math.Max(maxE - minE, maxN - minN) + 2 * Margin;
        var centre = new PlanPoint((minE + maxE) * 0.5, (minN + maxN) * 0.5);
        var minCorner = new PlanPoint(centre.East - extent * 0.5, centre.North - extent * 0.5);

        var rgba = new byte[Size * Size * 4];
        var elements = layout.Elements;
        Parallel.For(0, Size, row =>
        {
            double north = minCorner.North + extent * (Size - 1 - row + 0.5) / Size;
            for (int col = 0; col < Size; col++)
            {
                double east = minCorner.East + extent * (col + 0.5) / Size;
                var p = new PlanPoint(east, north);
                double edge = double.MaxValue;
                for (int k = 0; k < elements.Count; k++)
                    edge = Math.Min(edge, SignedDistance(elements[k], p));
                int i = (row * Size + col) * 4;
                rgba[i] = Encode((edge + EdgeInside) / EdgeRange);
                rgba[i + 1] = Encode((SignedDistance(grounds, p) + SignedRange * 0.5) / SignedRange);
                rgba[i + 2] = Encode((SignedDistance(strip, p) + SignedRange * 0.5) / SignedRange);
                rgba[i + 3] = 255;
            }
        });
        return new AirportGroundMap(rgba, minCorner, extent, grounds, strip);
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
}
