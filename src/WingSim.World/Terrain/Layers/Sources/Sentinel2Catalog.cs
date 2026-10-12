using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using WingSim.World.Terrain.Sources;

namespace WingSim.World.Terrain.Layers.Sources;

/// <summary>A Sentinel-2 L2A granule acquisition: what the mosaic needs to rank it and read it.</summary>
/// <param name="Id">STAC item id (e.g. S2B_55HFA_20221220_0_L2A).</param>
/// <param name="Date">Acquisition time, UTC.</param>
/// <param name="CloudCover">Cloud cover of the granule, %.</param>
/// <param name="NoData">Share of the granule outside the swath, %.</param>
/// <param name="SunElevation">Sun elevation at acquisition, degrees.</param>
/// <param name="Grid">MGRS grid square (e.g. 55HFA): one granule footprint.</param>
/// <param name="UtmZone">UTM zone of the granule's raster.</param>
/// <param name="South">Southern-hemisphere UTM (false northing 10 000 km).</param>
/// <param name="Bounds">Longitude/latitude bounds of the data (west, south, east, north), degrees.</param>
/// <param name="Red">COG URL of B04 (665 nm).</param>
/// <param name="Green">COG URL of B03 (560 nm).</param>
/// <param name="Blue">COG URL of B02 (490 nm).</param>
/// <param name="Scl">COG URL of the scene classification (20 m).</param>
/// <param name="Scale">Reflectance per digital number (1e-4).</param>
/// <param name="Offset">Reflectance offset (−0.1 from processing baseline 04.00, January 2022; 0 before).</param>
public sealed record Sentinel2Item(
    string Id, DateTime Date, double CloudCover, double NoData, double SunElevation, string Grid, int UtmZone, bool South,
    (double West, double South, double East, double North) Bounds, Uri Red, Uri Green, Uri Blue, Uri Scl, double Scale, double Offset)
{
    /// <summary>
    /// Mosaic preference (lower is better): clouds first, then partial granules at the swath edge, then a low
    /// sun (long shadows, terrain-correction artefacts in mountains). Weights are per percent / degree.
    /// </summary>
    public double Score => CloudCover + 0.25 * NoData + 0.3 * Math.Max(0, 45 - SunElevation);

    /// <summary>Choice order within its granule (0 = first choice), set by <see cref="Sentinel2Catalog.Rank"/>.</summary>
    public int Rank { get; init; }
}

/// <summary>
/// Searches Sentinel-2 L2A acquisitions in the Earth Search STAC API (Element 84; the COGs are the AWS Open
/// Data bucket <c>sentinel-cogs</c>, Copernicus Sentinel data: free, attribution "Contains modified Copernicus
/// Sentinel data"). Responses are cached on disk, so a bake can be repeated offline.
/// </summary>
public static class Sentinel2Catalog
{
    public static readonly Uri SearchEndpoint = new("https://earth-search.aws.element84.com/v1/search");

    private static readonly HttpClient Client = CreateClient();

    /// <summary>
    /// All L2A items over a box (degrees) between two dates with at most <paramref name="maxCloud"/> % cloud.
    /// </summary>
    public static List<Sentinel2Item> Search((double West, double South, double East, double North) box, DateTime from, DateTime to,
        double maxCloud, string cacheDirectory, bool offline, CancellationToken cancellation)
    {
        var items = new List<Sentinel2Item>();
        string bbox = string.Create(CultureInfo.InvariantCulture, $"[{box.West:0.######},{box.South:0.######},{box.East:0.######},{box.North:0.######}]");
        string? body = "{\"collections\":[\"sentinel-2-l2a\"],\"bbox\":" + bbox
            + ",\"datetime\":\"" + from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + "T00:00:00Z/" + to.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            + "T23:59:59Z\",\"limit\":100,\"query\":{\"eo:cloud_cover\":{\"lt\":" + maxCloud.ToString(CultureInfo.InvariantCulture) + "}}}";
        Directory.CreateDirectory(cacheDirectory);
        for (int page = 0; page < 100 && body is not null; page++)
        {
            string cache = Path.Combine(cacheDirectory, "stac-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(body)))[..24] + ".json");
            string json;
            if (File.Exists(cache))
                json = File.ReadAllText(cache);
            else if (offline)
                break;
            else
            {
                json = Post(body, cancellation);
                File.WriteAllText(cache, json);
            }
            using var doc = JsonDocument.Parse(json);
            foreach (var feature in doc.RootElement.GetProperty("features").EnumerateArray())
            {
                if (Parse(feature) is { } item)
                    items.Add(item);
            }
            body = NextBody(doc.RootElement);
        }
        return items;
    }

    /// <summary>Granules nearly free of cloud count as covered by an acquisition date, %.</summary>
    public const double ClearCloudCover = 3;

    /// <summary>
    /// Picks and orders acquisitions for a mosaic: at most <paramref name="perGranule"/> per granule, best first.
    /// <para>
    /// Reprocessed duplicates (same granule and day) are dropped. The first choice of each granule comes from a
    /// greedy cover by date: the day whose overpass is clear over the most granules (ties: better mean score)
    /// is taken for all of them, then the next day for the granules left, and so on. Neighbouring granules
    /// from one overpass share the date, sun and atmosphere, so they meet without a seam; picking each
    /// granule's clearest scene independently mixes seasons into a patchwork. The remaining picks are the
    /// granule's next best by <see cref="Sentinel2Item.Score"/> (fallbacks under clouds).
    /// </para>
    /// </summary>
    public static List<Sentinel2Item> Rank(IEnumerable<Sentinel2Item> items, int perGranule)
    {
        var unique = items
            .GroupBy(i => (i.Grid, i.Date.Date))
            .Select(g => g.OrderByDescending(i => i.Id, StringComparer.Ordinal).First())
            .ToList();
        var byGranule = unique.GroupBy(i => i.Grid).ToDictionary(g => g.Key, g => g.OrderBy(i => i.Score).ToList());
        var first = new Dictionary<string, Sentinel2Item>();
        var clearByDay = unique.Where(i => i.CloudCover <= ClearCloudCover && i.NoData < 50)
            .GroupBy(i => i.Date.Date)
            .ToDictionary(g => g.Key, g => g.ToList());
        while (first.Count < byGranule.Count)
        {
            var best = clearByDay
                .Select(d => (Day: d.Key, Items: d.Value.Where(i => !first.ContainsKey(i.Grid)).ToList()))
                .Where(d => d.Items.Count > 0)
                .OrderByDescending(d => d.Items.Count)
                .ThenBy(d => d.Items.Average(i => i.Score))
                .FirstOrDefault();
            if (best.Items is null)
                break;
            foreach (var item in best.Items)
                first[item.Grid] = item;
        }
        var ranked = new List<Sentinel2Item>();
        foreach (var (grid, list) in byGranule)
        {
            var picks = new List<Sentinel2Item>();
            if (first.TryGetValue(grid, out var chosen))
                picks.Add(chosen);
            picks.AddRange(list.Where(i => !ReferenceEquals(i, chosen)).Take(perGranule - picks.Count));
            ranked.AddRange(picks.Select((item, rank) => item with { Rank = rank }));
        }
        // Global order: first choices of all granules, then the fallbacks.
        return ranked.OrderBy(i => i.Rank).ThenBy(i => i.Score).ToList();
    }

    private static string Post(string body, CancellationToken cancellation)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                using var content = new StringContent(body, Encoding.UTF8);
                content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
                using var response = Client.PostAsync(SearchEndpoint, content, cancellation).GetAwaiter().GetResult();
                response.EnsureSuccessStatusCode();
                return response.Content.ReadAsStringAsync(cancellation).GetAwaiter().GetResult();
            }
            catch (Exception e) when (attempt < 8 && e is HttpRequestException or TaskCanceledException && !cancellation.IsCancellationRequested)
            {
                Thread.Sleep(Math.Min(30_000, 1000 << attempt)); // the public API answers 502 under load
            }
        }
    }

    /// <summary>The POST body of the "next" link (STAC paging), or null on the last page.</summary>
    private static string? NextBody(JsonElement root)
    {
        if (!root.TryGetProperty("links", out var links))
            return null;
        foreach (var link in links.EnumerateArray())
        {
            if (link.TryGetProperty("rel", out var rel) && rel.GetString() == "next" && link.TryGetProperty("body", out var next))
                return next.GetRawText();
        }
        return null;
    }

    private static Sentinel2Item? Parse(JsonElement f)
    {
        var p = f.GetProperty("properties");
        var assets = f.GetProperty("assets");
        if (!assets.TryGetProperty("red", out var red) || !assets.TryGetProperty("green", out var green)
            || !assets.TryGetProperty("blue", out var blue) || !assets.TryGetProperty("scl", out var scl))
            return null;
        int epsg = p.TryGetProperty("proj:epsg", out var e) && e.ValueKind == JsonValueKind.Number ? e.GetInt32()
            : p.TryGetProperty("proj:code", out var code) ? int.Parse(code.GetString()!.Split(':')[^1], CultureInfo.InvariantCulture) : 0;
        if (epsg / 100 is not (326 or 327))
            return null;
        var b = f.GetProperty("bbox");
        double scale = 1e-4, offset = 0;
        if (red.TryGetProperty("raster:bands", out var bands) && bands.GetArrayLength() > 0)
        {
            var band = bands[0];
            if (band.TryGetProperty("scale", out var s))
                scale = s.GetDouble();
            if (band.TryGetProperty("offset", out var o))
                offset = o.GetDouble();
        }
        // Earth Search re-encodes baseline ≥ 04.00 granules with the −1000 BOA offset already removed from the
        // pixels ("earthsearch:boa_offset_applied": true) yet keeps advertising offset −0.1; applying it again
        // turns dark vegetation and water negative. Measured on 55HFA (Lake Burley Griffin): DN 3 / 103 / 63 in
        // red / green / blue over deep water, i.e. ρ = DN · 10⁻⁴ without offset.
        if (p.TryGetProperty("earthsearch:boa_offset_applied", out var applied) && applied.ValueKind == JsonValueKind.True)
            offset = 0;
        string grid = p.TryGetProperty("grid:code", out var g) ? g.GetString()!.Replace("MGRS-", "", StringComparison.Ordinal) : f.GetProperty("id").GetString()!.Split('_')[1];
        return new Sentinel2Item(
            f.GetProperty("id").GetString()!,
            p.GetProperty("datetime").GetDateTime().ToUniversalTime(),
            Number(p, "eo:cloud_cover", 100),
            Number(p, "s2:nodata_pixel_percentage", 0),
            Number(p, "view:sun_elevation", 45),
            grid, epsg % 100, epsg / 100 == 327,
            (b[0].GetDouble(), b[1].GetDouble(), b[2].GetDouble(), b[3].GetDouble()),
            new Uri(red.GetProperty("href").GetString()!), new Uri(green.GetProperty("href").GetString()!),
            new Uri(blue.GetProperty("href").GetString()!), new Uri(scl.GetProperty("href").GetString()!),
            scale, offset);
    }

    private static double Number(JsonElement p, string name, double fallback) =>
        p.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : fallback;

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(120) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("WingSim-worldgen/1.0");
        return client;
    }

    /// <summary>Opens a remote COG through the shared block cache directory (each range read is kept on disk).</summary>
    public static TiffFile OpenCog(Uri uri, string cacheRoot, bool offline, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(uri);
        string name = uri.AbsolutePath.TrimStart('/').Replace("sentinel-s2-l2a-cogs/", "", StringComparison.Ordinal);
        IRangeReader inner = offline ? new OfflineRangeReader(uri.ToString()) : new HttpRangeReader(uri);
        return TiffFile.Open(new CachingRangeReader(inner, cacheRoot, name), cancellation);
    }
}
