using WingSim.Core.Mathematics;

namespace WingSim.Environment.Celestial;

/// <summary>
/// Earth orientation for the sky: Julian dates, Greenwich mean sidereal time and precession, giving the
/// rotation from catalogue (J2000 mean equator) coordinates to the Earth-fixed ECEF frame. Nutation
/// (≤ 17″) and polar motion are ignored: below the size of a pixel.
/// Equatorial vectors: x towards the equinox, z towards the celestial pole.
/// </summary>
public static class Sidereal
{
    /// <summary>
    /// TT − UT1, s. ≈ 69.2 s for 2020–2026 (IERS Bulletin A). Only matters for the Moon (0.5″/s).
    /// </summary>
    public const double DeltaTSeconds = 69.2;

    /// <summary>Julian day of a UTC instant.</summary>
    public static double JulianDay(DateTime utc)
    {
        if (utc.Kind == DateTimeKind.Local)
            utc = utc.ToUniversalTime();
        return utc.ToOADate() + 2415018.5;
    }

    /// <summary>Julian centuries of Terrestrial Time since J2000.0 for a UTC instant.</summary>
    public static double JulianCenturiesTt(DateTime utc) => (JulianDay(utc) + DeltaTSeconds / 86400 - 2451545.0) / 36525;

    /// <summary>Greenwich mean sidereal time, rad in [0, 2π) (Meeus, Astronomical Algorithms, eq. 12.4).</summary>
    public static double GreenwichMeanSiderealTime(DateTime utc)
    {
        double jd = JulianDay(utc);
        double t = (jd - 2451545.0) / 36525;
        double degrees = 280.46061837 + 360.98564736629 * (jd - 2451545.0) + 0.000387933 * t * t - t * t * t / 38710000;
        return MathUtil.Wrap2Pi(degrees * MathUtil.DegToRad);
    }

    /// <summary>Mean obliquity of the ecliptic, rad (Meeus eq. 22.2).</summary>
    public static double MeanObliquity(double julianCenturiesTt)
    {
        double t = julianCenturiesTt;
        double arcsec = 21.448 - 46.8150 * t - 0.00059 * t * t + 0.001813 * t * t * t;
        return (23 + 26 / 60.0 + arcsec / 3600) * MathUtil.DegToRad;
    }

    /// <summary>
    /// Precession of the mean equator from J2000.0 to the date (Meeus ch. 21, IAU 1976 angles ζ, z, θ):
    /// v_date = P · v_J2000.
    /// </summary>
    public static Mat3d PrecessionFromJ2000(double julianCenturiesTt)
    {
        double t = julianCenturiesTt;
        const double ArcsecToRad = Math.PI / (180 * 3600);
        double zeta = (2306.2181 * t + 0.30188 * t * t + 0.017998 * t * t * t) * ArcsecToRad;
        double z = (2306.2181 * t + 1.09468 * t * t + 0.018203 * t * t * t) * ArcsecToRad;
        double theta = (2004.3109 * t - 0.42665 * t * t - 0.041833 * t * t * t) * ArcsecToRad;
        // Meeus 21.4: rotate by ζ about the pole, tilt by θ, rotate by z.
        return RotationZ(z) * RotationY(-theta) * RotationZ(zeta);
    }

    /// <summary>Equatorial coordinates of date → ECEF: the Earth has turned by GMST about the pole.</summary>
    public static Mat3d EquatorOfDateToEcef(DateTime utc) => RotationZ(-GreenwichMeanSiderealTime(utc));

    /// <summary>Catalogue (J2000) direction → ECEF direction at <paramref name="utc"/>.</summary>
    public static Mat3d J2000ToEcef(DateTime utc) => EquatorOfDateToEcef(utc) * PrecessionFromJ2000(JulianCenturiesTt(utc));

    /// <summary>Unit vector of right ascension / declination (rad) in the equatorial frame.</summary>
    public static Vec3d EquatorialDirection(double rightAscension, double declination)
    {
        double c = Math.Cos(declination);
        return new Vec3d(c * Math.Cos(rightAscension), c * Math.Sin(rightAscension), Math.Sin(declination));
    }

    /// <summary>Active rotation by <paramref name="angle"/> about +Z.</summary>
    public static Mat3d RotationZ(double angle)
    {
        double c = Math.Cos(angle), s = Math.Sin(angle);
        return new Mat3d(c, -s, 0, s, c, 0, 0, 0, 1);
    }

    /// <summary>Active rotation by <paramref name="angle"/> about +Y.</summary>
    public static Mat3d RotationY(double angle)
    {
        double c = Math.Cos(angle), s = Math.Sin(angle);
        return new Mat3d(c, 0, s, 0, 1, 0, -s, 0, c);
    }

    /// <summary>Active rotation by <paramref name="angle"/> about +X.</summary>
    public static Mat3d RotationX(double angle)
    {
        double c = Math.Cos(angle), s = Math.Sin(angle);
        return new Mat3d(1, 0, 0, 0, c, -s, 0, s, c);
    }
}
