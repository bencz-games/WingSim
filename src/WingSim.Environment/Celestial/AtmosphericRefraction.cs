using WingSim.Environment.Atmosphere;

namespace WingSim.Environment.Celestial;

/// <summary>
/// Astronomical refraction traced through a vertical profile of the air (the weather's column at the observer: the 4D
/// field's, or a METAR's with the standard lapse; US-1976 above it), for any observer height and any apparent elevation
/// down to the apparent horizon, which from altitude is below the horizontal. Replaces Sæmundsson's and Bennett's
/// formulas (sea level, standard air, elevations ≥ 0) where the sky is drawn; they stay for the almanac.
/// <para>
/// <b>Refractivity</b> (n − 1) of moist air at a wavelength: Ciddor (1996) for dry air with 450 ppm CO₂ at 15 °C and
/// 101 325 Pa, and for water vapour at 20 °C and 1 333 Pa, each scaled by its own partial density (ideal gas): at 550 nm
/// dry air gives 2.778·10⁻⁴, and vapour 14 % less than the dry air it displaces, so humid air refracts a little less.
/// The dispersion of both terms makes the blue image of the sun stand higher than the red one.
/// </para>
/// <para>
/// <b>Ray tracing</b> in a spherically stratified atmosphere (Smart 1977, §56; Auer and Standish 2000): along a ray
/// n r sin z is constant and the bending is dR = −tan z dn / n. Integrated in height with h − h₀ = s² from the lowest
/// point of the ray (the observer, or the perigee of a ray sent below the horizontal), which removes the 1/√Δh
/// singularity of a ray at grazing incidence; Gauss–Legendre on three height bands. A ray whose perigee is below sea level
/// meets the sea: below the apparent horizon. Where the profile traps rays (dn/dh &lt; −1/r, a duct over cold water) the
/// table stops at the lowest apparent elevation that still escapes.
/// </para>
/// </summary>
public sealed class AtmosphericRefraction
{
    /// <summary>Mean Earth radius, m (the curvature of the layers).</summary>
    public const double EarthRadius = 6_371_000;

    /// <summary>Top of the traced air, m: above it n − 1 &lt; 2·10⁻⁸ (US-1976 at 86 km).</summary>
    public const double TopHeight = 86_000;

    /// <summary>Wavelength of the photopic centre, m (the default of <see cref="Refractivity"/>).</summary>
    public const double Photopic = 550e-9;

    private readonly double[] _h;      // node heights, m (sea level and up)
    private readonly double[] _n;      // n − 1 at the nodes
    private readonly double[] _slope;  // d(n − 1)/dh in each segment (linear between nodes), 1/m
    private readonly double _trapTop;  // top of the highest segment where n r falls with height (a duct), m; −1 none

    /// <summary>A profile from <paramref name="air"/>: height above MSL (m) → temperature (K), pressure (Pa), vapour pressure (Pa).</summary>
    public AtmosphericRefraction(Func<double, (double Temperature, double Pressure, double Vapour)> air, double wavelength = Photopic)
    {
        ArgumentNullException.ThrowIfNull(air);
        var heights = new List<double>();
        // 5 m to 300 m (surface layers, inversions over water), 25 m to 3 km, 200 m to 20 km, 1 km to the top.
        for (double h = 0; h < 300; h += 5) heights.Add(h);
        for (double h = 300; h < 3_000; h += 25) heights.Add(h);
        for (double h = 3_000; h < 20_000; h += 200) heights.Add(h);
        for (double h = 20_000; h <= TopHeight; h += 1_000) heights.Add(h);
        _h = [.. heights];
        _n = new double[_h.Length];
        for (int i = 0; i < _h.Length; i++)
        {
            var (t, p, e) = air(_h[i]);
            _n[i] = Refractivity(p, t, e, wavelength);
        }
        _slope = new double[_h.Length];
        _trapTop = -1;
        for (int i = 0; i + 1 < _h.Length; i++)
        {
            _slope[i] = (_n[i + 1] - _n[i]) / (_h[i + 1] - _h[i]);
            // d(n r)/dh = n + r dn/dh < 0: a ray grazing this layer is bent back down (superrefraction).
            if (1 + _n[i] + (EarthRadius + _h[i]) * _slope[i] < 0)
                _trapTop = _h[i + 1];
        }
    }

    /// <summary>Top of the highest layer that traps grazing rays (a duct), m; negative when there is none.</summary>
    public double DuctTop => _trapTop;

    // n r at height h.
    private double Invariant(double h) => (1 + At(h).N) * (EarthRadius + h);

    /// <summary>
    /// Apparent elevation (rad) of the lowest ray from <paramref name="observerHeight"/> that escapes: the one grazing
    /// the sea, or the top of a duct below the observer (rays bottoming lower stay in it).
    /// </summary>
    public double ApparentHorizon(double observerHeight)
    {
        double h0 = Math.Max(observerHeight, 0);
        double floor = _trapTop > 0 && _trapTop < h0 ? _trapTop : 0;
        return -Math.Acos(Math.Min(Invariant(floor) / Invariant(h0), 1));
    }

    /// <summary>The weather's column (<see cref="AtmosphereColumn.State"/>).</summary>
    public static AtmosphericRefraction FromColumn(AtmosphereColumn column, double wavelength = Photopic)
    {
        ArgumentNullException.ThrowIfNull(column);
        return new AtmosphericRefraction(h =>
        {
            column.State(h, out double t, out double p, out double e);
            return (t, p, e);
        }, wavelength);
    }

    /// <summary>
    /// n − 1 of moist air (Ciddor 1996): dry air of pressure <paramref name="pressure"/> − <paramref name="vapour"/> and
    /// water vapour of <paramref name="vapour"/> (Pa) at <paramref name="temperature"/> (K), wavelength in metres.
    /// </summary>
    public static double Refractivity(double pressure, double temperature, double vapour, double wavelength = Photopic)
    {
        double sigma2 = 1 / Math.Pow(wavelength * 1e6, 2);   // (1/µm)²
        double dry = (5_792_105 / (238.0185 - sigma2) + 167_917 / (57.362 - sigma2)) * 1e-8;   // 15 °C, 101 325 Pa
        double wet = 1.022 * (295.235 + 2.6422 * sigma2 - 0.032380 * sigma2 * sigma2 + 0.004028 * sigma2 * sigma2 * sigma2) * 1e-8;   // 20 °C, 1 333 Pa
        vapour = Math.Clamp(vapour, 0, pressure);
        return dry * (pressure - vapour) / 101_325 * (288.15 / temperature) + wet * vapour / 1_333 * (293.15 / temperature);
    }

    /// <summary>n − 1 at height <paramref name="h"/> (m) and its derivative.</summary>
    public (double N, double Slope) At(double h)
    {
        if (h <= 0)
            return (_n[0] + _slope[0] * h, _slope[0]);
        if (h >= TopHeight)
            return (0, 0);
        int i = Segment(h);
        return (_n[i] + _slope[i] * (h - _h[i]), _slope[i]);
    }

    private int Segment(double h)
    {
        int lo = 0, hi = _h.Length - 2;
        while (lo < hi)
        {
            int mid = (lo + hi + 1) >> 1;
            if (_h[mid] <= h) lo = mid;
            else hi = mid - 1;
        }
        return lo;
    }

    /// <summary>
    /// Refraction (rad) of a ray seen at apparent elevation <paramref name="apparentElevation"/> (rad, may be negative)
    /// from <paramref name="observerHeight"/> (m MSL): apparent minus true elevation. NaN below the apparent horizon (the
    /// ray meets the sea or stays trapped in a duct).
    /// </summary>
    public double Refraction(double observerHeight, double apparentElevation)
    {
        double h0 = Math.Max(observerHeight, 0);
        double n0 = 1 + At(h0).N;
        double k = n0 * (EarthRadius + h0) * Math.Cos(apparentElevation);   // n r sin z, z = 90° − elevation
        if (apparentElevation >= 0)
            return Integral(h0, TopHeight, h0, k);
        // Downwards: to the perigee, where n r = k, and back up through the same heights.
        double perigee = Perigee(h0, k);
        if (double.IsNaN(perigee))
            return double.NaN;
        return 2 * Integral(perigee, h0, perigee, k) + Integral(h0, TopHeight, perigee, k);
    }

    // Height below h0 where n r = k (the ray's lowest point), NaN when it is under sea level or in a duct.
    private double Perigee(double h0, double k)
    {
        double floor = _trapTop > 0 && _trapTop < h0 ? _trapTop : 0;
        if (Invariant(floor) >= k)
            return double.NaN;   // the ray reaches the sea, or bottoms out inside the duct, before n r grows to k
        double lo = floor, hi = h0;
        for (int i = 0; i < 50; i++)
        {
            double mid = 0.5 * (lo + hi);
            if (Invariant(mid) < k) lo = mid;
            else hi = mid;
        }
        return hi;
    }

    // ∫_{a}^{b} −tan z (dn/dh) / n dh over heights on a ray of invariant k, with h − base = s².
    private double Integral(double a, double b, double baseHeight, double k)
    {
        if (b <= a)
            return 0;
        // Bands: the lowest kilometre (most of the bending of a grazing ray), up to 12 km, the rest.
        double sum = 0;
        double lower = a;
        Span<double> edges = stackalloc double[] { a + 1_000, a + 12_000, b };
        foreach (double edge in edges)
        {
            double upper = Math.Min(edge, b);
            if (upper > lower)
                sum += Band(lower, upper, baseHeight, k);
            lower = upper;
            if (lower >= b)
                break;
        }
        return sum;
    }

    private double Band(double a, double b, double baseHeight, double k)
    {
        double s0 = Math.Sqrt(Math.Max(a - baseHeight, 0)), s1 = Math.Sqrt(Math.Max(b - baseHeight, 0));
        double mid = 0.5 * (s0 + s1), half = 0.5 * (s1 - s0);
        double sum = 0;
        for (int i = 0; i < GaussNodes.Length; i++)
        {
            double s = mid + half * GaussNodes[i];
            double h = baseHeight + s * s;
            var (n1, slope) = At(h);
            double n = 1 + n1;
            double r = EarthRadius + h;
            double sinZ = Math.Min(k / (n * r), 1);
            double cosZ = Math.Sqrt(Math.Max(1 - sinZ * sinZ, 0));
            // tan z · 2s, with cos z → 0 at a grazing base handled by the limit cos z ≈ √(2 s² (1/r + n'/n)).
            double tanTimes2S = cosZ > 1e-9 ? sinZ / cosZ * 2 * s : Math.Sqrt(2 / Math.Max(1 / r + slope / n, 1e-12));
            sum += GaussWeights[i] * (-slope / n) * tanTimes2S;
        }
        return sum * half;
    }

    // 24-point Gauss–Legendre on [−1, 1].
    private static readonly double[] GaussNodes =
    [
        -0.9951872199970214, -0.9747285559713095, -0.9382745520027328, -0.8864155270044011, -0.8200019859739029,
        -0.7401241915785544, -0.6480936519369755, -0.5454214713888396, -0.4337935076260451, -0.3150426796961634,
        -0.1911188674736163, -0.0640568928626056, 0.0640568928626056, 0.1911188674736163, 0.3150426796961634,
        0.4337935076260451, 0.5454214713888396, 0.6480936519369755, 0.7401241915785544, 0.8200019859739029,
        0.8864155270044011, 0.9382745520027328, 0.9747285559713095, 0.9951872199970214,
    ];

    private static readonly double[] GaussWeights =
    [
        0.0123412297999872, 0.0285313886289337, 0.0442774388174198, 0.0592985849154368, 0.0733464814110803,
        0.0861901615319533, 0.0976186521041139, 0.1074442701159656, 0.1155056680537256, 0.1216704729278034,
        0.1258374563468283, 0.1279381953467522, 0.1279381953467522, 0.1258374563468283, 0.1216704729278034,
        0.1155056680537256, 0.1074442701159656, 0.0976186521041139, 0.0861901615319533, 0.0733464814110803,
        0.0592985849154368, 0.0442774388174198, 0.0285313886289337, 0.0123412297999872,
    ];
}

/// <summary>
/// Refraction against apparent elevation for one observer height, from <see cref="AtmosphericRefraction"/>: sampled
/// densely towards the apparent horizon, interpolated, inverted (true → apparent) and differentiated (the flattening of a
/// disc). Built when the observer's column or height changes, not per frame.
/// </summary>
public sealed class RefractionTable
{
    /// <summary>Samples of the table.</summary>
    public const int Samples = 96;

    private readonly double[] _apparent = new double[Samples];
    private readonly double[] _refraction = new double[Samples];

    /// <summary>Traces the table for an observer at <paramref name="observerHeight"/> (m MSL).</summary>
    public RefractionTable(AtmosphericRefraction air, double observerHeight)
    {
        ArgumentNullException.ThrowIfNull(air);
        ObserverHeight = observerHeight;
        // Just above the apparent horizon (the grazing ray itself is the limit of the escaping ones).
        double hi = air.ApparentHorizon(observerHeight) + 1e-6;
        ApparentHorizon = hi;
        for (int i = 0; i < Samples; i++)
        {
            double t = i / (double)(Samples - 1);
            double e = hi + (Math.PI / 2 - hi) * t * t * t;   // dense near the horizon
            _apparent[i] = e;
            _refraction[i] = air.Refraction(observerHeight, e);
        }
    }

    /// <summary>Observer height of the table, m MSL.</summary>
    public double ObserverHeight { get; }

    /// <summary>Lowest apparent elevation that is not the sea (or a duct), rad.</summary>
    public double ApparentHorizon { get; }

    /// <summary>True elevation of the apparent horizon, rad.</summary>
    public double TrueHorizon => ApparentHorizon - _refraction[0];

    /// <summary>Refraction at apparent elevation <paramref name="apparent"/> (rad); below the horizon its value there.</summary>
    public double Refraction(double apparent)
    {
        if (apparent <= _apparent[0])
            return _refraction[0];
        if (apparent >= _apparent[^1])
            return _refraction[^1];
        int lo = 0, hi = Samples - 1;
        while (hi - lo > 1)
        {
            int mid = (lo + hi) >> 1;
            if (_apparent[mid] <= apparent) lo = mid;
            else hi = mid;
        }
        double f = (apparent - _apparent[lo]) / (_apparent[hi] - _apparent[lo]);
        return _refraction[lo] + f * (_refraction[hi] - _refraction[lo]);
    }

    /// <summary>
    /// Apparent elevation of a body at true elevation <paramref name="trueElevation"/> (rad): the root of
    /// a − R(a) = true; below the true horizon the horizon's refraction is added (the body is not seen there).
    /// </summary>
    public double Apparent(double trueElevation)
    {
        if (trueElevation <= TrueHorizon)
            return trueElevation + _refraction[0];
        double a = trueElevation + Refraction(trueElevation);
        for (int i = 0; i < 8; i++)
        {
            double f = a - Refraction(a) - trueElevation;
            double slope = 1 - Slope(a);
            a -= f / Math.Max(slope, 0.2);
        }
        return a;
    }

    /// <summary>dR/da at apparent elevation <paramref name="apparent"/> (negative: refraction falls with elevation).</summary>
    public double Slope(double apparent)
    {
        double d = Math.Max(2e-5, 0.002 * (apparent - ApparentHorizon));
        double a0 = Math.Max(apparent - d, ApparentHorizon);
        return (Refraction(a0 + 2 * d) - Refraction(a0)) / (2 * d);
    }

    /// <summary>
    /// Ratio of the apparent vertical to horizontal size of a small disc centred at <paramref name="apparent"/>: the true
    /// vertical size maps to 1 / (1 − dR/da) of itself.
    /// </summary>
    public double Aspect(double apparent) => 1 / (1 - Slope(apparent));

    /// <summary>
    /// Ratio of the apparent vertical diameter to the horizontal one of a disc of angular radius
    /// <paramref name="radius"/> (rad) whose centre is at true elevation <paramref name="trueElevation"/>: its limbs
    /// refracted apart (about 0.8 for the sun on a sea-level horizon: 35′ under the lower limb, 29′ under the upper).
    /// </summary>
    public double DiscAspect(double trueElevation, double radius) =>
        (Apparent(trueElevation + radius) - Apparent(trueElevation - radius)) / (2 * radius);
}
