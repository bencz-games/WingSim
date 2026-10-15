using System.Net;
using WingSim.Environment.Weather.Field;
using WingSim.Environment.Weather.Field.Grib2;

namespace WingSim.Simulation.Weather;

/// <summary>Outcome of one download.</summary>
internal enum FetchStatus
{
    Ok,
    NotAvailable,
    NetworkError,
}

/// <summary>
/// The HTTP and cache plumbing shared by the weather field sources: GET with an optional byte range (the
/// <c>.idx</c>/<c>.index</c> inventories of NOAA's and ECMWF's files), a descriptive User-Agent, network problems turned
/// into a status instead of exceptions, and loading/storing cached files.
/// </summary>
internal sealed class FieldDownloader : IDisposable
{
    private readonly HttpClient _http;
    private readonly bool _ownsClient;

    public FieldDownloader(HttpClient? client)
    {
        _ownsClient = client is null;
        _http = client ?? new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        if (!_http.DefaultRequestHeaders.UserAgent.TryParseAdd(AviationWeatherSource.UserAgent))
            _http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", AviationWeatherSource.UserAgent);
    }

    public async Task<(byte[]? Body, FetchStatus Status)> GetAsync(Uri uri, (long Start, long? End)? range, List<string> messages, CancellationToken ct)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            if (range is { } r)
                request.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(r.Start, r.End);
            using var response = await _http.SendAsync(request, ct).ConfigureAwait(false);
            if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Forbidden)
            {
                messages.Add($"{uri.Host}: {(int)response.StatusCode} {uri.AbsolutePath}");
                return (null, FetchStatus.NotAvailable);
            }
            response.EnsureSuccessStatusCode();
            return (await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false), FetchStatus.Ok);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
        {
            if (ct.IsCancellationRequested)
                throw;
            messages.Add($"{uri.Host}: {ex.Message}");
            return (null, FetchStatus.NetworkError);
        }
    }

    /// <summary>A cached GRIB2 subset or <c>.wsf</c> crop, or null (unreadable files are reported, not thrown).</summary>
    public static WeatherField? TryLoad(string path, WeatherFieldRegion region, WeatherFieldSource source, List<string> messages)
    {
        try
        {
            if (path.EndsWith(".wsf", StringComparison.OrdinalIgnoreCase))
            {
                using var file = File.OpenRead(path);
                return WeatherFieldFile.Read(file);
            }
            return WeatherFieldBuilder.FromGrib(Grib2Reader.ReadFields(File.ReadAllBytes(path)), source, region: region);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or NotSupportedException or UnauthorizedAccessException or ArgumentException)
        {
            messages.Add($"cache {Path.GetFileName(path)}: {ex.Message}");
            return null;
        }
    }

    public static void Store(string path, byte[] body, List<string> messages)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, body);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            messages.Add("cache: " + ex.Message);
        }
    }

    public static void Store(string path, WeatherField field, List<string> messages)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var file = File.Create(path);
            WeatherFieldFile.Write(file, field);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            messages.Add("cache: " + ex.Message);
        }
    }

    public void Dispose()
    {
        if (_ownsClient)
            _http.Dispose();
    }
}
