using WingSim.Environment.Celestial;

namespace WingSim.Tests;

/// <summary>
/// Daylight and twilight illuminance from the atmosphere model against measured ranges (doc 05 §3.8:
/// clear sky, sea level; tolerances wide on purpose).
/// </summary>
public class SkyLightTests
{
    // Koschmieder: 23 km visibility → β_ext = 3.912 / 23 km = 1.7e-4 /m at the ground, of which Rayleigh
    // contributes ~1.2e-5 at 550 nm; the rest is aerosol (extinction/scattering = 1.11).
    private static readonly AtmosphericScattering Atmosphere = new(mieScattering: (3.912 / 23_000 - 1.2e-5) / 1.11);

    [Theory]
    [InlineData(90, 100_000, 130_000)]
    [InlineData(30, 45_000, 65_000)]
    [InlineData(0, 300, 1_000)]
    [InlineData(-6, 1, 6)]
    [InlineData(-12, 0.003, 0.03)]
    public void GlobalHorizontalIlluminanceMatchesDaylightTables(double sunElevationDeg, double min, double max)
    {
        var (direct, diffuse) = Atmosphere.HorizontalIlluminance(0, sunElevationDeg * Math.PI / 180);
        Assert.InRange(direct + diffuse, min, max);
    }

    [Fact]
    public void ShadeIsLitByTheSkyAtNoon()
    {
        // Diffuse illuminance under a clear sky with the sun high: 10–25 klux; in the shade of an
        // object at noon the ground keeps ~15–25 % of its sunlit luminance (doc 05 §5.4).
        var (direct, diffuse) = new AtmosphericScattering().HorizontalIlluminance(0, 70 * Math.PI / 180);
        Assert.InRange(diffuse, 10_000, 25_000);
        Assert.InRange(diffuse / (direct + diffuse), 0.1, 0.25);
    }

    [Fact]
    public void ZenithSkyLuminanceIsAFewThousandNits()
    {
        var clear = new AtmosphericScattering();
        var sun = new WingSim.Core.Mathematics.Vec3d(Math.Cos(0.8), 0, Math.Sin(0.8));
        var zenith = clear.SkyRadiance(0, new WingSim.Core.Mathematics.Vec3d(0, 0, 1), sun);
        var horizon = clear.SkyRadiance(0, new WingSim.Core.Mathematics.Vec3d(0, 1, 0.03), sun);
        Assert.InRange(zenith.Luminance, 2_000, 8_000);
        Assert.InRange(horizon.Luminance / zenith.Luminance, 1.5, 4);   // the horizon is 2–3× brighter
        Assert.True(zenith.B > zenith.R, "the clear sky is blue");
    }
}
