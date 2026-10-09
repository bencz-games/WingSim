using WingSim.Core.Mathematics;

namespace WingSim.Environment.Celestial;

/// <summary>The Moon as seen by an observer: direction, distance, phase and brightness.</summary>
/// <param name="DirectionEcef">Unit vector from the observer to the Moon (topocentric, includes parallax).</param>
/// <param name="DistanceKm">Observer–Moon distance, km.</param>
/// <param name="PhaseAngle">Sun–Moon–observer angle, rad (0 = full, π = new).</param>
/// <param name="IlluminatedFraction">Fraction of the disc that is lit, 0..1.</param>
/// <param name="Illuminance">Illuminance at the observer above the atmosphere, lux (full Moon ≈ 0.26).</param>
/// <param name="AngularRadius">Apparent angular radius, rad (≈ 0.259°).</param>
public readonly record struct MoonState(
    Vec3d DirectionEcef, double DistanceKm, double PhaseAngle, double IlluminatedFraction, double Illuminance, double AngularRadius);

/// <summary>
/// Lunar ephemeris after Meeus, Astronomical Algorithms (2nd ed.), ch. 47, keeping the periodic terms
/// above ~0.002° (error ≲ 0.01° in longitude, ≲ 0.005° in latitude, ≲ 20 km in distance). The
/// topocentric parallax (up to ~1°, two lunar diameters) is applied exactly by subtracting the observer's
/// ECEF position. Brightness from Allen's phase law, m(α) = −12.73 + 0.026|α| + 4e-9 α⁴ (α in degrees).
/// </summary>
public static class MoonPosition
{
    /// <summary>Mean Earth–Moon distance, km, at which Allen's magnitudes apply.</summary>
    public const double MeanDistanceKm = 384_400;

    private const double AuKm = 149_597_870.7;

    // Meeus table 47.A: multiples of D, M, M', F; Σl coefficient (1e-6 °); Σr coefficient (1e-3 km).
    private static readonly (int D, int M, int Mp, int F, double L, double R)[] LongitudeDistanceTerms =
    [
        (0, 0, 1, 0, 6288774, -20905355), (2, 0, -1, 0, 1274027, -3699111), (2, 0, 0, 0, 658314, -2955968),
        (0, 0, 2, 0, 213618, -569925), (0, 1, 0, 0, -185116, 48888), (0, 0, 0, 2, -114332, -3149),
        (2, 0, -2, 0, 58793, 246158), (2, -1, -1, 0, 57066, -152138), (2, 0, 1, 0, 53322, -170733),
        (2, -1, 0, 0, 45758, -204586), (0, 1, -1, 0, -40923, -129620), (1, 0, 0, 0, -34720, 108743),
        (0, 1, 1, 0, -30383, 104755), (2, 0, 0, -2, 15327, 10321), (0, 0, 1, 2, -12528, 0),
        (0, 0, 1, -2, 10980, 79661), (4, 0, -1, 0, 10675, -34782), (0, 0, 3, 0, 10034, -23210),
        (4, 0, -2, 0, 8548, -21636), (2, 1, -1, 0, -7888, 24208), (2, 1, 0, 0, -6766, 30824),
        (1, 0, -1, 0, -5163, -8379), (1, 1, 0, 0, 4987, -16675), (2, -1, 1, 0, 4036, -12831),
        (2, 0, 2, 0, 3994, -10445), (4, 0, 0, 0, 3861, -11650), (2, 0, -3, 0, 3665, 14403),
        (0, 1, -2, 0, -2689, -7003), (2, 0, -1, 2, -2602, 0), (2, -1, -2, 0, 2390, 10056),
        (1, 0, 1, 0, -2348, 6322), (2, -2, 0, 0, 2236, -9884),
    ];

    // Meeus table 47.B: multiples of D, M, M', F; Σb coefficient (1e-6 °).
    private static readonly (int D, int M, int Mp, int F, double B)[] LatitudeTerms =
    [
        (0, 0, 0, 1, 5128122), (0, 0, 1, 1, 280602), (0, 0, 1, -1, 277693), (2, 0, 0, -1, 173237),
        (2, 0, -1, 1, 55413), (2, 0, -1, -1, 46271), (2, 0, 0, 1, 32573), (0, 0, 2, 1, 17198),
        (2, 0, 1, -1, 9266), (0, 0, 2, -1, 8822), (2, -1, 0, -1, 8216), (2, 0, -2, -1, 4324),
        (2, 0, 1, 1, 4200), (2, 1, 0, -1, -3359), (2, -1, -1, 1, 2463), (2, -1, 0, 1, 2211),
        (2, -1, -1, -1, 2065), (0, 1, -1, -1, -1870), (4, 0, -1, -1, 1828), (0, 1, 0, 1, -1794),
        (0, 0, 0, 3, -1749), (0, 1, -1, 1, -1565), (1, 0, 0, 1, -1491), (0, 1, 1, 1, -1475),
        (0, 1, 1, -1, -1410), (0, 1, 0, -1, -1344), (1, 0, 0, -1, -1335), (0, 0, 3, 1, 1107),
    ];

    /// <summary>
    /// Geocentric ecliptic longitude and latitude (mean equinox of date, rad) and distance (km) for a
    /// time in Julian centuries of TT since J2000.0.
    /// </summary>
    public static (double Longitude, double Latitude, double DistanceKm) GeocentricEcliptic(double julianCenturiesTt)
    {
        double t = julianCenturiesTt;
        double Deg(double x) => MathUtil.Wrap2Pi(x * MathUtil.DegToRad);
        double lp = Deg(218.3164477 + 481267.88123421 * t - 0.0015786 * t * t + t * t * t / 538841 - t * t * t * t / 65194000);
        double d = Deg(297.8501921 + 445267.1114034 * t - 0.0018819 * t * t + t * t * t / 545868 - t * t * t * t / 113065000);
        double m = Deg(357.5291092 + 35999.0502909 * t - 0.0001536 * t * t + t * t * t / 24490000);
        double mp = Deg(134.9633964 + 477198.8675055 * t + 0.0087414 * t * t + t * t * t / 69699 - t * t * t * t / 14712000);
        double f = Deg(93.2720950 + 483202.0175233 * t - 0.0036539 * t * t - t * t * t / 3526000 + t * t * t * t / 863310000);
        double a1 = Deg(119.75 + 131.849 * t);
        double a2 = Deg(53.09 + 479264.290 * t);
        double a3 = Deg(313.45 + 481266.484 * t);
        double e = 1 - 0.002516 * t - 0.0000074 * t * t;

        double sumL = 0, sumR = 0, sumB = 0;
        foreach (var (td, tm, tmp, tf, cl, cr) in LongitudeDistanceTerms)
        {
            double arg = td * d + tm * m + tmp * mp + tf * f;
            double ecc = Math.Abs(tm) == 1 ? e : Math.Abs(tm) == 2 ? e * e : 1;
            sumL += cl * ecc * Math.Sin(arg);
            sumR += cr * ecc * Math.Cos(arg);
        }
        foreach (var (td, tm, tmp, tf, cb) in LatitudeTerms)
        {
            double arg = td * d + tm * m + tmp * mp + tf * f;
            double ecc = Math.Abs(tm) == 1 ? e : Math.Abs(tm) == 2 ? e * e : 1;
            sumB += cb * ecc * Math.Sin(arg);
        }
        // Additive terms (Venus, Jupiter, flattening of the Earth).
        sumL += 3958 * Math.Sin(a1) + 1962 * Math.Sin(lp - f) + 318 * Math.Sin(a2);
        sumB += -2235 * Math.Sin(lp) + 382 * Math.Sin(a3) + 175 * Math.Sin(a1 - f) + 175 * Math.Sin(a1 + f)
                + 127 * Math.Sin(lp - mp) - 115 * Math.Sin(lp + mp);

        double longitude = MathUtil.Wrap2Pi(lp + sumL * 1e-6 * MathUtil.DegToRad);
        double latitude = sumB * 1e-6 * MathUtil.DegToRad;
        double distance = 385000.56 + sumR / 1000;
        return (longitude, latitude, distance);
    }

    /// <summary>Geocentric position of the Moon in ECEF, m.</summary>
    public static Vec3d GeocentricEcef(DateTime utc)
    {
        double t = Sidereal.JulianCenturiesTt(utc);
        var (lambda, beta, distanceKm) = GeocentricEcliptic(t);
        double cb = Math.Cos(beta);
        var ecliptic = new Vec3d(cb * Math.Cos(lambda), cb * Math.Sin(lambda), Math.Sin(beta)) * (distanceKm * 1000);
        // Ecliptic of date → equator of date (tilt by the obliquity about the equinox) → ECEF.
        var equatorial = Sidereal.RotationX(Sidereal.MeanObliquity(t)) * ecliptic;
        return Sidereal.EquatorOfDateToEcef(utc) * equatorial;
    }

    /// <summary>
    /// Topocentric Moon for an observer at <paramref name="observerEcef"/> (m), with the unit vector to
    /// the Sun <paramref name="sunDirectionEcef"/> used for the phase.
    /// </summary>
    public static MoonState Compute(DateTime utc, Vec3d observerEcef, Vec3d sunDirectionEcef)
    {
        var toMoon = GeocentricEcef(utc) - observerEcef;
        double distanceKm = toMoon.Length / 1000;
        var direction = toMoon / (distanceKm * 1000);

        // Phase angle at the Moon between the Sun and the observer.
        var moonToSun = sunDirectionEcef.Normalized() * (AuKm * 1000) - toMoon;
        double cosPhase = Vec3d.Dot(moonToSun.Normalized(), -direction);
        double phase = Math.Acos(Math.Clamp(cosPhase, -1, 1));
        double fraction = 0.5 * (1 + cosPhase);

        double alphaDeg = phase * MathUtil.RadToDeg;
        double magnitude = -12.73 + 0.026 * alphaDeg + 4e-9 * Math.Pow(alphaDeg, 4);
        double scale = MeanDistanceKm / distanceKm;
        double illuminance = Photometry.MagnitudeToIlluminance(magnitude) * scale * scale;
        double radius = Math.Asin(Photometry.MoonRadiusKm / distanceKm);
        return new MoonState(direction, distanceKm, phase, fraction, illuminance, radius);
    }
}
