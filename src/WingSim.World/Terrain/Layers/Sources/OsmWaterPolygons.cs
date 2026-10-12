using System.Buffers.Binary;
using System.IO.Compression;
using WingSim.World.Terrain.Sources;

namespace WingSim.World.Terrain.Layers.Sources;

/// <summary>
/// The OpenStreetMap ocean (osmdata.openstreetmap.de "water polygons, split, WGS84"; © OpenStreetMap
/// contributors, ODbL): the sea as polygons cut into small pieces, derived from the OSM coastline. Used for
/// the coastline of the surface layer, which is much sharper than any raster: rasterised per tile at twice
/// the surface layer's resolution, then turned into a signed distance.
/// <para>
/// The shapefile (~1.2 GB) is extracted once from the downloaded zip; a compact index of every record's
/// bounding box and file offset is built on first use, so a tile reads only the polygons that touch it.
/// </para>
/// </summary>
public sealed class OsmWaterPolygons
{
    public static readonly Uri Download = new("https://osmdata.openstreetmap.de/download/water-polygons-split-4326.zip");

    private readonly string _shpPath;
    private readonly (float West, float South, float East, float North, long Offset, int Length)[] _index;

    private OsmWaterPolygons(string shpPath, (float, float, float, float, long, int)[] index)
    {
        _shpPath = shpPath;
        _index = index;
    }

    public int PolygonCount => _index.Length;

    /// <summary>
    /// Opens the polygons under <c>&lt;data&gt;/sources/osm</c>, downloading and extracting them first if needed (and
    /// allowed); null when they are unavailable.
    /// </summary>
    public static OsmWaterPolygons? Open(string dataDirectory, bool offline, Action<string>? log = null)
    {
        string dir = Path.Combine(dataDirectory, "sources", "osm");
        string shp = Path.Combine(dir, "water_polygons.shp"), shx = Path.Combine(dir, "water_polygons.shx");
        string index = Path.Combine(dir, "water_polygons.wsi");
        if (!File.Exists(shp) || !File.Exists(shx))
        {
            if (offline)
                return null;
            Directory.CreateDirectory(dir);
            string zip = Path.Combine(dir, "water-polygons-split-4326.zip");
            if (!File.Exists(zip))
            {
                log?.Invoke($"Downloading {Download} (~900 MB, once) …");
                using var client = new HttpClient { Timeout = TimeSpan.FromMinutes(60) };
                client.DefaultRequestHeaders.UserAgent.ParseAdd("WingSim-worldgen/1.0");
                using var response = client.GetAsync(Download, HttpCompletionOption.ResponseHeadersRead).GetAwaiter().GetResult();
                response.EnsureSuccessStatusCode();
                string temp = zip + ".tmp";
                using (var output = File.Create(temp))
                    response.Content.ReadAsStream().CopyTo(output);
                File.Move(temp, zip, overwrite: true);
            }
            using (var archive = ZipFile.OpenRead(zip))
            {
                foreach (var entry in archive.Entries)
                {
                    if (entry.Name is "water_polygons.shp" or "water_polygons.shx")
                        entry.ExtractToFile(Path.Combine(dir, entry.Name), overwrite: true);
                }
            }
        }
        if (!File.Exists(index))
            BuildIndex(shp, shx, index, log);
        return new OsmWaterPolygons(shp, ReadIndex(index));
    }

    private static void BuildIndex(string shp, string shx, string indexPath, Action<string>? log)
    {
        log?.Invoke("Indexing the OSM water polygons …");
        var offsets = File.ReadAllBytes(shx);
        int count = (offsets.Length - 100) / 8;
        using var stream = new FileStream(shp, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.RandomAccess);
        using var output = new BinaryWriter(File.Create(indexPath + ".tmp"));
        output.Write(count);
        Span<byte> header = stackalloc byte[44];
        for (int r = 0; r < count; r++)
        {
            long offset = BinaryPrimitives.ReadInt32BigEndian(offsets.AsSpan(100 + r * 8)) * 2L;
            int length = BinaryPrimitives.ReadInt32BigEndian(offsets.AsSpan(104 + r * 8)) * 2;
            stream.Position = offset + 8;
            stream.ReadExactly(header);
            // Content: shape type (i32), bbox xmin ymin xmax ymax (f64), all little-endian.
            output.Write((float)BinaryPrimitives.ReadDoubleLittleEndian(header[4..]));
            output.Write((float)BinaryPrimitives.ReadDoubleLittleEndian(header[12..]));
            output.Write((float)BinaryPrimitives.ReadDoubleLittleEndian(header[20..]));
            output.Write((float)BinaryPrimitives.ReadDoubleLittleEndian(header[28..]));
            output.Write(offset + 8);
            output.Write(length);
        }
        output.Close();
        File.Move(indexPath + ".tmp", indexPath, overwrite: true);
    }

    private static (float, float, float, float, long, int)[] ReadIndex(string path)
    {
        using var input = new BinaryReader(File.OpenRead(path));
        int count = input.ReadInt32();
        var index = new (float, float, float, float, long, int)[count];
        for (int r = 0; r < count; r++)
            index[r] = (input.ReadSingle(), input.ReadSingle(), input.ReadSingle(), input.ReadSingle(), input.ReadInt64(), input.ReadInt32());
        return index;
    }

    /// <summary>
    /// Rasterises the sea over a lat/lon box onto a <paramref name="width"/> × <paramref name="height"/> grid (row 0 at
    /// <paramref name="north"/>; sample centres at half-cell offsets): true where the sample centre is inside a polygon
    /// (even-odd over every ring, so islands are holes). Returns false when no polygon touches the box.
    /// </summary>
    public bool Rasterise(double west, double south, double east, double north, int width, int height, bool[] sea)
    {
        ArgumentNullException.ThrowIfNull(sea);
        Array.Clear(sea);
        var crossings = new List<float>[height];
        for (int j = 0; j < height; j++)
            crossings[j] = [];
        double sx = width / (east - west), sy = height / (north - south);
        bool any = false;
        using var stream = new FileStream(_shpPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.RandomAccess);
        var buffer = Array.Empty<byte>();
        foreach (var (w, s, e, n, offset, length) in _index)
        {
            if (e < west || w > east || n < south || s > north)
                continue;
            any = true;
            if (buffer.Length < length)
                buffer = new byte[length];
            stream.Position = offset;
            stream.ReadExactly(buffer, 0, length);
            var content = buffer.AsSpan(0, length);
            int type = BinaryPrimitives.ReadInt32LittleEndian(content);
            if (type != 5)
                continue; // polygons only
            int parts = BinaryPrimitives.ReadInt32LittleEndian(content[36..]);
            int points = BinaryPrimitives.ReadInt32LittleEndian(content[40..]);
            var partStart = content.Slice(44, parts * 4);
            var xy = content.Slice(44 + parts * 4, points * 16);
            for (int p = 0; p < parts; p++)
            {
                int first = BinaryPrimitives.ReadInt32LittleEndian(partStart[(p * 4)..]);
                int last = p + 1 < parts ? BinaryPrimitives.ReadInt32LittleEndian(partStart[((p + 1) * 4)..]) : points;
                for (int k = first; k < last - 1; k++)
                {
                    double x0 = (BinaryPrimitives.ReadDoubleLittleEndian(xy[(k * 16)..]) - west) * sx;
                    double y0 = (north - BinaryPrimitives.ReadDoubleLittleEndian(xy[(k * 16 + 8)..])) * sy;
                    double x1 = (BinaryPrimitives.ReadDoubleLittleEndian(xy[((k + 1) * 16)..]) - west) * sx;
                    double y1 = (north - BinaryPrimitives.ReadDoubleLittleEndian(xy[((k + 1) * 16 + 8)..])) * sy;
                    AddEdge(x0, y0, x1, y1, crossings, height);
                }
            }
        }
        if (!any)
            return false;
        for (int j = 0; j < height; j++)
        {
            var row = crossings[j];
            if (row.Count == 0)
                continue;
            row.Sort();
            for (int c = 0; c + 1 < row.Count; c += 2)
            {
                int i0 = Math.Max(0, (int)Math.Ceiling(row[c] - 0.5)), i1 = Math.Min(width - 1, (int)Math.Floor(row[c + 1] - 0.5));
                for (int i = i0; i <= i1; i++)
                    sea[j * width + i] = true;
            }
        }
        return true;
    }

    /// <summary>Records where an edge crosses each row's sample-centre line (half-open in y, so vertices count once).</summary>
    private static void AddEdge(double x0, double y0, double x1, double y1, List<float>[] crossings, int height)
    {
        if (y0 == y1)
            return;
        if (y0 > y1)
        {
            (x0, x1) = (x1, x0);
            (y0, y1) = (y1, y0);
        }
        int j0 = Math.Max(0, (int)Math.Ceiling(y0 - 0.5)), j1 = Math.Min(height - 1, (int)Math.Ceiling(y1 - 0.5) - 1);
        double slope = (x1 - x0) / (y1 - y0);
        for (int j = j0; j <= j1; j++)
            crossings[j].Add((float)(x0 + (j + 0.5 - y0) * slope));
    }
}

/// <summary>
/// NASA Black Marble 2016 night lights (VIIRS day/night band, public domain): the grey-scale global composite at
/// 15″ (≈ 460 m), eight 90° × 90° GeoTIFFs read by HTTP range requests. The composite is a display product:
/// its 8-bit values are a logarithmic stretch of the annual radiance, inverted here with
/// <see cref="RadianceOfGrey"/> (see there for the calibration and its uncertainty).
/// </summary>
public sealed class BlackMarbleDataset
{
    public static readonly Uri BaseUri = new("https://eoimages.gsfc.nasa.gov/images/imagerecords/144000/144897/");

    /// <summary>Radiance at grey 0 and at saturation (255), nW cm⁻² sr⁻¹.</summary>
    public const double DarkRadiance = 0.5, SaturatedRadiance = 250;

    private readonly string _cacheRoot;
    private readonly bool _offline;
    private readonly RasterBlockCache _cache;
    private readonly Lazy<TiffFile?>[] _files = new Lazy<TiffFile?>[8];

    public BlackMarbleDataset(string dataDirectory, bool offline, RasterBlockCache cache)
    {
        _cacheRoot = Path.Combine(dataDirectory, "sources", "blackmarble");
        _offline = offline;
        _cache = cache;
        for (int k = 0; k < 8; k++)
        {
            int index = k;
            _files[k] = new Lazy<TiffFile?>(() => Open(index), LazyThreadSafetyMode.ExecutionAndPublication);
        }
    }

    /// <summary>
    /// Annual radiance (nW cm⁻² sr⁻¹) of a grey level. The 2016 composite maps radiance logarithmically onto 0–255;
    /// the end points are calibrated against the VNP46A4 annual product: unlit land reads ≈ 0.5 (residual airglow
    /// and noise; mapped to 0 here), and the grey saturates in city cores, which VNP46A4 puts at 150–400
    /// (250 taken). Mid-grey (128) is then ≈ 11 — a lit suburb. Accuracy: a factor of ~1.5 at mid levels.
    /// </summary>
    public static double RadianceOfGrey(int grey)
    {
        if (grey <= 2)
            return 0;
        return DarkRadiance * Math.Pow(SaturatedRadiance / DarkRadiance, grey / 255.0);
    }

    /// <summary>Radiance (nW cm⁻² sr⁻¹) at a point, bilinear between the 15″ pixels.</summary>
    public double Radiance(double latitudeDeg, double longitudeDeg, CancellationToken cancellation)
    {
        // Tiles A1..D2: columns A–D every 90° from −180°, rows 1 (north) and 2 (south).
        int column = Math.Clamp((int)Math.Floor((longitudeDeg + 180) / 90), 0, 3), row = latitudeDeg >= 0 ? 0 : 1;
        var file = _files[column * 2 + row].Value;
        if (file is null)
            return 0;
        var image = file.Images[0];
        double west = -180 + column * 90, northEdge = row == 0 ? 90 : 0;
        double x = (longitudeDeg - west) / 90 * image.Width - 0.5, y = (northEdge - latitudeDeg) / 90 * image.Height - 0.5;
        int x0 = Math.Clamp((int)Math.Floor(x), 0, image.Width - 2), y0 = Math.Clamp((int)Math.Floor(y), 0, image.Height - 2);
        double fx = Math.Clamp(x - x0, 0, 1), fy = Math.Clamp(y - y0, 0, 1);
        double v00 = RadianceOfGrey(Grey(image, x0, y0, cancellation)), v10 = RadianceOfGrey(Grey(image, x0 + 1, y0, cancellation));
        double v01 = RadianceOfGrey(Grey(image, x0, y0 + 1, cancellation)), v11 = RadianceOfGrey(Grey(image, x0 + 1, y0 + 1, cancellation));
        return (v00 * (1 - fx) + v10 * fx) * (1 - fy) + (v01 * (1 - fx) + v11 * fx) * fy;
    }

    private int Grey(TiffImage image, int col, int row, CancellationToken cancellation)
    {
        int bx = col / image.BlockWidth, by = row / image.BlockHeight;
        var block = _cache.Get(image, bx, by, cancellation);
        return (int)block[(row - by * image.BlockHeight) * image.BlockWidth + (col - bx * image.BlockWidth)];
    }

    private TiffFile? Open(int index)
    {
        string name = $"BlackMarble_2016_{(char)('A' + index / 2)}{1 + index % 2}_geo_gray.tif";
        IRangeReader inner = _offline ? new OfflineRangeReader(name) : new HttpRangeReader(new Uri(BaseUri, name));
        try
        {
            return TiffFile.Open(new CachingRangeReader(inner, _cacheRoot, name), CancellationToken.None);
        }
        catch (IOException)
        {
            return null;
        }
    }
}
