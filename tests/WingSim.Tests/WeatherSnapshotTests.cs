using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;
using WingSim.Environment.Atmosphere;
using WingSim.Environment.Surface;
using WingSim.Environment.Weather;
using WingSim.Environment.Weather.Gusts;
using WingSim.Environment.Weather.Turbulence;

namespace WingSim.Tests;

public class WeatherSnapshotTests
{
    [Fact]
    public void FrontEndEditsProduceANewSnapshotOnlyAtSynchronize()
    {
        var system = new WeatherSystem();
        var first = system.Synchronize(0);
        Assert.Same(first, system.Synchronize(1));   // nothing changed

        system.Atmosphere.IsaDeviation = 10;
        Assert.Same(first, system.Snapshot);          // not before the step boundary
        var second = system.Synchronize(2);
        Assert.NotSame(first, second);
        Assert.True(second.Version > first.Version);
        Assert.Equal(2, second.ValidFrom);
        Assert.Equal(298.15, second.Atmosphere.Temperature(0), 1e-9);
        Assert.Equal(288.15, first.Atmosphere.Temperature(0), 1e-9);  // old snapshot untouched

        system.Turbulence = TurbulenceSettings.Moderate;
        Assert.Equal(4, system.Synchronize(3).Turbulence.ProbabilityOfExceedanceIndex);
    }

    [Fact]
    public void SubmittedSnapshotWinsAndReseedsTheFrontEnds()
    {
        var system = new WeatherSystem();
        system.Synchronize(0);
        var wind = new WindProfile([new WindLayer(1000, Math.PI, 20)], BoundaryLayer.Default);
        var submitted = WeatherSnapshot.Standard with
        {
            Atmosphere = AtmosphereColumn.Isa(-5),
            Wind = wind,
            DefaultRunway = RunwayConditionReport.Uniform(RunwayCondition.Assess(RunwayContaminant.Slush, 0.006)),
        };
        system.Submit(submitted);
        var applied = system.Synchronize(5);
        Assert.Same(wind, applied.Wind);
        Assert.Equal(2, applied.DefaultRunway.Lowest.Rwycc);
        Assert.Same(wind, system.Wind.Profile);
        Assert.Equal(-5, system.Atmosphere.IsaDeviation, 1e-9);

        // A later front-end edit starts from the submitted weather.
        system.Turbulence = TurbulenceSettings.Light;
        var edited = system.Synchronize(6);
        Assert.Same(wind, edited.Wind);
        Assert.Equal(3, edited.Turbulence.ProbabilityOfExceedanceIndex);
    }

    [Fact]
    public void SynchronizeAndSamplingDoNotAllocate()
    {
        var system = new WeatherSystem();
        system.Wind.SetLayers([new WindLayer(0, 1, 5), new WindLayer(3000, 2, 25)]);
        var origin = GeodeticPosition.FromDegrees(10, 20, 0);
        system.Features = [new CosineGustEvent(new Vec3d(1, 2, 3), 0, 1, 10, 1),
                           new Environment.Weather.Shear.OsegueraBowlesMicroburst(origin, 1000, 400, 30, 0.03)];
        var snapshot = system.Synchronize(0);
        var query = WindQuery.At(origin with { Height = 300 }, 300, 2);
        var coupling = new AircraftWindCoupling { Wingspan = 35.92 };
        system.Turbulence = TurbulenceSettings.Severe;
        snapshot = system.Synchronize(0);
        coupling.Update(snapshot, query, new Vec3d(70, 0, 0), 1.0 / 240);

        long allocated = AllocationAssert.SteadyState(() =>
        {
            for (int i = 0; i < 5000; i++)
            {
                snapshot = system.Synchronize(i / 240.0);
                coupling.Update(snapshot, query, new Vec3d(70, 0, 0), 1.0 / 240);
            }
        });
        Assert.Equal(0, allocated);
        Assert.NotEqual(Vec3d.Zero, coupling.TurbulenceNed);
        Assert.NotEqual(Vec3d.Zero, coupling.GustRateNed);
    }

    [Fact]
    public void SnapshotSumsTheProfileAndFeatures()
    {
        var origin = GeodeticPosition.FromDegrees(0, 0, 0);
        var snapshot = WeatherSnapshot.Standard with
        {
            Wind = new WindProfile([new WindLayer(0, 0, 10)], BoundaryLayer.Default with { Height = 0 }),
            Features = [new CosineGustEvent(new Vec3d(0, 0, -4), 0, 0, 100, 0)],
        };
        var w = snapshot.WindNed(WindQuery.At(origin with { Height = 500 }, 500, 1));
        Assert.Equal(new Vec3d(-10, 0, -4).X, w.X, 1e-9);
        Assert.Equal(-4, w.Z, 1e-9);
        Span<Vec3d> batch = stackalloc Vec3d[2];
        snapshot.SampleBatch([WindQuery.At(origin, 0, 1), WindQuery.At(origin, 0, 200)], batch);
        Assert.Equal(-4, batch[0].Z, 1e-9);
        Assert.Equal(0, batch[1].Z, 1e-9);   // gust over
    }

    [Theory]
    [InlineData(RunwayContaminant.Dry, 0, 0, 6)]
    [InlineData(RunwayContaminant.Wet, 0.002, 0, 5)]
    [InlineData(RunwayContaminant.Frost, 0, -5, 5)]
    [InlineData(RunwayContaminant.CompactedSnow, 0, -20, 4)]
    [InlineData(RunwayContaminant.CompactedSnow, 0, -5, 3)]
    [InlineData(RunwayContaminant.DrySnow, 0.01, -5, 3)]
    [InlineData(RunwayContaminant.SlipperyWet, 0, 10, 3)]
    [InlineData(RunwayContaminant.StandingWater, 0.005, 10, 2)]
    [InlineData(RunwayContaminant.Slush, 0.005, 0, 2)]
    [InlineData(RunwayContaminant.Ice, 0, -5, 1)]
    [InlineData(RunwayContaminant.WetIce, 0, 0, 0)]
    [InlineData(RunwayContaminant.WaterOnCompactedSnow, 0, 0, 0)]
    public void RunwayConditionFollowsTheRcam(RunwayContaminant contaminant, double depth, double oatC, int rwycc)
    {
        var c = RunwayCondition.Assess(contaminant, depth, oatC + 273.15);
        Assert.Equal(rwycc, c.Rwycc);
        Assert.Equal(6, RunwayCondition.Assess(contaminant, depth, oatC + 273.15, coverage: 0.2).Rwycc);
    }

    [Fact]
    public void RunwayReportUsesThirds()
    {
        var report = new RunwayConditionReport(RunwayCondition.Assess(RunwayContaminant.Wet),
            RunwayCondition.Assess(RunwayContaminant.Wet), RunwayCondition.Assess(RunwayContaminant.Ice));
        Assert.Equal(1, report.Lowest.Rwycc);
        Assert.Equal(5, report.At(0.1).Rwycc);
        Assert.Equal(1, report.At(0.9).Rwycc);
        Assert.True(report.Lowest.IndicativeBrakingCoefficient < RunwayCondition.Dry.IndicativeBrakingCoefficient);
    }
}
