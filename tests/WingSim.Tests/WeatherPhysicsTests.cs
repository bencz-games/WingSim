using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;
using WingSim.Core.Units;
using WingSim.Environment.Atmosphere;
using WingSim.Environment.Surface;
using WingSim.Environment.Weather;
using WingSim.Environment.Weather.RealWeather;
using WingSim.Simulation.Weather;
using Xunit;

namespace WingSim.Tests;

/// <summary>Moisture, contrail and visibility relations, and the scenario → snapshot mapping, against published values.</summary>
public class WeatherPhysicsTests
{
    private const double K = 273.15;

    private static WeatherScenario Scenario(double t = 15, double td = 5, double qnh = 1013.25) =>
        WeatherScenario.Standard with { SurfaceTemperatureC = t, DewPointC = td, QnhHpa = qnh, VisibilityM = 9999 };

    // ---- Moisture ----------------------------------------------------------------------------------------

    [Theory]
    [InlineData(30, 20)]
    [InlineData(15, 5)]
    [InlineData(25, 10)]
    [InlineData(5, 3)]
    public void LclMatchesEspysRule(double t, double td)
    {
        // Espy: 125 m per °C of spread; Bolton's exact LCL agrees within ~4 % for ordinary spreads (Lawrence 2005).
        double espy = Moisture.CumulusBaseEspy(t + K, td + K);
        Assert.Equal(125 * (t - td), espy, 6);
        double bolton = Moisture.LiftingCondensationLevel(t + K, td + K);
        Assert.InRange(bolton / espy, 0.95, 1.05);
        Assert.Equal(0, Moisture.LiftingCondensationLevel(t + K, t + K), 0);
    }

    [Fact]
    public void IceSaturationAtCruiseLevels()
    {
        // At −40 °C saturation over ice is ~0.68 of that over water (WMO Magnus: 12.8 vs 18.9 Pa).
        double ratio = Moisture.SaturationVaporPressureIce(-40 + K) / Humidity.SaturationVaporPressure(-40 + K);
        Assert.InRange(ratio, 0.66, 0.70);
        Assert.InRange(Moisture.IceRelativeHumidity(-40 + K, 0.7), 1.0, 1.06); // 70 % over water is ice-supersaturated
    }

    [Fact]
    public void HazeGrowsWithHumidity()
    {
        // Hänel: f(RH) = (1 − RH)^−0.6 → ×1.5 at 50 %, ×2.6 at 80 %, ×6 at 95 %.
        Assert.Equal(1.516, Moisture.HazeGrowthFactor(0.5), 2);
        Assert.Equal(2.627, Moisture.HazeGrowthFactor(0.8), 2);
        Assert.Equal(6.03, Moisture.HazeGrowthFactor(0.95), 1);
        Assert.True(Visibility.HazeVisibility(0.95) < Visibility.HazeVisibility(0.5) / 3);
    }

    // ---- Contrails (Schmidt–Appleman) -------------------------------------------------------------------

    [Fact]
    public void ApplemanThresholdMatchesSchumann1996()
    {
        // Schumann (1996) eq. 31 fit: T_LM = −46.46 + 9.43 ln(G − 0.053) + 0.720 ln²(G − 0.053) °C.
        foreach (double p in (ReadOnlySpan<double>)[20_000, 25_000, 30_000])
        {
            foreach (double eta in (ReadOnlySpan<double>)[0.3, 0.37])
            {
                double g = Contrails.MixingLineSlope(p, eta);
                double lg = Math.Log(g - 0.053);
                double fit = -46.46 + 9.43 * lg + 0.720 * lg * lg;
                Assert.Equal(fit, Contrails.TangentTemperature(g) - K, 0.6);
            }
        }
        // 250 hPa, η = 0.3: G ≈ 1.67 Pa/K and T_LM ≈ −41.8 °C (the classic "contrails below −40 °C").
        double g250 = Contrails.MixingLineSlope(25_000, 0.3);
        Assert.Equal(1.668, g250, 2);
        Assert.Equal(-41.8, Contrails.TangentTemperature(g250) - K, 0.6);
        // Drier air needs colder air: T_LC(U = 0) < T_LC(U = 0.5) < T_LM.
        double dry = Contrails.ThresholdTemperature(25_000, 0, 0.3), half = Contrails.ThresholdTemperature(25_000, 0.5, 0.3);
        Assert.True(dry < half && half < Contrails.TangentTemperature(g250));
        Assert.InRange(Contrails.TangentTemperature(g250) - dry, 6, 12); // Schumann 1996 Fig. 2: ~8–10 K between U = 0 and 1
    }

    [Fact]
    public void ContrailKindFollowsIceHumidity()
    {
        // FL350 ISA: −54.3 °C, 238 hPa: well below the threshold.
        double t = -54.3 + K, p = 23_840;
        Assert.Equal(ContrailKind.Persistent, Contrails.Evaluate(t, p, 1.1).Kind);
        var shortLived = Contrails.Evaluate(t, p, 0.6);
        Assert.Equal(ContrailKind.ShortLived, shortLived.Kind);
        Assert.InRange(shortLived.Lifetime, 3, 30);
        // FL250 on a warm day (−20 °C): no contrail at any humidity.
        Assert.Equal(ContrailKind.None, Contrails.Evaluate(-20 + K, 37_600, 1.0).Kind);
    }

    [Fact]
    public void ScenarioUpperHumidityDrivesContrailPersistence()
    {
        foreach (var (rhi, kind) in new[] { (115.0, ContrailKind.Persistent), (60.0, ContrailKind.ShortLived) })
        {
            var s = Scenario() with { UpperAirIceHumidityPct = rhi };
            var air = WeatherScenarioMapper.Build(s, 0).Atmosphere.Sample(35_000 * 0.3048);
            double iceRh = Moisture.IceRelativeHumidity(air.Temperature, air.RelativeHumidity);
            Assert.InRange(iceRh, rhi / 100 - 0.05, rhi / 100 + 0.05);
            Assert.Equal(kind, Contrails.Evaluate(air.Temperature, air.Pressure, iceRh).Kind);
        }
    }

    // ---- Visibility -----------------------------------------------------------------------------------------

    [Fact]
    public void VisibilityAndExtinctionAreInverse()
    {
        foreach (double v in (ReadOnlySpan<double>)[50, 300, 1500, 5000, 10_000, 50_000])
        {
            double sigma = Visibility.ExtinctionFromVisibility(v);
            Assert.Equal(v, Visibility.VisibilityFromExtinction(sigma), 6);
            // 5 % contrast left at the MOR (WMO), 2 % at 1.306 MOR (Koschmieder).
            Assert.Equal(0.05, Math.Exp(-sigma * v), 6);
        }
        Assert.Equal(3.912 / 2.996, Visibility.KoschmiederOpticalDepth / Visibility.MorOpticalDepth, 3);
    }

    [Fact]
    public void RunwayLightsDisappearAtTheRvr()
    {
        // Allard: at the RVR the edge light delivers exactly the eye threshold, and beyond it less.
        foreach (double rvr in (ReadOnlySpan<double>)[200, 300, 550, 800, 1200])
        {
            foreach (double background in (ReadOnlySpan<double>)[10, 5_000])
            {
                double sigma = Visibility.ExtinctionFromRunwayVisualRange(rvr, background);
                double threshold = Visibility.IlluminanceThreshold(background);
                Assert.Equal(rvr, Visibility.RunwayVisualRange(sigma, background), rvr * 1e-3);
                Assert.True(Visibility.AllardIlluminance(Visibility.RunwayEdgeLightIntensity, rvr * 0.9, sigma) > threshold);
                Assert.True(Visibility.AllardIlluminance(Visibility.RunwayEdgeLightIntensity, rvr * 1.1, sigma) < threshold);
                // Lights reach farther than the MOR in fog (RVR ≥ visibility).
                Assert.True(Visibility.VisibilityFromExtinction(sigma) <= rvr * 1.001);
            }
        }
        // ICAO example scale: RVR 300 m by day ↔ MOR ≈ 130 m.
        Assert.InRange(Visibility.VisibilityFromExtinction(Visibility.ExtinctionFromRunwayVisualRange(300, 5_000)), 110, 150);
    }

    [Fact]
    public void PrecipitationReducesVisibilityAsObserved()
    {
        // Heavy rain (16 mm/h) ~1.5–2.5 km, moderate snow (1.5 mm/h) ~1 km, light rain > 10 km.
        Assert.InRange(Visibility.VisibilityFromExtinction(Visibility.PrecipitationExtinction(PrecipitationType.Rain, 16)), 1_000, 3_000);
        Assert.InRange(Visibility.VisibilityFromExtinction(Visibility.PrecipitationExtinction(PrecipitationType.Snow, 1.5)), 500, 1_500);
        Assert.True(Visibility.VisibilityFromExtinction(Visibility.PrecipitationExtinction(PrecipitationType.Rain, 1)) > 10_000);
    }

    // ---- Scenario → snapshot ------------------------------------------------------------------------------

    [Fact]
    public void IsaDeviationQnhAndHumidityChangeDensityAndDensityAltitude()
    {
        const double field = 0;
        var isa = WeatherScenarioMapper.Build(Scenario(15, -20), field).Atmosphere.Sample(field);
        Assert.Equal(1.225, isa.Density, 0.002);
        Assert.InRange(isa.DensityAltitude, -60, 60);

        // ISA+20: ρ/ρ0 = 288.15/308.15 → density altitude ≈ +2 400 ft (the E6B rule: 120 ft/°C).
        var hot = WeatherScenarioMapper.Build(Scenario(35, -10), field).Atmosphere.Sample(field);
        Assert.Equal(1.225 * 288.15 / 308.15, hot.Density, 0.003);
        Assert.InRange(hot.DensityAltitude * Units.MetersToFeet, 2_200, 2_600);

        // QNH 1033 vs 1013: +2 % density, −550 ft density altitude.
        var high = WeatherScenarioMapper.Build(Scenario(15, -20, 1033.25), field).Atmosphere.Sample(field);
        Assert.Equal(1033.25 / 1013.25, high.Density / isa.Density, 3);

        // Humid air is lighter: 30 °C / Td 28 °C vs dry 30 °C, ≈ 2 % less dense, DA several hundred ft higher (doc 03 §3.2).
        var humid = WeatherScenarioMapper.Build(Scenario(30, 28), field).Atmosphere.Sample(field);
        var dry = WeatherScenarioMapper.Build(Scenario(30, -30), field).Atmosphere.Sample(field);
        Assert.InRange(1 - humid.Density / dry.Density, 0.012, 0.025);
        Assert.InRange((humid.DensityAltitude - dry.DensityAltitude) * Units.MetersToFeet, 300, 900);

        // An altimeter set to QNH reads the field elevation at a high field too.
        var denver = WeatherScenarioMapper.Build(Scenario(30, 0, 1010), 1655).Atmosphere;
        double indicated = AtmosphereModel.IndicatedAltitude(denver.Sample(1655).Pressure, 1010 * 100);
        Assert.Equal(1655, indicated, 0);
    }

    [Fact]
    public void ColumnIsSaturatedInsideCloudsAndDrierBetween()
    {
        var s = Scenario(20, 12) with
        {
            Clouds = [new CloudLayerSpec(CloudType.Stratocumulus, 8, 3_000, 4_500), new CloudLayerSpec(CloudType.Altostratus, 6, 12_000, 15_000)],
        };
        var snap = WeatherScenarioMapper.Build(s, 0);
        double inSc = snap.Atmosphere.Sample(3_700 * 0.3048).RelativeHumidity;
        double between = snap.Atmosphere.Sample(8_000 * 0.3048).RelativeHumidity;
        Assert.InRange(inSc, 0.97, 1.0001);
        Assert.InRange(between, 0.3, 0.9);
        Assert.Equal(Moisture.RelativeHumidity(20 + K, 12 + K), snap.Atmosphere.Sample(0).RelativeHumidity, 3);
    }

    [Fact]
    public void ConvectiveBaseFollowsTheDewPointSpread()
    {
        var s = Scenario(30, 18) with { Clouds = [CloudLayerSpec.AtCondensationLevel(CloudType.Cumulus, 4, 4_000)] };
        var clouds = WeatherScenarioMapper.Build(s, 500).Clouds!;
        double baseAgl = clouds.Volumetric[0].BaseMsl - 500;
        Assert.InRange(baseAgl, 125 * 12 * 0.95, 125 * 12 * 1.05);
    }

    [Fact]
    public void FogAndHazeFollowHumidityInUserWeather()
    {
        var foggy = WeatherScenarioMapper.Build(Scenario(8, 7.8), 0).Medium;
        Assert.NotNull(foggy.Fog);
        Assert.InRange(foggy.VisibilityAt(2), 100, 600);
        var misty = WeatherScenarioMapper.Build(Scenario(8, 6.5), 0).Medium;
        Assert.InRange(misty.VisibilityAt(2), 1_000, 5_000);
        var windy = WeatherScenarioMapper.Build(Scenario(8, 7.8) with { SurfaceWind = new SurfaceWindSpec(270, 15) }, 0).Medium;
        Assert.Null(windy.Fog);
        // Haze: humid air is hazier than dry air, both at least 10 km when unrestricted.
        var humid = WeatherScenarioMapper.Build(Scenario(25, 22), 0).Medium.VisibilityAt(2);
        var dry = WeatherScenarioMapper.Build(Scenario(25, 0), 0).Medium.VisibilityAt(2);
        Assert.True(humid < dry);
        Assert.True(humid >= 9_999 && dry <= 80_000);
    }

    [Fact]
    public void ReportedVisibilityIsPartitionedNotDuplicated()
    {
        var s = Scenario(18, 16) with
        {
            VisibilityM = 2_000,
            Precipitation = new PrecipitationSpec(PrecipitationType.Rain, PrecipitationIntensity.Heavy),
            Clouds = [new CloudLayerSpec(CloudType.Nimbostratus, 8, 1_200, 10_000)],
        };
        var medium = WeatherScenarioMapper.Build(s, 0).Medium;
        Assert.Equal(2_000, medium.VisibilityAt(2), 0);           // what the report says
        Assert.True(medium.Precipitation!.Value.Extinction > 0);
        Assert.True(medium.HazeExtinction > 0);
        Assert.Equal(1_200 * 0.3048, medium.Precipitation.Value.BaseMsl, 0); // falls from the Ns base
    }

    [Fact]
    public void RainWetsTheRunwayThroughTheRcam()
    {
        RunwayConditionReport Runway(PrecipitationIntensity i, PrecipitationType type = PrecipitationType.Rain, double t = 15) =>
            WeatherScenarioMapper.BuildRunway(Scenario(t, t - 1) with
            {
                Precipitation = new PrecipitationSpec(type, i),
                RunwayCondition = RunwayConditionSpec.Automatic,
            });
        Assert.Equal(5, Runway(PrecipitationIntensity.Light).Lowest.Rwycc);       // wet
        Assert.Equal(2, Runway(PrecipitationIntensity.Heavy).Lowest.Rwycc);       // standing water > 3 mm
        Assert.Equal(0, Runway(PrecipitationIntensity.Light, PrecipitationType.FreezingRain, -2).Lowest.Rwycc); // wet ice
        Assert.Equal(3, Runway(PrecipitationIntensity.Heavy, PrecipitationType.Snow, -5).Lowest.Rwycc);        // dry snow > 3 mm
        Assert.Equal(6, WeatherScenarioMapper.BuildRunway(Scenario() with { RunwayCondition = RunwayConditionSpec.Automatic }).Lowest.Rwycc);
    }

    [Fact]
    public void CloudLayersAreMadeValid()
    {
        var s = Scenario(25, 18) with
        {
            Clouds =
            [
                new CloudLayerSpec(CloudType.Cumulonimbus, 2, 3_000, 38_000),
                new CloudLayerSpec(CloudType.Stratocumulus, 4, 4_000, 5_500),  // inside the Cb: dropped
                new CloudLayerSpec(CloudType.Cumulus, 3, 1_500, 3_500),        // grows into the Cb base: clipped
                new CloudLayerSpec(CloudType.Cirrus, 3, 30_000, 33_000),       // lifted above the anvil
                new CloudLayerSpec(CloudType.Cirrostratus, 1, 28_000, 30_000), // only one sheet (the denser cirrus)
            ],
        };
        var clouds = WeatherScenarioMapper.Build(s, 0).Clouds!;
        Assert.Equal(2, clouds.Volumetric.Length);
        Assert.Equal(CloudType.Cumulus, clouds.Volumetric[0].Type);
        Assert.True(clouds.Volumetric[0].TopMsl < clouds.Volumetric[1].BaseMsl);
        Assert.Equal(CloudType.Cirrus, clouds.Cirrus!.Value.Type);
        Assert.True(clouds.Cirrus.Value.BaseMsl > clouds.Volumetric[1].TopMsl);
    }

    [Fact]
    public void ConvectiveTurbulenceInsideAndBelowCumulus()
    {
        var frame = new LocalTangentFrame(GeodeticPosition.FromDegrees(-23, -47, 0));
        var s = Scenario(28, 16) with { Clouds = [new CloudLayerSpec(CloudType.Cumulonimbus, 8, 5_000, 35_000)] };
        var snap = WeatherScenarioMapper.Build(s, 0, frame);
        WindQuery At(double alt, double agl) =>
            new(frame.LocalToEcef(new Vec3d(0, 0, alt)), alt, agl, 0, Quatd.Identity);
        double inside = snap.ConvectiveSigma(At(5_000, 5_000), 0);
        double below = snap.ConvectiveSigma(At(800, 800), 0);
        double clear = WeatherScenarioMapper.Build(Scenario(28, 16), 0, frame).ConvectiveSigma(At(5_000, 5_000), 0);
        Assert.InRange(inside, 3, 6.5);
        Assert.InRange(below, 0.8, 2.0);
        Assert.Equal(0, clear);
    }

    [Fact]
    public void TransitionsAreContinuous()
    {
        var a = Scenario(10, 8) with { Clouds = [new CloudLayerSpec(CloudType.Stratus, 8, 500, 1_500)], VisibilityM = 2_000 };
        var b = Scenario(20, 10, 1005) with
        {
            Clouds = [new CloudLayerSpec(CloudType.Cumulus, 4, 3_000, 6_000)],
            SurfaceWind = new SurfaceWindSpec(350, 20),
            Precipitation = new PrecipitationSpec(PrecipitationType.Rain, PrecipitationIntensity.Moderate),
        };
        var tr = new WeatherTransition(a, b, 100, 60);
        Assert.Same(a, tr.At(100));
        Assert.Same(b, tr.At(160));
        double previousSigma = WeatherScenarioMapper.Build(a, 0).Medium.ExtinctionAt(2);
        double previousTemp = 10;
        for (double time = 101; time <= 160; time += 1)
        {
            var s = tr.At(time);
            var m = WeatherScenarioMapper.Build(s, 0).Medium;
            // Small steps only: nothing pops.
            Assert.True(Math.Abs(s.SurfaceTemperatureC - previousTemp) < 0.5);
            Assert.True(Math.Abs(Math.Log(m.ExtinctionAt(2) / previousSigma)) < 0.35,
                FormattableString.Invariant($"t={time}: σ {previousSigma:E3} → {m.ExtinctionAt(2):E3} (vis {s.VisibilityM:0}, fog {s.Fog?.VisibilityM:0}, rain {m.Precipitation?.Extinction:E2})"));
            previousTemp = s.SurfaceTemperatureC;
            previousSigma = m.ExtinctionAt(2);
            foreach (var c in s.Clouds)
                Assert.InRange(c.CoverageFraction ?? c.CoverageOktas / 8.0, 0, 1);
        }
        var mid = tr.At(130);
        Assert.Equal(2, mid.Clouds.Count); // stratus fading out while the cumulus fades in
    }

    [Fact]
    public void DirectorDrivesOneSharedWeatherSystem()
    {
        var director = new WeatherDirector(0, null, Scenario());
        var target = Scenario(25, 20, 1000);
        director.SetScenario(target, 10);
        director.Update(5);
        Assert.InRange(director.Current.SurfaceTemperatureC, 15.1, 24.9);
        Assert.Same(director.Snapshot, director.System.Snapshot);
        director.Update(10.5);
        Assert.Equal(25, director.Current.SurfaceTemperatureC, 6);
        Assert.Equal(1000 * 100, director.System.Snapshot.Atmosphere.Qnh(0), 1);
    }

    // ---- Real weather -------------------------------------------------------------------------------------

    [Fact]
    public void StationsAreInterpolatedByDistance()
    {
        var a = new StationObservation("AAAA", -23.0, -47.0, 600, Environment.Weather.Metar.MetarParser.Parse("AAAA 101900Z 09010KT 9999 20/10 Q1010"));
        var b = new StationObservation("BBBB", -23.0, -46.0, 600, Environment.Weather.Metar.MetarParser.Parse("BBBB 101900Z 27010KT 4000 HZ 30/10 Q1020"));
        var list = new List<(StationObservation, WeatherScenario)>
        {
            (a, Environment.Weather.Metar.MetarScenarioBuilder.Build(a.Metar)),
            (b, Environment.Weather.Metar.MetarScenarioBuilder.Build(b.Metar)),
        };
        var mid = StationInterpolation.Interpolate(-23.0, -46.5, list)!;
        Assert.Equal(25, mid.SurfaceTemperatureC, 6);
        Assert.Equal(1015, mid.QnhHpa, 6);
        Assert.True(mid.SurfaceWind.SpeedKt < 1); // opposite winds cancel as vectors
        var nearA = StationInterpolation.Interpolate(-23.0, -46.98, list)!;
        Assert.InRange(nearA.SurfaceTemperatureC, 20, 20.3);
        Assert.Null(StationInterpolation.Interpolate(10, 10, list));
    }

    [Fact]
    public void AviationWeatherJsonAndOpenMeteoAreDecoded()
    {
        const string json = """
            [{"icaoId":"SBKP","obsTime":1791673200,"rawOb":"METAR SBKP 102300Z 18006KT CAVOK 24/18 Q1019","lat":-23.007,"lon":-47.135,"elev":659},
             {"icaoId":"SBSP","obsTime":1791673200,"rawOb":"METAR SBSP 102300Z 12005KT 9999 BKN046 22/20 Q1021","lat":-23.627,"lon":-46.655,"elev":802},
             {"icaoId":"SBSP","obsTime":1791669600,"rawOb":"METAR SBSP 102200Z 12005KT 9999 BKN046 23/20 Q1020","lat":-23.627,"lon":-46.655,"elev":802}]
            """;
        var stations = AviationWeatherSource.ParseMetarJson(json);
        Assert.Equal(2, stations.Count);
        var sbsp = stations.Find(s => s.Station == "SBSP")!;
        Assert.Equal(22, sbsp.Metar.TemperatureC); // the latest report wins
        Assert.Equal(802, sbsp.ElevationM);

        const string aloft = """
            {"hourly":{"time":["2026-10-10T18:00","2026-10-10T19:00"],
              "wind_speed_850hPa":[10,12],"wind_direction_850hPa":[90,100],"geopotential_height_850hPa":[1500,1510],
              "wind_speed_250hPa":[60,70],"wind_direction_250hPa":[270,280],"geopotential_height_250hPa":[10400,10410],
              "temperature_250hPa":[-45,-46],"relative_humidity_250hPa":[70,75]}}
            """;
        var parsed = OpenMeteoPressureLevels.Parse(aloft, new DateTime(2026, 10, 10, 19, 10, 0, DateTimeKind.Utc))!.Value;
        Assert.Equal(2, parsed.Winds.Count);
        Assert.Equal(12, parsed.Winds[0].SpeedKt);
        Assert.Equal(10410 * Units.MetersToFeet, parsed.Winds[1].AltitudeFt, 3);
        Assert.InRange(parsed.UpperIceHumidityPct!.Value, 100, 120); // 75 % over water at −46 °C is ice-supersaturated

        var clim = WindsAloftClimatology.Estimate(45, 1, new SurfaceWindSpec(200, 10));
        Assert.True(clim[^3].SpeedKt > 40); // winter jet near FL340
    }

    [Fact]
    public async Task RealWeatherFallsBackOfflineWithoutThrowing()
    {
        string dir = Path.Combine(Path.GetTempPath(), "wingsim-wx-test-" + Guid.NewGuid().ToString("N"));
        using var client = new HttpClient(new FailingHandler());
        using var source = new AviationWeatherSource(dir, client);
        var result = await source.FetchAreaAsync(GeodeticPosition.FromDegrees(-23, -47, 600), DateTime.UtcNow, WeatherScenario.Standard);
        Assert.Null(await source.FetchAsync("SBGR", DateTime.UtcNow));
        Assert.Equal(RealWeatherOrigin.Fallback, result.Origin);
        Assert.Same(WeatherScenario.Standard, result.Scenario);
        Assert.NotNull(result.Message);
    }

    private sealed class FailingHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new HttpRequestException("offline");
    }
}
