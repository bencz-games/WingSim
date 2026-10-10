using WingSim.Core.Mathematics;
using WingSim.Environment.Celestial;

namespace WingSim.Tests;

/// <summary>Sun events behind the time-of-day presets, against published almanac times (timeanddate.com / USNO).</summary>
public class SolarDayTests
{
    private static void Near(DateTime expectedUtc, DateTime? actual, double minutes)
    {
        Assert.NotNull(actual);
        Assert.InRange((actual.Value - expectedUtc).TotalMinutes, -minutes, minutes);
    }

    [Fact]
    public void LondonMidsummer()
    {
        // London 2024-06-21: sunrise 04:43, solar noon 13:02, sunset 21:21 BST (UTC+1).
        var day = SolarDay.Compute(new DateTime(2024, 6, 21, 12, 0, 0, DateTimeKind.Utc), 51.5074 * MathUtil.DegToRad, -0.1278 * MathUtil.DegToRad);
        Near(new DateTime(2024, 6, 21, 3, 43, 0, DateTimeKind.Utc), day.Sunrise, 2);
        Near(new DateTime(2024, 6, 21, 12, 2, 0, DateTimeKind.Utc), day.SolarNoon, 2);
        Near(new DateTime(2024, 6, 21, 20, 21, 0, DateTimeKind.Utc), day.Sunset, 2);
        Assert.Equal(62.0, day.NoonElevation * MathUtil.RadToDeg, 0.3);
    }

    [Fact]
    public void SaoPauloSummerSolstice()
    {
        // São Paulo 2024-12-21: sunrise ≈05:15, sunset ≈18:57 local (UTC−3); published tables round to the minute and
        // differ by a few minutes with the city point used, hence the wider tolerance than London.
        var day = SolarDay.Compute(new DateTime(2024, 12, 21, 15, 0, 0, DateTimeKind.Utc), -23.5505 * MathUtil.DegToRad, -46.6333 * MathUtil.DegToRad);
        Near(new DateTime(2024, 12, 21, 8, 15, 0, DateTimeKind.Utc), day.Sunrise, 5);
        Near(new DateTime(2024, 12, 21, 21, 57, 0, DateTimeKind.Utc), day.Sunset, 5);
        Assert.True(day.TimeOf(DayTimePreset.Dawn) < day.Sunrise);
        Assert.True(day.TimeOf(DayTimePreset.Dusk) > day.Sunset);
    }

    [Fact]
    public void PolarNightHasNoSunriseButPresetsStillWork()
    {
        var day = SolarDay.Compute(new DateTime(2024, 12, 21, 12, 0, 0, DateTimeKind.Utc), 78.2 * MathUtil.DegToRad, 15.6 * MathUtil.DegToRad);
        Assert.Null(day.Sunrise);
        Assert.Null(day.Sunset);
        Assert.True(day.TimeOf(DayTimePreset.Morning) < day.TimeOf(DayTimePreset.Noon));
    }

    [Theory]
    [InlineData(1, 15, 45.0, Season.Winter)]
    [InlineData(1, 15, -23.0, Season.Summer)]
    [InlineData(4, 15, 45.0, Season.Spring)]
    [InlineData(7, 15, -23.0, Season.Winter)]
    [InlineData(10, 15, 45.0, Season.Autumn)]
    [InlineData(10, 15, -23.0, Season.Spring)]
    public void SeasonsFlipAcrossTheEquator(int month, int dayOfMonth, double latitudeDeg, Season expected) =>
        Assert.Equal(expected, SolarDay.SeasonOf(new DateTime(2025, month, dayOfMonth), latitudeDeg * MathUtil.DegToRad));
}
