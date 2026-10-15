using WingSim.Core.Mathematics;

namespace WingSim.Environment.Celestial;

/// <summary>Apparent position of a body in the local sky.</summary>
public readonly record struct HorizontalCoordinates(double Azimuth, double Elevation)
{
    /// <summary>Unit vector towards the body in NED.</summary>
    public Vec3d DirectionNed
    {
        get
        {
            double c = Math.Cos(Elevation);
            return new Vec3d(c * Math.Cos(Azimuth), c * Math.Sin(Azimuth), -Math.Sin(Elevation));
        }
    }
}

/// <summary>
/// Solar position (low-precision almanac of the Astronomical Almanac / USNO, ~0.01°) with standard
/// atmospheric refraction; sidereal time comes from <see cref="Sidereal"/>.
/// Azimuth is measured from true north, clockwise; elevation above the horizon. Radians.
/// </summary>
public static class SunPosition
{
    /// <summary>Sun azimuth and elevation at a UTC instant for a place (latitude/longitude in radians).</summary>
    public static HorizontalCoordinates Compute(DateTime utc, double latitude, double longitude)
    {
        var geometric = ComputeGeometric(utc, latitude, longitude);
        return geometric with { Elevation = geometric.Elevation + Refraction(geometric.Elevation) };
    }

    /// <summary>
    /// Sun azimuth and true (unrefracted) elevation: what an observer's own refraction table (<see cref="RefractionTable"/>,
    /// traced through the air above them) turns into the apparent position.
    /// </summary>
    public static HorizontalCoordinates ComputeGeometric(DateTime utc, double latitude, double longitude)
    {
        if (utc.Kind == DateTimeKind.Local)
            utc = utc.ToUniversalTime();
        double n = JulianDay(utc) - 2451545.0;

        double meanLongitude = MathUtil.Wrap2Pi((280.460 + 0.9856474 * n) * MathUtil.DegToRad);
        double meanAnomaly = MathUtil.Wrap2Pi((357.528 + 0.9856003 * n) * MathUtil.DegToRad);
        double eclipticLongitude = meanLongitude
                                   + (1.915 * Math.Sin(meanAnomaly) + 0.020 * Math.Sin(2 * meanAnomaly)) * MathUtil.DegToRad;
        double obliquity = (23.439 - 0.0000004 * n) * MathUtil.DegToRad;

        double rightAscension = Math.Atan2(Math.Cos(obliquity) * Math.Sin(eclipticLongitude), Math.Cos(eclipticLongitude));
        double declination = Math.Asin(Math.Sin(obliquity) * Math.Sin(eclipticLongitude));

        double localSidereal = Sidereal.GreenwichMeanSiderealTime(utc) + longitude;
        double hourAngle = MathUtil.WrapPi(localSidereal - rightAscension);

        double sinElevation = Math.Sin(latitude) * Math.Sin(declination)
                              + Math.Cos(latitude) * Math.Cos(declination) * Math.Cos(hourAngle);
        double elevation = Math.Asin(Math.Clamp(sinElevation, -1, 1));
        double azimuth = Math.Atan2(-Math.Sin(hourAngle),
            Math.Tan(declination) * Math.Cos(latitude) - Math.Sin(latitude) * Math.Cos(hourAngle));

        return new HorizontalCoordinates(MathUtil.Wrap2Pi(azimuth), elevation);
    }

    /// <summary>
    /// Sæmundsson's refraction formula (true elevation in, refraction out, radians; sea level, 1010 hPa, 10 °C): the
    /// almanac's (sunrise and sunset times). The sky uses the traced <see cref="RefractionTable"/>.
    /// </summary>
    public static double Refraction(double elevation)
    {
        double h = elevation * MathUtil.RadToDeg;
        if (h < -2)
            return 0;
        double arcMinutes = 1.02 / Math.Tan((h + 10.3 / (h + 5.11)) * MathUtil.DegToRad);
        return arcMinutes / 60.0 * MathUtil.DegToRad;
    }

    /// <summary>
    /// Unit vector from the Earth's centre towards the Sun, ECEF, at a UTC instant (the same almanac, geocentric, without
    /// refraction): the direction of the subsolar point, for lighting the whole globe at once.
    /// </summary>
    public static Vec3d DirectionEcef(DateTime utc)
    {
        if (utc.Kind == DateTimeKind.Local)
            utc = utc.ToUniversalTime();
        double n = JulianDay(utc) - 2451545.0;
        double meanLongitude = MathUtil.Wrap2Pi((280.460 + 0.9856474 * n) * MathUtil.DegToRad);
        double meanAnomaly = MathUtil.Wrap2Pi((357.528 + 0.9856003 * n) * MathUtil.DegToRad);
        double eclipticLongitude = meanLongitude
                                   + (1.915 * Math.Sin(meanAnomaly) + 0.020 * Math.Sin(2 * meanAnomaly)) * MathUtil.DegToRad;
        double obliquity = (23.439 - 0.0000004 * n) * MathUtil.DegToRad;
        double rightAscension = Math.Atan2(Math.Cos(obliquity) * Math.Sin(eclipticLongitude), Math.Cos(eclipticLongitude));
        double declination = Math.Asin(Math.Sin(obliquity) * Math.Sin(eclipticLongitude));
        double longitude = rightAscension - Sidereal.GreenwichMeanSiderealTime(utc);
        return new Vec3d(Math.Cos(declination) * Math.Cos(longitude), Math.Cos(declination) * Math.Sin(longitude), Math.Sin(declination));
    }

    /// <summary>Julian day of a UTC instant (forwards to <see cref="Sidereal.JulianDay"/>).</summary>
    public static double JulianDay(DateTime utc) => Sidereal.JulianDay(utc);

    /// <summary>Earth–Sun distance, au (low-precision almanac, ±0.0003 au).</summary>
    public static double DistanceAu(DateTime utc)
    {
        double n = JulianDay(utc) - 2451545.0;
        double g = (357.528 + 0.9856003 * n) * MathUtil.DegToRad;
        return 1.00014 - 0.01671 * Math.Cos(g) - 0.00014 * Math.Cos(2 * g);
    }
}
