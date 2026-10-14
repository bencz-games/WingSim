using WingSim.Core.Mathematics;

namespace WingSim.Core.Geodesy;

/// <summary>Geodetic position: latitude/longitude in radians, height above the WGS-84 ellipsoid in meters.</summary>
/// <param name="Latitude">Geodetic latitude, rad (north positive).</param>
/// <param name="Longitude">Longitude, rad (east positive).</param>
/// <param name="Height">Height above the WGS-84 ellipsoid, m (not MSL: the geoid is in WingSim.World).</param>
public readonly record struct GeodeticPosition(double Latitude, double Longitude, double Height)
{
    /// <summary>Creates a position from degrees (data files and UI use degrees).</summary>
    public static GeodeticPosition FromDegrees(double latDeg, double lonDeg, double height) =>
        new(latDeg * MathUtil.DegToRad, lonDeg * MathUtil.DegToRad, height);

    /// <summary>Latitude in degrees.</summary>
    public double LatitudeDegrees => Latitude * MathUtil.RadToDeg;

    /// <summary>Longitude in degrees.</summary>
    public double LongitudeDegrees => Longitude * MathUtil.RadToDeg;
}

/// <summary>
/// WGS-84 ellipsoid: conversions between geodetic and Earth-Centered Earth-Fixed (ECEF) coordinates,
/// local North-East-Down frames and the J2 gravity model.
/// </summary>
public static class Wgs84
{
    /// <summary>Equatorial radius a, m (defining constant).</summary>
    public const double SemiMajorAxis = 6378137.0;

    /// <summary>Flattening f = 1/298.257223563 (defining constant).</summary>
    public const double Flattening = 1.0 / 298.257223563;

    /// <summary>Polar radius b = a(1 − f), m.</summary>
    public const double SemiMinorAxis = SemiMajorAxis * (1.0 - Flattening);

    /// <summary>First eccentricity squared e² = f(2 − f).</summary>
    public const double EccentricitySquared = Flattening * (2.0 - Flattening);

    /// <summary>Second eccentricity squared e'² = e²/(1 − e²).</summary>
    public const double SecondEccentricitySquared = EccentricitySquared / (1.0 - EccentricitySquared);

    /// <summary>Earth's gravitational parameter GM, m³/s² (includes the atmosphere).</summary>
    public const double GravitationalParameter = 3.986004418e14; // GM, m^3/s^2

    /// <summary>
    /// Second zonal harmonic J2 (oblateness term of the gravity model): the WGS 84 value, J2 = −√5·C̄2,0 with the
    /// normalised coefficient C̄2,0 = −0.484166774985e-3 of NIMA TR8350.2 (3rd ed., Amendment 1, 2000, ch. 3 and 5).
    /// It is also the value of the NASA TM-2015-218675 EOM check cases (<c>J2 = 1.08262982e-3</c>).
    /// </summary>
    public const double J2 = 1.08262982131e-3;

    /// <summary>Earth rotation rate ω, rad/s (defining constant).</summary>
    public const double RotationRate = 7.292115e-5; // rad/s

    /// <summary>Earth angular velocity expressed in ECEF.</summary>
    public static readonly Vec3d EarthRotationEcef = new(0, 0, RotationRate);

    /// <summary>Geodetic position → ECEF, m (closed form).</summary>
    public static Vec3d GeodeticToEcef(in GeodeticPosition p)
    {
        double sinLat = Math.Sin(p.Latitude), cosLat = Math.Cos(p.Latitude);
        double sinLon = Math.Sin(p.Longitude), cosLon = Math.Cos(p.Longitude);
        double n = SemiMajorAxis / Math.Sqrt(1.0 - EccentricitySquared * sinLat * sinLat);
        return new Vec3d(
            (n + p.Height) * cosLat * cosLon,
            (n + p.Height) * cosLat * sinLon,
            (n * (1.0 - EccentricitySquared) + p.Height) * sinLat);
    }

    /// <summary>Closed form ECEF to geodetic conversion (Heikkinen 1982), exact to sub-millimetre.</summary>
    public static GeodeticPosition EcefToGeodetic(Vec3d ecef)
    {
        const double a = SemiMajorAxis, b = SemiMinorAxis, e2 = EccentricitySquared;
        double x = ecef.X, y = ecef.Y, z = ecef.Z;
        double p = Math.Sqrt(x * x + y * y);
        double lon = Math.Atan2(y, x);

        if (p < 1e-6)
        {
            // Poles: latitude is ±90°, height measured along the polar axis.
            return new GeodeticPosition(Math.CopySign(Math.PI / 2, z), lon, Math.Abs(z) - b);
        }

        double z2 = z * z;
        double f = 54.0 * b * b * z2;
        double g = p * p + (1.0 - e2) * z2 - e2 * (a * a - b * b);
        double c = e2 * e2 * f * p * p / (g * g * g);
        double s = Math.Cbrt(1.0 + c + Math.Sqrt(c * c + 2.0 * c));
        double k = s + 1.0 + 1.0 / s;
        double pp = f / (3.0 * k * k * g * g);
        double q = Math.Sqrt(1.0 + 2.0 * e2 * e2 * pp);
        double r0 = -(pp * e2 * p) / (1.0 + q)
                    + Math.Sqrt(0.5 * a * a * (1.0 + 1.0 / q) - pp * (1.0 - e2) * z2 / (q * (1.0 + q)) - 0.5 * pp * p * p);
        double t = p - e2 * r0;
        double u = Math.Sqrt(t * t + z2);
        double v = Math.Sqrt(t * t + (1.0 - e2) * z2);
        double z0 = b * b * z / (a * v);
        double h = u * (1.0 - b * b / (a * v));
        double lat = Math.Atan((z + SecondEccentricitySquared * z0) / p);
        return new GeodeticPosition(lat, lon, h);
    }

    /// <summary>
    /// Rotation from the local North-East-Down frame at (lat, lon) into ECEF.
    /// Columns of the equivalent matrix are the N, E and D unit vectors expressed in ECEF.
    /// </summary>
    public static Quatd NedToEcef(double latitude, double longitude)
    {
        double sLat = Math.Sin(latitude), cLat = Math.Cos(latitude);
        double sLon = Math.Sin(longitude), cLon = Math.Cos(longitude);
        var north = new Vec3d(-sLat * cLon, -sLat * sLon, cLat);
        var east = new Vec3d(-sLon, cLon, 0);
        var down = new Vec3d(-cLat * cLon, -cLat * sLon, -sLat);
        return Quatd.FromMatrix(Mat3d.FromColumns(north, east, down));
    }

    /// <summary>Gravitational acceleration (no centrifugal term) in ECEF using the J2 zonal harmonic.</summary>
    public static Vec3d GravitationEcef(Vec3d ecef)
    {
        double r2 = ecef.LengthSquared;
        double r = Math.Sqrt(r2);
        double mu_r3 = GravitationalParameter / (r2 * r);
        double zr2 = ecef.Z * ecef.Z / r2;
        double j2Term = 1.5 * J2 * (SemiMajorAxis * SemiMajorAxis / r2);
        double kxy = 1.0 + j2Term * (1.0 - 5.0 * zr2);
        double kz = 1.0 + j2Term * (3.0 - 5.0 * zr2);
        return new Vec3d(-mu_r3 * ecef.X * kxy, -mu_r3 * ecef.Y * kxy, -mu_r3 * ecef.Z * kz);
    }

    /// <summary>
    /// Gravitational potential energy per unit mass of the J2 field, U = −μ/r + μ·J2·a²·(3z² − r²)/(2r⁵), J/kg:
    /// the potential whose negative gradient is <see cref="GravitationEcef"/> (g = −∇U). Energy audits add the
    /// centrifugal potential −½|Ω×r|² to obtain the Jacobi integral of the rotating frame.
    /// </summary>
    public static double GravitationalPotential(Vec3d ecef)
    {
        double r2 = ecef.LengthSquared;
        double r = Math.Sqrt(r2);
        double j2 = J2 * SemiMajorAxis * SemiMajorAxis * (3.0 * ecef.Z * ecef.Z - r2) / (2.0 * r2 * r2 * r);
        return GravitationalParameter * (-1.0 / r + j2);
    }

    /// <summary>
    /// Centrifugal potential energy per unit mass in the rotating ECEF frame, −½|Ω×r|², J/kg (its negative gradient
    /// is the centrifugal acceleration −Ω×(Ω×r) of the equations of motion).
    /// </summary>
    public static double CentrifugalPotential(Vec3d ecef) =>
        -0.5 * RotationRate * RotationRate * (ecef.X * ecef.X + ecef.Y * ecef.Y);

    /// <summary>Geodetic surface normal (local "up") in ECEF.</summary>
    public static Vec3d UpEcef(double latitude, double longitude)
    {
        double cLat = Math.Cos(latitude);
        return new Vec3d(cLat * Math.Cos(longitude), cLat * Math.Sin(longitude), Math.Sin(latitude));
    }
}
