using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;
using WingSim.Environment.Celestial;

namespace WingSim.Tests;

/// <summary>Sidereal time, precession, lunar ephemeris, star catalogue and colorimetry against published values.</summary>
public class CelestialTests
{
    private const double Deg = Math.PI / 180;

    [Fact]
    public void GreenwichSiderealTimeMatchesMeeusExamples()
    {
        // Meeus, Astronomical Algorithms, examples 12.a and 12.b.
        double a = Sidereal.GreenwichMeanSiderealTime(new DateTime(1987, 4, 10, 0, 0, 0, DateTimeKind.Utc)) / Deg;
        double b = Sidereal.GreenwichMeanSiderealTime(new DateTime(1987, 4, 10, 19, 21, 0, DateTimeKind.Utc)) / Deg;
        Assert.Equal(197.693195, a, 4);
        Assert.Equal(128.737873, b, 4);
    }

    [Fact]
    public void PrecessionMatchesMeeusExample21b()
    {
        // θ Persei, J2000 position already advanced by its proper motion, precessed to 2028 Nov 13.19 TD.
        double t = (2462088.69 - 2451545.0) / 36525;
        var v = Sidereal.PrecessionFromJ2000(t) * Sidereal.EquatorialDirection(41.054063 * Deg, 49.227750 * Deg);
        double ra = MathUtil.Wrap2Pi(Math.Atan2(v.Y, v.X)) / Deg;
        double dec = Math.Asin(v.Z) / Deg;
        Assert.Equal(41.547214, ra, 3);
        Assert.Equal(49.348483, dec, 3);
    }

    [Fact]
    public void MoonMatchesMeeusExample47a()
    {
        // 1992 April 12, 0h TD: λ = 133.162655°, β = −3.229126°, Δ = 368 409.7 km.
        double t = (2448724.5 - 2451545.0) / 36525;
        var (lambda, beta, distance) = MoonPosition.GeocentricEcliptic(t);
        Assert.InRange(lambda / Deg, 133.162655 - 0.01, 133.162655 + 0.01);
        Assert.InRange(beta / Deg, -3.229126 - 0.005, -3.229126 + 0.005);
        Assert.InRange(distance, 368409.7 - 30, 368409.7 + 30);
    }

    [Theory]
    [InlineData(2024, 4, 8, 18, 21, 0.0, 0.01)]     // new Moon (total solar eclipse)
    [InlineData(2024, 4, 23, 23, 49, 0.99, 1.0)]    // full Moon
    [InlineData(2024, 4, 15, 19, 13, 0.4, 0.6)]     // first quarter
    public void MoonPhaseFollowsTheLunation(int y, int mo, int d, int h, int mi, double minFraction, double maxFraction)
    {
        var utc = new DateTime(y, mo, d, h, mi, 0, DateTimeKind.Utc);
        var observer = Wgs84.GeodeticToEcef(GeodeticPosition.FromDegrees(-23, -47, 0));
        var moon = MoonPosition.Compute(utc, observer, SunDirectionEcef(utc));
        Assert.InRange(moon.IlluminatedFraction, minFraction, maxFraction);
        Assert.InRange(moon.AngularRadius / Deg, 0.24, 0.28);
    }

    [Fact]
    public void FullMoonIlluminanceIsAQuarterLux()
    {
        var utc = new DateTime(2024, 4, 23, 23, 49, 0, DateTimeKind.Utc);
        var moon = MoonPosition.Compute(utc, Wgs84.GeodeticToEcef(GeodeticPosition.FromDegrees(0, 0, 0)), SunDirectionEcef(utc));
        Assert.InRange(moon.Illuminance, 0.2, 0.32);
    }

    [Fact]
    public void TopocentricParallaxShiftsTheMoonByUpToADegree()
    {
        var utc = new DateTime(2024, 4, 15, 19, 13, 0, DateTimeKind.Utc);
        var geocentric = MoonPosition.GeocentricEcef(utc).Normalized();
        var observer = Wgs84.GeodeticToEcef(GeodeticPosition.FromDegrees(-23, -47, 0));
        var topocentric = MoonPosition.Compute(utc, observer, SunDirectionEcef(utc)).DirectionEcef;
        double shift = Math.Acos(Math.Clamp(Vec3d.Dot(geocentric, topocentric), -1, 1)) / Deg;
        Assert.InRange(shift, 0.05, 1.0);
    }

    [Fact]
    public void CatalogueHoldsTheNakedEyeSky()
    {
        var stars = BrightStarCatalog.Stars;
        Assert.InRange(stars.Count, 9000, 9110);
        var sirius = stars[0];
        Assert.Equal(-1.46, sirius.VisualMagnitude, 2);
        Assert.InRange(sirius.RightAscension / Deg, 101.25, 101.32);   // 6h45m09s
        Assert.InRange(sirius.Declination / Deg, -16.75, -16.69);     // −16°42′58″
        Assert.InRange(sirius.Illuminance, 7e-6, 9.5e-6);              // ≈ 8.2e-6 lux
        for (int i = 1; i < stars.Count; i++)
            Assert.True(stars[i].VisualMagnitude >= stars[i - 1].VisualMagnitude);
        Assert.Contains(stars, s => s.Declination > 89 * Deg && s.VisualMagnitude < 2.1); // Polaris
    }

    [Fact]
    public void SiriusCulminatesAtTheRightAltitudeAndAzimuth()
    {
        // At upper culmination a star is on the meridian at altitude 90° − |φ − δ|.
        var site = GeodeticPosition.FromDegrees(-23, -47, 0);
        var frame = new LocalTangentFrame(site);
        var sirius = BrightStarCatalog.Stars[0];
        var j2000 = Sidereal.EquatorialDirection(sirius.RightAscension, sirius.Declination);
        double bestElevation = -1, bestAzimuth = 0;
        var day = new DateTime(2026, 1, 15, 0, 0, 0, DateTimeKind.Utc);
        for (int minute = 0; minute < 24 * 60; minute++)
        {
            var utc = day.AddMinutes(minute);
            var enu = frame.EcefToEnu * (Sidereal.J2000ToEcef(utc) * j2000);
            double elevation = Math.Asin(enu.Z);
            if (elevation > bestElevation)
            {
                bestElevation = elevation;
                bestAzimuth = MathUtil.Wrap2Pi(Math.Atan2(enu.X, enu.Y));
            }
        }
        double dateDec = Math.Asin((Sidereal.PrecessionFromJ2000(0.26) * j2000).Z);
        Assert.InRange(bestElevation / Deg, 90 - Math.Abs(-23 - dateDec / Deg) - 0.1, 90 - Math.Abs(-23 - dateDec / Deg) + 0.1);
        // δ ≈ −16.6° is north of a −23° site's zenith: the star culminates due north.
        Assert.True(Math.Cos(bestAzimuth) > 0.995, $"azimuth {bestAzimuth / Deg:0.0}°");
    }

    [Fact]
    public void BlackbodyAndStarColoursAreOrdered()
    {
        var d65 = Colorimetry.ChromaticityToLinearSrgb(Colorimetry.D65.X, Colorimetry.D65.Y);
        Assert.Equal(1.0, d65.R, 2);
        Assert.Equal(1.0, d65.G, 2);
        Assert.Equal(1.0, d65.B, 2);
        Assert.InRange(Colorimetry.ColorIndexToTemperature(0.65), 5600, 5950); // the Sun
        var warm = Colorimetry.BlackbodyColor(3000);
        var cool = Colorimetry.BlackbodyColor(12000);
        Assert.True(warm.R > warm.G && warm.G > warm.B);
        Assert.True(cool.B > cool.G && cool.G > cool.R);
        Assert.Equal(1.0, warm.Luminance, 6);
    }

    [Fact]
    public void WhiteBalanceNeutralisesTheIlluminantWhenFullyAdapted()
    {
        var tungsten = Colorimetry.BlackbodyColor(2856);
        var m = Colorimetry.WhiteBalance(Colorimetry.Chromaticity(tungsten), 1);
        var balanced = m * new Vec3d(tungsten.R, tungsten.G, tungsten.B);
        Assert.Equal(balanced.X, balanced.Y, 2);
        Assert.Equal(balanced.Z, balanced.Y, 2);
        var none = Colorimetry.WhiteBalance(Colorimetry.Chromaticity(tungsten), 0);
        var same = none * new Vec3d(0.3, 0.5, 0.7);
        Assert.Equal(0.3, same.X, 6);
        Assert.Equal(0.7, same.Z, 6);
    }

    [Fact]
    public void PhotometricAnchorsMatchReferenceValues()
    {
        Assert.InRange(Photometry.MagnitudeToIlluminance(0), 2.0e-6, 2.2e-6);
        Assert.InRange(Photometry.NightSkyLuminance, 2.0e-4, 3.0e-4);
        Assert.InRange(Photometry.SunSolidAngle, 6.7e-5, 6.9e-5);
        // "Sunny 16": a sunlit scene averaging ~4 000 cd/m² meters at EV100 ≈ 15.
        Assert.InRange(Photometry.Ev100FromAverageLuminance(4000), 14.8, 15.2);
        Assert.Equal(0, Photometry.ExposureCompensation(15));
        Assert.Equal(-1, Photometry.ExposureCompensation(6), 9);
        Assert.Equal(-2.5, Photometry.ExposureCompensation(-4), 9);
        Assert.Equal(-2.5, Photometry.ExposureCompensation(Photometry.MinEv100), 9);
    }

    private static Vec3d SunDirectionEcef(DateTime utc)
    {
        // Sun direction from the geocentre: evaluate the almanac at (0°, 0°) and rotate NED → ECEF.
        var sun = SunPosition.Compute(utc, 0, 0);
        return Wgs84.NedToEcef(0, 0).Rotate(sun.DirectionNed);
    }
}
