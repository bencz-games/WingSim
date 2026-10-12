using WingSim.Core.Units;
using WingSim.Environment.Atmosphere;
using WingSim.Environment.Surface;
using WingSim.Environment.Weather;

namespace WingSim.Tests;

/// <summary>
/// The shared weather description (<see cref="WeatherScenario"/>) must land in the physical models exactly:
/// temperature/ISA deviation and QNH in the atmosphere column, density altitude, METAR wind and winds aloft,
/// cloud layers in metres MSL, turbulence and runway condition. Presets in <c>data/weather</c> must all load.
/// </summary>
public class WeatherScenarioTests
{
    private static string PresetDirectory => Path.Combine(AppContext.BaseDirectory, "data", "weather");

    private static WeatherScenario Scenario(double t = 15, double dp = 5, double qnh = 1013.25) =>
        WeatherScenario.Standard with { SurfaceTemperatureC = t, DewPointC = dp, QnhHpa = qnh };

    [Fact]
    public void IsaDeviationAndQnhRoundTripThroughTheColumn()
    {
        const double field = 1600; // m
        var s = Scenario(t: 38, dp: 2, qnh: 1008);
        var system = new WeatherSystem();
        s.Apply(system, field);
        var column = system.Synchronize(0).Atmosphere;

        // ISA at 1600 m is 15 − 6.5·1.6 ≈ 4.6 °C (geopotential), so +38 °C is ISA+33.4.
        Assert.Equal(38 + 273.15, column.Temperature(field), 1e-6);
        Assert.Equal(s.IsaDeviationAt(field), column.IsaDeviation(field), 1e-6);
        Assert.Equal(33.4, s.IsaDeviationAt(field), 0.1);
        // An altimeter set to the reported QNH reads the field elevation.
        Assert.Equal(1008 * 100, column.Qnh(field), 0.5);
        double indicated = AtmosphereModel.IndicatedAltitude(column.Pressure(field), 1008 * 100);
        Assert.Equal(field, indicated, 0.5);
        // Dew point at the field.
        Assert.Equal(2 + 273.15, column.Sample(field).DewPoint, 0.01);
    }

    [Fact]
    public void WithIsaDeviationKeepsTheDewPointSpread()
    {
        var s = Scenario(t: 20, dp: 12).WithIsaDeviation(-10, 0);
        Assert.Equal(5, s.SurfaceTemperatureC, 1e-9);
        Assert.Equal(-3, s.DewPointC, 1e-9);
        Assert.Equal(-10, s.IsaDeviationAt(0), 1e-9);
    }

    [Fact]
    public void DensityAltitudeMatchesTheIdealGasLawWithHumidity()
    {
        // Hot and high: 38 °C, dew point 2 °C, QNH 1013.25 at a 1600 m field (pressure altitude 1600 m).
        const double field = 1600;
        var s = Scenario(t: 38, dp: 2, qnh: 1013.25);
        var sample = s.BuildColumn(field).Sample(field);

        // Independent computation: station pressure from the ISA (QNH = standard), moist air density
        // ρ = (p − e)/(R_d·T) + e/(R_v·T), then the ISA altitude of that density.
        double p = StandardAtmosphere.Pressure(field);
        double t = 38 + 273.15;
        double e = Humidity.SaturationVaporPressure(2 + 273.15);
        double rho = (p - e) / (StandardAtmosphere.GasConstant * t) + e / (Humidity.VaporGasConstant * t);
        Assert.Equal(p, sample.Pressure, 1.0);
        Assert.Equal(rho, sample.Density, 1e-4);
        Assert.Equal(StandardAtmosphere.DensityAltitude(rho), sample.DensityAltitude, 2.0);

        // Pilot's rule of thumb (FAA PHAK ch. 4): DA ≈ PA + 120 ft per °C above ISA → ≈ 9250 ft here.
        double ruleOfThumbFt = field * Units.MetersToFeet + 120 * s.IsaDeviationAt(field);
        Assert.InRange(sample.DensityAltitude * Units.MetersToFeet, ruleOfThumbFt - 250, ruleOfThumbFt + 350);
    }

    [Fact]
    public void SurfaceWindAndWindsAloftReachTheWindModel()
    {
        const double field = 600;
        var s = WeatherScenario.Standard with
        {
            SurfaceWind = new SurfaceWindSpec(240, 15, 25),
            WindsAloft = [new WindLayerSpec(10_000, 270, 40), new WindLayerSpec(30_000, 280, 80)],
        };
        var atmosphere = new AtmosphereModel();
        var wind = new WindModel();
        s.Apply(atmosphere, wind, field);

        Assert.Equal(240 * Math.PI / 180, wind.Surface!.Value.FromDirection, 1e-9);
        Assert.Equal(15 * Units.KnotsToMps, wind.Surface!.Value.Speed, 1e-9);
        Assert.Equal(25 * Units.KnotsToMps, wind.Surface!.Value.GustSpeed, 1e-9);

        // At the anemometer height the mean wind is the METAR wind.
        var surface = wind.VelocityNed(field + 10, 10);
        Assert.Equal(15 * Units.KnotsToMps, Math.Sqrt(surface.X * surface.X + surface.Y * surface.Y), 1e-6);
        Assert.Equal(240, Degrees(WindProfile.FromDirectionOf(surface.X, surface.Y)), 1e-6);

        // Above the boundary layer the layer winds rule.
        double alt = 10_000 * Units.FeetToMeters;
        var aloft = wind.VelocityNed(alt, alt - field);
        Assert.Equal(40 * Units.KnotsToMps, Math.Sqrt(aloft.X * aloft.X + aloft.Y * aloft.Y), 1e-6);
        Assert.Equal(270, Degrees(WindProfile.FromDirectionOf(aloft.X, aloft.Y)), 1e-6);
    }

    [Fact]
    public void CalmSurfaceWindIsAReportedCalm()
    {
        // 00000KT is a reported calm (zero at 10 m), not a missing report to be derived from the winds aloft.
        var wind = new WindModel();
        WeatherScenario.Standard.Apply(new AtmosphereModel(), wind, 0);
        Assert.Equal(0, wind.Surface!.Value.Speed);
        Assert.True(wind.Profile.IsCalm);
    }

    [Fact]
    public void CloudLayersAreConvertedToMetresMslAndMadeValid()
    {
        const double field = 600;
        var s = WeatherScenario.Standard with
        {
            Clouds =
            [
                new CloudLayerSpec(CloudType.Cirrus, 3, 30_000, 31_000),
                new CloudLayerSpec(CloudType.Cumulus, 4, 3_000, 6_000),
                new CloudLayerSpec(CloudType.Altostratus, 6, 5_000, 8_000),  // overlaps the cumulus: stacked on top
                new CloudLayerSpec(CloudType.Cirrus, 2, 35_000, 36_000),     // second cirrus: dropped
                new CloudLayerSpec(CloudType.Stratus, 0, 500, 900),          // 0 oktas: nothing
            ],
            SurfaceWind = new SurfaceWindSpec(270, 10),
            WindsAloft = [new WindLayerSpec(5_000, 270, 20)],
        };
        var clouds = s.BuildClouds(field);

        Assert.Equal(2, clouds.Volumetric.Length);
        var cu = clouds.Volumetric[0];
        Assert.Equal(CloudType.Cumulus, cu.Type);
        Assert.Equal(4, cu.CoverageOktas);
        Assert.Equal(field + 3_000 * Units.FeetToMeters, cu.BaseMsl, 1e-6);
        Assert.Equal(field + 6_000 * Units.FeetToMeters, cu.TopMsl, 1e-6);
        Assert.True(clouds.Volumetric[1].BaseMsl >= cu.TopMsl);
        Assert.Equal(CloudType.Cirrus, clouds.Cirrus!.Value.Type);
        Assert.Equal(field + 30_000 * Units.FeetToMeters, clouds.Cirrus.Value.BaseMsl, 1e-6);
        // Westerly wind: the clouds drift east (positive WindEast).
        Assert.True(cu.WindEast > 5 && Math.Abs(cu.WindNorth) < 1e-6);
    }

    [Fact]
    public void TurbulenceAndRunwayConditionReachTheWeatherSystem()
    {
        var system = new WeatherSystem();
        var s = WeatherScenario.Standard with
        {
            Turbulence = TurbulenceLevel.Moderate,
            RunwayCondition = new RunwayConditionSpec(RunwayContaminant.StandingWater, 4),
        };
        s.Apply(system, 0);
        var snapshot = system.Synchronize(0);
        Assert.Equal(4, snapshot.Turbulence.ProbabilityOfExceedanceIndex);
        Assert.Equal(2, snapshot.DefaultRunway.Lowest.Rwycc);   // RCAM: standing water > 3 mm
        Assert.Equal(RunwayContaminant.StandingWater, snapshot.DefaultRunway.Touchdown.Contaminant);

        (s with { RunwayCondition = RunwayConditionSpec.Dry, Turbulence = TurbulenceLevel.None }).Apply(system, 0);
        snapshot = system.Synchronize(1);
        Assert.Equal(6, snapshot.DefaultRunway.Lowest.Rwycc);
        Assert.Equal(0, snapshot.Turbulence.ProbabilityOfExceedanceIndex);
    }

    [Fact]
    public void CompactedSnowRwyccDependsOnTheSurfaceTemperature()
    {
        var snow = new RunwayConditionSpec(RunwayContaminant.CompactedSnow);
        Assert.Equal(4, (WeatherScenario.Standard with { SurfaceTemperatureC = -15, RunwayCondition = snow }).BuildRunwayReport().Lowest.Rwycc);
        Assert.Equal(3, (WeatherScenario.Standard with { SurfaceTemperatureC = -5, RunwayCondition = snow }).BuildRunwayReport().Lowest.Rwycc);
    }

    [Fact]
    public void EveryPresetLoadsAndApplies()
    {
        var presets = WeatherPresets.LoadAll(PresetDirectory, msg => Assert.Fail(msg));
        Assert.True(presets.Count >= 11, $"{presets.Count} presets");
        foreach (string id in new[] { "clear", "few-clouds", "scattered", "broken", "overcast", "rain", "thunderstorms", "fog", "hot-and-high", "cold-winter", "gusty-crosswind" })
            Assert.Contains(presets, p => p.Id == id);
        foreach (var preset in presets)
        {
            var system = new WeatherSystem();
            preset.Scenario.Apply(system, 600);
            system.Synchronize(0);
            _ = preset.Scenario.BuildClouds(600);
            Assert.False(string.IsNullOrWhiteSpace(preset.Name));
        }
        Assert.Equal("clear", presets[0].Id);
    }

    [Fact]
    public void RunwayRelativePresetTurnsWithTheRunway()
    {
        var preset = WeatherPresets.Load(Path.Combine(PresetDirectory, "gusty-crosswind.json"));
        Assert.True(preset.RunwayRelativeWind);
        var on27 = preset.ScenarioFor(270);
        Assert.Equal(0, on27.SurfaceWind.FromDirectionDeg, 1e-9);   // 90° right of 270 = 360
        Assert.Equal(preset.Scenario.SurfaceWind.SpeedKt, on27.SurfaceWind.SpeedKt);
    }

    [Fact]
    public void JsonRoundTripPreservesEveryField()
    {
        var s = WeatherScenario.Standard with
        {
            SurfaceTemperatureC = -3.5,
            WindsAloft = [new WindLayerSpec(12_000, 300, 45)],
            Clouds = [new CloudLayerSpec(CloudType.Nimbostratus, 8, 900, 7_000)],
            Fog = new FogSpec(400, 250),
            Precipitation = new PrecipitationSpec(PrecipitationType.Snow, PrecipitationIntensity.Heavy),
            RunwayCondition = new RunwayConditionSpec(RunwayContaminant.WetSnow, 5, 50),
            RealWeather = true,
        };
        string json = WeatherPresets.Serialize(s);
        Assert.Contains("\"Nimbostratus\"", json, StringComparison.Ordinal);
        var back = WeatherPresets.Deserialize(json);
        Assert.Equal(s.SurfaceTemperatureC, back.SurfaceTemperatureC);
        Assert.Equal(s.WindsAloft[0], back.WindsAloft[0]);
        Assert.Equal(s.Clouds[0], back.Clouds[0]);
        Assert.Equal(s.Fog, back.Fog);
        Assert.Equal(s.Precipitation, back.Precipitation);
        Assert.Equal(s.RunwayCondition, back.RunwayCondition);
        Assert.True(back.RealWeather);
    }

    [Fact]
    public void BlendInterpolatesAlongTheShortArc()
    {
        var a = WeatherScenario.Standard with { QnhHpa = 1000, SurfaceWind = new SurfaceWindSpec(350, 10) };
        var b = WeatherScenario.Standard with { QnhHpa = 1020, SurfaceWind = new SurfaceWindSpec(10, 20) };
        var mid = a.Blend(b, 0.5);
        Assert.Equal(1010, mid.QnhHpa, 1e-9);
        Assert.Equal(0, mid.SurfaceWind.FromDirectionDeg, 1e-9);
        Assert.Equal(15, mid.SurfaceWind.SpeedKt, 1e-9);
        Assert.Same(b, a.Blend(b, 1));
    }

    [Fact]
    public void MetarSummaryFollowsAnnex3()
    {
        var utc = new DateTime(2026, 10, 10, 15, 30, 0, DateTimeKind.Utc);
        // 5 oktas of Cb: BKN (5–7 oktas; WMO-No. 306 code 2700).
        var storm = WeatherPresets.Load(Path.Combine(PresetDirectory, "thunderstorms.json")).Scenario;
        Assert.Equal("XWSF 101530Z 24018G35KT 3000 +SHRA BKN030CB 28/22 Q1006", storm.ToMetar("XWSF", utc));
        var clear = WeatherPresets.Load(Path.Combine(PresetDirectory, "clear.json")).Scenario;
        Assert.Equal("XWSF 101530Z 27005KT CAVOK 18/06 Q1018", clear.ToMetar("XWSF", utc));
        var winter = WeatherScenario.Standard with { SurfaceTemperatureC = -15.4, DewPointC = -19, VisibilityM = 350, Fog = new FogSpec(350, 200), SurfaceWind = SurfaceWindSpec.Calm };
        Assert.Equal("XWSF 101530Z 00000KT 0350 FG NSC M15/M19 Q1013", winter.ToMetar("XWSF", utc));
    }

    private static double Degrees(double rad) => ((rad * 180 / Math.PI) % 360 + 360) % 360;
}
