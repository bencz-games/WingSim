using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using WingSim.Core.Geodesy;
using WingSim.Environment.Weather;
using WingSim.Environment.Weather.Metar;
using WingSim.Environment.Weather.RealWeather;

namespace WingSim.Simulation.Weather;

/// <summary>
/// Live weather from the NOAA Aviation Weather Center (https://aviationweather.gov/data/api/, US Government work,
/// public domain):
/// <list type="bullet">
/// <item>one aerodrome (the menus' "Real weather (METAR)"): <c>/api/data/metar?ids=…&amp;format=json</c>;</item>
/// <item>the area around the aircraft: the bulk cache <c>/data/cache/metars.cache.csv.gz</c> (every station, refreshed
/// each minute, one small download instead of many API calls), or the <c>bbox=</c> API when the bulk file is
/// unavailable;</item>
/// <item>the TAF of the nearest station (<c>/api/data/taf</c>);</item>
/// <item>winds and temperatures aloft from the Open-Meteo pressure-level forecast (CC BY 4.0; AWC's windtemp
/// product covers the US only), or a climatological estimate.</item>
/// </list>
/// The raw METAR (<c>rawOb</c>, <c>raw_text</c>) is decoded by <see cref="MetarParser"/>, which is the authority; the
/// JSON/CSV fields only fill what the report lacks or what cannot be decoded. Following AWC's usage guidance every
/// response is cached on disk, no URL is requested more than once a minute, and requests carry a descriptive
/// User-Agent. Without network the cache is used however old it is, and with nothing at all the caller's fallback
/// scenario. Never throws for network or data problems; all I/O is asynchronous.
/// </summary>
public sealed class AviationWeatherSource : IRealWeatherSource, IAreaWeatherSource, IStationSource, IDisposable
{
    /// <summary>Attribution shown with real weather.</summary>
    public const string MetarAttribution = "METAR/TAF: NOAA Aviation Weather Center (aviationweather.gov, public domain)";

    /// <summary>User-Agent sent with every request (AWC asks clients to identify themselves).</summary>
    public const string UserAgent = "WingSim/0.1 (open-source flight simulator; github.com/bencz-games/WingSim)";

    /// <summary>Shortest interval between two requests of the same URL (AWC usage guidance: at most once a minute).</summary>
    public static readonly TimeSpan MinimumRequestInterval = TimeSpan.FromMinutes(1);

    private const string Api = "https://aviationweather.gov/api/data/";
    private const string BulkCacheUrl = "https://aviationweather.gov/data/cache/metars.cache.csv.gz";

    private readonly HttpClient _http;
    private readonly bool _ownsClient;
    private readonly string _cacheDirectory;
    private readonly Dictionary<string, DateTime> _lastRequest = new(StringComparer.Ordinal);
    private readonly Lock _gate = new();

    /// <param name="cacheDirectory">Directory of the response cache (created when needed).</param>
    /// <param name="client">HTTP client to use (null: a private one with a 15 s timeout).</param>
    public AviationWeatherSource(string cacheDirectory, HttpClient? client = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(cacheDirectory);
        _cacheDirectory = cacheDirectory;
        _ownsClient = client is null;
        _http = client ?? new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        if (!_http.DefaultRequestHeaders.UserAgent.TryParseAdd(UserAgent))
            _http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", UserAgent);
    }

    /// <summary>Default cache location: <c>data/cache/weather</c>.</summary>
    public static string DefaultCacheDirectory => Path.Combine(WingSim.Core.IO.DataPaths.Cache, "weather");

    /// <inheritdoc />
    public string Name => "NOAA aviationweather.gov";

    /// <inheritdoc />
    public bool Available => true;

    /// <summary>A cached METAR response younger than this is used without asking the network (reports change every 10–60 min).</summary>
    public TimeSpan MetarMaxAge { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>A cached forecast (TAF, winds aloft) younger than this is used without asking the network.</summary>
    public TimeSpan ForecastMaxAge { get; set; } = TimeSpan.FromHours(3);

    /// <summary>Half size of the station search area, degrees.</summary>
    public double SearchRadiusDeg { get; set; } = 1.5;

    /// <summary>Area queries read the bulk cache file (all stations) instead of the bbox API.</summary>
    public bool UseBulkCache { get; set; } = true;

    /// <summary>Last decoding or network problems (diagnostics, menus).</summary>
    public string? LastMessage { get; private set; }

    /// <inheritdoc />
    public async Task<WeatherScenario?> FetchAsync(string icao, DateTime utc, CancellationToken cancellation = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(icao);
        var messages = new List<string>();
        string id = icao.Trim().ToUpperInvariant();
        var uri = new Uri($"{Api}metar?ids={Uri.EscapeDataString(id)}&format=json");
        var (json, _) = await GetCachedAsync(uri, $"metar_{id}.json", MetarMaxAge, messages, cancellation).ConfigureAwait(false);
        var stations = json is null ? [] : ParseMetarJson(json, messages);
        LastMessage = messages.Count > 0 ? string.Join("; ", messages) : null;
        if (stations.Count == 0)
            return null;
        var s = stations.Find(st => st.Station == id) ?? stations[0];
        var winds = await WindsAloftAsync(s.LatitudeDeg, s.LongitudeDeg, utc, messages, cancellation).ConfigureAwait(false);
        var scenario = MetarScenarioBuilder.Build(s.Metar, null,
            winds?.Winds ?? WindsAloftClimatology.Estimate(s.LatitudeDeg, utc.Month, MetarScenarioBuilder.Build(s.Metar).SurfaceWind));
        return scenario with { UpperAirIceHumidityPct = winds?.UpperIceHumidityPct ?? scenario.UpperAirIceHumidityPct };
    }

    /// <inheritdoc />
    public async Task<RealWeatherResult> FetchAreaAsync(GeodeticPosition position, DateTime utc, WeatherScenario fallback, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(fallback);
        double lat = position.LatitudeDegrees, lon = position.LongitudeDegrees;
        var messages = new List<string>();

        // Stations around the position: the bulk file (every station worldwide), else the bbox API.
        List<StationObservation> stations = [];
        bool fromCache = false;
        if (UseBulkCache)
        {
            var (csv, cached) = await GetCachedAsync(new Uri(BulkCacheUrl), "metars.cache.csv.gz", TimeSpan.FromMinutes(5), messages,
                cancellationToken, gzip: true).ConfigureAwait(false);
            if (csv is not null)
            {
                stations = ParseBulkCsv(csv, messages);
                stations.RemoveAll(st => Math.Abs(st.LatitudeDeg - lat) > SearchRadiusDeg || Math.Abs(Delta(st.LongitudeDeg, lon)) > SearchRadiusDeg / Math.Max(Math.Cos(lat * Math.PI / 180), 0.2));
                fromCache = cached;
            }
        }
        if (stations.Count == 0)
        {
            string bbox = string.Create(CultureInfo.InvariantCulture,
                $"{lat - SearchRadiusDeg:0.###},{lon - SearchRadiusDeg:0.###},{lat + SearchRadiusDeg:0.###},{lon + SearchRadiusDeg:0.###}");
            string key = string.Create(CultureInfo.InvariantCulture, $"{Math.Round(lat, 1):0.0}_{Math.Round(lon, 1):0.0}");
            var (json, cached) = await GetCachedAsync(new Uri($"{Api}metar?bbox={bbox}&format=json&hours=3"), $"metar_{key}.json", MetarMaxAge,
                messages, cancellationToken).ConfigureAwait(false);
            stations = json is null ? [] : ParseMetarJson(json, messages);
            fromCache = cached;
        }
        if (stations.Count == 0)
        {
            messages.Add("no METAR within reach: using the fallback weather");
            LastMessage = string.Join("; ", messages);
            return new RealWeatherResult(fallback, [], RealWeatherOrigin.Fallback, MetarAttribution, LastMessage);
        }
        stations.Sort((a, b) => StationInterpolation.Distance(lat, lon, a.LatitudeDeg, a.LongitudeDeg)
            .CompareTo(StationInterpolation.Distance(lat, lon, b.LatitudeDeg, b.LongitudeDeg)));

        // TAF of the nearest station (informational; the scenario follows the observation).
        var nearest = stations[0];
        var (taf, _) = await GetCachedAsync(new Uri($"{Api}taf?ids={nearest.Station}&format=raw"), $"taf_{nearest.Station}.txt", ForecastMaxAge,
            messages, cancellationToken).ConfigureAwait(false);
        stations[0] = nearest with { RawTaf = string.IsNullOrWhiteSpace(taf) ? null : taf.Trim() };

        var aloft = await WindsAloftAsync(lat, lon, utc, messages, cancellationToken).ConfigureAwait(false);
        string attribution = aloft is null ? MetarAttribution : MetarAttribution + "; " + OpenMeteoPressureLevels.Attribution;

        var scenarios = new List<(StationObservation, WeatherScenario)>(Math.Min(stations.Count, 12));
        for (int i = 0; i < stations.Count && i < 12; i++)
        {
            var s = stations[i];
            var winds = aloft?.Winds ?? WindsAloftClimatology.Estimate(s.LatitudeDeg, utc.Month, MetarScenarioBuilder.Build(s.Metar, fallback).SurfaceWind);
            var station = MetarScenarioBuilder.Build(s.Metar, fallback, winds);
            scenarios.Add((s, station with { UpperAirIceHumidityPct = aloft?.UpperIceHumidityPct ?? station.UpperAirIceHumidityPct }));
        }
        var scenario = StationInterpolation.Interpolate(lat, lon, scenarios) ?? scenarios[0].Item2;
        LastMessage = messages.Count > 0 ? string.Join("; ", messages) : null;
        return new RealWeatherResult(scenario, stations, fromCache ? RealWeatherOrigin.Cache : RealWeatherOrigin.Live, attribution, LastMessage);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<StationObservation>> FetchStationsAsync(double southDeg, double northDeg, double westDeg, double eastDeg,
        CancellationToken cancellationToken = default)
    {
        var messages = new List<string>();
        var (csv, _) = await GetCachedAsync(new Uri(BulkCacheUrl), "metars.cache.csv.gz", TimeSpan.FromMinutes(5), messages,
            cancellationToken, gzip: true).ConfigureAwait(false);
        if (csv is null)
        {
            LastMessage = messages.Count > 0 ? string.Join("; ", messages) : null;
            return [];
        }
        double width = ((eastDeg - westDeg) % 360 + 360) % 360;
        var stations = ParseBulkCsv(csv, messages);
        stations.RemoveAll(st => st.LatitudeDeg < southDeg || st.LatitudeDeg > northDeg || ((st.LongitudeDeg - westDeg) % 360 + 360) % 360 > width);
        if (stations.Count > 0)
        {
            // The TAF of the station nearest the centre (one request; the others' forecasts are not needed by the analysis).
            double lat = 0.5 * (southDeg + northDeg), lon = westDeg + 0.5 * width;
            int nearest = 0;
            for (int i = 1; i < stations.Count; i++)
            {
                if (StationInterpolation.Distance(lat, lon, stations[i].LatitudeDeg, stations[i].LongitudeDeg)
                    < StationInterpolation.Distance(lat, lon, stations[nearest].LatitudeDeg, stations[nearest].LongitudeDeg))
                    nearest = i;
            }
            var s = stations[nearest];
            var (taf, _) = await GetCachedAsync(new Uri($"{Api}taf?ids={s.Station}&format=raw"), $"taf_{s.Station}.txt", ForecastMaxAge,
                messages, cancellationToken).ConfigureAwait(false);
            stations[nearest] = s with { RawTaf = string.IsNullOrWhiteSpace(taf) ? null : taf.Trim() };
        }
        LastMessage = messages.Count > 0 ? string.Join("; ", messages) : null;
        return stations;
    }

    private async Task<(IReadOnlyList<WindLayerSpec> Winds, double? UpperIceHumidityPct)?> WindsAloftAsync(double lat, double lon, DateTime utc,
        List<string> messages, CancellationToken ct)
    {
        string key = string.Create(CultureInfo.InvariantCulture, $"{Math.Round(lat, 1):0.0}_{Math.Round(lon, 1):0.0}");
        var (forecast, _) = await GetCachedAsync(OpenMeteoPressureLevels.RequestUri(lat, lon), $"aloft_{key}.json", ForecastMaxAge, messages, ct).ConfigureAwait(false);
        if (forecast is null)
            return null;
        try
        {
            return OpenMeteoPressureLevels.Parse(forecast, utc);
        }
        catch (JsonException ex)
        {
            messages.Add("winds aloft unreadable: " + ex.Message);
            return null;
        }
    }

    private static double Delta(double a, double b) => ((a - b) % 360 + 540) % 360 - 180;

    // ---- Decoding ---------------------------------------------------------------------------------------------

    /// <summary>
    /// Stations of an aviationweather.gov METAR JSON response, the latest report per station. <c>rawOb</c> is
    /// decoded with <see cref="MetarParser"/>; the JSON fields (<c>temp</c>, <c>dewp</c>, <c>wdir</c> which may be
    /// "VRB", <c>wspd</c>, <c>wgst</c>, <c>visib</c> which may be "6+", <c>altim</c> in hPa) fill whatever the
    /// report lacks, and replace it entirely when the raw text cannot be decoded.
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
                if (!TryNumber(e, "lat", out double la) || !TryNumber(e, "lon", out double lo))
                    continue;
                string id = e.TryGetProperty("icaoId", out var ic) && ic.GetString() is { } s ? s : "";
                double elev = TryNumber(e, "elev", out double el) ? el : 0;
                long time = e.TryGetProperty("obsTime", out var ot) && ot.ValueKind == JsonValueKind.Number ? ot.GetInt64() : 0;
                var fields = new MetarFields(
                    TryNumber(e, "temp", out double t) ? t : null,
                    TryNumber(e, "dewp", out double td) ? td : null,
                    e.TryGetProperty("wdir", out var wd) ? (wd.ValueKind == JsonValueKind.Number ? wd.GetDouble() : null) : null,
                    e.TryGetProperty("wdir", out var wv) && wv.ValueKind == JsonValueKind.String && wv.GetString() == "VRB",
                    TryNumber(e, "wspd", out double ws) ? ws : null,
                    TryNumber(e, "wgst", out double wg) ? wg : null,
                    VisibilityMiles(e),
                    TryNumber(e, "altim", out double qnh) ? qnh : null);
                string raw = e.TryGetProperty("rawOb", out var r) && r.GetString() is { } rs ? rs : "";
                var report = Decode(raw, id, fields, messages);
                if (report is null)
                    continue;
                var obs = new StationObservation(report.Station, la, lo, elev, report);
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

    /// <summary>
    /// Stations of the AWC bulk cache (<c>metars.cache.csv</c>, decompressed): <c>raw_text</c> decoded with
    /// <see cref="MetarParser"/>, position from <c>latitude</c>/<c>longitude</c>/<c>elevation_m</c>, the numeric
    /// columns as fallback. Header-driven, so column order changes do not break it.
    /// </summary>
    public static List<StationObservation> ParseBulkCsv(string csv, ICollection<string>? messages = null)
    {
        ArgumentNullException.ThrowIfNull(csv);
        var result = new List<StationObservation>();
        using var reader = new StringReader(csv);
        string? header = reader.ReadLine();
        if (header is null)
            return result;
        var columns = SplitCsv(header);
        int Col(string name) => columns.IndexOf(name);
        int cRaw = Col("raw_text"), cId = Col("station_id"), cLat = Col("latitude"), cLon = Col("longitude"), cElev = Col("elevation_m");
        int cT = Col("temp_c"), cTd = Col("dewpoint_c"), cDir = Col("wind_dir_degrees"), cSpd = Col("wind_speed_kt"), cGst = Col("wind_gust_kt");
        int cVis = Col("visibility_statute_mi"), cAlt = Col("altim_in_hg");
        if (cRaw < 0 || cLat < 0 || cLon < 0)
        {
            messages?.Add("bulk METAR cache: unexpected header");
            return result;
        }
        var seen = new HashSet<string>(StringComparer.Ordinal);
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            var f = SplitCsv(line);
            string Field(int i) => i >= 0 && i < f.Count ? f[i] : "";
            double? Num(int i) => double.TryParse(Field(i), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : null;
            if (Num(cLat) is not { } la || Num(cLon) is not { } lo)
                continue;
            string vis = Field(cVis);
            double? miles = vis.EndsWith('+') ? 10 : Num(cVis);
            var fields = new MetarFields(Num(cT), Num(cTd), Num(cDir), Field(cDir) == "VRB", Num(cSpd), Num(cGst), miles,
                Num(cAlt) is { } inHg ? inHg * 33.8638866667 : null);
            var report = Decode(Field(cRaw), Field(cId), fields, messages);
            if (report is null || !seen.Add(report.Station))
                continue; // the file lists the latest report first
            result.Add(new StationObservation(report.Station, la, lo, Num(cElev) ?? 0, report));
        }
        return result;
    }

    /// <summary>The numeric fields AWC sends beside the raw report.</summary>
    private readonly record struct MetarFields(double? TemperatureC, double? DewPointC, double? DirectionDeg, bool Variable,
        double? SpeedKt, double? GustKt, double? VisibilityMiles, double? QnhHpa);

    /// <summary>The decoded report with the numeric fields filling its gaps; built from the fields alone when undecodable.</summary>
    private static MetarReport? Decode(string raw, string station, MetarFields f, ICollection<string>? messages)
    {
        MetarReport? report = null;
        if (raw.Length > 0)
        {
            try
            {
                report = MetarParser.Parse(raw);
            }
            catch (FormatException ex)
            {
                messages?.Add(ex.Message);
            }
        }
        if (report is null)
        {
            if (station.Length != 4 || f.TemperatureC is null)
                return null;
            report = new MetarReport { Raw = raw.Length > 0 ? raw : station, Station = station };
        }
        MetarWind? wind = report.Wind;
        if (wind is null && f.SpeedKt is { } spd)
            wind = new MetarWind(f.Variable ? null : f.DirectionDeg, spd, f.GustKt, f.Variable);
        MetarVisibility? visibility = report.Visibility;
        if (visibility is null && f.VisibilityMiles is { } mi)
            visibility = mi >= 6 ? new MetarVisibility(10_000, AtLeast: true) : new MetarVisibility(mi * 1609.344);
        return report with
        {
            TemperatureC = report.TemperatureC ?? f.TemperatureC,
            DewPointC = report.DewPointC ?? f.DewPointC,
            QnhHpa = report.QnhHpa ?? f.QnhHpa,
            Wind = wind,
            Visibility = visibility,
        };
    }

    private static double? VisibilityMiles(JsonElement e)
    {
        if (!e.TryGetProperty("visib", out var v))
            return null;
        if (v.ValueKind == JsonValueKind.Number)
            return v.GetDouble();
        if (v.ValueKind == JsonValueKind.String && v.GetString() is { } s)
        {
            if (s.EndsWith('+'))
                return 10;
            if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double d))
                return d;
        }
        return null;
    }

    private static bool TryNumber(JsonElement e, string name, out double value)
    {
        value = 0;
        if (!e.TryGetProperty(name, out var v))
            return false;
        if (v.ValueKind == JsonValueKind.Number)
        {
            value = v.GetDouble();
            return true;
        }
        return v.ValueKind == JsonValueKind.String && double.TryParse(v.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out value);
    }

    private static List<string> SplitCsv(string line)
    {
        var fields = new List<string>();
        var sb = new System.Text.StringBuilder();
        bool quoted = false;
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (quoted)
            {
                if (c == '"' && i + 1 < line.Length && line[i + 1] == '"')
                {
                    sb.Append('"');
                    i++;
                }
                else if (c == '"')
                {
                    quoted = false;
                }
                else
                {
                    sb.Append(c);
                }
            }
            else if (c == '"')
            {
                quoted = true;
            }
            else if (c == ',')
            {
                fields.Add(sb.ToString());
                sb.Clear();
            }
            else
            {
                sb.Append(c);
            }
        }
        fields.Add(sb.ToString());
        return fields;
    }

    // ---- Cache and requests -------------------------------------------------------------------------------------

    /// <summary>
    /// Fresh cache, else the network (cached on success; at most once a minute per URL), else stale cache, else
    /// null. <paramref name="gzip"/>: the response is gzip-compressed text.
    /// </summary>
    private async Task<(string? Body, bool FromCache)> GetCachedAsync(Uri uri, string file, TimeSpan maxAge, List<string> messages,
        CancellationToken ct, bool gzip = false)
    {
        string path = Path.Combine(_cacheDirectory, file);
        bool cached = File.Exists(path);
        bool throttled;
        lock (_gate)
            throttled = _lastRequest.TryGetValue(uri.AbsoluteUri, out var last) && DateTime.UtcNow - last < MinimumRequestInterval;
        if (cached && (throttled || DateTime.UtcNow - File.GetLastWriteTimeUtc(path) < maxAge))
            return (await ReadCacheAsync(path, gzip, ct).ConfigureAwait(false), true);
        if (throttled)
            return (null, false);
        lock (_gate)
            _lastRequest[uri.AbsoluteUri] = DateTime.UtcNow;
        try
        {
            using var response = await _http.GetAsync(uri, ct).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            byte[] body = await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
            if (body.Length > 0)
            {
                Directory.CreateDirectory(_cacheDirectory);
                await File.WriteAllBytesAsync(path, body, ct).ConfigureAwait(false);
                return (Text(body, gzip), false);
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or UnauthorizedAccessException or InvalidDataException)
        {
            if (ct.IsCancellationRequested)
                throw;
            messages.Add($"{uri.Host}: {ex.Message}");
        }
        return cached ? (await ReadCacheAsync(path, gzip, ct).ConfigureAwait(false), true) : (null, false);
    }

    private static async Task<string?> ReadCacheAsync(string path, bool gzip, CancellationToken ct)
    {
        try
        {
            return Text(await File.ReadAllBytesAsync(path, ct).ConfigureAwait(false), gzip);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException)
        {
            return null;
        }
    }

    private static string Text(byte[] body, bool gzip)
    {
        if (!gzip)
            return System.Text.Encoding.UTF8.GetString(body);
        using var input = new MemoryStream(body);
        using var unzip = new GZipStream(input, CompressionMode.Decompress);
        using var reader = new StreamReader(unzip, System.Text.Encoding.UTF8);
        return reader.ReadToEnd();
    }

    /// <summary>Releases the HTTP client.</summary>
    public void Dispose()
    {
        if (_ownsClient)
            _http.Dispose();
    }
}
