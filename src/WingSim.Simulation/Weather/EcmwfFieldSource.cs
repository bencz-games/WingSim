using System.Globalization;
using System.Text;
using System.Text.Json;
using WingSim.Environment.Weather.Field;
using WingSim.Environment.Weather.Field.Grib2;

namespace WingSim.Simulation.Weather;

/// <summary>
/// The ECMWF IFS 0.25° weather field from ECMWF Open Data (research 14 B1 §2; licence CC BY 4.0, attribution "© ECMWF"
/// shown with the weather): <c>https://data.ecmwf.int/forecasts/…</c>, one global file per step with a JSON-lines
/// <c>.index</c> of byte ranges. Each message is a global field packed with CCSDS (GRIB2 template 5.42, decoded by WingSim's
/// own <c>AecDecoder</c>), ≈ 0.5 MB: a forecast step of the variables below is ≈ 40 MB, so this is the heavy alternative
/// to GFS, cropped to the region on arrival and cached as <c>.wsf</c> under <c>data/cache/weather/ecmwf</c>.
/// </summary>
/// <remarks>
/// Variables: geopotential height, temperature, specific humidity, u, v and ω (converted to w) on 12 levels from 1000 to
/// 100 hPa; surface pressure, MSL pressure, 2 m temperature and dew point, 10 m wind; the orography (surface geopotential)
/// from the analysis step. There is no boundary-layer height in Open Data (the column uses its default). Steps: every 3 h
/// to 144 h (00/12 UTC cycles) or 90 h (06/18 UTC). Never throws for network or data problems.
/// </remarks>
public sealed class EcmwfFieldSource : IWeatherFieldSource, IDisposable
{
    /// <summary>Root of ECMWF Open Data.</summary>
    public const string Root = "https://data.ecmwf.int/forecasts";

    /// <summary>Isobaric levels requested, hPa (the Open Data set from 1000 to 100 hPa).</summary>
    public static readonly int[] Levels = [1000, 925, 850, 700, 600, 500, 400, 300, 250, 200, 150, 100];

    private static readonly string[] LevelParams = ["gh", "t", "q", "u", "v", "w"];
    private static readonly string[] SurfaceParams = ["sp", "msl", "2t", "2d", "10u", "10v"];

    private readonly FieldDownloader _download;
    private readonly Func<DateTime> _clock;
    private bool _trimmed;

    /// <param name="cacheDirectory">The cache (default <see cref="DefaultCacheDirectory"/>).</param>
    /// <param name="client">HTTP client (null: a private one).</param>
    /// <param name="clock">UTC now (tests).</param>
    public EcmwfFieldSource(string? cacheDirectory = null, HttpClient? client = null, Func<DateTime>? clock = null)
    {
        Cache = new WeatherFieldCache(cacheDirectory ?? DefaultCacheDirectory);
        _download = new FieldDownloader(client);
        _clock = clock ?? (() => DateTime.UtcNow);
    }

    /// <summary><c>data/cache/weather/ecmwf</c>.</summary>
    public static string DefaultCacheDirectory => Path.Combine(AviationWeatherSource.DefaultCacheDirectory, "ecmwf");

    /// <inheritdoc />
    public string Name => "ECMWF IFS Open Data 0.25°";

    /// <summary>The cache.</summary>
    public WeatherFieldCache Cache { get; }

    /// <summary>How long after its base time a cycle is assumed published.</summary>
    public TimeSpan AvailabilityDelay { get; set; } = TimeSpan.FromHours(9);

    /// <summary>At most this many valid times per field.</summary>
    public int MaximumTimes { get; set; } = 3;

    /// <summary>Progress of a download, 0–1, or null.</summary>
    public IProgress<double>? Progress { get; set; }

    /// <summary>Last problems (diagnostics).</summary>
    public string? LastMessage { get; private set; }

    /// <inheritdoc />
    public async Task<WeatherFieldResult> FetchFieldAsync(WeatherFieldRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var messages = new List<string>();
        var now = _clock();
        if (!_trimmed)
        {
            _trimmed = true;
            Cache.Trim(now);
        }
        var t = request.FromUtc < now - AvailabilityDelay ? request.FromUtc : now - AvailabilityDelay;
        var latest = new DateTime(t.Year, t.Month, t.Day, t.Hour / 6 * 6, 0, 0, DateTimeKind.Utc);
        bool networkFailed = false;
        for (int attempt = 0; attempt < 4 && !networkFailed; attempt++)
        {
            var cycle = latest.AddHours(-6 * attempt);
            var parts = new List<WeatherField>();
            bool cachedAll = true, failed = false;
            foreach (int step in Steps(cycle, request.FromUtc, request.ToUtc, MaximumTimes))
            {
                if (Cache.Find(cycle, step, request.Region) is { } path && FieldDownloader.TryLoad(path, request.Region, WeatherFieldSource.Ecmwf, messages) is { } c)
                {
                    parts.Add(c);
                    continue;
                }
                cachedAll = false;
                var (field, status) = await StepAsync(cycle, step, request.Region, messages, cancellationToken).ConfigureAwait(false);
                if (field is null)
                {
                    failed = true;
                    networkFailed = status == FetchStatus.NetworkError;
                    break;
                }
                parts.Add(field);
            }
            if (failed)
                continue;
            LastMessage = messages.Count > 0 ? string.Join("; ", messages) : null;
            return new WeatherFieldResult(WeatherFieldBuilder.Merge(parts), cachedAll ? WeatherFieldOrigin.Cache : WeatherFieldOrigin.Live, false, LastMessage);
        }
        foreach (var (cycle, files) in Cache.Covering(request.Region))
        {
            if (cycle > request.ToUtc)
                continue;
            var parts = new List<WeatherField>();
            foreach (var (_, path) in files)
            {
                if (FieldDownloader.TryLoad(path, request.Region, WeatherFieldSource.Ecmwf, messages) is { } f)
                    parts.Add(f);
            }
            if (parts.Count == 0)
                continue;
            messages.Add($"offline: cached ECMWF cycle {WeatherFieldCache.CycleName(cycle)}");
            LastMessage = string.Join("; ", messages);
            return new WeatherFieldResult(WeatherFieldBuilder.Merge(parts), WeatherFieldOrigin.Cache, true, LastMessage);
        }
        messages.Add("no ECMWF field available (network and cache)");
        LastMessage = string.Join("; ", messages);
        return new WeatherFieldResult(null, WeatherFieldOrigin.None, networkFailed, LastMessage);
    }

    /// <summary>Steps (h) of <paramref name="cycle"/> bracketing [from, to], every 3 h; at least two, at most <paramref name="maximum"/>.</summary>
    public static List<int> Steps(DateTime cycle, DateTime from, DateTime to, int maximum)
    {
        int last = cycle.Hour is 0 or 12 ? 144 : 90;
        double a = Math.Max(0, (from - cycle).TotalHours), b = Math.Max(a, (to - cycle).TotalHours);
        int s = Math.Min((int)Math.Floor(a / 3) * 3, last - 3);
        var steps = new List<int> { s };
        while ((s < b || steps.Count < 2) && steps.Count < Math.Max(2, maximum) && s < last)
        {
            s += 3;
            steps.Add(s);
        }
        return steps;
    }

    private async Task<(WeatherField?, FetchStatus)> StepAsync(DateTime cycle, int step, WeatherFieldRegion region, List<string> messages,
        CancellationToken ct)
    {
        string date = cycle.ToString("yyyyMMdd", CultureInfo.InvariantCulture), hh = cycle.ToString("HH", CultureInfo.InvariantCulture);
        string Base(int s) => $"{Root}/{date}/{hh}z/ifs/0p25/oper/{date}{hh}0000-{s}h-oper-fc";
        var wanted = new HashSet<string>(StringComparer.Ordinal);
        foreach (var p in LevelParams)
        {
            foreach (int l in Levels)
                wanted.Add($"{p}:{l}");
        }
        foreach (var p in SurfaceParams)
            wanted.Add($"{p}:sfc");
        var ranges = await RangesAsync(new Uri(Base(step) + ".index"), wanted, messages, ct).ConfigureAwait(false);
        if (ranges.Status != FetchStatus.Ok)
            return (null, ranges.Status);
        // The orography (surface geopotential) is in the analysis step only.
        var orography = await RangesAsync(new Uri(Base(0) + ".index"), new HashSet<string>(StringComparer.Ordinal) { "z:sfc" }, messages, ct).ConfigureAwait(false);
        var jobs = new List<(Uri, long, long)>();
        foreach (var (_, (o, l)) in ranges.Ranges)
            jobs.Add((new Uri(Base(step) + ".grib2"), o, l));
        foreach (var (_, (o, l)) in orography.Ranges)
            jobs.Add((new Uri(Base(0) + ".grib2"), o, l));
        var fields = new List<Grib2Field>();
        int done = 0;
        foreach (var (uri, offset, length) in jobs)
        {
            var (bytes, status) = await _download.GetAsync(uri, (offset, offset + length - 1), messages, ct).ConfigureAwait(false);
            if (bytes is null)
                return (null, status);
            fields.AddRange(Grib2Reader.ReadFields(bytes));
            Progress?.Report(++done / (double)jobs.Count);
        }
        try
        {
            var field = WeatherFieldBuilder.FromGrib(fields, WeatherFieldSource.Ecmwf, region: region);
            FieldDownloader.Store(Cache.PathOf(cycle, step, region, "wsf"), field, messages);
            return (field, FetchStatus.Ok);
        }
        catch (Exception ex) when (ex is InvalidDataException or NotSupportedException)
        {
            messages.Add($"ECMWF {WeatherFieldCache.CycleName(cycle)} +{step} h: {ex.Message}");
            return (null, FetchStatus.NotAvailable);
        }
    }

    private async Task<(SortedDictionary<string, (long Offset, long Length)> Ranges, FetchStatus Status)> RangesAsync(Uri index, HashSet<string> wanted,
        List<string> messages, CancellationToken ct)
    {
        var result = new SortedDictionary<string, (long, long)>(StringComparer.Ordinal);
        var (body, status) = await _download.GetAsync(index, null, messages, ct).ConfigureAwait(false);
        if (body is null)
            return (result, status);
        foreach (var line in Encoding.UTF8.GetString(body).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            try
            {
                using var doc = JsonDocument.Parse(line);
                var e = doc.RootElement;
                string param = e.GetProperty("param").GetString() ?? "";
                string level = e.TryGetProperty("levelist", out var l) ? l.GetString() ?? "" : e.GetProperty("levtype").GetString() ?? "";
                string key = param + ":" + level;
                if (wanted.Contains(key))
                    result.TryAdd(key, (e.GetProperty("_offset").GetInt64(), e.GetProperty("_length").GetInt64()));
            }
            catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
            {
                messages.Add("ECMWF index: " + ex.Message);
            }
        }
        return (result, FetchStatus.Ok);
    }

    /// <summary>Releases the HTTP client.</summary>
    public void Dispose() => _download.Dispose();
}
