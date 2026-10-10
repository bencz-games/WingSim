using System.Globalization;
using System.Text.Json;
using WingSim.Core.Geodesy;
using WingSim.Environment.Weather;
using WingSim.Environment.Weather.Metar;
using WingSim.Environment.Weather.RealWeather;

namespace WingSim.Simulation.Weather;

/// <summary>
/// Live weather from the NOAA Aviation Weather Center Data API (https://aviationweather.gov/data/api/,
/// US Government work, public domain): every METAR within ~1.5° of the position (JSON with station
/// coordinates), the TAF of the nearest station, and winds aloft from the Open-Meteo pressure-level forecast
/// (CC BY 4.0) or, without it, a climatological estimate. Responses are cached on disk; when the network is
/// unavailable the cache is used however old it is, and with nothing at all the fallback scenario is returned.
/// Never throws for network or data problems; all I/O is asynchronous.
/// </summary>
public sealed class AviationWeatherSource : IRealWeatherSource, IDisposable
{
    /// <summary>Attribution shown with real weather.</summary>
    public const string MetarAttribution = "METAR/TAF: NOAA Aviation Weather Center (aviationweather.gov, public domain)";

    private readonly HttpClient _http;
    private readonly bool _ownsClient;
    private readonly string _cacheDirectory;

    /// <param name="cacheDirectory">Directory of the response cache (created when needed).</param>
    /// <param name="client">HTTP client to use (null: a private one with a 15 s timeout).</param>
    public AviationWeatherSource(string cacheDirectory, HttpClient? client = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(cacheDirectory);
        _cacheDirectory = cacheDirectory;
        _ownsClient = client is null;
        _http = client ?? new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        if (_ownsClient)
            _http.DefaultRequestHeaders.UserAgent.ParseAdd("WingSim/0.1 (flight simulator; weather)");
    }

    /// <summary>Default cache location (per user).</summary>
    public static string DefaultCacheDirectory =>
        Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData), "WingSim", "weather-cache");

    /// <summary>A cached METAR response younger than this is used without asking the network.</summary>
    public TimeSpan MetarMaxAge { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>A cached winds-aloft forecast younger than this is used without asking the network.</summary>
    public TimeSpan ForecastMaxAge { get; set; } = TimeSpan.FromHours(3);

    /// <summary>Half size of the station search box, degrees.</summary>
    public double SearchRadiusDeg { get; set; } = 1.5;

    /// <inheritdoc />
    public async Task<RealWeatherResult> FetchAsync(GeodeticPosition position, DateTime utc, WeatherScenario fallback, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(fallback);
        double lat = position.LatitudeDegrees, lon = position.LongitudeDegrees;
        string key = string.Create(CultureInfo.InvariantCulture, $"{Math.Round(lat, 1):0.0}_{Math.Round(lon, 1):0.0}");
        var messages = new List<string>();

        // METARs around the position.
        string bbox = string.Create(CultureInfo.InvariantCulture,
            $"{lat - SearchRadiusDeg:0.###},{lon - SearchRadiusDeg:0.###},{lat + SearchRadiusDeg:0.###},{lon + SearchRadiusDeg:0.###}");
        var metarUri = new Uri($"https://aviationweather.gov/api/data/metar?bbox={bbox}&format=json&hours=3");
        var (metarJson, metarFromCache) = await GetCachedAsync(metarUri, $"metar_{key}.json", MetarMaxAge, messages, cancellationToken).ConfigureAwait(false);
        var stations = metarJson is null ? [] : ParseMetarJson(metarJson, messages);
        if (stations.Count == 0)
        {
            messages.Add("no METAR within reach: using the fallback weather");
            return new RealWeatherResult(fallback, [], RealWeatherOrigin.Fallback, MetarAttribution, string.Join("; ", messages));
        }
        stations.Sort((a, b) => StationInterpolation.Distance(lat, lon, a.LatitudeDeg, a.LongitudeDeg)
            .CompareTo(StationInterpolation.Distance(lat, lon, b.LatitudeDeg, b.LongitudeDeg)));

        // TAF of the nearest station (informational; the scenario follows the observation).
        var nearest = stations[0];
        var tafUri = new Uri($"https://aviationweather.gov/api/data/taf?ids={nearest.Station}&format=raw");
        var (taf, _) = await GetCachedAsync(tafUri, $"taf_{nearest.Station}.txt", ForecastMaxAge, messages, cancellationToken).ConfigureAwait(false);
        stations[0] = nearest with { RawTaf = string.IsNullOrWhiteSpace(taf) ? null : taf.Trim() };

        // Winds aloft and upper-air humidity.
        var (forecast, _) = await GetCachedAsync(OpenMeteoPressureLevels.RequestUri(lat, lon), $"aloft_{key}.json", ForecastMaxAge, messages, cancellationToken).ConfigureAwait(false);
        IReadOnlyList<WindLayerSpec>? winds = null;
        double? upperIce = null;
        string attribution = MetarAttribution;
        if (forecast is not null)
        {
            try
            {
                if (OpenMeteoPressureLevels.Parse(forecast, utc) is { } aloft)
                {
                    winds = aloft.Winds;
                    upperIce = aloft.UpperIceHumidityPct;
                    attribution += "; " + OpenMeteoPressureLevels.Attribution;
                }
            }
            catch (JsonException ex)
            {
                messages.Add("winds aloft unreadable: " + ex.Message);
            }
        }

        var scenarios = new List<(StationObservation, WeatherScenario)>(stations.Count);
        foreach (var s in stations)
        {
            var station = MetarScenarioBuilder.Build(s.Metar, fallback,
                winds ?? WindsAloftClimatology.Estimate(s.LatitudeDeg, utc.Month, MetarScenarioBuilder.Build(s.Metar, fallback).SurfaceWind));
            scenarios.Add((s, station with { UpperAirIceHumidityPct = upperIce ?? station.UpperAirIceHumidityPct }));
        }
        var scenario = StationInterpolation.Interpolate(lat, lon, scenarios) ?? scenarios[0].Item2;
        return new RealWeatherResult(scenario, stations, metarFromCache ? RealWeatherOrigin.Cache : RealWeatherOrigin.Live, attribution,
            messages.Count > 0 ? string.Join("; ", messages) : null);
    }

    /// <summary>
    /// Stations of an aviationweather.gov METAR JSON response (fields <c>icaoId</c>, <c>rawOb</c>, <c>lat</c>,
    /// <c>lon</c>, <c>elev</c>, <c>obsTime</c>), the latest report per station. Undecodable reports are skipped.
    /// </summary>
    public static List<StationObservation> ParseMetarJson(string json, ICollection<string>? messages = null)
    {
        ArgumentNullException.ThrowIfNull(json);
        var latest = new Dictionary<string, (long Time, StationObservation Obs)>(StringComparer.Ordinal);
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
                return [];
            foreach (var e in doc.RootElement.EnumerateArray())
            {
                if (!e.TryGetProperty("rawOb", out var raw) || raw.GetString() is not { } text)
                    continue;
                if (!e.TryGetProperty("lat", out var la) || !e.TryGetProperty("lon", out var lo))
                    continue;
                double elev = e.TryGetProperty("elev", out var el) && el.ValueKind == JsonValueKind.Number ? el.GetDouble() : 0;
                long time = e.TryGetProperty("obsTime", out var ot) && ot.ValueKind == JsonValueKind.Number ? ot.GetInt64() : 0;
                MetarReport report;
                try
                {
                    report = MetarParser.Parse(text);
                }
                catch (FormatException ex)
                {
                    messages?.Add(ex.Message);
                    continue;
                }
                var obs = new StationObservation(report.Station, la.GetDouble(), lo.GetDouble(), elev, report);
                if (!latest.TryGetValue(report.Station, out var existing) || time > existing.Time)
                    latest[report.Station] = (time, obs);
            }
        }
        catch (JsonException ex)
        {
            messages?.Add("METAR response unreadable: " + ex.Message);
        }
        var list = new List<StationObservation>(latest.Count);
        foreach (var (_, v) in latest)
            list.Add(v.Obs);
        return list;
    }

    /// <summary>Fresh cache, else network (cached on success), else stale cache, else null.</summary>
    private async Task<(string? Body, bool FromCache)> GetCachedAsync(Uri uri, string file, TimeSpan maxAge, List<string> messages, CancellationToken ct)
    {
        string path = Path.Combine(_cacheDirectory, file);
        bool cached = File.Exists(path);
        if (cached && DateTime.UtcNow - File.GetLastWriteTimeUtc(path) < maxAge)
            return (await File.ReadAllTextAsync(path, ct).ConfigureAwait(false), true);
        try
        {
            using var response = await _http.GetAsync(uri, ct).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            string body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            if (body.Length > 0)
            {
                Directory.CreateDirectory(_cacheDirectory);
                await File.WriteAllTextAsync(path, body, ct).ConfigureAwait(false);
                return (body, false);
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or UnauthorizedAccessException)
        {
            if (ct.IsCancellationRequested)
                throw;
            messages.Add($"{uri.Host}: {ex.Message}");
        }
        return cached ? (await File.ReadAllTextAsync(path, ct).ConfigureAwait(false), true) : (null, false);
    }

    public void Dispose()
    {
        if (_ownsClient)
            _http.Dispose();
    }
}
