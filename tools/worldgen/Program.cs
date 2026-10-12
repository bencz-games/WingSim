using System.Diagnostics;
using System.Globalization;
using WingSim.World.Terrain;
using WingSim.World.Terrain.Sources;

namespace WingSim.WorldGen;

/// <summary>
/// <c>worldgen</c>: builds and inspects WingSim's terrain tiles (docs/WORLD_DATA.md §6).
/// <code>
/// worldgen bake    --region S,W,N,E [--levels 4-11] [--data DIR] [--threads N] [--offline] [--force]
/// worldgen sample  LAT LON [--level L]          height, geoid and source of one point
/// worldgen geoid   LAT LON                      EGM2008 undulation N (h = H + N)
/// worldgen tile    L/X/Y                        build (if needed) and describe one tile
/// worldgen preview --region S,W,N,E --level L --out FILE.png   shaded relief of built tiles
/// worldgen info    [--data DIR]                 tiles and downloads in the data directory
/// </code>
/// The runtime builds missing tiles the same way on demand; baking a region ahead of time just avoids the
/// downloads during flight.
/// </summary>
public static partial class Program
{
    public static int Main(string[] args)
    {
        if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
        {
            PrintUsage();
            return args.Length == 0 ? 1 : 0;
        }
        try
        {
            var options = Options.Parse(args.AsSpan(1));
            return args[0] switch
            {
                "bake" => Bake(options),
                "sample" => Sample(options),
                "geoid" => Geoid(options),
                "geoid-patch" => GeoidPatch(options),
                "tile" => Tile(options),
                "preview" => Preview(options),
                "info" => Info(options),
                "imagery" => Imagery(options),
                "imagery-probe" => ImageryProbe(options),
                "surface" => Surface(options),
                "basemap" => BaseMap(options),
                "basemap-calibrate" => BaseMapCalibrate(options),
                "summits" => Summits(options),
                "layers-preview" => LayersPreview(options),
                "city" => City(options),
                "city-info" => CityInfo(options),
                "city-check" => CityCheck(options),
                "osm-points" => OsmPoints(options),
                "osm-find" => OsmFind(options),
                _ => throw new ArgumentException($"Unknown command '{args[0]}'."),
            };
        }
        catch (ArgumentException e)
        {
            Console.Error.WriteLine(e.Message);
            PrintUsage();
            return 2;
        }
    }

    private static void PrintUsage()
    {
        Console.WriteLine("""
            worldgen — WingSim terrain tiles (Copernicus DEM GLO-30/90, ETOPO 2022, EGM2008 geoid)

              bake    --region S,W,N,E [--levels 4-11] [--threads N] [--force]
              sample  LAT LON [--level L]
              geoid   LAT LON
              tile    L/X/Y
              preview --region S,W,N,E --level L --out FILE.png
              info
              imagery --region S,W,N,E [--levels 6-11] [--dates 2019-01-01/2024-12-31] [--max-cloud 20] [--scenes 4]
              surface --region S,W,N,E [--levels 6-11] [--pbf EXTRACT.osm.pbf]   land cover, water, streets and night lights
              basemap [--region S,W,N,E] [--levels 4-6]    Blue Marble NG imagery where no tile exists (global by default)
              basemap-calibrate [--region S,W,N,E]          fit the Blue Marble colour to the baked Sentinel-2 level-7 tiles
              summits [--region S,W,N,E]                    surveyed summits (sources/summits/*.csv) and their DEM corrections
              layers-preview --region S,W,N,E --level L --out FILE.png [--layer imagery|class|water|lights|streets]
              city    --region S,W,N,E --pbf EXTRACT.osm.pbf [--pbf ...] [--no-infill] [--landmarks FILE]   3D buildings and bridges (OSM, ODbL)
              city-info --region S,W,N,E                    counts and sizes of the baked city tiles
              city-check --airports SBGR,SBRJ               no city building on an airport's pavement, aerodrome or service roads
              osm-points --region S,W,N,E --pbf EXTRACT.osm.pbf --out FILE.csv   peaks, statues, towers (CSV)
              osm-find --pbf EXTRACT.osm.pbf --name TEXT     nodes, ways and relations whose name contains TEXT, with tags

            Common: --data DIR (default: the platform data directory, or $WINGSIM_WORLD_DATA), --offline.
            """);
    }

    private static int Bake(Options o)
    {
        var region = o.Region ?? throw new ArgumentException("bake needs --region S,W,N,E.");
        var store = o.CreateStore();
        var ids = new List<TileId>();
        for (int level = o.MinLevel; level <= o.MaxLevel; level++)
            ids.AddRange(TilesIn(region, level));
        Console.WriteLine($"Baking {ids.Count} tiles, levels {o.MinLevel}–{o.MaxLevel}, into {store.DataDirectory}");
        var timer = Stopwatch.StartNew();
        int built = 0, skipped = 0, failed = 0;
        long bytes = 0;
        // Coarse levels first (cheap, and what the runtime needs first), each level in parallel.
        foreach (var level in ids.GroupBy(id => id.Level).OrderBy(g => g.Key))
        {
            var levelTimer = Stopwatch.StartNew();
            Parallel.ForEach(level, new ParallelOptions { MaxDegreeOfParallelism = o.Threads }, id =>
            {
                if (!o.Force && store.Exists(id))
                {
                    Interlocked.Increment(ref skipped);
                    return;
                }
                try
                {
                    var tile = store.Builder!.Build(id, CancellationToken.None);
                    if (tile is null)
                    {
                        Interlocked.Increment(ref failed);
                        return;
                    }
                    store.Save(tile);
                    tile.Release();
                    Interlocked.Add(ref bytes, new FileInfo(store.PathOf(id)).Length);
                    Interlocked.Increment(ref built);
                }
                catch (Exception e) when (e is IOException or InvalidDataException or HttpRequestException or NotSupportedException)
                {
                    Interlocked.Increment(ref failed);
                    Console.Error.WriteLine($"  {id}: {e.Message}");
                }
            });
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"  level {level.Key,2}: {level.Count(),5} tiles  {TileId.SpacingMetres(level.Key),7:0.0} m spacing  {levelTimer.Elapsed.TotalSeconds,6:0.0} s"));
        }
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"Built {built}, already present {skipped}, failed {failed}; {bytes / 1048576.0:0.0} MB written in {timer.Elapsed.TotalSeconds:0} s."));
        return failed == 0 ? 0 : 1;
    }

    private static IEnumerable<TileId> TilesIn((double S, double W, double N, double E) region, int level)
    {
        var nw = TileId.FromDegrees(level, region.N, region.W);
        var se = TileId.FromDegrees(level, region.S, region.E);
        for (int y = nw.Y; y <= se.Y; y++)
        {
            for (int x = nw.X; x <= se.X; x++)
                yield return new TileId(level, x, y);
        }
    }

    private static int Sample(Options o)
    {
        var (lat, lon) = o.Point ?? throw new ArgumentException("sample needs LAT LON.");
        var store = o.CreateStore();
        for (int level = o.MinLevel; level <= (o.Level ?? o.MaxLevel); level++)
        {
            var id = TileId.FromDegrees(level, lat, lon);
            var tile = store.Load(id, CancellationToken.None);
            if (tile is null)
            {
                Console.WriteLine($"  {id}: no data");
                continue;
            }
            double h = tile.SampleSurface(lat, lon, out _, out double depth);
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"  {id,-16} h = {h,9:0.00} m (WGS-84)  water {depth,7:0.0} m  [{tile.Sources}]"));
            tile.Release();
        }
        if (store.Builder is TerrainTileBuilder builder)
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  geoid N = {builder.Geoid.Undulation(lat, lon, CancellationToken.None):0.000} m"));
        return 0;
    }

    private static int Geoid(Options o)
    {
        var (lat, lon) = o.Point ?? throw new ArgumentException("geoid needs LAT LON.");
        var builder = new TerrainTileBuilder(o.DataDirectory, o.Offline);
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"EGM2008 N({lat}, {lon}) = {builder.Geoid.Undulation(lat, lon, CancellationToken.None):0.0000} m"));
        return 0;
    }

    /// <summary>
    /// Prints the four EGM2008 grid nodes (ETOPO 2022 60″ geoid) around a point, as a C# initialiser: the test
    /// fixture of the geoid conversion tests (tests/WingSim.Tests/GeoidTests.cs).
    /// </summary>
    private static int GeoidPatch(Options o)
    {
        var (lat, lon) = o.Point ?? throw new ArgumentException("geoid-patch needs LAT LON.");
        const string name = "ETOPO_2022_v1_60s_N90W180_geoid.tif";
        var reader = new CachingRangeReader(
            o.Offline ? new OfflineRangeReader(name) : new HttpRangeReader(new Uri("https://www.ngdc.noaa.gov/mgg/global/relief/ETOPO2022/data/60s/60s_geoid_gtif/" + name)),
            Path.Combine(o.DataDirectory, "sources", "etopo2022"), name);
        var raster = new GeoRaster(TiffFile.Open(reader, CancellationToken.None), 0, new RasterBlockCache(64L << 20));
        int col = (int)Math.Floor((lon - raster.FirstCentreLon) / raster.PixelWidth);
        int row = (int)Math.Floor((raster.FirstCentreLat - lat) / raster.PixelHeight);
        float P(int c, int r) => raster.GetPixel(c, r, CancellationToken.None);
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"new({row}, {col}, {P(col, row)}f, {P(col + 1, row)}f, {P(col, row + 1)}f, {P(col + 1, row + 1)}f), // ({lat}, {lon})"));
        return 0;
    }

    private static int Tile(Options o)
    {
        var id = o.TileId ?? throw new ArgumentException("tile needs L/X/Y.");
        var store = o.CreateStore();
        var timer = Stopwatch.StartNew();
        var tile = store.Load(id, CancellationToken.None);
        if (tile is null)
        {
            Console.WriteLine($"{id}: no data");
            return 1;
        }
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"{id}: N {id.North:0.#####} S {id.South:0.#####} W {id.West:0.#####} E {id.East:0.#####}, spacing {id.Spacing * 3600:0.###}″ ({TileId.SpacingMetres(id.Level):0.0} m)"));
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"  heights {tile.MinHeight:0.0} … {tile.MaxHeight:0.0} m, water layer {(tile.WaterDepth is null ? "no" : "yes")}, sources {tile.Sources}, {timer.ElapsedMilliseconds} ms"));
        if (store.Exists(id))
            Console.WriteLine($"  file {store.PathOf(id)} ({new FileInfo(store.PathOf(id)).Length / 1024.0:0.0} KB)");
        tile.Release();
        return 0;
    }

    private static int Preview(Options o)
    {
        var region = o.Region ?? throw new ArgumentException("preview needs --region S,W,N,E.");
        int level = o.Level ?? throw new ArgumentException("preview needs --level L.");
        string output = o.Output ?? throw new ArgumentException("preview needs --out FILE.png.");
        var store = o.CreateStore();
        double spacing = TileId.SpacingDegrees(level);
        int width = (int)Math.Ceiling((region.E - region.W) / spacing), height = (int)Math.Ceiling((region.N - region.S) / spacing);
        if ((long)width * height > 64_000_000)
            throw new ArgumentException("Preview too large: pick a coarser level or a smaller region.");
        var tiles = new Dictionary<TileId, TerrainTile?>();
        TerrainTile? TileAt(double lat, double lon)
        {
            var id = TileId.FromDegrees(level, lat, lon);
            if (!tiles.TryGetValue(id, out var t))
                tiles[id] = t = store.Load(id, CancellationToken.None);
            return t;
        }
        var h = new float[width * height];
        var d = new float[width * height];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                double lat = region.N - (y + 0.5) * spacing, lon = region.W + (x + 0.5) * spacing;
                var tile = TileAt(lat, lon);
                if (tile is null)
                    continue;
                h[y * width + x] = (float)tile.SampleSurface(lat, lon, out _, out double depth);
                d[y * width + x] = (float)depth;
            }
        }
        double metres = TileId.SpacingMetres(level);
        double cosLat = Math.Cos((region.N + region.S) * 0.5 * Math.PI / 180);
        var rgb = new byte[width * height * 3];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int k = y * width + x;
                double dzdx = (h[y * width + Math.Min(x + 1, width - 1)] - h[y * width + Math.Max(x - 1, 0)]) / (2 * metres * cosLat);
                double dzdy = (h[Math.Max(y - 1, 0) * width + x] - h[Math.Min(y + 1, height - 1) * width + x]) / (2 * metres);
                // Light from the north-west, 45° up.
                double nx = -dzdx, ny = -dzdy, nz = 1, len = Math.Sqrt(nx * nx + ny * ny + 1);
                double shade = Math.Clamp((nx * -0.5 + ny * 0.5 + nz * 0.707) / len, 0, 1);
                (double r, double g, double b) colour = d[k] > 0
                    ? (0.10, 0.25 + 0.25 * Math.Exp(-d[k] / 200), 0.45 + 0.3 * Math.Exp(-d[k] / 200))
                    : Hypsometric(h[k]);
                double s = d[k] > 0 ? 1 : 0.35 + 0.85 * shade;
                rgb[k * 3] = (byte)Math.Clamp(colour.r * s * 255, 0, 255);
                rgb[k * 3 + 1] = (byte)Math.Clamp(colour.g * s * 255, 0, 255);
                rgb[k * 3 + 2] = (byte)Math.Clamp(colour.b * s * 255, 0, 255);
            }
        }
        foreach (var t in tiles.Values)
            t?.Release();
        PngWriter.WriteRgb(output, width, height, rgb);
        Console.WriteLine($"Wrote {output} ({width}×{height}, level {level}).");
        return 0;
    }

    private static (double, double, double) Hypsometric(double h)
    {
        (double H, double R, double G, double B)[] stops =
        [
            (-100, 0.30, 0.45, 0.30), (0, 0.32, 0.52, 0.30), (300, 0.45, 0.60, 0.33), (800, 0.65, 0.65, 0.40),
            (1500, 0.62, 0.50, 0.35), (3000, 0.55, 0.45, 0.40), (5000, 0.95, 0.95, 0.95),
        ];
        if (h <= stops[0].H) return (stops[0].R, stops[0].G, stops[0].B);
        for (int i = 1; i < stops.Length; i++)
        {
            if (h <= stops[i].H)
            {
                double t = (h - stops[i - 1].H) / (stops[i].H - stops[i - 1].H);
                return (stops[i - 1].R + (stops[i].R - stops[i - 1].R) * t, stops[i - 1].G + (stops[i].G - stops[i - 1].G) * t, stops[i - 1].B + (stops[i].B - stops[i - 1].B) * t);
            }
        }
        return (stops[^1].R, stops[^1].G, stops[^1].B);
    }

    private static int Info(Options o)
    {
        string tiles = Path.Combine(o.DataDirectory, "tiles");
        Console.WriteLine($"Data directory: {o.DataDirectory}");
        if (Directory.Exists(tiles))
        {
            foreach (var dir in Directory.GetDirectories(tiles).OrderBy(d => int.Parse(Path.GetFileName(d), CultureInfo.InvariantCulture)))
            {
                var files = Directory.GetFiles(dir, "*.wst", SearchOption.AllDirectories);
                long size = files.Sum(f => new FileInfo(f).Length);
                Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                    $"  level {Path.GetFileName(dir),2}: {files.Length,6} tiles  {size / 1048576.0,8:0.0} MB  ({(files.Length > 0 ? size / files.Length / 1024.0 : 0):0.0} KB/tile)"));
            }
        }
        string sources = Path.Combine(o.DataDirectory, "sources");
        if (Directory.Exists(sources))
        {
            foreach (var dir in Directory.GetDirectories(sources))
            {
                var files = Directory.GetFiles(dir, "*", SearchOption.AllDirectories);
                Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                    $"  sources/{Path.GetFileName(dir)}: {files.Length} files, {files.Sum(f => new FileInfo(f).Length) / 1048576.0:0.0} MB"));
            }
        }
        return 0;
    }

    private sealed class Options
    {
        public string DataDirectory { get; private set; } = TerrainSettings.DefaultDataDirectory();
        public bool Offline { get; private set; }
        public bool Force { get; private set; }
        public int MinLevel { get; private set; } = 4;
        public int MaxLevel { get; private set; } = 11;
        public int? Level { get; private set; }
        public int Threads { get; private set; } = Math.Max(1, System.Environment.ProcessorCount / 2);
        public (double S, double W, double N, double E)? Region { get; private set; }
        public (double Lat, double Lon)? Point { get; private set; }
        public TileId? TileId { get; private set; }
        public string? Output { get; private set; }
        public DateTime From { get; private set; } = new(2019, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        public DateTime To { get; private set; } = new(2024, 12, 31, 0, 0, 0, DateTimeKind.Utc);
        public double MaxCloud { get; private set; } = 20;
        public int ScenesPerGranule { get; private set; } = 4;
        public string Layer { get; private set; } = "imagery";
        public bool LevelsGiven { get; private set; }
        public List<string> Pbf { get; } = [];
        public bool Infill { get; private set; } = true;
        public string? Name { get; private set; }
        public string? Landmarks { get; private set; }

        public TerrainTileStore CreateStore() =>
            new(DataDirectory, new TerrainTileBuilder(DataDirectory, Offline));

        public static Options Parse(ReadOnlySpan<string> args)
        {
            var o = new Options();
            var positional = new List<string>();
            for (int i = 0; i < args.Length; i++)
            {
                string Next(ReadOnlySpan<string> a) => i + 1 < a.Length ? a[++i] : throw new ArgumentException($"Missing value after {a[i]}.");
                switch (args[i])
                {
                    case "--data": o.DataDirectory = Next(args); break;
                    case "--offline": o.Offline = true; break;
                    case "--force": o.Force = true; break;
                    case "--threads": o.Threads = int.Parse(Next(args), CultureInfo.InvariantCulture); break;
                    case "--level": o.Level = int.Parse(Next(args), CultureInfo.InvariantCulture); break;
                    case "--out": o.Output = Next(args); break;
                    case "--max-cloud": o.MaxCloud = double.Parse(Next(args), CultureInfo.InvariantCulture); break;
                    case "--scenes": o.ScenesPerGranule = int.Parse(Next(args), CultureInfo.InvariantCulture); break;
                    case "--layer": o.Layer = Next(args); break;
                    case "--pbf": o.Pbf.Add(Next(args)); break;
                    case "--no-infill": o.Infill = false; break;
                    case "--name": o.Name = Next(args); break;
                    case "--airports": o.Name = Next(args); break;
                    case "--landmarks": o.Landmarks = Next(args); break;
                    case "--dates":
                    {
                        var parts = Next(args).Split('/');
                        o.From = DateTime.SpecifyKind(DateTime.Parse(parts[0], CultureInfo.InvariantCulture), DateTimeKind.Utc);
                        o.To = DateTime.SpecifyKind(DateTime.Parse(parts[^1], CultureInfo.InvariantCulture), DateTimeKind.Utc);
                        break;
                    }
                    case "--levels":
                    {
                        var parts = Next(args).Split('-');
                        o.MinLevel = int.Parse(parts[0], CultureInfo.InvariantCulture);
                        o.MaxLevel = int.Parse(parts[^1], CultureInfo.InvariantCulture);
                        o.LevelsGiven = true;
                        break;
                    }
                    case "--region":
                    {
                        var v = Next(args).Split(',').Select(s => double.Parse(s, CultureInfo.InvariantCulture)).ToArray();
                        if (v.Length != 4 || v[0] >= v[2] || v[1] >= v[3])
                            throw new ArgumentException("--region expects S,W,N,E in degrees (south < north, west < east).");
                        o.Region = (v[0], v[1], v[2], v[3]);
                        break;
                    }
                    default:
                        positional.Add(args[i]);
                        break;
                }
            }
            if (positional.Count == 2)
                o.Point = (double.Parse(positional[0], CultureInfo.InvariantCulture), double.Parse(positional[1], CultureInfo.InvariantCulture));
            else if (positional.Count == 1)
                o.TileId = WingSim.World.Terrain.TileId.Parse(positional[0]);
            return o;
        }
    }
}
