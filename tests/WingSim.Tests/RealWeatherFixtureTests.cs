using WingSim.Environment.Weather;
using WingSim.Environment.Weather.Metar;
using WingSim.Simulation.Weather;

namespace WingSim.Tests;

/// <summary>Decoding of real aviationweather.gov responses recorded on 2026-10-11 (public domain) and the request policy.</summary>
public class RealWeatherFixtureTests
{
    private static string Fixture(string name) =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Weather", name));

    [Fact]
    public void ApiJsonResponseDecodesFromRawOb()
    {
        var stations = AviationWeatherSource.ParseMetarJson(Fixture("awc-metar-ids-2026-10-11.json"));
        Assert.Equal(5, stations.Count);
        var eddf = stations.Find(s => s.Station == "EDDF")!;
        Assert.True(eddf.Metar.Cavok);               // rawOb is the authority ("visib": "6+" in the JSON)
        Assert.Equal(13, eddf.Metar.TemperatureC);
        Assert.Equal(1013, eddf.Metar.QnhHpa);
        Assert.Equal(113, eddf.ElevationM);
        var cyul = stations.Find(s => s.Station == "CYUL")!;
        Assert.Equal(2, cyul.Metar.CloudTypeRemarks.Count); // RMK AC2CS6
        foreach (var s in stations)
        {
            Assert.Empty(s.Metar.Unparsed);
            var scenario = MetarScenarioBuilder.Build(s.Metar);
            Assert.Equal(s.Metar.Raw.Trim(), scenario.ReportedMetar);
            Assert.True(WeatherScenarioMapper.Build(scenario, s.ElevationM).Atmosphere.Sample(s.ElevationM).Density > 0.9);
        }
    }

    [Fact]
    public void JsonFieldsFillAnUndecodableReport()
    {
        // Odd field types as AWC sends them: wdir "VRB", visib "10+", and a garbled raw report.
        const string json = """
            [{"icaoId":"KXYZ","obsTime":1791723600,"temp":21.5,"dewp":12,"wdir":"VRB","wspd":4,"visib":"10+","altim":1016.2,
              "rawOb":"%%% not a metar %%%","lat":40.0,"lon":-75.0,"elev":20},
             {"icaoId":"KABC","obsTime":1791723600,"temp":18,"dewp":10,"wdir":270,"wspd":12,"wgst":22,"visib":3,"altim":1009,
              "rawOb":"METAR KABC 111300Z 27012G22KT 3SM BR OVC008 A2980","lat":40.5,"lon":-75.5,"elev":50}]
            """;
        var messages = new List<string>();
        var stations = AviationWeatherSource.ParseMetarJson(json, messages);
        Assert.Equal(2, stations.Count);
        var xyz = stations.Find(s => s.Station == "KXYZ")!.Metar;
        Assert.Equal(21.5, xyz.TemperatureC);
        Assert.True(xyz.Wind!.Value.Variable);
        Assert.True(xyz.Visibility!.Value.AtLeast);
        Assert.Equal(1016.2, xyz.QnhHpa);
        Assert.NotEmpty(messages); // the undecodable report is reported
        var abc = stations.Find(s => s.Station == "KABC")!.Metar;
        Assert.Equal(18, abc.TemperatureC); // missing T/Td group in the report: from the JSON
        Assert.Equal(22, abc.Wind!.Value.GustKt);
    }

    [Fact]
    public void BulkCacheCsvDecodes()
    {
        var stations = AviationWeatherSource.ParseBulkCsv(Fixture("awc-metars-cache-2026-10-11.csv"));
        Assert.True(stations.Count >= 30);
        var pit = stations.Find(s => s.Station == "KPIT")!;
        Assert.Equal(40.4814, pit.LatitudeDeg, 4);
        Assert.Equal(13.9, pit.Metar.TemperatureC!.Value, 6); // remark T-group tenths
        Assert.Equal(PrecipitationType.Rain, MetarScenarioBuilder.Build(pit.Metar).Precipitation!.Type);
        foreach (var s in stations)
            Assert.Empty(s.Metar.Unparsed);
    }

    [Fact]
    public void TafFixtureIsAReport()
    {
        string taf = Fixture("awc-taf-sbgr-2026-10-11.txt");
        Assert.StartsWith("TAF SBGR", taf, StringComparison.Ordinal);
        // The body of a TAF uses the METAR groups: its first line decodes with the same parser.
        var first = MetarParser.Parse(taf.Split('\n')[0].Replace("TAF ", "", StringComparison.Ordinal));
        Assert.Equal("SBGR", first.Station);
    }

    [Fact]
    public async Task RequestsAreThrottledAndCached()
    {
        string dir = Path.Combine(Path.GetTempPath(), "wingsim-wx-throttle-" + Guid.NewGuid().ToString("N"));
        var handler = new CountingHandler(Fixture("awc-metar-ids-2026-10-11.json"));
        using var client = new HttpClient(handler);
        using var source = new AviationWeatherSource(dir, client);
        var a = await source.FetchAsync("EDDF", DateTime.UtcNow);
        var b = await source.FetchAsync("EDDF", DateTime.UtcNow);
        Assert.NotNull(a);
        Assert.NotNull(b);
        Assert.True(a!.RealWeather);
        Assert.Equal(1, handler.MetarRequests); // the second answer comes from the cache
        Assert.Contains("WingSim", handler.UserAgent, StringComparison.Ordinal);
    }

    private sealed class CountingHandler(string metarJson) : HttpMessageHandler
    {
        public int MetarRequests { get; private set; }
        public string UserAgent { get; private set; } = "";

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            UserAgent = request.Headers.UserAgent.ToString();
            if (request.RequestUri!.AbsolutePath.EndsWith("/metar", StringComparison.Ordinal))
            {
                MetarRequests++;
                return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent(metarJson) });
            }
            throw new HttpRequestException("offline"); // winds aloft: climatology
        }
    }
}
