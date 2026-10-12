using System.Buffers.Binary;
using System.IO.Compression;

namespace WingSim.World.Terrain.Layers;

/// <summary>Which data a surface tile was built from (bit mask, stored in the header).</summary>
[Flags]
public enum SurfaceSources
{
    None = 0,
    /// <summary>ESA WorldCover 2021 v200 land cover (10 m, CC-BY 4.0).</summary>
    WorldCover = 1,
    /// <summary>OpenStreetMap water polygons (osmdata.openstreetmap.de, ODbL): the coastline.</summary>
    OsmWater = 2,
    /// <summary>NASA Black Marble night lights (VIIRS, public domain).</summary>
    BlackMarble = 4,
    /// <summary>Water from the terrain tile's bathymetry (no coastline data).</summary>
    Bathymetry = 8,
}

/// <summary>
/// The surface layer of one quadtree tile (docs/WORLD_DATA.md §8): <see cref="Size"/>² texels (<see cref="SizeFor"/>:
/// 512, or 1024 at level 11 for the streets near the camera) of four 8-bit
/// channels covering exactly the tile's footprint (texel (i, j) is centred at tile uv ((i + ½)/Size, (j + ½)/Size),
/// north-west origin, like the terrain samples). The same bytes go to the GPU as an RGBA8 texture and to the
/// physics (water and surface type under the wheels).
/// <list type="table">
/// <item><term>R</term><description>Water: signed distance to the shoreline, <see cref="WaterScale"/> per texel around
/// 128 (≥ 128 = water). A distance, not a coverage, so bilinear filtering puts the shoreline between texels with
/// sub-texel accuracy, and foam can follow the shore.</description></item>
/// <item><term>G</term><description><see cref="LandClass"/> × <see cref="ClassScale"/>, plus <see cref="SeaFlag"/> where the
/// water is the ocean (open-sea waves, bathymetry) rather than land or inland water (read at texel centres:
/// <see cref="EncodeClass"/>).</description></item>
/// <item><term>B</term><description>Streets: signed distance to the nearest road surface, <see cref="RoadScale"/> per texel
/// around 128 (≤ 128 = on the road), the night lights' street pattern; 255 where no road data was used (levels
/// ≤ 9, or no OSM extract).</description></item>
/// <item><term>A</term><description>Night lights: upward radiance, <see cref="EncodeLight"/> (log scale of nW cm⁻² sr⁻¹). Where
/// B holds streets it is the radiance of the lit road surface (the texel's mean divided by its road coverage,
/// <see cref="RoadCoverage"/>; dilated a little beyond the roads so bilinear filtering does not dim them), elsewhere
/// the texel's mean. <see cref="MeanRadiance"/> gives the area mean either way.</description></item>
/// </list>
/// </summary>
public sealed class SurfaceTile
{
    /// <summary>Texels per side of the tiles up to level 10 (38 m at level 10).</summary>
    public const int DefaultSize = 512;

    /// <summary>
    /// Texels per side at <see cref="FineLevel"/>: 9.5 m, the imagery's resolution, so the street channel draws
    /// streets of 7–10 m as lines near the camera rather than blobs (format v3).
    /// </summary>
    public const int FineSize = 1024;

    /// <summary>The level whose tiles have <see cref="FineSize"/> texels.</summary>
    public const int FineLevel = 11;

    /// <summary>Texels per side of a level's tiles.</summary>
    public static int SizeFor(int level) => level >= FineLevel ? FineSize : DefaultSize;

    /// <summary>Water channel units per texel of signed distance (±8 texels around the shore are resolved).</summary>
    public const float WaterScale = 16f;

    /// <summary>Class channel units per class index.</summary>
    public const int ClassScale = 20;

    /// <summary>Added to the class channel on sea texels (half a class step: <c>G / ClassScale</c> is still the class).</summary>
    public const int SeaFlag = 10;

    /// <summary>Street channel units per texel of signed distance to a road surface (±8 texels resolved).</summary>
    public const float RoadScale = 16f;

    /// <summary>Street channel value where no road data was used.</summary>
    public const byte NoRoads = 255;

    /// <summary>Night-light encoding: value = <see cref="LightScale"/> · log2(1 + radiance in nW cm⁻² sr⁻¹) (255 ≈ 1 600).</summary>
    public const float LightScale = 24f;

    /// <param name="id">The tile.</param>
    /// <param name="rgba">Texels: <see cref="DefaultSize"/>² or <see cref="FineSize"/>² RGBA.</param>
    /// <param name="sources">What the tile was built from.</param>
    public SurfaceTile(TileId id, byte[] rgba, SurfaceSources sources)
    {
        ArgumentNullException.ThrowIfNull(rgba);
        Size = rgba.Length == FineSize * FineSize * 4 ? FineSize
             : rgba.Length == DefaultSize * DefaultSize * 4 ? DefaultSize
             : throw new ArgumentException($"A surface tile holds {DefaultSize}² or {FineSize}² RGBA texels.", nameof(rgba));
        Id = id;
        Rgba = rgba;
        Sources = sources;
        for (int k = 0; k < Size * Size; k++)
        {
            if (rgba[k * 4] >= 128)
                HasWater = true;
            if (rgba[k * 4 + 3] != 0)
                HasLights = true;
        }
    }

    public TileId Id { get; }

    /// <summary>Texels per side (<see cref="DefaultSize"/> or <see cref="FineSize"/>).</summary>
    public int Size { get; }

    /// <summary>Texels, row-major from the north-west corner, 4 bytes each (R water, G class and sea, B streets, A lights).</summary>
    public byte[] Rgba { get; }

    public SurfaceSources Sources { get; }

    /// <summary>True when any texel is water (the shader can skip the water path on dry tiles).</summary>
    public bool HasWater { get; }

    /// <summary>True when any texel emits light at night.</summary>
    public bool HasLights { get; }

    /// <summary>Encodes a radiance (nW cm⁻² sr⁻¹) into the light channel.</summary>
    public static byte EncodeLight(double radiance) =>
        (byte)Math.Clamp(Math.Round(LightScale * Math.Log2(1 + Math.Max(0, radiance))), 0, 255);

    /// <summary>Radiance (nW cm⁻² sr⁻¹) of a light channel value.</summary>
    public static double DecodeLight(byte value) => Math.Pow(2, value / LightScale) - 1;

    /// <summary>The class channel of a texel: its class and whether its water is the sea.</summary>
    public static byte EncodeClass(LandClass landClass, bool sea) => (byte)((int)landClass * ClassScale + (sea ? SeaFlag : 0));

    /// <summary>Encodes a signed distance to a road surface (texels, negative on the road) into the street channel.</summary>
    public static byte EncodeRoad(double signedTexels) => (byte)Math.Clamp(Math.Round(128 + RoadScale * signedTexels), 0, NoRoads - 1);

    /// <summary>Encodes a signed distance to the shore (texels, positive inside water) into the water channel.</summary>
    public static byte EncodeWater(double signedTexels) => (byte)Math.Clamp(Math.Round(128 + WaterScale * signedTexels), 0, 255);

    /// <summary>
    /// Fraction of a texel covered by road surface, from its street channel value: the signed distance at its
    /// centre through a one-texel ramp (a road through the centre of width w covers ≈ w / texel). 1 where no road
    /// data was used (the light channel is then the mean already).
    /// </summary>
    public static double RoadCoverage(byte street) =>
        street == NoRoads ? 1.0 : Math.Clamp(0.5 - (street - 128) / RoadScale, 0.0, 1.0);

    /// <summary>Area-mean radiance (nW cm⁻² sr⁻¹) of the texel at (i, j): the light channel times the road coverage.</summary>
    public double TexelMeanRadiance(int i, int j)
    {
        int k = (Math.Clamp(j, 0, Size - 1) * Size + Math.Clamp(i, 0, Size - 1)) * 4;
        return DecodeLight(Rgba[k + 3]) * RoadCoverage(Rgba[k + 2]);
    }

    /// <summary>
    /// Mean upward radiance (nW cm⁻² sr⁻¹) over the (2r + 1)² texels around a point: city light by area, as for
    /// lit windows or skyglow, whether the tile carries streets or not.
    /// </summary>
    public double MeanRadiance(double latitudeDeg, double longitudeDeg, int radiusTexels = 1)
    {
        var (x, y) = TexelCoordinates(latitudeDeg, longitudeDeg);
        int ci = (int)Math.Round(x), cj = (int)Math.Round(y);
        double sum = 0;
        for (int j = cj - radiusTexels; j <= cj + radiusTexels; j++)
            for (int i = ci - radiusTexels; i <= ci + radiusTexels; i++)
                sum += TexelMeanRadiance(i, j);
        return sum / ((2 * radiusTexels + 1) * (2 * radiusTexels + 1));
    }

    /// <summary>Signed distance from a point to the nearest road surface, texels (negative on the road; null without road data), bilinear.</summary>
    public double? RoadDistance(double latitudeDeg, double longitudeDeg)
    {
        var (x, y) = TexelCoordinates(latitudeDeg, longitudeDeg);
        x = Math.Clamp(x, 0, Size - 1);
        y = Math.Clamp(y, 0, Size - 1);
        int i = Math.Min((int)x, Size - 2), j = Math.Min((int)y, Size - 2);
        double fx = x - i, fy = y - j;
        int k00 = (j * Size + i) * 4 + 2, k10 = k00 + 4, k01 = k00 + Size * 4, k11 = k01 + 4;
        if (Rgba[k00] == NoRoads || Rgba[k10] == NoRoads || Rgba[k01] == NoRoads || Rgba[k11] == NoRoads)
            return null;
        double b = (Rgba[k00] * (1 - fx) + Rgba[k10] * fx) * (1 - fy) + (Rgba[k01] * (1 - fx) + Rgba[k11] * fx) * fy;
        return (b - 128) / RoadScale;
    }

    /// <summary>Texel coordinates (continuous, texel centres at integers) of a point in degrees.</summary>
    public (double X, double Y) TexelCoordinates(double latitudeDeg, double longitudeDeg) =>
        ((longitudeDeg - Id.West) / Id.Span * Size - 0.5, (Id.North - latitudeDeg) / Id.Span * Size - 0.5);

    /// <summary>
    /// Water at a point: the bilinear signed distance to the shore, in texels (positive = water), as the GPU
    /// sees it. Allocation-free.
    /// </summary>
    public double WaterDistance(double latitudeDeg, double longitudeDeg)
    {
        var (x, y) = TexelCoordinates(latitudeDeg, longitudeDeg);
        x = Math.Clamp(x, 0, Size - 1);
        y = Math.Clamp(y, 0, Size - 1);
        int i = Math.Min((int)x, Size - 2), j = Math.Min((int)y, Size - 2);
        double fx = x - i, fy = y - j;
        double r00 = Rgba[(j * Size + i) * 4], r10 = Rgba[(j * Size + i + 1) * 4];
        double r01 = Rgba[((j + 1) * Size + i) * 4], r11 = Rgba[((j + 1) * Size + i + 1) * 4];
        double r = (r00 * (1 - fx) + r10 * fx) * (1 - fy) + (r01 * (1 - fx) + r11 * fx) * fy;
        return (r - 128) / WaterScale;
    }

    /// <summary>Land class of the texel containing a point.</summary>
    public LandClass ClassAt(double latitudeDeg, double longitudeDeg)
    {
        var (x, y) = TexelCoordinates(latitudeDeg, longitudeDeg);
        int i = Math.Clamp((int)Math.Round(x), 0, Size - 1), j = Math.Clamp((int)Math.Round(y), 0, Size - 1);
        return (LandClass)Math.Min(LandClasses.Count - 1, Rgba[(j * Size + i) * 4 + 1] / ClassScale);
    }

    /// <summary>True when the texel containing a point is sea (as opposed to inland water or land).</summary>
    public bool IsSea(double latitudeDeg, double longitudeDeg)
    {
        var (x, y) = TexelCoordinates(latitudeDeg, longitudeDeg);
        int i = Math.Clamp((int)Math.Round(x), 0, Size - 1), j = Math.Clamp((int)Math.Round(y), 0, Size - 1);
        return Rgba[(j * Size + i) * 4 + 1] % ClassScale >= SeaFlag / 2;
    }
}

/// <summary>
/// The <c>.wsl</c> surface tile file ("WingSim surface layer"), version 3: a 32-byte little-endian header and
/// a Brotli stream of the four channels as separate planes (each plane delta-coded along rows: the class plane
/// is long runs, the distance planes are smooth), which compresses far better than interleaved RGBA. Version 1
/// (the sea in B, no streets) is converted on reading; version 2 is version 3 at 512 texels.
/// <code>
///  0 u32 magic "WSSL"   4 u16 version (3)   6 u16 header size (32)
///  8 u8  level          9 u8 reserved      10 u16 size (512, or 1024 at level 11)
/// 12 u32 x             16 u32 y            20 u32 sources (SurfaceSources)
/// 24 u32 payload size  28 u32 reserved
/// </code>
/// </summary>
public static class SurfaceTileCodec
{
    public const uint Magic = 0x4C535357; // "WSSL"
    public const ushort Version = 3;
    public const int HeaderSize = 32;

    public static byte[] Encode(SurfaceTile tile)
    {
        ArgumentNullException.ThrowIfNull(tile);
        int size = tile.Size, n = size * size;
        var planes = new byte[n * 4];
        var rgba = tile.Rgba;
        for (int c = 0; c < 4; c++)
        {
            for (int j = 0; j < size; j++)
            {
                byte previous = 0;
                for (int i = 0; i < size; i++)
                {
                    int k = j * size + i;
                    byte v = rgba[k * 4 + c];
                    planes[c * n + k] = (byte)(v - previous);
                    previous = v;
                }
            }
        }
        var compressed = new byte[BrotliEncoder.GetMaxCompressedLength(planes.Length)];
        if (!BrotliEncoder.TryCompress(planes, compressed, out int written, quality: 9, window: 22))
            throw new InvalidOperationException("Brotli compression failed.");
        var file = new byte[HeaderSize + written];
        var h = file.AsSpan(0, HeaderSize);
        BinaryPrimitives.WriteUInt32LittleEndian(h, Magic);
        BinaryPrimitives.WriteUInt16LittleEndian(h[4..], Version);
        BinaryPrimitives.WriteUInt16LittleEndian(h[6..], HeaderSize);
        h[8] = (byte)tile.Id.Level;
        BinaryPrimitives.WriteUInt16LittleEndian(h[10..], (ushort)size);
        BinaryPrimitives.WriteUInt32LittleEndian(h[12..], (uint)tile.Id.X);
        BinaryPrimitives.WriteUInt32LittleEndian(h[16..], (uint)tile.Id.Y);
        BinaryPrimitives.WriteUInt32LittleEndian(h[20..], (uint)tile.Sources);
        BinaryPrimitives.WriteUInt32LittleEndian(h[24..], (uint)written);
        compressed.AsSpan(0, written).CopyTo(file.AsSpan(HeaderSize));
        return file;
    }

    /// <summary>Decodes a file (throws <see cref="InvalidDataException"/> on a foreign, newer or corrupt file).</summary>
    public static SurfaceTile Decode(ReadOnlySpan<byte> file)
    {
        if (file.Length < HeaderSize || BinaryPrimitives.ReadUInt32LittleEndian(file) != Magic)
            throw new InvalidDataException("Not a WingSim surface tile.");
        int version = BinaryPrimitives.ReadUInt16LittleEndian(file[4..]);
        if (version is < 1 or > Version)
            throw new InvalidDataException("Unsupported surface tile version.");
        int headerSize = BinaryPrimitives.ReadUInt16LittleEndian(file[6..]);
        int size = BinaryPrimitives.ReadUInt16LittleEndian(file[10..]);
        if (size is not (SurfaceTile.DefaultSize or SurfaceTile.FineSize) || (version < 3 && size != SurfaceTile.DefaultSize))
            throw new InvalidDataException("Surface tile size does not match this build.");
        var id = new TileId(file[8], (int)BinaryPrimitives.ReadUInt32LittleEndian(file[12..]), (int)BinaryPrimitives.ReadUInt32LittleEndian(file[16..]));
        var sources = (SurfaceSources)BinaryPrimitives.ReadUInt32LittleEndian(file[20..]);
        int payload = (int)BinaryPrimitives.ReadUInt32LittleEndian(file[24..]);
        if (headerSize < HeaderSize || headerSize + payload > file.Length || !id.IsValid)
            throw new InvalidDataException("Corrupt surface tile header.");
        int n = size * size;
        var planes = new byte[n * 4];
        if (!BrotliDecoder.TryDecompress(file.Slice(headerSize, payload), planes, out int written) || written != planes.Length)
            throw new InvalidDataException($"Surface tile {id}: payload does not decompress to {planes.Length} bytes.");
        var rgba = new byte[n * 4];
        for (int c = 0; c < 4; c++)
        {
            for (int j = 0; j < size; j++)
            {
                byte value = 0;
                for (int i = 0; i < size; i++)
                {
                    int k = j * size + i;
                    value = (byte)(value + planes[c * n + k]);
                    rgba[k * 4 + c] = value;
                }
            }
        }
        if (version == 1)
        {
            // Version 1 kept the sea in B; it moved into G when B became the street distance.
            for (int k = 0; k < n; k++)
            {
                if (rgba[k * 4 + 2] >= 128)
                    rgba[k * 4 + 1] += SurfaceTile.SeaFlag;
                rgba[k * 4 + 2] = SurfaceTile.NoRoads;
            }
        }
        return new SurfaceTile(id, rgba, sources);
    }
}
