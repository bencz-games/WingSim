using WingSim.Core.Mathematics;
using WingSim.Environment.Celestial;

namespace WingSim.Tests;

public class SunPositionTests
{
    [Fact]
    public void EquinoxNoonAtEquatorIsOverhead()
    {
        // 2024 March equinox; solar noon at Greenwich ≈ 12:07 UTC (equation of time).
        var sun = SunPosition.Compute(new DateTime(2024, 3, 20, 12, 7, 0, DateTimeKind.Utc), 0, 0);
        Assert.InRange(sun.Elevation * MathUtil.RadToDeg, 89.0, 90.0);
    }

    [Fact]
    public void SaoPauloSummerSolsticeNoonNearZenithToTheNorthOrSouth()
    {
        // Tropic of Capricorn ≈ São Paulo latitude: the sun passes almost exactly overhead at the solstice.
        var sun = SunPosition.Compute(new DateTime(2024, 12, 21, 15, 7, 0, DateTimeKind.Utc),
            -23.55 * MathUtil.DegToRad, -46.63 * MathUtil.DegToRad);
        Assert.InRange(sun.Elevation * MathUtil.RadToDeg, 88.5, 90.0);
    }

    [Fact]
    public void SunRisesInTheEastAndSetsInTheWest()
    {
        double lat = -23 * MathUtil.DegToRad, lon = -47 * MathUtil.DegToRad;
        var morning = SunPosition.Compute(new DateTime(2024, 10, 9, 9, 30, 0, DateTimeKind.Utc), lat, lon);  // ~06:20 local
        var evening = SunPosition.Compute(new DateTime(2024, 10, 9, 21, 30, 0, DateTimeKind.Utc), lat, lon); // ~18:20 local
        Assert.InRange(morning.Azimuth * MathUtil.RadToDeg, 60, 120);
        Assert.InRange(evening.Azimuth * MathUtil.RadToDeg, 240, 300);
        // ~06:22 local mean time; in October the equation of time puts the sun ~13 min ahead: ≈10° up.
        Assert.InRange(morning.Elevation * MathUtil.RadToDeg, 5, 15);
    }

    [Fact]
    public void SunlightReddensTowardsTheHorizon()
    {
        var atmosphere = new AtmosphericScattering();
        var high = atmosphere.SunTransmittance(0, new Vec3d(Math.Cos(1.2), 0, Math.Sin(1.2)));
        var low = atmosphere.SunTransmittance(0, new Vec3d(Math.Cos(0.03), 0, Math.Sin(0.03)));
        Assert.True(high.B / high.R > 0.75, "midday sun is nearly white");
        Assert.True(low.B / low.R < 0.25, "sunset sun is strongly reddened");
    }
}
