namespace WingSim.Core.Geodesy;

/// <summary>
/// Transverse Mercator projection on an ellipsoid with Krüger's series to sixth order in the third flattening
/// n (Karney 2011, "Transverse Mercator with an accuracy of a few nanometers", J. Geodesy 85:475): errors below
/// 5 nm within 3 900 km of the central meridian, the projection behind UTM and so behind the Sentinel-2
/// granules the imagery mosaic is built from. Angles in radians, coordinates in metres.
/// </summary>
public sealed class TransverseMercator
{
    private readonly double _a1, _e, _k0;
    private readonly double[] _alpha = new double[7], _beta = new double[7];

    /// <param name="semiMajorAxis">a, m.</param>
    /// <param name="flattening">f.</param>
    /// <param name="scale">Scale on the central meridian k₀ (UTM: 0.9996).</param>
    public TransverseMercator(double semiMajorAxis, double flattening, double scale)
    {
        double n = flattening / (2 - flattening);
        double n2 = n * n, n3 = n2 * n, n4 = n3 * n, n5 = n4 * n, n6 = n5 * n;
        _a1 = semiMajorAxis / (1 + n) * (1 + n2 / 4 + n4 / 64 + n6 / 256);
        _e = Math.Sqrt(flattening * (2 - flattening));
        _k0 = scale;
        _alpha[1] = n / 2 - 2 * n2 / 3 + 5 * n3 / 16 + 41 * n4 / 180 - 127 * n5 / 288 + 7891 * n6 / 37800;
        _alpha[2] = 13 * n2 / 48 - 3 * n3 / 5 + 557 * n4 / 1440 + 281 * n5 / 630 - 1983433 * n6 / 1935360;
        _alpha[3] = 61 * n3 / 240 - 103 * n4 / 140 + 15061 * n5 / 26880 + 167603 * n6 / 181440;
        _alpha[4] = 49561 * n4 / 161280 - 179 * n5 / 168 + 6601661 * n6 / 7257600;
        _alpha[5] = 34729 * n5 / 80640 - 3418889 * n6 / 1995840;
        _alpha[6] = 212378941 * n6 / 319334400;
        _beta[1] = n / 2 - 2 * n2 / 3 + 37 * n3 / 96 - n4 / 360 - 81 * n5 / 512 + 96199 * n6 / 604800;
        _beta[2] = n2 / 48 + n3 / 15 - 437 * n4 / 1440 + 46 * n5 / 105 - 1118711 * n6 / 3870720;
        _beta[3] = 17 * n3 / 480 - 37 * n4 / 840 - 209 * n5 / 4480 + 5569 * n6 / 90720;
        _beta[4] = 4397 * n4 / 161280 - 11 * n5 / 504 - 830251 * n6 / 7257600;
        _beta[5] = 4583 * n5 / 161280 - 108847 * n6 / 3991680;
        _beta[6] = 20648693 * n6 / 638668800;
    }

    /// <summary>UTM on WGS-84 (k₀ = 0.9996).</summary>
    public static TransverseMercator Utm { get; } = new(Wgs84.SemiMajorAxis, Wgs84.Flattening, 0.9996);

    /// <summary>Easting and northing relative to the central meridian and the equator (no false origin), m.</summary>
    public (double X, double Y) Forward(double latitude, double longitudeFromCentralMeridian)
    {
        double sinPhi = Math.Sin(latitude);
        double t = Math.Sinh(Math.Atanh(sinPhi) - _e * Math.Atanh(_e * sinPhi));
        double xiP = Math.Atan2(t, Math.Cos(longitudeFromCentralMeridian));
        double etaP = Math.Atanh(Math.Sin(longitudeFromCentralMeridian) / Math.Sqrt(1 + t * t));
        double xi = xiP, eta = etaP;
        for (int j = 1; j <= 6; j++)
        {
            xi += _alpha[j] * Math.Sin(2 * j * xiP) * Math.Cosh(2 * j * etaP);
            eta += _alpha[j] * Math.Cos(2 * j * xiP) * Math.Sinh(2 * j * etaP);
        }
        return (_k0 * _a1 * eta, _k0 * _a1 * xi);
    }

    /// <summary>Latitude and longitude from the central meridian (rad) of projected coordinates without false origin.</summary>
    public (double Latitude, double Longitude) Inverse(double x, double y)
    {
        double xi = y / (_k0 * _a1), eta = x / (_k0 * _a1);
        double xiP = xi, etaP = eta;
        for (int j = 1; j <= 6; j++)
        {
            xiP -= _beta[j] * Math.Sin(2 * j * xi) * Math.Cosh(2 * j * eta);
            etaP -= _beta[j] * Math.Cos(2 * j * xi) * Math.Sinh(2 * j * eta);
        }
        double sinhEta = Math.Sinh(etaP), cosXi = Math.Cos(xiP);
        double tauP = Math.Sin(xiP) / Math.Sqrt(sinhEta * sinhEta + cosXi * cosXi);
        double lambda = Math.Atan2(sinhEta, cosXi);
        // Conformal → geographic latitude (Karney 2011, eqs. 19–21), Newton from τ = τ′.
        double e2 = _e * _e, tau = tauP;
        for (int i = 0; i < 5; i++)
        {
            double s = Math.Sqrt(1 + tau * tau);
            double sigma = Math.Sinh(_e * Math.Atanh(_e * tau / s));
            double tauI = tau * Math.Sqrt(1 + sigma * sigma) - sigma * s;
            double d = (tauP - tauI) / Math.Sqrt(1 + tauI * tauI) * (1 + (1 - e2) * tau * tau) / ((1 - e2) * s);
            tau += d;
            if (Math.Abs(d) < 1e-14)
                break;
        }
        return (Math.Atan(tau), lambda);
    }

    /// <summary>Central meridian of a UTM zone (1–60), rad.</summary>
    public static double UtmCentralMeridian(int zone) => (zone * 6 - 183) * Math.PI / 180;

    /// <summary>UTM easting/northing (with the 500 km false easting and, south, the 10 000 km false northing).</summary>
    public static (double Easting, double Northing) ToUtm(double latitude, double longitude, int zone, bool south)
    {
        double dl = Math.IEEERemainder(longitude - UtmCentralMeridian(zone), 2 * Math.PI);
        var (x, y) = Utm.Forward(latitude, dl);
        return (x + 500_000, south ? y + 10_000_000 : y);
    }

    /// <summary>Latitude and longitude (rad) of UTM coordinates.</summary>
    public static (double Latitude, double Longitude) FromUtm(double easting, double northing, int zone, bool south)
    {
        var (lat, dl) = Utm.Inverse(easting - 500_000, south ? northing - 10_000_000 : northing);
        return (lat, Math.IEEERemainder(dl + UtmCentralMeridian(zone), 2 * Math.PI));
    }
}
