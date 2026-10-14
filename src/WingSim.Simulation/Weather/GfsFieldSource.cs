using System.Globalization;
using System.Net;
using System.Text;
using WingSim.Environment.Weather.Field;
using WingSim.Environment.Weather.Field.Grib2;

namespace WingSim.Simulation.Weather;

/// <summary>Where GFS data is downloaded from.</summary>
public enum GfsMirror
{
    /// <summary>NOMADS for the last days (server-side subset), AWS Open Data for older cycles.</summary>
    Automatic,

    /// <summary>NOAA NOMADS grib filter only.</summary>
    Nomads,

    /// <summary>NOAA's AWS Open Data bucket only (byte ranges of the global files, cropped here).</summary>
    Aws,
}

/// <summary>
/// The NOAA/NCEP GFS 0.25° weather field (research 14 B1 §2; US Government work, public domain): from the NOMADS
/// <i>grib filter</i>, which cuts the region, variables and levels on the server (≈ 150 kB per forecast hour for a
/// 1 000 km box), or from the AWS Open Data bucket <c>noaa-gfs-bdp-pds</c> by byte ranges of the <c>.idx</c> inventory
/// (whole global messages, ≈ 0.7 MB each: the "historical weather" path, also the fallback when NOMADS fails).
/// </summary>
/// <remarks>
/// <para><b>What is requested</b> (<see cref="Levels"/>, 1000–100 hPa): HGT, TMP, SPFH, UGRD, VGRD and DZDT on 21
/// isobaric levels; PRES, HGT, HPBL and GUST at the surface, PRMSL, TMP and SPFH at 2 m, UGRD and VGRD at 10 m. Cycles at
/// 00/06/12/18 UTC appear about 3.5–5 h later; hourly steps to 120 h.</para>
/// <para><b>Cache</b> (<see cref="WeatherFieldCache"/> under <c>data/cache/weather/gfs</c>): the NOMADS subsets as received
/// (GRIB2), the AWS crops as <c>.wsf</c>. A request is served from the cache when a covering file exists; NOMADS is asked at
/// most once a second (its usage policy blocks heavier clients). Without network the most recent cached cycle covering
/// the region is used and flagged <see cref="WeatherFieldResult.Offline"/>. Never throws for network or data problems.</para>
/// </remarks>
public sealed class GfsFieldSource : IWeatherFieldSource, IDisposable
{
    /// <summary>The NOMADS grib filter of the 0.25° GFS.</summary>
    public const string NomadsFilter = "https://nomads.ncep.noaa.gov/cgi-bin/filter_gfs_0p25.pl";

    /// <summary>NOAA's GFS bucket on AWS Open Data.</summary>
    public const string AwsBucket = "https://noaa-gfs-bdp-pds.s3.amazonaws.com";

    /// <summary>Isobaric levels requested, hPa.</summary>
    public static readonly int[] Levels = [1000, 975, 950, 925, 900, 850, 800, 750, 700, 650, 600, 550, 500, 450, 400, 350, 300, 250, 200, 150, 100];

    private static readonly string[] LevelVariables = ["HGT", "TMP", "SPFH", "UGRD", "VGRD", "DZDT"];
    private static readonly (string Variable, string Level)[] SurfaceFields =
    [
        ("PRES", "surface"), ("HGT", "surface"), ("PRMSL", "mean sea level"), ("TMP", "2 m above ground"),
        ("SPFH", "2 m above ground"), ("UGRD", "10 m above ground"), ("VGRD", "10 m above ground"), ("HPBL", "surface"), ("GUST", "surface"),
    ];

    private readonly FieldDownloader _download;
    private readonly Func<DateTime> _clock;
    private readonly SemaphoreSlim _nomadsGate = new(1, 1);
    private DateTime _lastNomads = DateTime.MinValue;
    private bool _trimmed;

    /// <param name="cacheDirectory">The GFS cache (default <see cref="DefaultCacheDirectory"/>).</param>
    /// <param name="client">HTTP client (null: a private one, 60 s timeout).</param>
    /// <param name="clock">UTC now (tests).</param>
    public GfsFieldSource(string? cacheDirectory = null, HttpClient? client = null, Func<DateTime>? clock = null)
    {
        Cache = new WeatherFieldCache(cacheDirectory ?? DefaultCacheDirectory);
        _download = new FieldDownloader(client);
        _clock = clock ?? (() => DateTime.UtcNow);
    }

    /// <summary><c>data/cache/weather/gfs</c>.</summary>
    public static string DefaultCacheDirectory => Path.Combine(AviationWeatherSource.DefaultCacheDirectory, "gfs");

    /// <inheritdoc />
    public string Name => "NOAA/NCEP GFS 0.25°";

    /// <summary>The cache.</summary>
    public WeatherFieldCache Cache { get; }

    /// <summary>Mirror policy.</summary>
    public GfsMirror Mirror { get; set; } = GfsMirror.Automatic;

    /// <summary>How long after its analysis time a cycle is assumed complete on the servers.</summary>
    public TimeSpan AvailabilityDelay { get; set; } = TimeSpan.FromHours(4);

    /// <summary>NOMADS keeps about ten days; older cycles come from AWS.</summary>
    public TimeSpan NomadsRetention { get; set; } = TimeSpan.FromDays(9);

    /// <summary>At most this many valid times per field (B1 §3.1: 2–3).</summary>
    public int MaximumTimes { get; set; } = 3;

    /// <summary>Progress of a download, 0–1 (the heavy AWS path), or null.</summary>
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
        bool networkFailed = false;
        var latest = Floor6(Min(request.FromUtc, now - AvailabilityDelay));
        for (int attempt = 0; attempt < 4 && !networkFailed; attempt++)
        {
            var cycle = latest.AddHours(-6 * attempt);
            var hours = ForecastHours(cycle, request.FromUtc, request.ToUtc, MaximumTimes);
            var parts = new List<WeatherField>();
            bool allCached = true, missing = false;
            foreach (int hour in hours)
            {
                var (field, cached, status) = await HourAsync(cycle, hour, request.Region, now, messages, cancellationToken).ConfigureAwait(false);
                if (field is null)
                {
                    missing = true;
                    networkFailed = status == FetchStatus.NetworkError;
                    break;
                }
                allCached &= cached;
                parts.Add(field);
            }
            if (missing)
                continue;
            LastMessage = messages.Count > 0 ? string.Join("; ", messages) : null;
            return new WeatherFieldResult(WeatherFieldBuilder.Merge(parts), allCached ? WeatherFieldOrigin.Cache : WeatherFieldOrigin.Live, false, LastMessage);
        }

        // Offline (B1 §3.7): the most recent cached cycle covering the region; outside its times the field is held.
        foreach (var (cycle, files) in Cache.Covering(request.Region))
        {
            if (cycle > request.ToUtc)
                continue;
            var parts = new List<WeatherField>();
            var hours = ForecastHours(cycle, request.FromUtc, request.ToUtc, MaximumTimes);
            foreach (int h in hours)
            {
                if (files.TryGetValue(h, out var path) && FieldDownloader.TryLoad(path, request.Region, WeatherFieldSource.Gfs, messages) is { } f)
                    parts.Add(f);
            }
            if (parts.Count == 0)
            {
                // None of the wanted hours: the latest the cache has for this cycle (held frozen by the field).
                var last = files.Last();
                if (FieldDownloader.TryLoad(last.Value, request.Region, WeatherFieldSource.Gfs, messages) is { } f)
                    parts.Add(f);
            }
            if (parts.Count == 0)
                continue;
            messages.Add($"offline: cached GFS cycle {WeatherFieldCache.CycleName(cycle)}");
            LastMessage = string.Join("; ", messages);
            return new WeatherFieldResult(WeatherFieldBuilder.Merge(parts), WeatherFieldOrigin.Cache, true, LastMessage);
        }
        messages.Add("no GFS field available (network and cache)");
        LastMessage = string.Join("; ", messages);
        return new WeatherFieldResult(null, WeatherFieldOrigin.None, networkFailed, LastMessage);
    }

    /// <summary>
    /// Forecast hours of <paramref name="cycle"/> that bracket [<paramref name="from"/>, <paramref name="to"/>]: hourly to
    /// 120 h, three-hourly after; at least two, at most <paramref name="maximum"/>.
    /// </summary>
    public static List<int> ForecastHours(DateTime cycle, DateTime from, DateTime to, int maximum)
    {
        double a = Math.Max(0, (from - cycle).TotalHours), b = Math.Max(a, (to - cycle).TotalHours);
        int step(double h) => h < 120 ? 1 : 3;
        int lo = (int)Math.Floor(a);
        if (lo >= 120)
            lo = (int)(Math.Floor(a / 3) * 3);
        var hours = new List<int> { lo };
        int h = lo;
        while ((h < b || hours.Count < 2) && hours.Count < Math.Max(2, maximum) && h < 384)
        {
            h += step(h);
            hours.Add(h);
        }
        return hours;
    }

    /// <summary>The NOMADS grib-filter URL of one forecast hour of a region.</summary>
    public static Uri NomadsUri(DateTime cycle, int hour, WeatherFieldRegion region)
    {
        var sb = new StringBuilder(NomadsFilter);
        string date = cycle.ToString("yyyyMMdd", CultureInfo.InvariantCulture), hh = cycle.ToString("HH", CultureInfo.InvariantCulture);
        sb.Append(CultureInfo.InvariantCulture, $"?dir=%2Fgfs.{date}%2F{hh}%2Fatmos&file=gfs.t{hh}z.pgrb2.0p25.f{hour:000}");
        var variables = new SortedSet<string>(LevelVariables, StringComparer.Ordinal);
        foreach (var (v, _) in SurfaceFields)
            variables.Add(v);
        foreach (var v in variables)
            sb.Append("&var_").Append(v).Append("=on");
        foreach (int p in Levels)
            sb.Append(CultureInfo.InvariantCulture, $"&lev_{p}_mb=on");
        foreach (var level in new SortedSet<string>(SurfaceFields.Select(s => s.Level), StringComparer.Ordinal))
            sb.Append("&lev_").Append(level.Replace(' ', '_')).Append("=on");
        double west = region.WestDeg, east = west + region.WidthDeg;
        sb.Append(CultureInfo.InvariantCulture,
            $"&subregion=&leftlon={west:0.00}&rightlon={east:0.00}&toplat={region.NorthDeg:0.00}&bottomlat={region.SouthDeg:0.00}");
        return new Uri(sb.ToString());
    }

    private async Task<(WeatherField? Field, bool Cached, FetchStatus Status)> HourAsync(DateTime cycle, int hour, WeatherFieldRegion region,
        DateTime now, List<string> messages, CancellationToken ct)
    {
        if (Cache.Find(cycle, hour, region) is { } cached && FieldDownloader.TryLoad(cached, region, WeatherFieldSource.Gfs, messages) is { } field)
            return (field, true, FetchStatus.Ok);
        bool recent = now - cycle < NomadsRetention;
        FetchStatus status = FetchStatus.NotAvailable;
        if (Mirror == GfsMirror.Nomads || (Mirror == GfsMirror.Automatic && recent))
        {
            (field, status) = await FromNomadsAsync(cycle, hour, region, messages, ct).ConfigureAwait(false);
            if (field is not null)
                return (field, false, FetchStatus.Ok);
            if (Mirror == GfsMirror.Nomads || status == FetchStatus.NotAvailable)
                return (null, false, status);
        }
        (field, var aws) = await FromAwsAsync(cycle, hour, region, messages, ct).ConfigureAwait(false);
        return (field, false, field is not null ? FetchStatus.Ok : status == FetchStatus.NetworkError ? status : aws);
    }

    private async Task<(WeatherField?, FetchStatus)> FromNomadsAsync(DateTime cycle, int hour, WeatherFieldRegion region, List<string> messages,
        CancellationToken ct)
    {
        var uri = NomadsUri(cycle, hour, region);
        byte[]? body;
        FetchStatus status;
        await _nomadsGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            // NOMADS usage policy: no hammering. One request a second at most from this process.
            var wait = _lastNomads + TimeSpan.FromSeconds(1) - DateTime.UtcNow;
            if (wait > TimeSpan.Zero)
                await Task.Delay(wait, ct).ConfigureAwait(false);
            _lastNomads = DateTime.UtcNow;
            (body, status) = await _download.GetAsync(uri, null, messages, ct).ConfigureAwait(false);
        }
        finally
        {
            _nomadsGate.Release();
        }
        if (body is null)
            return (null, status);
        // NOMADS answers a missing file with an HTML page and 200: only GRIB2 counts.
        if (body.Length < 16 || !body.AsSpan(0, 4).SequenceEqual("GRIB"u8))
        {
            messages.Add($"NOMADS: no GFS {WeatherFieldCache.CycleName(cycle)} f{hour:000} yet");
            return (null, FetchStatus.NotAvailable);
        }
        try
        {
            var field = WeatherFieldBuilder.FromGrib(Grib2Reader.ReadFields(body), WeatherFieldSource.Gfs, region: region);
            FieldDownloader.Store(Cache.PathOf(cycle, hour, region, "grib2"), body, messages);
            return (field, FetchStatus.Ok);
        }
        catch (Exception ex) when (ex is InvalidDataException or NotSupportedException or ArgumentException)
        {
            messages.Add($"NOMADS GFS f{hour:000}: {ex.Message}");
            return (null, FetchStatus.NotAvailable);
        }
    }

    private async Task<(WeatherField?, FetchStatus)> FromAwsAsync(DateTime cycle, int hour, WeatherFieldRegion region, List<string> messages,
        CancellationToken ct)
    {
        string date = cycle.ToString("yyyyMMdd", CultureInfo.InvariantCulture), hh = cycle.ToString("HH", CultureInfo.InvariantCulture);
        var data = new Uri($"{AwsBucket}/gfs.{date}/{hh}/atmos/gfs.t{hh}z.pgrb2.0p25.f{hour:000}");
        var (idx, status) = await _download.GetAsync(new Uri(data.AbsoluteUri + ".idx"), null, messages, ct).ConfigureAwait(false);
        if (idx is null)
            return (null, status);
        var wanted = new HashSet<string>(StringComparer.Ordinal);
        foreach (var v in LevelVariables)
        {
            foreach (int p in Levels)
                wanted.Add($"{v}:{p} mb");
        }
        foreach (var (v, l) in SurfaceFields)
            wanted.Add($"{v}:{l}");
        var ranges = IdxRanges(Encoding.ASCII.GetString(idx), wanted);
        var fields = new List<Grib2Field>();
        int done = 0;
        foreach (var (_, (start, end)) in ranges)
        {
            var (bytes, s) = await _download.GetAsync(data, (start, end), messages, ct).ConfigureAwait(false);
            if (bytes is null)
                return (null, s);
            fields.AddRange(Grib2Reader.ReadFields(bytes));
            Progress?.Report(++done / (double)ranges.Count);
        }
        try
        {
            var field = WeatherFieldBuilder.FromGrib(fields, WeatherFieldSource.Gfs, region: region);
            FieldDownloader.Store(Cache.PathOf(cycle, hour, region, "wsf"), field, messages);
            return (field, FetchStatus.Ok);
        }
        catch (Exception ex) when (ex is InvalidDataException or NotSupportedException or IOException or UnauthorizedAccessException)
        {
            messages.Add($"AWS GFS f{hour:000}: {ex.Message}");
            return (null, FetchStatus.NotAvailable);
        }
    }

    /// <summary>Byte ranges (inclusive) of the messages named in <paramref name="wanted"/> ("VAR:level") in a NOAA <c>.idx</c>.</summary>
    public static SortedDictionary<string, (long Start, long? End)> IdxRanges(string idx, IReadOnlySet<string> wanted)
    {
        ArgumentNullException.ThrowIfNull(idx);
        ArgumentNullException.ThrowIfNull(wanted);
        var lines = idx.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var result = new SortedDictionary<string, (long, long?)>(StringComparer.Ordinal);
        for (int i = 0; i < lines.Length; i++)
        {
            var p = lines[i].Split(':');
            if (p.Length < 5)
                continue;
            string key = p[3] + ":" + p[4];
            if (!wanted.Contains(key) || result.ContainsKey(key))
                continue;
            long start = long.Parse(p[1], CultureInfo.InvariantCulture);
            long? end = null;
            if (i + 1 < lines.Length && lines[i + 1].Split(':') is { Length: > 1 } next)
                end = long.Parse(next[1], CultureInfo.InvariantCulture) - 1;
            result[key] = (start, end);
        }
        return result;
    }

    private static DateTime Floor6(DateTime t) => new(t.Year, t.Month, t.Day, t.Hour / 6 * 6, 0, 0, DateTimeKind.Utc);

    private static DateTime Min(DateTime a, DateTime b) => a < b ? a : b;

    /// <summary>Releases the HTTP client.</summary>
    public void Dispose()
    {
        _download.Dispose();
        _nomadsGate.Dispose();
    }
}
