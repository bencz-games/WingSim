using System.Diagnostics;
using WingSim.Environment.Atmosphere;
using WingSim.Environment.Celestial;

namespace WingSim.Tests;

/// <summary>
/// Astronomical refraction traced through the air column (R-FIX item 11), against the standard tables: the Explanatory
/// Supplement to the Astronomical Almanac (Seidelmann 1992, §3.28; 1010 hPa, 10 °C) and Bennett's fit to the Pulkovo
/// tables (1982), the P/T scaling of the first-order term, the flattening of the setting sun, the looming over cold water
/// and the horizon below the horizontal from altitude.
/// </summary>
public sealed class AtmosphericRefractionTests
{
    private const double Arcmin = Math.PI / (180 * 60), Arcsec = Arcmin / 60;

    // The tables' standard air: 1010 hPa and 10 °C at sea level, the standard lapse above, dry.
    private static AtmosphericRefraction Standard(double pressure = 101_000, double temperature = 283.15) =>
        AtmosphericRefraction.FromColumn(AtmosphereColumn.Isa(temperature - 288.15, pressure));

    private static double Deg(double d) => d * Math.PI / 180;

    [Fact]
    public void MatchesTheStandardTables()
    {
        var air = Standard();
        // 45°: (n0 − 1)·tan z = 58.1″ (16.27″·P/T); within 1″.
        Assert.InRange(air.Refraction(0, Deg(45)) / Arcsec, 57.1, 59.1);
        // 5°: Bennett 9.88′, within 0.5′.
        Assert.InRange(air.Refraction(0, Deg(5)) / Arcmin, 9.38, 10.38);
        // The horizon: 34–35′ (Explanatory Supplement 34.5′; Pulkovo 35.4′ at 760 mmHg).
        Assert.InRange(air.Refraction(0, 0) / Arcmin, 33.5, 35.5);
    }

    [Fact]
    public void ScalesWithPressureOverTemperature()
    {
        double standard = Standard().Refraction(0, Deg(45));
        double cold = Standard(90_000, 263.15).Refraction(0, Deg(45));
        Assert.Equal(90_000.0 / 101_000 * 283.15 / 263.15, cold / standard, 2);
    }

    [Fact]
    public void FlattensTheSunOnTheHorizon()
    {
        var table = new RefractionTable(Standard(), 0);
        double radius = Deg(0.2666);
        // Lower limb on the apparent horizon.
        double aspect = table.DiscAspect(table.TrueHorizon + radius, radius);
        Assert.InRange(aspect, 0.75, 0.88);
        // High up the disc is round.
        Assert.InRange(table.DiscAspect(Deg(45), radius), 0.999, 1.0);
    }

    [Fact]
    public void InversionOverColdWaterLiftsTheHorizon()
    {
        // Air 5 K warmer 50 m up than at the cold sea surface (+0.1 K/m): rays bend more near the surface. Sampson et al.
        // (2003, "Variability of refraction at sunset") measured horizon refraction from 25′ to 49′, the spread coming from
        // such near-surface gradients; Young (2006) traces the same in his mirage models.
        var inversion = AtmosphericRefraction.FromColumn(AtmosphereColumn.FromLevels(
        [
            new AtmosphereLevel(0, 278.15), new AtmosphereLevel(50, 283.15), new AtmosphereLevel(1_000, 277.0),
            new AtmosphereLevel(11_000, 212.0), new AtmosphereLevel(20_000, 212.0),
        ], PressureAnchor.AtSeaLevel(101_000)));
        double standard = Standard().Refraction(0, 0), lifted = inversion.Refraction(0, 0);
        Assert.True(lifted - standard > 3 * Arcmin, $"horizon {standard / Arcmin:0.0}′ → {lifted / Arcmin:0.0}′");
    }

    [Fact]
    public void SeesBelowTheHorizontalFromAltitude()
    {
        var air = Standard();
        var table = new RefractionTable(air, 10_000);
        // The geometric dip from 10 km is 3.21°; refraction lifts the apparent horizon a little above it.
        Assert.InRange(table.ApparentHorizon, Deg(-3.21), Deg(-2.9));
        double below = air.Refraction(10_000, Deg(-2.5)), level = air.Refraction(10_000, 0);
        Assert.True(double.IsFinite(below) && below > level);
        Assert.True(double.IsNaN(air.Refraction(10_000, Deg(-3.5))));   // meets the sea
        // Inverting the table recovers the apparent elevation.
        Assert.Equal(Deg(1), table.Apparent(Deg(1) - table.Refraction(Deg(1))), 6);
    }

    [Fact]
    public void TableBuildsInUnderAMillisecondOrTwo()
    {
        var air = Standard();
        _ = new RefractionTable(air, 900);
        var watch = Stopwatch.StartNew();
        const int builds = 20;
        for (int i = 0; i < builds; i++)
            _ = new RefractionTable(air, 900 + i);
        double ms = watch.Elapsed.TotalMilliseconds / builds;
        Assert.True(ms < 2.0, $"{ms:0.00} ms per table");
    }
}
