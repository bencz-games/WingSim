using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;
using WingSim.Core.Navigation;
using WingSim.Physics.Contact;

namespace WingSim.World.Navigation;

/// <summary>
/// The world's radio environment (<see cref="IRadioEnvironment"/>, research 14 A4 §6.1): the stations of a
/// <see cref="NavaidDatabase"/> and the propagation over the terrain of an <see cref="IGroundProvider"/>.
/// <para>
/// Line of sight: the straight path between the antennas sampled every ≈ 1 km (16–256 samples), each sample's
/// clearance over the ground (the DSM: hills, forests, buildings), with the standard refraction of a 4/3 effective
/// Earth radius (the ray bows up by d₁d₂/(8R) over the chord). Obstruction loss by knife-edge diffraction
/// (ITU-R P.526-15 §4.1, J(ν) = 6.9 + 20·log₁₀(√((ν−0.1)²+1) + ν − 0.1) for ν &gt; −0.78), over up to three edges by the
/// Deygout construction (§4.5.1). The receiver keeps the result in its <see cref="RadioPathCache"/> and the profile is
/// recomputed only after the receiver has moved by <see cref="RecomputeDistance"/>.
/// </para>
/// </summary>
public sealed class RadioEnvironment : IRadioEnvironment
{
    private const double SpeedOfLight = 299_792_458.0;
    private const double EarthRadius = 6_371_000.0;
    private const int MaxSamples = 256;
    private readonly NavaidDatabase _db;
    private readonly IGroundProvider _ground;
    private readonly double[] _clearance = new double[MaxSamples];
    private readonly double[] _distance = new double[MaxSamples];
    private readonly object _gate = new();

    /// <summary>Creates the environment.</summary>
    /// <param name="database">The stations.</param>
    /// <param name="ground">The terrain the paths cross.</param>
    public RadioEnvironment(NavaidDatabase database, IGroundProvider ground)
    {
        _db = database;
        _ground = ground;
    }

    /// <summary>The stations.</summary>
    public NavaidDatabase Database => _db;

    /// <summary>Distance from either antenna within which the ground is not an obstacle (the antenna's own siting), m.</summary>
    public double SitingClearance { get; set; } = 300;

    /// <summary>Receiver displacement after which a path's terrain profile is recomputed, m.</summary>
    public double RecomputeDistance { get; set; } = 500;

    /// <inheritdoc />
    public int Tune(NavBand band, double frequencyHz, Vec3d receiverEcef, Span<int> stations)
    {
        var list = _db.OnFrequency(band, frequencyHz);
        int count = 0;
        Span<double> dist = stackalloc double[stations.Length];
        for (int i = 0; i < list.Count; i++)
        {
            var st = _db.Stations[list[i]];
            double d = (st.PositionEcef - receiverEcef).Length;
            if (d > 2 * st.ServiceRange)
                continue;
            // Insert by distance, nearest first; drop the farthest when full.
            int at = count;
            while (at > 0 && dist[at - 1] > d)
                at--;
            if (at >= stations.Length)
                continue;
            int last = Math.Min(count, stations.Length - 1);
            for (int k = last; k > at; k--)
            {
                stations[k] = stations[k - 1];
                dist[k] = dist[k - 1];
            }
            stations[at] = list[i];
            dist[at] = d;
            count = Math.Min(count + 1, stations.Length);
        }
        return count;
    }

    /// <inheritdoc />
    public NavStation Station(int id) => _db.Stations[id];

    /// <inheritdoc />
    public RadioPath Path(int station, Vec3d receiverEcef, ref RadioPathCache cache)
    {
        var st = _db.Stations[station];
        double slant = (st.PositionEcef - receiverEcef).Length;
        if (cache.Station == station && (cache.ReceiverEcef - receiverEcef).Length < RecomputeDistance)
            return cache.Path with { SlantRange = slant };
        RadioPath path;
        lock (_gate)
            path = Profile(st.PositionEcef, receiverEcef, SpeedOfLight / st.FrequencyHz);
        cache.Station = station;
        cache.ReceiverEcef = receiverEcef;
        cache.Path = path;
        return path;
    }

    /// <summary>Knife-edge diffraction loss J(ν), dB (ITU-R P.526 eq. 31); 0 for ν ≤ −0.78.</summary>
    /// <param name="nu">Fresnel–Kirchhoff parameter ν.</param>
    /// <returns>Loss, dB.</returns>
    public static double KnifeEdgeLoss(double nu) =>
        nu <= -0.78 ? 0 : 6.9 + 20 * Math.Log10(Math.Sqrt((nu - 0.1) * (nu - 0.1) + 1) + nu - 0.1);

    /// <summary>
    /// Terrain profile between two antennas: line of sight and the Deygout diffraction loss. Fills the clearance
    /// (ray height above the ground, refraction included) and the distance from the first antenna of each sample.
    /// </summary>
    private RadioPath Profile(Vec3d a, Vec3d b, double wavelength)
    {
        double total = (b - a).Length;
        int n = Math.Clamp((int)(total / 1000), 16, MaxSamples);
        bool clear = true;
        for (int i = 0; i < n; i++)
        {
            double t = (i + 0.5) / n;
            var p = a + (b - a) * t;
            double d1 = t * total, d2 = total - d1;
            // The antennas' own foreground (their siting area, where a glide slope's ground plane is part of the
            // antenna) is not an obstacle.
            if (Math.Min(d1, d2) < SitingClearance)
            {
                _clearance[i] = double.PositiveInfinity;
                _distance[i] = d1;
                continue;
            }
            var g = _ground.Query(p);
            // HeightAboveGround is the point's height over the ground below it; the refracted ray is higher by d₁d₂/(8R).
            double c = g.HeightAboveGround + d1 * d2 / (8 * EarthRadius);
            _clearance[i] = c;
            _distance[i] = d1;
            if (c <= 0)
                clear = false;
        }
        double loss = Deygout(0, n, 0, 0, total, 0, wavelength, depth: 0);
        return new RadioPath(total, clear, loss);
    }

    /// <summary>
    /// Deygout's method over samples [<paramref name="from"/>, <paramref name="to"/>) of a (sub-)path between terminals at
    /// distances <paramref name="start"/> and <paramref name="end"/> whose clearances below the main ray are
    /// <paramref name="cStart"/> and <paramref name="cEnd"/> (0 for an antenna, the edge's clearance for an edge): the
    /// obstruction of each sample is measured from the line joining the two terminals. The main edge, then the worst
    /// edge on each side of it (three edges at most).
    /// </summary>
    private double Deygout(int from, int to, double start, double cStart, double end, double cEnd, double wavelength, int depth)
    {
        double span = end - start;
        if (to - from < 1 || span <= 0)
            return 0;
        int worst = -1;
        double nuMax = double.NegativeInfinity;
        for (int i = from; i < to; i++)
        {
            double d1 = _distance[i] - start, d2 = end - _distance[i];
            if (d1 <= 0 || d2 <= 0)
                continue;
            double line = cStart + (cEnd - cStart) * d1 / span;
            double h = line - _clearance[i]; // obstruction height above the terminals' line
            double nu = h * Math.Sqrt(2 * span / (wavelength * d1 * d2));
            if (nu > nuMax)
            {
                nuMax = nu;
                worst = i;
            }
        }
        if (worst < 0 || nuMax <= -0.78)
            return 0;
        double loss = KnifeEdgeLoss(nuMax);
        if (depth == 0)
        {
            double edge = _distance[worst], cEdge = _clearance[worst];
            loss += Deygout(from, worst, start, cStart, edge, cEdge, wavelength, depth + 1);
            loss += Deygout(worst + 1, to, edge, cEdge, end, cEnd, wavelength, depth + 1);
        }
        return loss;
    }
}
