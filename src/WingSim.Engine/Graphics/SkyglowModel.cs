using WingSim.Environment.Celestial;

namespace WingSim.Engine.Graphics;

/// <summary>
/// Artificial skyglow: the light of the cities around the viewer scattered by the air above them, the orange
/// dome over São Paulo seen from anywhere near it. Single scattering of a grid of ground sources (the
/// night-light field: mean upward luminance per 4 km cell, emitted as Lambertian) by the Rayleigh and aerosol
/// columns of the current atmosphere, attenuated on the way up and to the viewer; the integral Garstang's model
/// evaluates for the night-sky atlases (Garstang 1986, PASP 98; Falchi et al. 2016, Sci. Adv. 2), without his
/// near-horizontal emission term and without multiple scattering, so the horizon gains a little less than
/// measured. São Paulo (0.5 cd/m² mean within 30 km, 20 km visibility) gives ≈ 10 mcd/m² at the zenith, at the top
/// of the 3–10 mcd/m² Falchi's atlas gives for the city (the nadir-viewed VIIRS radiance taken as Lambertian).
/// <para>
/// The sky shader needs only a few numbers: the azimuth-mean radiance at <see cref="ElevationsDeg"/> and the first
/// azimuthal harmonic at 8° (towards the light centroid). The table is rebuilt when the sources, the viewer's
/// position (2 km) or height (15 %), or the haze change, one direction per <see cref="Step"/> call
/// (≈ 0.05 ms, 64 per rebuild), and published when complete: no allocation after construction.
/// </para>
/// </summary>
public sealed class SkyglowModel
{
    /// <summary>Elevations of the radiance profile, degrees (the shader interpolates linearly between them).</summary>
    public static readonly float[] ElevationsDeg = [0.5f, 3f, 8f, 15f, 30f, 50f, 70f, 90f];

    private const int Azimuths = 8;
    private const int Steps = 24;
    private const double FirstStep = 30, LastDistance = 120_000, Ceiling = 30_000;
    private const double AerosolAsymmetry = 0.75;
    private const int LobeRow = 2; // 8°

    private readonly double[] _x, _z, _flux;   // sources: east, north (m, from the viewer), L·A (cd)
    private int _sources;
    private readonly double[] _rowMean = new double[8], _rowCos = new double[8], _rowSin = new double[8];
    private int _next = -1;
    private double _height, _sigmaR, _sigmaM, _hazeHeight;

    // Last request (rebuild triggers).
    private int _version = int.MinValue;
    private double _east, _north, _builtHeight, _builtHaze;

    public SkyglowModel(int maxSources = 256)
    {
        _x = new double[maxSources];
        _z = new double[maxSources];
        _flux = new double[maxSources];
    }

    /// <summary>Azimuth-mean luminance at <see cref="ElevationsDeg"/>, cd/m², with every light on.</summary>
    public float[] Profile { get; } = new float[8];

    /// <summary>Horizontal unit vector (east, north) towards the brightest part of the horizon.</summary>
    public (float East, float North) LobeDirection { get; private set; } = (1, 0);

    /// <summary>Relative first azimuthal harmonic at 8°: radiance ∝ 1 + gain · cos(azimuth from the lobe).</summary>
    public float LobeGain { get; private set; }

    /// <summary>Number of completed rebuilds.</summary>
    public int Version { get; private set; }

    /// <summary>
    /// Starts a rebuild if the sources or the viewer changed enough. <paramref name="luminance"/> is the field's
    /// grid (row 0 north, column 0 west, cd/m²), <paramref name="cellMetres"/> its cell size,
    /// <paramref name="sourceVersion"/> its version; the viewer is <paramref name="viewerEast"/>,
    /// <paramref name="viewerNorth"/> metres from the grid centre at <paramref name="height"/> above the
    /// sources; <paramref name="hazeExtinction"/> is the sea-level aerosol extinction (1/m) with its scale height.
    /// </summary>
    public void Request(ReadOnlySpan<float> luminance, int gridSize, double cellMetres, int sourceVersion,
                        double viewerEast, double viewerNorth, double height, double hazeExtinction, double hazeHeight)
    {
        height = Math.Max(height, 2);
        bool moved = Math.Abs(viewerEast - _east) > 2000 || Math.Abs(viewerNorth - _north) > 2000;
        bool climbed = Math.Abs(height - _builtHeight) > 0.15 * Math.Max(_builtHeight, 100);
        bool haze = Math.Abs(hazeExtinction - _builtHaze) > 0.15 * Math.Max(_builtHaze, 1e-6);
        if (sourceVersion == _version && !moved && !climbed && !haze)
            return;
        _version = sourceVersion;
        _east = viewerEast;
        _north = viewerNorth;
        _builtHeight = height;
        _builtHaze = hazeExtinction;
        _height = height;
        _sigmaR = AtmosphericScattering.RayleighScattering.G;
        _sigmaM = Math.Max(hazeExtinction, 0);
        _hazeHeight = Math.Max(hazeHeight, 100);
        double area = cellMetres * cellMetres;
        _sources = 0;
        for (int row = 0; row < gridSize; row++)
        {
            for (int column = 0; column < gridSize; column++)
            {
                double l = luminance[row * gridSize + column];
                if (!(l > 0) || _sources == _x.Length)
                    continue;
                _x[_sources] = (column - (gridSize - 1) * 0.5) * cellMetres - viewerEast;
                _z[_sources] = ((gridSize - 1) * 0.5 - row) * cellMetres - viewerNorth;
                _flux[_sources] = l * area;
                _sources++;
            }
        }
        _next = 0;
    }

    /// <summary>Computes the next direction of a pending rebuild (64 per rebuild); publishes the table after the last.</summary>
    public void Step()
    {
        if (_next < 0)
            return;
        int r = _next / Azimuths, a = _next % Azimuths;
        double e = ElevationsDeg[r] * (Math.PI / 180);
        double az = 2 * Math.PI * a / Azimuths;
        double value = Radiance(Math.Cos(e) * Math.Cos(az), Math.Sin(e), Math.Cos(e) * Math.Sin(az));
        if (a == 0)
            _rowMean[r] = _rowCos[r] = _rowSin[r] = 0;
        _rowMean[r] += value / Azimuths;
        _rowCos[r] += 2 * value * Math.Cos(az) / Azimuths;
        _rowSin[r] += 2 * value * Math.Sin(az) / Azimuths;
        if (++_next < ElevationsDeg.Length * Azimuths)
            return;
        _next = -1;
        for (int i = 0; i < Profile.Length; i++)
            Profile[i] = (float)_rowMean[i];
        double amplitude = Math.Sqrt(_rowCos[LobeRow] * _rowCos[LobeRow] + _rowSin[LobeRow] * _rowSin[LobeRow]);
        LobeGain = _rowMean[LobeRow] > 0 ? (float)Math.Min(amplitude / _rowMean[LobeRow], 1) : 0;
        LobeDirection = amplitude > 0 ? ((float)(_rowCos[LobeRow] / amplitude), (float)(_rowSin[LobeRow] / amplitude)) : (1f, 0f);
        Version++;
    }

    /// <summary>Runs a whole pending rebuild at once (tests, first frame).</summary>
    public void Complete()
    {
        while (_next >= 0)
            Step();
    }

    // Luminance (cd/m²) seen along the direction (east, up, north) from the viewer, single scattering.
    private double Radiance(double we, double wu, double wn)
    {
        double total = 0, tauViewer = 0, previous = 0;
        double ratio = Math.Pow(LastDistance / FirstStep, 1.0 / Steps);
        double t1 = FirstStep;
        for (int k = 0; k < Steps; k++)
        {
            double t0 = previous;
            double ds = t1 - t0;
            double t = 0.5 * (t0 + t1);
            previous = t1;
            t1 *= ratio;
            double z = _height + wu * t;
            if (z < 0 || z > Ceiling)
                break;
            double sr = _sigmaR * Math.Exp(-z / AtmosphericScattering.RayleighHeight);
            double sm = _sigmaM * Math.Exp(-z / _hazeHeight);
            double transmittance = Math.Exp(-tauViewer - 0.5 * (sr + sm) * ds);
            tauViewer += (sr + sm) * ds;
            // Column optical depth from the ground to z (vertical), for the slant path from each source.
            double column = _sigmaR * AtmosphericScattering.RayleighHeight * (1 - Math.Exp(-z / AtmosphericScattering.RayleighHeight))
                          + _sigmaM * _hazeHeight * (1 - Math.Exp(-z / _hazeHeight));
            double px = we * t, pz = wn * t;
            double scattered = 0;
            for (int i = 0; i < _sources; i++)
            {
                double dx = px - _x[i], dz = pz - _z[i];
                double d2 = dx * dx + dz * dz + z * z;
                double d = Math.Sqrt(d2);
                double cosSource = z / d;
                double illuminance = _flux[i] * cosSource / d2 * Math.Exp(-column / Math.Max(cosSource, 0.05));
                // Light travels along (dx, z, dz)/d and leaves towards the viewer along −w.
                double mu = -(dx * we + z * wu + dz * wn) / d;
                double rayleigh = 3 / (16 * Math.PI) * (1 + mu * mu);
                double g = AerosolAsymmetry;
                double x = 1 + g * g - 2 * g * mu;
                double mie = (1 - g * g) / (4 * Math.PI * x * Math.Sqrt(x));
                scattered += illuminance * (sr * rayleigh + sm * mie);
            }
            total += scattered * transmittance * ds;
        }
        return total;
    }
}
