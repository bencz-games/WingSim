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
/// The surface layer of one quadtree tile (docs/WORLD_DATA.md §7): <see cref="Size"/>² texels of four 8-bit
/// channels covering exactly the tile's footprint (texel (i, j) is centred at tile uv ((i + ½)/Size, (j + ½)/Size),
/// north-west origin, like the terrain samples). The same bytes go to the GPU as an RGBA8 texture and to the
/// physics (water and surface type under the wheels).
/// <list type="table">
/// <item><term>R</term><description>Water: signed distance to the shoreline, <see cref="WaterScale"/> per texel around
/// 128 (≥ 128 = water). A distance, not a coverage, so bilinear filtering puts the shoreline between texels with
/// sub-texel accuracy, and foam can follow the shore.</description></item>
/// <item><term>G</term><description><see cref="LandClass"/> × <see cref="ClassScale"/> (read at texel centres).</description></item>
/// <item><term>B</term><description>Sea: 255 where the water is the ocean (open-sea waves, bathymetry), 0 on land and inland water.</description></item>
/// <item><term>A</term><description>Night lights: upward radiance of the ground, <see cref="EncodeLight"/> (log scale of nW cm⁻² sr⁻¹).</description></item>
/// </list>
/// </summary>
public sealed class SurfaceTile
{
    /// <summary>Texels per side (19 m at level 11, half the imagery's resolution).</summary>
    public const int Size = 512;

    /// <summary>Water channel units per texel of signed distance (±8 texels around the shore are resolved).</summary>
    public const float WaterScale = 16f;

    /// <summary>Class channel units per class index.</summary>
    public const int ClassScale = 20;

    /// <summary>Night-light encoding: value = <see cref="LightScale"/> · log2(1 + radiance in nW cm⁻² sr⁻¹) (255 ≈ 1 600).</summary>
    public const float LightScale = 24f;

    public SurfaceTile(TileId id, byte[] rgba, SurfaceSources sources)
    {
        ArgumentNullException.ThrowIfNull(rgba);
        if (rgba.Length < Size * Size * 4)
            throw new ArgumentException($"A surface tile holds {Size}² RGBA texels.", nameof(rgba));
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

    /// <summary>Texels, row-major from the north-west corner, 4 bytes each (R water, G class, B sea, A lights).</summary>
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

    /// <summary>Encodes a signed distance to the shore (texels, positive inside water) into the water channel.</summary>
    public static byte EncodeWater(double signedTexels) => (byte)Math.Clamp(Math.Round(128 + WaterScale * signedTexels), 0, 255);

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
        return (LandClass)Math.Min(LandClasses.Count - 1, (Rgba[(j * Size + i) * 4 + 1] + ClassScale / 2) / ClassScale);
    }

    /// <summary>True when the texel containing a point is sea (as opposed to inland water or land).</summary>
    public bool IsSea(double latitudeDeg, double longitudeDeg)
    {
        var (x, y) = TexelCoordinates(latitudeDeg, longitudeDeg);
        int i = Math.Clamp((int)Math.Round(x), 0, Size - 1), j = Math.Clamp((int)Math.Round(y), 0, Size - 1);
        return Rgba[(j * Size + i) * 4 + 2] >= 128;
    }
}

/// <summary>
/// The <c>.wsl</c> surface tile file ("WingSim surface layer"), version 1: a 32-byte little-endian header and
/// a Brotli stream of the four channels as separate planes (each plane delta-coded along rows: the class and
/// sea planes are long runs, the distance plane is smooth), which compresses far better than interleaved RGBA.
/// <code>
///  0 u32 magic "WSSL"   4 u16 version (1)   6 u16 header size (32)
///  8 u8  level          9 u8 reserved      10 u16 size (512)
/// 12 u32 x             16 u32 y            20 u32 sources (SurfaceSources)
/// 24 u32 payload size  28 u32 reserved
/// </code>
/// </summary>
public static class SurfaceTileCodec
{
    public const uint Magic = 0x4C535357; // "WSSL"
    public const ushort Version = 1;
    public const int HeaderSize = 32;

    public static byte[] Encode(SurfaceTile tile)
    {
        ArgumentNullException.ThrowIfNull(tile);
        const int n = SurfaceTile.Size * SurfaceTile.Size;
        var planes = new byte[n * 4];
        var rgba = tile.Rgba;
        for (int c = 0; c < 4; c++)
        {
            for (int j = 0; j < SurfaceTile.Size; j++)
            {
                byte previous = 0;
                for (int i = 0; i < SurfaceTile.Size; i++)
                {
                    int k = j * SurfaceTile.Size + i;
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
        BinaryPrimitives.WriteUInt16LittleEndian(h[10..], SurfaceTile.Size);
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
        if (BinaryPrimitives.ReadUInt16LittleEndian(file[4..]) != Version)
            throw new InvalidDataException("Unsupported surface tile version.");
        int headerSize = BinaryPrimitives.ReadUInt16LittleEndian(file[6..]);
        if (BinaryPrimitives.ReadUInt16LittleEndian(file[10..]) != SurfaceTile.Size)
            throw new InvalidDataException("Surface tile size does not match this build.");
        var id = new TileId(file[8], (int)BinaryPrimitives.ReadUInt32LittleEndian(file[12..]), (int)BinaryPrimitives.ReadUInt32LittleEndian(file[16..]));
        var sources = (SurfaceSources)BinaryPrimitives.ReadUInt32LittleEndian(file[20..]);
        int payload = (int)BinaryPrimitives.ReadUInt32LittleEndian(file[24..]);
        if (headerSize < HeaderSize || headerSize + payload > file.Length || !id.IsValid)
            throw new InvalidDataException("Corrupt surface tile header.");
        const int n = SurfaceTile.Size * SurfaceTile.Size;
        var planes = new byte[n * 4];
        if (!BrotliDecoder.TryDecompress(file.Slice(headerSize, payload), planes, out int written) || written != planes.Length)
            throw new InvalidDataException($"Surface tile {id}: payload does not decompress to {planes.Length} bytes.");
        var rgba = new byte[n * 4];
        for (int c = 0; c < 4; c++)
        {
            for (int j = 0; j < SurfaceTile.Size; j++)
            {
                byte value = 0;
                for (int i = 0; i < SurfaceTile.Size; i++)
                {
                    int k = j * SurfaceTile.Size + i;
                    value = (byte)(value + planes[c * n + k]);
                    rgba[k * 4 + c] = value;
                }
            }
        }
        return new SurfaceTile(id, rgba, sources);
    }
}
