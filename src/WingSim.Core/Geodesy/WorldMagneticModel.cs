using System.Globalization;
using System.Reflection;

namespace WingSim.Core.Geodesy;

/// <summary>Main geomagnetic field at a point: north, east, down components (nT) and declination.</summary>
/// <param name="North">X, northward component, nT.</param>
/// <param name="East">Y, eastward component, nT.</param>
/// <param name="Down">Z, downward component, nT.</param>
public readonly record struct GeomagneticField(double North, double East, double Down)
{
    /// <summary>Horizontal intensity H, nT.</summary>
    public double Horizontal => Math.Sqrt(North * North + East * East);

    /// <summary>Declination (magnetic variation) D, degrees, positive east: magnetic heading = true heading − D.</summary>
    public double DeclinationDeg => Math.Atan2(East, North) * 180 / Math.PI;

    /// <summary>Inclination (dip) I, degrees, positive down.</summary>
    public double InclinationDeg => Math.Atan2(Down, Horizontal) * 180 / Math.PI;
}

/// <summary>
/// The World Magnetic Model (NOAA NCEI / BGS, WMM2025: epoch 2025.0, valid 2025–2030; public domain): the
/// degree-12 spherical-harmonic main field with its secular variation. Aviation publishes runway and route
/// headings magnetic, so the menus convert the true headings of the airport data with the declination here
/// (runway 10L at Guarulhos: 074° true, ≈ 096° magnetic in 2026).
/// <para>
/// Implementation after the WMM2025 technical report (Chulliat et al., NOAA NCEI, 2024, §1.2 equations 7–19):
/// geodetic → geocentric spherical coordinates, Schmidt semi-normalised associated Legendre functions,
/// field in the geocentric frame rotated to the geodetic one. Checked against the report's test values
/// (<c>WMM2025_TestValues.txt</c>). Outside 2025–2030 the secular variation is extrapolated (degrading by
/// roughly 0.1–0.2° a year), which is still far better than a fixed variation.
/// </para>
/// </summary>
public sealed class WorldMagneticModel
{
    private const int MaxDegree = 12;

    /// <summary>Geomagnetic reference radius, m.</summary>
    private const double ReferenceRadius = 6_371_200.0;

    private readonly double _epoch;
    private readonly double[,] _g = new double[MaxDegree + 1, MaxDegree + 1];
    private readonly double[,] _h = new double[MaxDegree + 1, MaxDegree + 1];
    private readonly double[,] _gDot = new double[MaxDegree + 1, MaxDegree + 1];
    private readonly double[,] _hDot = new double[MaxDegree + 1, MaxDegree + 1];
    private readonly double[,] _schmidt = new double[MaxDegree + 1, MaxDegree + 1];

    private static readonly Lazy<WorldMagneticModel> Wmm2025 = new(() =>
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("WingSim.Core.Geodesy.WMM2025.COF")
            ?? throw new InvalidOperationException("WMM2025.COF resource missing.");
        using var reader = new StreamReader(stream);
        return Parse(reader);
    });

    /// <summary>The built-in WMM2025 model.</summary>
    public static WorldMagneticModel Current => Wmm2025.Value;

    private WorldMagneticModel(double epoch)
    {
        _epoch = epoch;
        for (int n = 0; n <= MaxDegree; n++)
        {
            for (int m = 0; m <= n; m++)
            {
                double ratio = 1; // (n−m)!/(n+m)!
                for (int k = n - m + 1; k <= n + m; k++)
                    ratio /= k;
                _schmidt[n, m] = m == 0 ? 1 : Math.Sqrt(2 * ratio);
            }
        }
    }

    /// <summary>Epoch of the coefficients, decimal year.</summary>
    public double Epoch => _epoch;

    /// <summary>Reads a coefficient file in NOAA's <c>WMM.COF</c> format.</summary>
    public static WorldMagneticModel Parse(TextReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var header = reader.ReadLine() ?? throw new InvalidDataException("Empty WMM coefficient file.");
        double epoch = double.Parse(header.Split(' ', StringSplitOptions.RemoveEmptyEntries)[0], CultureInfo.InvariantCulture);
        var model = new WorldMagneticModel(epoch);
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            var f = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (f.Length < 6 || f[0].StartsWith("9999", StringComparison.Ordinal))
                break;
            int n = int.Parse(f[0], CultureInfo.InvariantCulture), m = int.Parse(f[1], CultureInfo.InvariantCulture);
            if (n > MaxDegree || m > n)
                throw new InvalidDataException($"WMM coefficient out of range: {line}");
            model._g[n, m] = double.Parse(f[2], CultureInfo.InvariantCulture);
            model._h[n, m] = double.Parse(f[3], CultureInfo.InvariantCulture);
            model._gDot[n, m] = double.Parse(f[4], CultureInfo.InvariantCulture);
            model._hDot[n, m] = double.Parse(f[5], CultureInfo.InvariantCulture);
        }
        return model;
    }

    /// <summary>Decimal year of a UTC instant (2026-07-02 ≈ 2026.5).</summary>
    public static double DecimalYear(DateTime utc)
    {
        var start = new DateTime(utc.Year, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        double days = DateTime.IsLeapYear(utc.Year) ? 366 : 365;
        return utc.Year + (utc - start).TotalDays / days;
    }

    /// <summary>Declination (magnetic variation), degrees, positive east, at a geodetic position and date.</summary>
    public double DeclinationDeg(GeodeticPosition position, DateTime utc) => Field(position, DecimalYear(utc)).DeclinationDeg;

    /// <summary>Main field at a geodetic position (height above the ellipsoid) and decimal year.</summary>
    public GeomagneticField Field(GeodeticPosition position, double decimalYear)
    {
        double dt = decimalYear - _epoch;

        // Geocentric spherical coordinates (eq. 7–8).
        var ecef = Wgs84.GeodeticToEcef(position);
        double p = Math.Sqrt(ecef.X * ecef.X + ecef.Y * ecef.Y);
        double r = Math.Sqrt(p * p + ecef.Z * ecef.Z);
        double phiC = Math.Atan2(ecef.Z, p);
        double lambda = position.Longitude;

        // Schmidt semi-normalised associated Legendre functions of sin φ' and their φ' derivatives, from the
        // unnormalised Ferrers functions (no Condon–Shortley phase) of colatitude θ = 90° − φ'.
        double mu = Math.Sin(phiC), s = Math.Cos(phiC);
        Span<double> pnm = stackalloc double[(MaxDegree + 2) * (MaxDegree + 2)];
        int stride = MaxDegree + 2;
        pnm[0] = 1;
        for (int m = 0; m <= MaxDegree + 1; m++)
        {
            if (m > 0)
                pnm[m * stride + m] = (2 * m - 1) * s * pnm[(m - 1) * stride + (m - 1)];
            if (m + 1 <= MaxDegree)
                pnm[(m + 1) * stride + m] = (2 * m + 1) * mu * pnm[m * stride + m];
            for (int n = m + 2; n <= MaxDegree; n++)
                pnm[n * stride + m] = ((2 * n - 1) * mu * pnm[(n - 1) * stride + m] - (n + m - 1) * pnm[(n - 2) * stride + m]) / (n - m);
        }

        double x = 0, y = 0, z = 0;
        double ratio = ReferenceRadius / r;
        double power = ratio * ratio; // (a/r)^(n+2), n = 0
        for (int n = 1; n <= MaxDegree; n++)
        {
            power *= ratio;
            for (int m = 0; m <= n; m++)
            {
                double g = _g[n, m] + dt * _gDot[n, m];
                double h = _h[n, m] + dt * _hDot[n, m];
                double cos = Math.Cos(m * lambda), sin = Math.Sin(m * lambda);
                double norm = _schmidt[n, m];
                double pn = norm * pnm[n * stride + m];
                // dP/dθ = ½[(n+m)(n−m+1) P_n^(m−1) − P_n^(m+1)]  (m ≥ 1);  dP_n^0/dθ = −P_n^1.
                double dTheta = m == 0
                    ? -(n >= 1 ? pnm[n * stride + 1] : 0)
                    : 0.5 * ((n + m) * (n - m + 1) * pnm[n * stride + m - 1] - (m + 1 <= n ? pnm[n * stride + m + 1] : 0));
                double dPhi = -norm * dTheta; // φ' = 90° − θ
                double gcos = g * cos + h * sin;
                x += -power * gcos * dPhi;
                y += power * m * (g * sin - h * cos) * pn;
                z += -(n + 1) * power * gcos * pn;
            }
        }
        if (s > 1e-12)
            y /= s;

        // Rotate from geocentric to geodetic axes (eq. 17).
        double psi = phiC - position.Latitude;
        double north = x * Math.Cos(psi) - z * Math.Sin(psi);
        double down = x * Math.Sin(psi) + z * Math.Cos(psi);
        return new GeomagneticField(north, y, down);
    }
}
