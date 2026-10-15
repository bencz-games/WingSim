using System.Globalization;
using WingSim.Environment.Weather.Field;

namespace WingSim.Simulation.Weather;

/// <summary>
/// The on-disk cache of downloaded weather fields (research 14 B1 §3.6): <c>&lt;root&gt;/&lt;yyyyMMddHH&gt;/f&lt;FFF&gt;_&lt;region&gt;.&lt;ext&gt;</c>
/// under <c>data/cache/weather/&lt;model&gt;</c>, one file per cycle, forecast hour and region (GRIB2 subsets as the server
/// sent them, or <c>.wsf</c> crops of global messages). Finds a file whose region covers a request, the most recent cycle
/// usable offline, and trims the cache by age (7 days) and size (500 MB).
/// </summary>
public sealed class WeatherFieldCache
{
    private readonly string _root;

    /// <param name="root">The model's cache directory (created when needed).</param>
    public WeatherFieldCache(string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        _root = root;
    }

    /// <summary>The model's cache directory.</summary>
    public string Root => _root;

    /// <summary>Files older than this (by cycle time) are deleted.</summary>
    public TimeSpan MaximumAge { get; set; } = TimeSpan.FromDays(7);

    /// <summary>The cache is trimmed (oldest cycles first) above this size, bytes.</summary>
    public long MaximumBytes { get; set; } = 500L * 1024 * 1024;

    /// <summary>The file name a (cycle, hour, region) is stored under.</summary>
    public string PathOf(DateTime cycle, int hour, WeatherFieldRegion region, string extension) =>
        Path.Combine(_root, CycleName(cycle), string.Create(CultureInfo.InvariantCulture,
            $"f{hour:000}_s{region.SouthDeg:0.00}_n{region.NorthDeg:0.00}_w{region.WestDeg:0.00}_e{region.EastDeg:0.00}.{extension}"));

    /// <summary>A cached file of that cycle and hour whose region covers <paramref name="region"/>, or null.</summary>
    public string? Find(DateTime cycle, int hour, WeatherFieldRegion region)
    {
        string dir = Path.Combine(_root, CycleName(cycle));
        if (!Directory.Exists(dir))
            return null;
        foreach (var file in Directory.EnumerateFiles(dir, $"f{hour:000}_*"))
        {
            if (TryParse(Path.GetFileNameWithoutExtension(file), out int h, out var r) && h == hour && r.Covers(region) && new FileInfo(file).Length > 0)
                return file;
        }
        return null;
    }

    /// <summary>
    /// Cycles in the cache (most recent first) with the forecast hours whose regions cover <paramref name="region"/>:
    /// what an offline start can use.
    /// </summary>
    public List<(DateTime Cycle, SortedDictionary<int, string> Hours)> Covering(WeatherFieldRegion region)
    {
        var result = new List<(DateTime, SortedDictionary<int, string>)>();
        if (!Directory.Exists(_root))
            return result;
        foreach (var dir in Directory.EnumerateDirectories(_root))
        {
            if (!TryCycle(Path.GetFileName(dir), out var cycle))
                continue;
            var hours = new SortedDictionary<int, string>();
            foreach (var file in Directory.EnumerateFiles(dir))
            {
                if (TryParse(Path.GetFileNameWithoutExtension(file), out int h, out var r) && r.Covers(region) && new FileInfo(file).Length > 0)
                    hours.TryAdd(h, file);
            }
            if (hours.Count > 0)
                result.Add((cycle, hours));
        }
        result.Sort(static (a, b) => b.Item1.CompareTo(a.Item1));
        return result;
    }

    /// <summary>Deletes cycles older than <see cref="MaximumAge"/> and, above <see cref="MaximumBytes"/>, the oldest ones.</summary>
    public void Trim(DateTime nowUtc)
    {
        if (!Directory.Exists(_root))
            return;
        var cycles = new List<(DateTime Cycle, string Dir, long Bytes)>();
        foreach (var dir in Directory.EnumerateDirectories(_root))
        {
            if (!TryCycle(Path.GetFileName(dir), out var cycle))
                continue;
            long bytes = 0;
            foreach (var f in Directory.EnumerateFiles(dir))
                bytes += new FileInfo(f).Length;
            cycles.Add((cycle, dir, bytes));
        }
        cycles.Sort(static (a, b) => a.Cycle.CompareTo(b.Cycle));
        long total = 0;
        foreach (var c in cycles)
            total += c.Bytes;
        foreach (var c in cycles)
        {
            if (nowUtc - c.Cycle <= MaximumAge && total <= MaximumBytes)
                continue;
            try
            {
                Directory.Delete(c.Dir, recursive: true);
                total -= c.Bytes;
            }
            catch (IOException)
            {
                // In use by another process: try next time.
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    /// <summary>Directory name of a cycle.</summary>
    public static string CycleName(DateTime cycle) => cycle.ToString("yyyyMMddHH", CultureInfo.InvariantCulture);

    private static bool TryCycle(string name, out DateTime cycle) =>
        DateTime.TryParseExact(name, "yyyyMMddHH", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out cycle);

    private static bool TryParse(string name, out int hour, out WeatherFieldRegion region)
    {
        hour = 0;
        region = default;
        var parts = name.Split('_');
        if (parts.Length != 5 || parts[0].Length != 4 || parts[0][0] != 'f' || !int.TryParse(parts[0].AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out hour))
            return false;
        if (!Coordinate(parts[1], 's', out double s) || !Coordinate(parts[2], 'n', out double n)
            || !Coordinate(parts[3], 'w', out double w) || !Coordinate(parts[4], 'e', out double e))
            return false;
        region = new WeatherFieldRegion(s, n, w, e);
        return true;

        static bool Coordinate(string part, char tag, out double value)
        {
            value = 0;
            return part.Length > 1 && part[0] == tag
                && double.TryParse(part.AsSpan(1), NumberStyles.Float, CultureInfo.InvariantCulture, out value);
        }
    }
}
