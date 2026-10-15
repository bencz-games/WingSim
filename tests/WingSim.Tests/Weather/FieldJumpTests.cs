using WingSim.Core.Geodesy;
using WingSim.Environment.Weather.Field;
using Xunit.Abstractions;

namespace WingSim.Tests.Weather;

/// <summary>
/// An aircraft placed at another airport with real weather gets that airport's field (a new <see cref="WeatherFieldState"/>)
/// at a position far from the last one. The field swap used to blend from the old column extrapolated across the jump with
/// its local gradients: found by the flight setup's globe (selecting Innsbruck after São Paulo), where the preview's settle
/// read a NaN air density and the 737's flight-control script threw. A swap with a jump now starts the new column clean.
/// </summary>
public sealed class FieldJumpTests(ITestOutputHelper output)
{
    [Fact]
    public void NewFieldAfterAJumpStartsWithoutBlendingFromTheOldColumn()
    {
        var field = WeatherFieldTests.Corridor; // São Paulo → Brasília
        var first = new WeatherFieldState(field, field.FirstTime);
        var second = first with { }; // another state of the same data, as a newly fetched field is
        var saoPaulo = GeodeticPosition.FromDegrees(-23.43, -46.47, 750);
        var brasilia = GeodeticPosition.FromDegrees(-15.87, -47.92, 1060);

        var cache = new FieldColumnCache();
        cache.Sample(first, saoPaulo.Latitude, saoPaulo.Longitude, saoPaulo.Height + 10, 10, 0);
        var jumped = cache.Sample(second, brasilia.Latitude, brasilia.Longitude, brasilia.Height + 10, 10, 1);
        var fresh = new FieldColumnCache().Sample(second, brasilia.Latitude, brasilia.Longitude, brasilia.Height + 10, 10, 1);
        output.WriteLine($"after the jump: {jumped.Air.Temperature:0.00} K, {jumped.Air.Pressure:0} Pa; fresh: {fresh.Air.Temperature:0.00} K, {fresh.Air.Pressure:0} Pa");
        Assert.True(double.IsFinite(jumped.Air.Density));
        Assert.Equal(fresh.Air.Temperature, jumped.Air.Temperature, 9);
        Assert.Equal(fresh.Air.Pressure, jumped.Air.Pressure, 6);
        Assert.Equal(fresh.WindNed, jumped.WindNed);
        Assert.All(cache.RebuildOffset.ToArray(), o => Assert.Equal(0, o));

        // Without a jump a new field still blends in from the old one (a new cycle or METAR analysis in flight): 5 km on,
        // the old column's first-order extrapolation and the new column differ a little, and that difference is carried.
        var nearby = GeodeticPosition.FromDegrees(-15.83, -47.90, 1060);
        var third = second with { };
        cache.Sample(third, nearby.Latitude, nearby.Longitude, nearby.Height + 10, 10, 2);
        Assert.Contains(cache.RebuildOffset.ToArray(), o => o != 0);
        Assert.All(cache.RebuildOffset.ToArray(), o => Assert.True(Math.Abs(o) < 1, $"offset {o}"));
    }
}
