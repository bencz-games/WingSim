using System.Net;

namespace WingSim.World.Airports.Database;

/// <summary>
/// Where downloaded world data lives: the user data directory (<c>$WINGSIM_DATA</c>, else
/// <c>~/.local/share/WingSim</c> on Linux, <c>%LOCALAPPDATA%\WingSim</c> on Windows,
/// <c>~/Library/Application Support/WingSim</c> on macOS). Nothing here is committed to the repository:
/// the OurAirports CSV files and the compiled index (<c>airports/</c>), and the per-airport OSM extracts
/// (<c>osm/</c>) are fetched on demand and cached.
/// </summary>
public static class AirportDataStore
{
    public const string OurAirportsBaseUrl = "https://davidmegginson.github.io/ourairports-data/";

    /// <summary>The CSV files of OurAirports used by the database.</summary>
    public static readonly string[] OurAirportsFiles = ["airports.csv", "runways.csv", "navaids.csv", "airport-frequencies.csv"];

    /// <summary>Compiled database file name inside <see cref="AirportsDirectory"/>.</summary>
    public const string DatabaseFileName = "airports.wsad";

    /// <summary>User agent sent to the data servers (the Overpass API asks clients to identify themselves).</summary>
    public const string UserAgent = "WingSim/0.1 (open-source flight simulator)";

    /// <summary>Root of the user data directory.</summary>
    public static string DataDirectory
    {
        get
        {
            var env = System.Environment.GetEnvironmentVariable("WINGSIM_DATA");
            if (!string.IsNullOrWhiteSpace(env))
                return env;
            var root = System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData, System.Environment.SpecialFolderOption.Create);
            if (string.IsNullOrEmpty(root))
                root = Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.UserProfile), ".local", "share");
            return Path.Combine(root, "WingSim");
        }
    }

    public static string AirportsDirectory => Path.Combine(DataDirectory, "airports");

    public static string OsmDirectory => Path.Combine(DataDirectory, "osm");

    /// <summary>
    /// Opens the airport database, compiling it from the cached CSV files or downloading them first
    /// (~20 MB once). Returns null when neither a cached index nor the network is available.
    /// </summary>
    public static AirportDatabase? Open(Action<string>? log = null, bool allowDownload = true)
    {
        var dir = AirportsDirectory;
        var dbPath = Path.Combine(dir, DatabaseFileName);
        if (File.Exists(dbPath))
        {
            try
            {
                return AirportDatabase.Load(dbPath);
            }
            catch (InvalidDataException e)
            {
                log?.Invoke($"Airport database {dbPath} is unusable ({e.Message}); rebuilding.");
            }
        }
        Directory.CreateDirectory(dir);
        bool haveCsv = File.Exists(Path.Combine(dir, "airports.csv")) && File.Exists(Path.Combine(dir, "runways.csv"));
        if (!haveCsv)
        {
            if (!allowDownload)
                return null;
            try
            {
                Download(dir, log);
            }
            catch (Exception e) when (e is HttpRequestException or IOException or TaskCanceledException)
            {
                log?.Invoke($"Could not download OurAirports data: {e.Message}");
                return null;
            }
        }
        log?.Invoke("Compiling the airport database from OurAirports…");
        var db = AirportDatabaseBuilder.BuildFromDirectory(dir);
        var tmp = dbPath + ".tmp";
        using (var file = File.Create(tmp))
            db.Write(file);
        File.Move(tmp, dbPath, overwrite: true);
        log?.Invoke($"Airport database: {db.Count} airports, {db.RunwayCount} runways ({new FileInfo(dbPath).Length / 1024} KiB).");
        return db;
    }

    /// <summary>Downloads (or refreshes) the OurAirports CSV files into <paramref name="directory"/>.</summary>
    public static void Download(string directory, Action<string>? log = null)
    {
        Directory.CreateDirectory(directory);
        using var http = CreateHttpClient(TimeSpan.FromMinutes(5));
        foreach (var name in OurAirportsFiles)
        {
            log?.Invoke($"Downloading {OurAirportsBaseUrl}{name}");
            var bytes = http.GetByteArrayAsync(new Uri(OurAirportsBaseUrl + name)).GetAwaiter().GetResult();
            var path = Path.Combine(directory, name);
            File.WriteAllBytes(path + ".tmp", bytes);
            File.Move(path + ".tmp", path, overwrite: true);
        }
    }

    /// <summary>An HTTP client that identifies WingSim and accepts compressed responses.</summary>
    public static HttpClient CreateHttpClient(TimeSpan timeout)
    {
        var handler = new HttpClientHandler { AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli };
        var http = new HttpClient(handler, disposeHandler: true) { Timeout = timeout };
        http.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
        return http;
    }
}
