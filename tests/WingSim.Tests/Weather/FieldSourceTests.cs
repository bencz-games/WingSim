using System.Net;
using WingSim.Environment.Weather;
using WingSim.Environment.Weather.Field;
using WingSim.Simulation.Weather;

namespace WingSim.Tests.Weather;

/// <summary>
/// The GFS source's request, cache and offline behaviour (research 14 B1 §3.6–§3.7) against a fake NOMADS that serves the
/// recorded corridor subsets; no real network.
/// </summary>
public sealed class FieldSourceTests : IDisposable
{
    private static readonly DateTime Cycle = new(2026, 10, 14, 0, 0, 0, DateTimeKind.Utc);
    private readonly string _cache = Path.Combine(Path.GetTempPath(), "wingsim-gfs-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_cache))
            Directory.Delete(_cache, recursive: true);
    }

    /// <summary>Serves the corridor subsets for NOMADS filter requests of cycle 2026101400 f000/f001; counts requests.</summary>
    private sealed class FakeNomads(bool online) : HttpMessageHandler
    {
        public int Requests { get; private set; }

        public List<Uri> Uris { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            Uris.Add(request.RequestUri!);
            if (!online)
                throw new HttpRequestException("network unreachable (test)");
            string q = request.RequestUri!.Query;
            string? file = q.Contains("gfs.t00z.pgrb2.0p25.f000", StringComparison.Ordinal) ? "corridor-2026101400-f000.grib2"
                : q.Contains("gfs.t00z.pgrb2.0p25.f001", StringComparison.Ordinal) ? "corridor-2026101400-f001.grib2" : null;
            if (request.RequestUri.Host != "nomads.ncep.noaa.gov" || !q.Contains("gfs.20261014", StringComparison.Ordinal) || file is null)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            var body = File.ReadAllBytes(Grib2Tests.FixturePath("Gfs", file));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) });
        }
    }

    private static readonly WeatherFieldRegion Region = WeatherFieldRegion.Around(-20, -47, 120_000);

    [Fact]
    public async Task OnlineFetchesSubsetsAndCachesThem()
    {
        using var handler = new FakeNomads(online: true);
        using var source = new GfsFieldSource(_cache, new HttpClient(handler), () => Cycle.AddHours(6));
        var result = await source.FetchFieldAsync(new WeatherFieldRequest(Region, Cycle.AddMinutes(10), Cycle.AddMinutes(50)));
        Assert.Equal(WeatherFieldOrigin.Live, result.Origin);
        Assert.False(result.Offline);
        var field = result.Field!;
        Assert.Equal(2, field.Times.Length);
        Assert.Equal(Cycle, field.Cycle);
        Assert.True(field.Contains(-20, -47));
        Assert.True(field.SouthDeg >= Region.SouthDeg - 0.25 && field.NorthDeg <= Region.NorthDeg + 0.25);
        Assert.Equal(2, handler.Requests);
        // The request is a server-side subset: the region, the 21 levels and the variables, nothing global.
        string q = handler.Uris[0].Query;
        Assert.Contains("subregion=", q, StringComparison.Ordinal);
        Assert.Contains("lev_250_mb=on", q, StringComparison.Ordinal);
        Assert.Contains("var_DZDT=on", q, StringComparison.Ordinal);
        Assert.Contains("lev_2_m_above_ground=on", q, StringComparison.Ordinal);

        // Again: from the cache, no network.
        var again = await source.FetchFieldAsync(new WeatherFieldRequest(Region, Cycle.AddMinutes(10), Cycle.AddMinutes(50)));
        Assert.Equal(WeatherFieldOrigin.Cache, again.Origin);
        Assert.Equal(2, handler.Requests);
        Assert.Equal(2, Directory.GetFiles(Path.Combine(_cache, "2026101400")).Length);
    }

    [Fact]
    public async Task OfflineFallsBackAndFlagsStale()
    {
        using (var handler = new FakeNomads(online: true))
        using (var source = new GfsFieldSource(_cache, new HttpClient(handler), () => Cycle.AddHours(6)))
            await source.FetchFieldAsync(new WeatherFieldRequest(Region, Cycle.AddMinutes(10), Cycle.AddMinutes(50)));

        // The network is gone and the flight is later than anything cached: the cached cycle, held frozen.
        using var offline = new FakeNomads(online: false);
        using var cut = new GfsFieldSource(_cache, new HttpClient(offline), () => Cycle.AddHours(9));
        var later = Cycle.AddHours(3);
        var result = await cut.FetchFieldAsync(new WeatherFieldRequest(Region, later, later.AddHours(1)));
        Assert.Equal(WeatherFieldOrigin.Cache, result.Origin);
        Assert.True(result.Offline);
        var field = result.Field!;
        var state = new WeatherFieldState(field, later) { Offline = true };
        Assert.True(state.IsStale(0));
        Assert.Equal(new DateTime(2026, 10, 14, 1, 0, 0, DateTimeKind.Utc), field.LastTime);

        // The aircraft sees it: weather.field_stale = 1, the source GFS, the age of the analysis.
        using var sim = new SimHarness();
        sim.Aircraft.PlaceOnGround(SimHarness.Airport, Math.PI / 2);
        sim.Aircraft.FlightModel.Weather.Submit(WeatherSnapshot.Standard with { Field = state });
        sim.Run(0.5);
        Assert.Equal(1, sim["weather.field_stale"]);
        Assert.Equal((int)WeatherFieldSource.Gfs, sim["weather.source"]);
        Assert.Equal(3.0, sim["weather.field_age_h"], 0.01);

        // No network and no cache: nothing (the scenario stays).
        using var empty = new GfsFieldSource(Path.Combine(_cache, "empty"), new HttpClient(new FakeNomads(online: false)), () => Cycle.AddHours(9));
        var none = await empty.FetchFieldAsync(new WeatherFieldRequest(Region, later, later.AddHours(1)));
        Assert.Equal(WeatherFieldOrigin.None, none.Origin);
        Assert.Null(none.Field);
    }

    /// <summary>
    /// <c>--weather-snapshot</c>: a frozen copy of the cache replayed through <see cref="OfflineHttpHandler"/> with the
    /// simulated time as the source's clock gives the cached cycle at the flight's time, sends nothing out and leaves the
    /// snapshot's files as they were (no download written, no cycle trimmed), on any later day.
    /// </summary>
    [Fact]
    public async Task FrozenSnapshotReplaysOfflineAndStaysUntouched()
    {
        using (var handler = new FakeNomads(online: true))
        using (var source = new GfsFieldSource(_cache, new HttpClient(handler), () => Cycle.AddHours(6)))
            await source.FetchFieldAsync(new WeatherFieldRequest(Region, Cycle.AddMinutes(10), Cycle.AddMinutes(50)));
        var before = Directory.GetFiles(_cache, "*", SearchOption.AllDirectories)
            .Select(f => (f, File.GetLastWriteTimeUtc(f), new FileInfo(f).Length)).OrderBy(x => x.f).ToArray();

        var flight = Cycle.AddMinutes(30);
        using var client = OfflineHttpHandler.CreateClient();
        using var replay = new GfsFieldSource(_cache, client, () => flight);
        var result = await replay.FetchFieldAsync(new WeatherFieldRequest(Region, flight, flight.AddMinutes(20)));
        Assert.Equal(WeatherFieldOrigin.Cache, result.Origin);
        Assert.Equal(Cycle, result.Field!.Cycle);
        Assert.True(result.Field.Contains(-20, -47));

        var after = Directory.GetFiles(_cache, "*", SearchOption.AllDirectories)
            .Select(f => (f, File.GetLastWriteTimeUtc(f), new FileInfo(f).Length)).OrderBy(x => x.f).ToArray();
        Assert.Equal(before, after);
        await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync(new Uri("https://nomads.ncep.noaa.gov/")));
    }

    [Fact]
    public void FieldIsNotStaleInsideItsTimes()
    {
        var state = new WeatherFieldState(WeatherFieldTests.Corridor, Cycle);
        using var sim = new SimHarness();
        sim.Aircraft.PlaceOnGround(SimHarness.Airport, Math.PI / 2);
        sim.Aircraft.FlightModel.Weather.Submit(WeatherSnapshot.Standard with { Field = state });
        sim.Run(0.5);
        Assert.Equal(0, sim["weather.field_stale"]);
        Assert.Equal(1, sim["weather.source"]);
        // SimHarness's flat airport is at sea level, far below the model's ground near São Paulo (~800 m): the column is
        // continued downwards, a hot, dense day. The local QNH is what a station there would report.
        Assert.InRange(sim["weather.qnh_local_hpa"], 1000, 1030);
        Assert.InRange(sim["airdata.oat_c"], 15, 40);
    }

    [Fact]
    public void ForecastHoursBracketTheRequest()
    {
        Assert.Equal([0, 1], GfsFieldSource.ForecastHours(Cycle, Cycle.AddMinutes(10), Cycle.AddMinutes(50), 3));
        Assert.Equal([5, 6, 7], GfsFieldSource.ForecastHours(Cycle, Cycle.AddHours(5.5), Cycle.AddHours(7.2), 3));
        Assert.Equal([120, 123], GfsFieldSource.ForecastHours(Cycle, Cycle.AddHours(121), Cycle.AddHours(121.5), 3));
        Assert.Equal([0, 3], EcmwfFieldSource.Steps(Cycle, Cycle.AddMinutes(10), Cycle.AddMinutes(50), 3));
    }

    [Fact]
    public void CacheTrimsByAge()
    {
        var cache = new WeatherFieldCache(_cache);
        var old = cache.PathOf(Cycle.AddDays(-10), 0, Region, "grib2");
        var fresh = cache.PathOf(Cycle, 0, Region, "grib2");
        foreach (var p in new[] { old, fresh })
        {
            Directory.CreateDirectory(Path.GetDirectoryName(p)!);
            File.WriteAllBytes(p, [1, 2, 3]);
        }
        Assert.Equal(fresh, cache.Find(Cycle, 0, Region));
        Assert.Equal(fresh, cache.Find(Cycle, 0, WeatherFieldRegion.Around(-20, -47, 50_000)));
        Assert.Null(cache.Find(Cycle, 0, WeatherFieldRegion.Around(-20, -47, 500_000)));
        cache.Trim(Cycle.AddHours(1));
        Assert.False(File.Exists(old));
        Assert.True(File.Exists(fresh));
    }
}
