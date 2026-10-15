using WingSim.Core.Units;
using WingSim.Environment.Atmosphere;
using WingSim.Environment.Weather.Field;
using WingSim.Environment.Weather.Metar;
using WingSim.Environment.Weather.RealWeather;
using Xunit.Abstractions;

namespace WingSim.Tests.Weather;

/// <summary>The METAR surface analysis on the weather field (research 14 B1 §3.3) on the real corridor field.</summary>
public class MetarAnalysisTests(ITestOutputHelper output)
{
    // São Paulo/Guarulhos (SBGR): 23.4356 S, 46.4731 W, 750 m.
    private const double Lat = -23.4356, Lon = -46.4731, Elevation = 750;

    private static StationObservation Station(string metar) =>
        new("SBGR", Lat, Lon, Elevation, MetarParser.Parse(metar));

    [Fact]
    public void MetarIncrementPullsTheSurfaceToTheObservation()
    {
        var field = WeatherFieldTests.Corridor;
        var time = field.FirstTime;
        // A report several kelvin and hectopascals away from the model, with a crosswind it does not have.
        var station = Station("METAR SBGR 140000Z 18015KT 9999 FEW030 28/12 Q1019");
        var analysis = MetarAnalysis.Build(field, [station], time.AddMinutes(5));
        var s = Assert.Single(analysis.Stations);
        output.WriteLine($"innovation: T {s.Innovation.Temperature:F2} K, Td {s.Innovation.DewPoint:F2} K, u {s.Innovation.WindEast:F2}, v {s.Innovation.WindNorth:F2} m/s, ln p {s.Innovation.LogPressure:E3}");
        Assert.True(Math.Abs(s.Innovation.Temperature) > 1 && Math.Abs(s.Innovation.LogPressure) > 1e-3);

        // At the station the column reads the METAR (2 m temperature and dew point, 10 m wind, QNH).
        var column = FieldColumnBuilder.Build(field, Lat, Lon, time, analysis);
        double h = Geopotential.ToStandardGeometric(Elevation, Lat * Math.PI / 180);
        var air = column.Atmosphere.Sample(h + 2);
        output.WriteLine($"model ground {column.GroundHeight:F0} m, PBL {column.BoundaryLayerHeight:F0} m");
        Assert.Equal(28 + Units.CelsiusToKelvinOffset, air.Temperature, 0.1);
        Assert.Equal(12 + Units.CelsiusToKelvinOffset, air.DewPoint, 0.1);
        // QNH: the column sampled at the station's geopotential, reduced by the ICAO atmosphere from its true elevation.
        double qnh = StandardAtmosphere.Pressure(StandardAtmosphere.PressureAltitude(column.Atmosphere.Pressure(h)) - Elevation);
        Assert.Equal(1019, qnh / 100, 0.1);
        var wind = column.Wind.VelocityNed(h + 10, 10);
        Assert.Equal(15 * Units.KnotsToMps, wind.X, 0.15);   // from 180°: towards north
        Assert.Equal(0, wind.Y, 0.15);

        // 150 km away the increment is under 10 % of the station's; above the boundary layer it is zero.
        var atStation = analysis.At(Lat, Lon, time);
        var far = analysis.At(Lat - 150_000 / 111_195.0, Lon, time);
        Assert.True(Math.Abs(far.Temperature) < 0.1 * Math.Abs(atStation.Temperature), $"{far.Temperature} vs {atStation.Temperature}");
        Assert.True(Math.Abs(far.WindNorth) < 0.1 * Math.Abs(atStation.WindNorth));
        var bare = FieldColumnBuilder.Build(field, Lat, Lon, time);
        double above = column.GroundHeight + column.BoundaryLayerHeight + 100;
        Assert.Equal(bare.Atmosphere.Temperature(above), column.Atmosphere.Temperature(above), 1e-9);
        var wa = bare.Wind.VelocityNed(above, above - column.GroundHeight);
        var wb = column.Wind.VelocityNed(above, above - column.GroundHeight);
        Assert.Equal(wa.X, wb.X, 1e-9);
        Assert.Equal(wa.Y, wb.Y, 1e-9);
        // The pressure increment is a uniform shift of ln p (a different QNH moves every isobar): against the same column
        // without it, every pressure differs by exp(δ ln p). (Against the bare model the warmer boundary layer adds its own
        // hydrostatic change above it.)
        Span<FieldLevel> levels = stackalloc FieldLevel[field.LevelCount];
        var surface = field.SampleColumn(Lat, Lon, time, levels);
        var noPressure = FieldColumnBuilder.Build(levels, surface, atStation with { LogPressure = 0 });
        // To 1e-5 (0.003 hPa at 10 km): the virtual temperature depends on e/p, so a higher pressure makes the moist air
        // a hair denser, and that accumulates with height.
        foreach (double z in new[] { h, above, 5_000.0, 10_000.0 })
            Assert.Equal(Math.Exp(atStation.LogPressure), column.Atmosphere.Pressure(z) / noPressure.Atmosphere.Pressure(z), 1e-5);
    }

    [Fact]
    public void ReportsFadeWithAge()
    {
        var field = WeatherFieldTests.Corridor;
        var time = field.FirstTime;
        var analysis = MetarAnalysis.Build(field, [Station("METAR SBGR 140000Z 18015KT 9999 FEW030 28/12 Q1019")], time);
        double full = analysis.At(Lat, Lon, time.AddMinutes(30)).Temperature;
        double half = analysis.At(Lat, Lon, time.AddMinutes(105)).Temperature;
        double none = analysis.At(Lat, Lon, time.AddHours(3)).Temperature;
        Assert.Equal(analysis.Stations[0].Innovation.Temperature / (1 + MetarAnalysis.ObservationErrorRatio), full, 1e-6);
        Assert.Equal(0.5 * full, half, 1e-6);
        Assert.Equal(0, none, 1e-12);
        // Continuous in time (coefficients solved at 10 min knots, interpolated between).
        double previous = analysis.At(Lat, Lon, time).Temperature;
        for (int s = 1; s <= 4 * 3600; s += 7)
        {
            double t = analysis.At(Lat, Lon, time.AddSeconds(s)).Temperature;
            Assert.True(Math.Abs(t - previous) < 0.01, $"{s} s: {previous} → {t}");
            previous = t;
        }
    }

    [Fact]
    public void NeighbouringStationsShareTheirInnovationsConsistently()
    {
        // Two stations 20 km apart with opposite innovations: each still reads its own report closely.
        var a = new AnalysedStation("AAAA", -23.0, -46.5, default, new SurfaceIncrement(2, double.NaN, double.NaN, double.NaN, double.NaN), null);
        var b = new AnalysedStation("BBBB", -23.18, -46.5, default, new SurfaceIncrement(-2, double.NaN, double.NaN, double.NaN, double.NaN), null);
        var analysis = MetarAnalysis.FromInnovations([a, b]);
        double ta = analysis.At(-23.0, -46.5, default).Temperature, tb = analysis.At(-23.18, -46.5, default).Temperature;
        output.WriteLine($"A {ta:F3} K, B {tb:F3} K, midway {analysis.At(-23.09, -46.5, default).Temperature:F3} K");
        Assert.True(ta > 1.5 && tb < -1.5);
        Assert.Equal(0, analysis.At(-23.09, -46.5, default).Temperature, 1e-9);
    }
}
