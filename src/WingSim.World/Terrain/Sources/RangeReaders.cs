using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;

namespace WingSim.World.Terrain.Sources;

/// <summary>Random access to the bytes of a file, local or remote (HTTP range requests on a Cloud-Optimized GeoTIFF).</summary>
public interface IRangeReader
{
    /// <summary>Human-readable location (path or URL), for messages.</summary>
    string Location { get; }

    /// <summary>Reads exactly <paramref name="count"/> bytes at <paramref name="offset"/> (fewer only at the end of the file).</summary>
    byte[] Read(long offset, int count, CancellationToken cancellation);
}

/// <summary>Thrown when a remote file does not exist (HTTP 403/404): for tiled datasets, "no tile here".</summary>
public sealed class RemoteFileMissingException(string location) : IOException($"Not found: {location}");

/// <summary>A local file.</summary>
public sealed class LocalFileRangeReader(string path) : IRangeReader
{
    public string Location => path;

    public byte[] Read(long offset, int count, CancellationToken cancellation)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.RandomAccess);
        stream.Position = offset;
        int n = (int)Math.Min(count, Math.Max(0, stream.Length - offset));
        var buffer = new byte[n];
        stream.ReadExactly(buffer, 0, n);
        return buffer;
    }
}

/// <summary>
/// A remote file read with HTTP range requests (public buckets: AWS Open Data, NOAA). Transient failures
/// (timeouts, 5xx, dropped connections) are retried with back-off; 403/404 raise
/// <see cref="RemoteFileMissingException"/>.
/// </summary>
public sealed class HttpRangeReader(Uri uri) : IRangeReader
{
    private static readonly HttpClient Client = CreateClient();

    public string Location => uri.ToString();

    public byte[] Read(long offset, int count, CancellationToken cancellation)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, uri);
                request.Headers.Range = new RangeHeaderValue(offset, offset + count - 1);
                using var response = Client.Send(request, HttpCompletionOption.ResponseHeadersRead, cancellation);
                if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Forbidden)
                    throw new RemoteFileMissingException(Location);
                if (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
                    return [];
                response.EnsureSuccessStatusCode();
                using var stream = response.Content.ReadAsStream(cancellation);
                using var memory = new MemoryStream(count);
                stream.CopyTo(memory);
                var bytes = memory.ToArray();
                // A server that ignores the range sends the whole file.
                if (response.StatusCode == HttpStatusCode.OK && bytes.Length > count)
                    return bytes.AsSpan((int)Math.Min(offset, bytes.Length), (int)Math.Min(count, Math.Max(0, bytes.Length - offset))).ToArray();
                return bytes;
            }
            catch (Exception e) when (attempt < 4 && e is HttpRequestException or IOException or TaskCanceledException
                                      && e is not RemoteFileMissingException && !cancellation.IsCancellationRequested)
            {
                Thread.Sleep(500 * (1 << attempt));
            }
        }
    }

    /// <summary>Downloads a whole (small) file.</summary>
    public static byte[] Download(Uri uri, CancellationToken cancellation)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                using var response = Client.Send(new HttpRequestMessage(HttpMethod.Get, uri), HttpCompletionOption.ResponseHeadersRead, cancellation);
                if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Forbidden)
                    throw new RemoteFileMissingException(uri.ToString());
                response.EnsureSuccessStatusCode();
                using var stream = response.Content.ReadAsStream(cancellation);
                using var memory = new MemoryStream();
                stream.CopyTo(memory);
                return memory.ToArray();
            }
            catch (Exception e) when (attempt < 4 && e is HttpRequestException or IOException or TaskCanceledException
                                      && e is not RemoteFileMissingException && !cancellation.IsCancellationRequested)
            {
                Thread.Sleep(500 * (1 << attempt));
            }
        }
    }

    private static HttpClient CreateClient()
    {
        var client = new HttpClient(new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.None,
            MaxConnectionsPerServer = 16, // S3 from South America: ~0.2 MB/s per connection
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        })
        {
            Timeout = TimeSpan.FromSeconds(90),
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("WingSim-worldgen/1.0 (+https://github.com/)");
        return client;
    }
}

/// <summary>
/// Disk cache in front of another reader: every range read is stored as its own file under
/// <c>directory/&lt;hash of the location&gt;/&lt;offset&gt;-&lt;count&gt;.bin</c>, so a COG block is downloaded once
/// and the cache can be deleted at any time. A missing remote file is remembered as <c>missing</c>.
/// </summary>
public sealed class CachingRangeReader : IRangeReader
{
    private readonly IRangeReader _inner;
    private readonly string _directory;

    public CachingRangeReader(IRangeReader inner, string cacheRoot, string name)
    {
        ArgumentNullException.ThrowIfNull(inner);
        _inner = inner;
        _directory = Path.Combine(cacheRoot, Sanitize(name));
    }

    public string Location => _inner.Location;

    /// <summary>True when the remote file is known not to exist.</summary>
    public bool KnownMissing => File.Exists(Path.Combine(_directory, "missing"));

    public byte[] Read(long offset, int count, CancellationToken cancellation)
    {
        string path = Path.Combine(_directory, $"{offset}-{count}.bin");
        if (File.Exists(path))
            return File.ReadAllBytes(path);
        if (KnownMissing)
            throw new RemoteFileMissingException(Location);
        byte[] bytes;
        try
        {
            bytes = _inner.Read(offset, count, cancellation);
        }
        catch (RemoteFileMissingException)
        {
            Directory.CreateDirectory(_directory);
            File.WriteAllText(Path.Combine(_directory, "missing"), Location);
            throw;
        }
        Directory.CreateDirectory(_directory);
        string temp = path + "." + Environment.CurrentManagedThreadId + ".tmp";
        File.WriteAllBytes(temp, bytes);
        File.Move(temp, path, overwrite: true);
        return bytes;
    }

    private static string Sanitize(string name)
    {
        var sb = new StringBuilder(name.Length);
        foreach (char c in name)
            sb.Append(char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.' ? c : '_');
        if (sb.Length > 96)
        {
            string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(name)))[..16];
            return sb.ToString(0, 72) + "_" + hash;
        }
        return sb.ToString();
    }
}
