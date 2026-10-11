using System.Globalization;

namespace WingSim.World.Airports;

/// <summary>
/// A painted shape in runway coordinates: <c>s</c> along the centre line from the threshold of the end
/// it belongs to, <c>t</c> across, positive to the right of that landing direction. A box (axis-aligned
/// rectangle) or a capsule (segment with a radius: glyph strokes).
/// </summary>
/// <param name="S0">Start along (box: min s; capsule: first end).</param>
/// <param name="T0">Start across.</param>
/// <param name="S1">End along (box: max s; capsule: second end).</param>
/// <param name="T1">End across.</param>
/// <param name="Radius">0 for a box, the half stroke width for a capsule, m.</param>
public readonly record struct MarkingShape(double S0, double T0, double S1, double T1, double Radius = 0)
{
    public bool IsBox => Radius <= 0;

    /// <summary>Signed distance from (s, t) to the shape, m (negative inside).</summary>
    public double Distance(double s, double t)
    {
        if (IsBox)
        {
            double qx = Math.Abs(s - (S0 + S1) * 0.5) - (S1 - S0) * 0.5;
            double qy = Math.Abs(t - (T0 + T1) * 0.5) - (T1 - T0) * 0.5;
            double outside = Math.Sqrt(Math.Pow(Math.Max(qx, 0), 2) + Math.Pow(Math.Max(qy, 0), 2));
            return outside + Math.Min(Math.Max(qx, qy), 0);
        }
        double bx = S1 - S0, by = T1 - T0, px = s - S0, py = t - T0;
        double h = Math.Clamp((px * bx + py * by) / Math.Max(bx * bx + by * by, 1e-12), 0, 1);
        return Math.Sqrt(Math.Pow(px - bx * h, 2) + Math.Pow(py - by * h, 2)) - Radius;
    }

    /// <summary>Along-track extent (for spatial binning).</summary>
    public (double Min, double Max) AlongRange =>
        (Math.Min(S0, S1) - Radius, Math.Max(S0, S1) + Radius);
}

/// <summary>
/// The ICAO Annex 14 Vol I chapter 5 markings of one landing direction of a precision approach runway,
/// code 4, as geometry: threshold (5.2.4), designation (5.2.3), aiming point (5.2.5), touchdown zone
/// (5.2.6), centre line (5.2.7) and side stripes (5.2.8), from the threshold up to the runway midpoint
/// (the other direction paints the other half, mirrored). The renderer rasterises these into a signed
/// distance atlas, so the shapes are exact at any distance and testable here.
/// </summary>
public static class RunwayMarkings
{
    public const double ThresholdStart = 6, ThresholdLength = 30, ThresholdEdgeMargin = 3;
    public const double DesignationGap = 12, GlyphHeight = 9, GlyphWidth = 3, GlyphStroke = 0.9, GlyphSpacing = 1.5;
    public const double AimingStart = 400, AimingLength = 60, AimingWidth = 9, AimingInner = 9;
    public const double TdzSpacing = 150, TdzLength = 22.5, TdzStripe = 1.8, TdzGap = 1.5;
    public const double CentrelineStripe = 30, CentrelineGap = 20, CentrelineWidth = 0.9;
    public const double SideStripeWidth = 0.9;

    /// <summary>Number of threshold stripes for a runway width (Annex 14 5.2.4.5).</summary>
    public static int ThresholdStripes(double width) =>
        width < 20 ? 4 : width < 26 ? 6 : width < 37 ? 8 : width < 52 ? 12 : 16;

    /// <summary>
    /// Width of each threshold stripe (and of the gaps between them): ~1.8 m, narrowed so the pattern
    /// (with a doubled central gap) stays 3 m inside the edges or within 27 m of the centre line.
    /// </summary>
    public static double ThresholdStripeWidth(double width) =>
        Math.Min(1.8, Math.Min(width * 0.5 - ThresholdEdgeMargin, 27) / ThresholdStripes(width));

    /// <summary>Touchdown-zone stripe pairs for a landing distance (5.2.6.3, Table 5-2).</summary>
    public static int TouchdownPairs(double length) =>
        length >= 2400 ? 6 : length >= 1500 ? 4 : length >= 1200 ? 3 : length >= 900 ? 2 : 1;

    /// <summary>Stripes in each touchdown-zone marking, pairs ordered from the threshold (pattern A: 3, 3, 2, 2, 1, 1).</summary>
    public static int TouchdownBars(int pair) => pair < 2 ? 3 : pair < 4 ? 2 : 1;

    /// <summary>Distance of touchdown-zone pair <paramref name="pair"/> from the threshold: every 150 m, skipping the one within 50 m of the aiming point.</summary>
    public static double TouchdownStart(int pair) => pair < 2 ? TdzSpacing * (pair + 1) : TdzSpacing * (pair + 2);

    /// <summary>
    /// Aiming point marking for a landing distance available (Annex 14 Table 5-1): distance of its start
    /// from the threshold, stripe length, stripe width and the lateral spacing of the inner edges' half.
    /// </summary>
    public static (double Start, double Length, double Width, double Inner) AimingPoint(double landingDistance) => landingDistance switch
    {
        < 800 => (150, 30, 4, 3),
        < 1200 => (250, 30, 6, 4.5),
        < 2400 => (300, 45, 6, 9),
        _ => (AimingStart, AimingLength, AimingWidth, AimingInner),
    };

    /// <summary>
    /// All shapes of <paramref name="end"/> on a runway of the given length and width, up to the midpoint, in s
    /// from the runway end (a displaced threshold shifts the threshold markings and puts arrows before it).
    /// The set depends on the end's <see cref="RunwayEnd.Markings"/> class (Annex 14 5.2): a precision runway
    /// gets everything; a non-precision runway no touchdown zone; a visual runway its designation and centre
    /// line, plus threshold and aiming point when it is code 3/4 (≥ 1 200 m); an unpaved one nothing.
    /// </summary>
    public static List<MarkingShape> Build(RunwayEnd end, double length, double width)
    {
        var shapes = new List<MarkingShape>();
        if (end.Markings == RunwayMarkingClass.None)
            return shapes;
        double half = width * 0.5, mid = length * 0.5;
        double d = Math.Clamp(end.DisplacedThreshold, 0, Math.Max(0, mid - 150));
        double lda = length - d;
        bool instrument = end.Markings >= RunwayMarkingClass.NonPrecision;
        bool code34 = length >= 1200;
        bool threshold = instrument || code34;

        if (d > 0)
            AddDisplacedThreshold(shapes, d, width, threshold);

        // Threshold stripes, symmetric about the centre line with a doubled central gap.
        double s0 = d + 6;
        if (threshold)
        {
            int count = ThresholdStripes(width);
            double w = ThresholdStripeWidth(width);
            for (int k = 0; k < count / 2; k++)
            {
                double t0 = w + 2 * w * k;
                shapes.Add(new MarkingShape(d + ThresholdStart, t0, d + ThresholdStart + ThresholdLength, t0 + w));
                shapes.Add(new MarkingShape(d + ThresholdStart, -t0 - w, d + ThresholdStart + ThresholdLength, -t0));
            }
            s0 = d + ThresholdStart + ThresholdLength + DesignationGap;
        }

        // Designation: the letter (if any) nearest the threshold, then the two digits side by side,
        // reading upright for the pilot on approach.
        if (end.Number > 0)
        {
            if (end.Letter != '\0')
            {
                AddGlyph(shapes, end.Letter, s0, -GlyphWidth * 0.5);
                s0 += GlyphHeight + DesignationGap;
            }
            string digits = end.Number.ToString("00", CultureInfo.InvariantCulture);
            AddGlyph(shapes, digits[0], s0, -GlyphWidth - GlyphSpacing * 0.5);
            AddGlyph(shapes, digits[1], s0, GlyphSpacing * 0.5);
            s0 += GlyphHeight;
        }
        double designationEnd = s0;

        // Aiming point: instrument runways, and code 3/4 visual runways (5.2.5.1).
        var (aimStart, aimLength, aimWidth, aimInner) = AimingPoint(lda);
        bool aiming = (instrument || code34) && d + aimStart + aimLength < mid;
        if (aiming)
        {
            shapes.Add(new MarkingShape(d + aimStart, aimInner, d + aimStart + aimLength, aimInner + aimWidth));
            shapes.Add(new MarkingShape(d + aimStart, -aimInner - aimWidth, d + aimStart + aimLength, -aimInner));
        }

        // Touchdown zone (precision runways): pairs every 150 m, skipping those within 50 m of the aiming
        // point, inner edges in line with the aiming point's.
        if (end.Markings == RunwayMarkingClass.Precision)
        {
            int pairs = TouchdownPairs(lda), placed = 0;
            for (int k = 1; placed < pairs && k < 20; k++)
            {
                double s = k * TdzSpacing;
                if (aiming && s + TdzLength > aimStart - 50 && s < aimStart + aimLength + 50)
                    continue;
                if (d + s + TdzLength > mid)
                    break;
                for (int b = 0; b < TouchdownBars(placed); b++)
                {
                    double t0 = aimInner + b * (TdzStripe + TdzGap);
                    shapes.Add(new MarkingShape(d + s, t0, d + s + TdzLength, t0 + TdzStripe));
                    shapes.Add(new MarkingShape(d + s, -t0 - TdzStripe, d + s + TdzLength, -t0));
                }
                placed++;
            }
        }

        // Centre line: 30 m stripes and 20 m gaps fitted evenly between the two designations, laid out
        // from this end to the midpoint (the pattern is symmetric, so both halves join).
        double c0 = designationEnd + DesignationGap;
        double span = length - 2 * c0 + CentrelineGap;
        if (span > CentrelineStripe)
        {
            int n = Math.Max(1, (int)Math.Floor(span / (CentrelineStripe + CentrelineGap)));
            double period = span / n;
            double gap = period - CentrelineStripe;
            for (int k = 0; k < n; k++)
            {
                double a = c0 + k * period, b = a + CentrelineStripe;
                if (a >= mid)
                    break;
                shapes.Add(new MarkingShape(a, -CentrelineWidth * 0.5, Math.Min(b, mid + gap), CentrelineWidth * 0.5));
            }
        }

        // Side stripes along both edges, threshold to threshold (instrument runways).
        if (instrument)
        {
            shapes.Add(new MarkingShape(d, half - SideStripeWidth, mid + 1, half));
            shapes.Add(new MarkingShape(d, -half, mid + 1, -half + SideStripeWidth));
        }
        return shapes;
    }

    /// <summary>
    /// Displaced threshold (Annex 14 5.2.4.9 and Figure 5-4; FAA AC 150/5340-1): a 1.8 m transverse bar
    /// across the runway at the threshold, arrowheads across the width just before it, and arrows along the
    /// centre line of the displaced portion pointing towards the threshold.
    /// </summary>
    private static void AddDisplacedThreshold(List<MarkingShape> shapes, double d, double width, bool bar)
    {
        double half = width * 0.5;
        if (bar)
            shapes.Add(new MarkingShape(d, -half + 0.5, d + 1.8, half - 0.5));
        const double r = 0.45;
        // Arrowheads across the width, 3 m before the bar.
        int heads = Math.Max(2, (int)Math.Floor(width / 9));
        for (int k = 0; k < heads; k++)
        {
            double t = -half + width * (k + 0.5) / heads;
            AddArrowHead(shapes, d - 3, t, r);
        }
        // Centre-line arrows every 60 m (shaft 20 m), stopping short of the arrowheads.
        for (double s = 15; s + 30 < d - 10; s += 60)
        {
            shapes.Add(new MarkingShape(s, -r, s + 22, r));
            AddArrowHead(shapes, s + 30, 0, r);
        }
    }

    private static void AddArrowHead(List<MarkingShape> shapes, double tip, double t, double r)
    {
        shapes.Add(new MarkingShape(tip, t, tip - 8, t - 2.5, r));
        shapes.Add(new MarkingShape(tip, t, tip - 8, t + 2.5, r));
    }

    // Glyphs (Annex 14 Figure 5-3 proportions, 9 m × 3 m) as strokes in a 3 × 9 m box; the box origin is
    // its corner nearest the threshold on the left. Glyph y (box height) runs along the runway, x across.
    private static readonly (double X0, double Y0, double X1, double Y1)[] Slots =
    [
        (0.45, 8.55, 2.55, 8.55), (2.55, 4.5, 2.55, 8.55), (2.55, 0.45, 2.55, 4.5), (0.45, 0.45, 2.55, 0.45),
        (0.45, 0.45, 0.45, 4.5), (0.45, 4.5, 0.45, 8.55), (0.45, 4.5, 2.55, 4.5), (1.6, 0.45, 1.6, 8.55),
        (1.2, 4.5, 2.55, 0.45), (0.5, 7.2, 1.6, 8.55),
    ];

    /// <summary>Stroke slots of a glyph (seven-segment style plus a centre bar, the diagonal of R and the flag of 1).</summary>
    public static int GlyphMask(char c) => c switch
    {
        '0' => 63, '1' => 640, '2' => 91, '3' => 79, '4' => 102, '5' => 109, '6' => 125, '7' => 7, '8' => 127, '9' => 111,
        'L' => 56, 'R' => 371, 'C' => 57,
        _ => 0,
    };

    private static void AddGlyph(List<MarkingShape> shapes, char c, double s0, double t0)
    {
        int mask = GlyphMask(c);
        for (int k = 0; k < Slots.Length; k++)
        {
            if ((mask & (1 << k)) == 0)
                continue;
            var (x0, y0, x1, y1) = Slots[k];
            shapes.Add(new MarkingShape(s0 + y0, t0 + x0, s0 + y1, t0 + x1, GlyphStroke * 0.5));
        }
    }
}
