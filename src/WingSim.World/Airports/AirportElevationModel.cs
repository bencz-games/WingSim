namespace WingSim.World.Airports;

/// <summary>
/// The height of an aerodrome's surfaces on its plan (m, WGS-84 ellipsoid): every runway follows its own
/// longitudinal profile, linear between its published end elevations (the threshold elevation difference
/// gives the slope; Annex 14 3.1.13 limits it to 1 % on code 4 runways), with a 1 % crown either side of
/// the centre line (3.1.18: transverse slope 1–1.5 % on code C–F); everything else (taxiways, aprons, the
/// graded strip) lies on a plane fitted through the runway ends. Around each runway the two blend over
/// <see cref="BlendDistance"/> with a smoothstep, so the field is continuous with continuous slope where
/// runways meet each other and the taxiways: no steps for the tyres, and the terrain can be flattened to it.
/// </summary>
public sealed class AirportElevationModel
{
    /// <summary>Distance beyond a runway's paved edge over which its profile fades into the plane, m.</summary>
    public const double BlendDistance = 150;

    /// <summary>Transverse (crown) slope of runways either side of the centre line.</summary>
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
        var profiles = new List<RunwayProfile>();
        var samples = new List<(PlanPoint P, double H)>();
        foreach (var r in layout.Runways)
        {
            var start = layout.ThresholdOf(r);
            double h0 = double.IsNaN(r.PrimaryEndHeight) ? double.NaN : r.PrimaryEndHeight;
            double h1 = double.IsNaN(r.ReciprocalEndHeight) ? double.NaN : r.ReciprocalEndHeight;
            var dir = PlanPoint.FromHeading(r.Runway.Heading);
            var end = start + dir * r.Runway.Length;
            if (!double.IsNaN(h0)) samples.Add((start, h0));
            if (!double.IsNaN(h1)) samples.Add((end, h1));
            profiles.Add(new RunwayProfile(start, dir, r.Runway.Length, r.Runway.Width * 0.5 + r.ShoulderWidth, h0, h1));
        }
        (_a, _b, _c) = FitPlane(samples, FieldElevation);
        // Runways without published elevations follow the plane.
        for (int i = 0; i < profiles.Count; i++)
        {
            var p = profiles[i];
            double h0 = double.IsNaN(p.H0) ? Plane(p.Start) : p.H0;
            double h1 = double.IsNaN(p.H1) ? Plane(p.Start + p.Direction * p.Length) : p.H1;
            profiles[i] = p with { H0 = h0, H1 = h1 };
        }
        _runways = [.. profiles];
    }

    public double FieldElevation { get; }

    /// <summary>Gradient of the fitted plane (rise per metre east, north).</summary>
    public (double East, double North) PlaneGradient => (_b, _c);

    /// <summary>Height of the plane (taxiways, aprons, graded ground) at a plan point.</summary>
    public double Plane(PlanPoint p) => _a + _b * p.East + _c * p.North;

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
            double f = Math.Clamp(along / r.Length, 0, 1);
            double h = r.H0 + (r.H1 - r.H0) * f - CrownSlope * Math.Min(Math.Abs(across), r.HalfWidth);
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
    /// nothing across it) stays level, and limited to a 2 % gradient.
    /// </summary>
    private static (double A, double B, double C) FitPlane(List<(PlanPoint P, double H)> samples, double fallback)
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
        if (g > 0.02)
        {
            b *= 0.02 / g;
            c *= 0.02 / g;
        }
        return (meanH - b * meanE - c * meanN, b, c);
    }

    private readonly record struct RunwayProfile(PlanPoint Start, PlanPoint Direction, double Length, double HalfWidth, double H0, double H1);
}
