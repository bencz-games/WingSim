namespace WingSim.Systems.Runtime;

/// <summary>
/// The inverse geodesic problem on WGS-84 for the waypoint components (JSBSim calls GeographicLib's
/// <c>Geodesic::Inverse</c>): Vincenty's iteration (T. Vincenty, Survey Review XXIII, 1975), which agrees with
/// Karney's algorithm to well under a millimetre and 1e-9 rad except for nearly antipodal points, where it falls back
/// to the last iterate. Allocation-free.
/// </summary>
internal static class Geodesy
{
    private const double A = 6378137.0;
    private const double F = 1.0 / 298.257223563;
    private const double B = A * (1 - F);

    /// <summary>Distance (m) and initial azimuth (rad, clockwise from north, in (−π, π]) from point 1 to point 2.</summary>
    public static (double DistanceM, double Azimuth) Inverse(double lat1, double lon1, double lat2, double lon2)
    {
        double l = lon2 - lon1;
        double u1 = Math.Atan((1 - F) * Math.Tan(lat1));
        double u2 = Math.Atan((1 - F) * Math.Tan(lat2));
        double sinU1 = Math.Sin(u1), cosU1 = Math.Cos(u1), sinU2 = Math.Sin(u2), cosU2 = Math.Cos(u2);
        double lambda = l;
        double sinSigma = 0, cosSigma = 1, sigma = 0, cos2Alpha = 1, cos2SigmaM = 0, sinLambda = 0, cosLambda = 1;
        for (int i = 0; i < 200; i++)
        {
            sinLambda = Math.Sin(lambda);
            cosLambda = Math.Cos(lambda);
            double t1 = cosU2 * sinLambda, t2 = cosU1 * sinU2 - sinU1 * cosU2 * cosLambda;
            sinSigma = Math.Sqrt(t1 * t1 + t2 * t2);
            if (sinSigma == 0)
                return (0.0, 0.0);
            cosSigma = sinU1 * sinU2 + cosU1 * cosU2 * cosLambda;
            sigma = Math.Atan2(sinSigma, cosSigma);
            double sinAlpha = cosU1 * cosU2 * sinLambda / sinSigma;
            cos2Alpha = 1 - sinAlpha * sinAlpha;
            cos2SigmaM = cos2Alpha != 0 ? cosSigma - 2 * sinU1 * sinU2 / cos2Alpha : 0;
            double c = F / 16 * cos2Alpha * (4 + F * (4 - 3 * cos2Alpha));
            double previous = lambda;
            lambda = l + (1 - c) * F * sinAlpha * (sigma + c * sinSigma * (cos2SigmaM + c * cosSigma * (-1 + 2 * cos2SigmaM * cos2SigmaM)));
            if (Math.Abs(lambda - previous) < 1e-13)
                break;
        }
        double uSq = cos2Alpha * (A * A - B * B) / (B * B);
        double bigA = 1 + uSq / 16384 * (4096 + uSq * (-768 + uSq * (320 - 175 * uSq)));
        double bigB = uSq / 1024 * (256 + uSq * (-128 + uSq * (74 - 47 * uSq)));
        double deltaSigma = bigB * sinSigma * (cos2SigmaM + bigB / 4 * (cosSigma * (-1 + 2 * cos2SigmaM * cos2SigmaM) -
            bigB / 6 * cos2SigmaM * (-3 + 4 * sinSigma * sinSigma) * (-3 + 4 * cos2SigmaM * cos2SigmaM)));
        double distance = B * bigA * (sigma - deltaSigma);
        double azimuth = Math.Atan2(cosU2 * sinLambda, cosU1 * sinU2 - sinU1 * cosU2 * cosLambda);
        return (distance, azimuth);
    }
}
