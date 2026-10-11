namespace WingSim.World.Airports;

/// <summary>
/// The height of an aerodrome's surfaces on its plan (m, WGS-84 ellipsoid): every runway follows its own
/// longitudinal profile (<see cref="RunwayLayout.Profile"/> when surveyed, else a straight line between the
/// published end elevations; Annex 14 3.1.13 limits the slope to 1 % on code 4 runways, Lukla has 11.7 %),
/// with its crown (3.1.18: 1–1.5 % either side of the centre line on code C–F) and one-way cross slope;
/// everything else (taxiways, aprons, the graded strip) lies on a plane fitted through the runway profiles.
/// Around each runway the two blend over <see cref="BlendDistance"/> with a smoothstep, so the field is
/// continuous with continuous slope where runways meet each other and the taxiways: no steps for the tyres,
/// and the terrain can be flattened to it.
/// </summary>
public sealed class AirportElevationModel
{
    /// <summary>Distance beyond a runway's paved edge over which its profile fades into the plane, m.</summary>
    public const double BlendDistance = 150;

    /// <summary>Default transverse (crown) slope of runways either side of the centre line.</summary>
    public const double CrownSlope = 0.01;

    private readonly RunwayProfile[] _runways;
    private readonly double _a, _b, _c; // plane: a + b·east + c·north

    /// <summary>Flat model at <paramref name="fieldElevation"/> (no runways known).</summary>
    public AirportElevationModel(double fieldElevation)
    {
        _runways = [];
        _a = fieldElevation;
        FieldElevation = fieldElevation;
    }

    public AirportElevationModel(AirportLayout layout)
    {
        FieldElevation = layout.FieldElevation;
        var samples = new List<(PlanPoint P, double H)>();
        var raw = new List<(RunwayLayout R, PlanPoint Start, PlanPoint Dir, double[] S, double[] H)>();
        double steepest = 0;
        foreach (var r in layout.Runways)
        {
            var start = layout.ThresholdOf(r);
            var dir = PlanPoint.FromHeading(r.Runway.Heading);
            double[] s, h;
            if (r.Profile.Count >= 2)
            {
                s = r.Profile.Select(p => p.Along).ToArray();
                h = r.Profile.Select(p => p.Height).ToArray();
            }
            else
            {
                s = [0, r.Runway.Length];
                h = [r.PrimaryEndHeight, r.ReciprocalEndHeight];
            }
            for (int i = 0; i < s.Length; i++)
            {
                if (!double.IsNaN(h[i]))
                    samples.Add((start + dir * s[i], h[i]));
            }
            if (!double.IsNaN(h[0]) && !double.IsNaN(h[^1]) && s[^1] > s[0])
                steepest = Math.Max(steepest, Math.Abs(h[^1] - h[0]) / (s[^1] - s[0]));
            raw.Add((r, start, dir, s, h));
        }
        // The plane may tilt like the runways it is fitted to (steep airfields), never less than 2 %.
        (_a, _b, _c) = FitPlane(samples, FieldElevation, Math.Max(0.02, steepest));
        var profiles = new List<RunwayProfile>();
        foreach (var (r, start, dir, s, h) in raw)
        {
            // Runways without published elevations follow the plane.
            for (int i = 0; i < h.Length; i++)
            {
                if (double.IsNaN(h[i]))
                    h[i] = Plane(start + dir * s[i]);
            }
            profiles.Add(new RunwayProfile(start, dir, r.Runway.Length, r.Runway.Width * 0.5 + r.ShoulderWidth,
                new MonotoneCubic(s, h), r.CrownSlope, r.CrossSlope));
        }
        _runways = [.. profiles];
    }

    public double FieldElevation { get; }

    /// <summary>Gradient of the fitted plane (rise per metre east, north).</summary>
    public (double East, double North) PlaneGradient => (_b, _c);

    /// <summary>Height of the plane (taxiways, aprons, graded ground) at a plan point.</summary>
    public double Plane(PlanPoint p) => _a + _b * p.East + _c * p.North;

    /// <summary>Height of runway <paramref name="index"/>'s centre line at <paramref name="along"/> metres from its primary end.</summary>
    public double CentrelineHeight(int index, double along) => _runways[index].Profile.Evaluate(along);

    /// <summary>Surface height (m, ellipsoidal) at a plan point.</summary>
    public double Height(PlanPoint p)
    {
        double sumW = 0, sumH = 0;
        for (int i = 0; i < _runways.Length; i++)
        {
            ref readonly var r = ref _runways[i];
            var d = p - r.Start;
            double along = PlanPoint.Dot(d, r.Direction);
            double across = d.East * r.Direction.North - d.North * r.Direction.East;
            double outAlong = Math.Max(Math.Max(-along, along - r.Length), 0);
            double outAcross = Math.Max(Math.Abs(across) - r.HalfWidth, 0);
            double dist = Math.Sqrt(outAlong * outAlong + outAcross * outAcross);
            if (dist >= BlendDistance)
                continue;
            double x = dist / BlendDistance;
            double w = 1 - x * x * (3 - 2 * x);
            double t = Math.Clamp(across, -r.HalfWidth, r.HalfWidth);
            double h = r.Profile.Evaluate(Math.Clamp(along, 0, r.Length)) - r.Crown * Math.Abs(t) - r.Cross * t;
            sumW += w;
            sumH += w * h;
        }
        if (sumW <= 0)
            return Plane(p);
        double plane = Plane(p);
        return sumW >= 1 ? sumH / sumW : sumH + (1 - sumW) * plane;
    }

    /// <summary>Unit surface normal (east, north, up) from the height gradient (central differences over 0.5 m).</summary>
    public (double East, double North, double Up) Normal(PlanPoint p)
    {
        const double h = 0.5;
        double gx = (Height(p + new PlanPoint(h, 0)) - Height(p - new PlanPoint(h, 0))) / (2 * h);
        double gy = (Height(p + new PlanPoint(0, h)) - Height(p - new PlanPoint(0, h))) / (2 * h);
        double inv = 1 / Math.Sqrt(gx * gx + gy * gy + 1);
        return (-gx * inv, -gy * inv, inv);
    }

    /// <summary>
    /// Least-squares plane through the samples, ridge-regularised so an undetermined direction (one runway:
    /// nothing across it) stays level, and limited to <paramref name="maxGradient"/>.
    /// </summary>
    private static (double A, double B, double C) FitPlane(List<(PlanPoint P, double H)> samples, double fallback, double maxGradient)
    {
        if (samples.Count == 0)
            return (fallback, 0, 0);
        double meanE = samples.Average(s => s.P.East), meanN = samples.Average(s => s.P.North), meanH = samples.Average(s => s.H);
        double see = 0, snn = 0, sen = 0, seh = 0, snh = 0;
        foreach (var (p, h) in samples)
        {
            double e = p.East - meanE, n = p.North - meanN, z = h - meanH;
            see += e * e; snn += n * n; sen += e * n; seh += e * z; snh += n * z;
        }
        double lambda = 1e-3 * (see + snn) + 1;
        see += lambda;
        snn += lambda;
        double det = see * snn - sen * sen;
        double b = 0, c = 0;
        if (Math.Abs(det) > 1e-9)
        {
            b = (seh * snn - snh * sen) / det;
            c = (snh * see - seh * sen) / det;
        }
        double g = Math.Sqrt(b * b + c * c);
        if (g > maxGradient)
        {
            b *= maxGradient / g;
            c *= maxGradient / g;
        }
        return (meanH - b * meanE - c * meanN, b, c);
    }

    private readonly record struct RunwayProfile(PlanPoint Start, PlanPoint Direction, double Length, double HalfWidth, MonotoneCubic Profile,
        double Crown, double Cross);
}

/// <summary>
/// Monotone piecewise-cubic Hermite interpolation (Fritsch &amp; Carlson 1980, "Monotone Piecewise Cubic
/// Interpolation", SIAM J. Numer. Anal. 17): passes through every point, keeps monotone data monotone
/// (no overshoot between survey points of a runway profile) and has a continuous first derivative; held
/// constant beyond the ends. Two points give the straight line.
/// </summary>
public sealed class MonotoneCubic
{
    private readonly double[] _x, _y, _m;

    public MonotoneCubic(double[] x, double[] y)
    {
        ArgumentNullException.ThrowIfNull(x);
        ArgumentNullException.ThrowIfNull(y);
        if (x.Length != y.Length || x.Length == 0)
            throw new ArgumentException("Profile needs matching, non-empty abscissae and ordinates.");
        _x = x;
        _y = y;
        int n = x.Length;
        _m = new double[n];
        if (n == 1)
            return;
        var delta = new double[n - 1];
        for (int i = 0; i < n - 1; i++)
            delta[i] = (y[i + 1] - y[i]) / Math.Max(x[i + 1] - x[i], 1e-9);
        _m[0] = delta[0];
        _m[n - 1] = delta[n - 2];
        for (int i = 1; i < n - 1; i++)
            _m[i] = delta[i - 1] * delta[i] <= 0 ? 0 : (delta[i - 1] + delta[i]) * 0.5;
        // Fritsch–Carlson limiter: keep (α, β) inside the circle of radius 3.
        for (int i = 0; i < n - 1; i++)
        {
            if (delta[i] == 0)
            {
                _m[i] = _m[i + 1] = 0;
                continue;
            }
            double a = _m[i] / delta[i], b = _m[i + 1] / delta[i];
            double r = a * a + b * b;
            if (r > 9)
            {
                double t = 3 / Math.Sqrt(r);
                _m[i] = t * a * delta[i];
                _m[i + 1] = t * b * delta[i];
            }
        }
    }

    public double Evaluate(double x)
    {
        int n = _x.Length;
        if (n == 1 || x <= _x[0])
            return _y[0];
        if (x >= _x[n - 1])
            return _y[n - 1];
        int i = 0;
        while (i < n - 2 && x > _x[i + 1])
            i++;
        double h = _x[i + 1] - _x[i];
        double t = (x - _x[i]) / h;
        double t2 = t * t, t3 = t2 * t;
        return (2 * t3 - 3 * t2 + 1) * _y[i] + (t3 - 2 * t2 + t) * h * _m[i] + (-2 * t3 + 3 * t2) * _y[i + 1] + (t3 - t2) * h * _m[i + 1];
    }

    /// <summary>First derivative at <paramref name="x"/> (0 beyond the ends).</summary>
    public double Slope(double x)
    {
        int n = _x.Length;
        if (n == 1 || x <= _x[0] || x >= _x[n - 1])
            return 0;
        int i = 0;
        while (i < n - 2 && x > _x[i + 1])
            i++;
        double h = _x[i + 1] - _x[i];
        double t = (x - _x[i]) / h;
        double t2 = t * t;
        return ((6 * t2 - 6 * t) * _y[i] + (3 * t2 - 4 * t + 1) * h * _m[i] + (-6 * t2 + 6 * t) * _y[i + 1] + (3 * t2 - 2 * t) * h * _m[i + 1]) / h;
    }
}
