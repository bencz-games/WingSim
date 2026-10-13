using System.Globalization;
using WingSim.World.Airports.Database;

namespace WingSim.World.Airports.Osm;

/// <summary>A latitude/longitude box, degrees.</summary>
public readonly record struct GeoBox(double South, double West, double North, double East)
{
    public string ToOverpass() => string.Create(CultureInfo.InvariantCulture, $"{South:0.######},{West:0.######},{North:0.######},{East:0.######}");
}

/// <summary>
/// Fetches an aerodrome's <c>aeroway=*</c> features and the buildings around it from the Overpass API,
/// once, and caches the raw response as <c>osm/&lt;code&gt;.json</c> in the user data directory. Public
/// Overpass servers are busy and sometimes refuse or time out: the client walks a list of mirrors with
/// retries and backs off, and a failed fetch is remembered for the session (the layout then falls back to
/// synthesised taxiways). Data © OpenStreetMap contributors, ODbL: derived databases (this cache) share alike.
/// <para>
/// Cached extracts older than <see cref="MaxAge"/> (30 days) are still used at once — an airport never waits for
/// the network once it has data — but are refreshed in the background (<see cref="RefreshIfStale"/>); the next
/// load of that airport picks the new extract up.
/// </para>
/// </summary>
public sealed class OverpassClient : IDisposable
{
    /// <summary>Public Overpass endpoints, tried in order.</summary>
    public static readonly string[] Endpoints =
    [
        "https://overpass-api.de/api/interpreter",
        "https://lambert.openstreetmap.de/api/interpreter",
        "https://maps.mail.ru/osm/tools/overpass/api/interpreter",
        "https://overpass.kumi.systems/api/interpreter",
        "https://overpass.private.coffee/api/interpreter",
    ];

    private readonly HttpClient _http;
    private readonly string _cacheDirectory;
    private readonly SemaphoreSlim _gate = new(1, 1);   // one query at a time (fair use)
    private readonly CancellationTokenSource _disposing = new();
    private readonly HashSet<string> _refreshing = new(StringComparer.OrdinalIgnoreCase);

    public OverpassClient(string? cacheDirectory = null)
    {
        _cacheDirectory = cacheDirectory ?? AirportDataStore.OsmDirectory;
        _http = AirportDataStore.CreateHttpClient(TimeSpan.FromSeconds(150));
    }

    /// <summary>Age after which a cached extract is refreshed in the background.</summary>
    public TimeSpan MaxAge { get; init; } = TimeSpan.FromDays(30);

    /// <summary>Clock for the cache age (tests).</summary>
    public Func<DateTime> UtcNow { get; init; } = () => DateTime.UtcNow;

    /// <summary>
    /// Version of <see cref="Query"/>: extracts cached with an older query (no signs, windsocks, service roads or
    /// fences before version 2, no light masts before 3) count as stale, so they are refreshed in the background like
    /// old ones.
    /// </summary>
    public const int QueryVersion = 3;

    /// <summary>The cached extract exists and is older than <see cref="MaxAge"/> or than the current <see cref="QueryVersion"/>.</summary>
    public bool IsStale(string code)
    {
        var path = CachePath(code);
        if (!File.Exists(path))
            return false;
        return UtcNow() - File.GetLastWriteTimeUtc(path) > MaxAge || CachedVersion(code) < QueryVersion;
    }

    /// <summary>Query version of a cached extract (the <c>.v</c> file beside it; 1 when there is none).</summary>
    public int CachedVersion(string code)
    {
        try
        {
            var path = CachePath(code) + ".v";
            return File.Exists(path) && int.TryParse(File.ReadAllText(path).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : 1;
        }
        catch (IOException)
        {
            return 1;
        }
    }

    /// <summary>
    /// Starts a background download replacing a stale cached extract (at most one per airport and session).
    /// Returns the refresh, or null when the cache is fresh, missing or already being refreshed.
    /// </summary>
    public Task<OsmData?>? RefreshIfStale(string code, GeoBox box, Action<string>? log)
    {
        if (!IsStale(code))
            return null;
        lock (_refreshing)
        {
            if (!_refreshing.Add(code))
                return null;
        }
        log?.Invoke($"OSM {code}: cached extract is out of date (older than {MaxAge.TotalDays:0} days or query v{CachedVersion(code)} < v{QueryVersion}), refreshing in the background");
        var token = _disposing.Token;
        return Task.Run(async () =>
        {
            try
            {
                return await FetchAsync(code, box, log, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return null;
            }
        }, token);
    }

    /// <summary>Path of the cached extract of an airport.</summary>
    public string CachePath(string code) => Path.Combine(_cacheDirectory, Sanitize(code) + ".json");

    /// <summary>The cached extract, or null when the airport was never fetched.</summary>
    public OsmData? TryLoadCached(string code)
    {
        var path = CachePath(code);
        if (!File.Exists(path))
            return null;
        try
        {
            using var file = File.OpenRead(path);
            return OsmData.Parse(file);
        }
        catch (Exception e) when (e is IOException or System.Text.Json.JsonException or InvalidDataException)
        {
            return null;
        }
    }

    /// <summary>
    /// The Overpass QL query for an aerodrome's box: every <c>aeroway=*</c> feature in the box, and the
    /// buildings inside the aerodrome boundary or within 800 m of a runway (so a city airport like Congonhas
    /// gets the blocks around it without pulling a whole city: KJFK's box alone holds 130 000 buildings).
    /// </summary>
    public static string Query(GeoBox box, int timeoutSeconds = 120)
    {
        string b = box.ToOverpass();
        return $"[out:json][timeout:{timeoutSeconds.ToString(CultureInfo.InvariantCulture)}];" +
               "(" +
               $"way[\"aeroway\"]({b});" +
               $"relation[\"aeroway\"]({b});" +
               $"node[\"aeroway\"~\"^(holding_position|parking_position|gate|sign|windsock)$\"]({b});" +
               ")->.aero;" +
               $"(way[\"aeroway\"=\"aerodrome\"]({b});relation[\"aeroway\"=\"aerodrome\"]({b});)->.ad;" +
               $"way[\"aeroway\"=\"runway\"]({b})->.rw;" +
               ".ad map_to_area->.inside;" +
               "(" +
               "way[\"building\"](area.inside);" +
               "relation[\"building\"][\"type\"=\"multipolygon\"](area.inside);" +
               "way[\"building\"](around.rw:800);" +
               ")->.bld;" +
               "(way[\"highway\"=\"service\"](area.inside);way[\"barrier\"=\"fence\"](area.inside);" +
               "node[\"man_made\"=\"mast\"](area.inside);node[\"highway\"=\"street_lamp\"](area.inside);)->.misc;" +
               "(.aero;.bld;.misc;);out body;>;out skel qt;";
    }

    /// <summary>
    /// The airport's OSM extract: from the cache (refreshed in the background when stale), else fetched (and
    /// cached). Returns null when every endpoint failed.
    /// </summary>
    public async Task<OsmData?> GetAsync(string code, GeoBox box, Action<string>? log, CancellationToken cancel)
    {
        var cached = TryLoadCached(code);
        if (cached is not null)
        {
            _ = RefreshIfStale(code, box, log);
            return cached;
        }
        return await FetchAsync(code, box, log, cancel, useCache: true).ConfigureAwait(false);
    }

    /// <summary>Downloads (and caches) an extract; <paramref name="useCache"/>: return a cached one found after waiting for the gate.</summary>
    private async Task<OsmData?> FetchAsync(string code, GeoBox box, Action<string>? log, CancellationToken cancel, bool useCache = false)
    {
        await _gate.WaitAsync(cancel).ConfigureAwait(false);
        try
        {
            if (useCache && TryLoadCached(code) is { } cached)
                return cached;
            string query = Query(box);
            for (int attempt = 0; attempt < 2; attempt++)
            {
                foreach (var endpoint in Endpoints)
                {
                    cancel.ThrowIfCancellationRequested();
                    try
                    {
                        using var content = new FormUrlEncodedContent([new KeyValuePair<string, string>("data", query)]);
                        using var response = await _http.PostAsync(new Uri(endpoint), content, cancel).ConfigureAwait(false);
                        if (!response.IsSuccessStatusCode)
                        {
                            log?.Invoke($"OSM {code}: {endpoint} answered {(int)response.StatusCode}");
                            continue;
                        }
                        var bytes = await response.Content.ReadAsByteArrayAsync(cancel).ConfigureAwait(false);
                        // Busy servers answer 200 with an XML/HTML error page.
                        if (bytes.Length == 0 || bytes[0] != (byte)'{')
                        {
                            log?.Invoke($"OSM {code}: {endpoint} is busy");
                            continue;
                        }
                        var data = OsmData.Parse(new MemoryStream(bytes));
                        Directory.CreateDirectory(_cacheDirectory);
                        var path = CachePath(code);
                        await File.WriteAllBytesAsync(path + ".tmp", bytes, cancel).ConfigureAwait(false);
                        File.Move(path + ".tmp", path, overwrite: true);
                        await File.WriteAllTextAsync(path + ".v", QueryVersion.ToString(CultureInfo.InvariantCulture), cancel).ConfigureAwait(false);
                        log?.Invoke($"OSM {code}: {data.Ways.Count} ways, {data.Nodes.Count} tagged nodes ({bytes.Length / 1024} KiB) from {endpoint}");
                        return data;
                    }
                    catch (Exception e) when (e is HttpRequestException or IOException or System.Text.Json.JsonException or InvalidDataException
                                                  || (e is TaskCanceledException && !cancel.IsCancellationRequested))
                    {
                        log?.Invoke($"OSM {code}: {endpoint} failed ({e.GetType().Name}: {e.Message})");
                    }
                }
                await Task.Delay(TimeSpan.FromSeconds(5 * (attempt + 1)), cancel).ConfigureAwait(false);
            }
            return null;
        }
        finally
        {
            _gate.Release();
        }
    }

    private static string Sanitize(string code)
    {
        var chars = code.ToUpperInvariant().Where(c => char.IsAsciiLetterOrDigit(c) || c == '-').ToArray();
        return chars.Length > 0 ? new string(chars) : "unknown";
    }

    public void Dispose()
    {
        _disposing.Cancel();
        _disposing.Dispose();
        _http.Dispose();
        _gate.Dispose();
    }
}
