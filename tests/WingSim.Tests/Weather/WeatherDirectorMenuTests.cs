using WingSim.Core.Geodesy;
using WingSim.Environment.Weather;
using WingSim.Environment.Weather.Metar;
using WingSim.Environment.Weather.RealWeather;
using WingSim.Simulation.Weather;

namespace WingSim.Tests.Weather;

/// <summary>
/// Real weather turned off, the weather edited and real weather turned back on in the flight set-up must show the report
/// again at once (owner's report, 2026-10-15). The director blends a new report over
/// <see cref="WeatherDirector.RealWeatherTransition"/> in simulation time, which stands still in the menus, so the edited
/// weather stayed on screen; <see cref="WeatherDirector.Immediate"/> (set by the host in the menus) applies it at once.
/// </summary>
public sealed class WeatherDirectorMenuTests
{
    private const string Metar = "SBGR 151200Z 27012KT 9999 FEW030 33/18 Q1006";

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RealWeatherTurnedBackOnShowsTheReport(bool immediate)
    {
        var reported = MetarScenarioBuilder.Build(MetarParser.Parse(Metar)) with { RealWeather = true };
        var source = new FixedAreaWeather(new RealWeatherResult(reported, [], RealWeatherOrigin.Live, "test"));
        var director = new WeatherDirector(750, null, WeatherScenario.Standard with { RealWeather = true })
        {
            RealWeatherSource = source,
            RealWeatherTransition = 30,
            Immediate = immediate,
        };

        // Start-up: the first report applies at once.
        director.RequestRealWeather();
        Assert.True(director.WaitForRealWeather(TimeSpan.FromSeconds(10)));
        Assert.Equal(33, director.Current.SurfaceTemperatureC);

        // Off, edited, back on: the clock does not move (a menu).
        director.SetScenario(director.Current with { RealWeather = false });
        director.SetScenario(director.Current with { SurfaceTemperatureC = 5 });
        Assert.Equal(5, director.Current.SurfaceTemperatureC);
        director.SetScenario(director.Current with { RealWeather = true });
        director.RequestRealWeather();
        Assert.True(director.WaitForRealWeather(TimeSpan.FromSeconds(10)));

        if (immediate)
            Assert.Equal(33, director.Current.SurfaceTemperatureC);
        else
            Assert.Equal(5, director.Current.SurfaceTemperatureC); // in flight it blends in over the transition instead
    }

    private sealed class FixedAreaWeather(RealWeatherResult result) : IAreaWeatherSource
    {
        public Task<RealWeatherResult> FetchAreaAsync(GeodeticPosition position, DateTime utc, WeatherScenario fallback, CancellationToken cancellationToken = default) =>
            Task.FromResult(result);
    }
}
