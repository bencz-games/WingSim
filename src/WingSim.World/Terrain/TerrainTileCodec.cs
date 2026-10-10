using System.Buffers;
using System.Buffers.Binary;
using System.IO.Compression;

namespace WingSim.World.Terrain;

/// <summary>
/// The <c>.wst</c> tile file ("WingSim terrain tile"), version 1. A 64-byte little-endian header followed
/// by a Brotli stream of 16-bit samples:
/// <code>
///  0 u32  magic "WSTT"             24 f64  height step (m per unit)
///  4 u16  version (1)              32 f64  height base (m, a multiple of the step)
///  6 u16  header size (64)         40 f32  water depth step (m per unit)
///  8 u8   level                    44 f32  min height (m)       48 f32 max height (m)
///  9 u8   flags (1 = water layer)  52 u32  payload size (bytes, compressed)
/// 10 u16  cells (256)              56 u32  sources (TerrainSources)
/// 12 u16  border (1)               60 u32  reserved (0)
/// 16 u32  x            20 u32  y
/// </code>
/// Payload: the height layer, then the water-depth layer if flagged; each is <see cref="TerrainGrid.SampleCount"/>
/// unsigned 16-bit values, row-major from the north-west border sample, delta-coded (left neighbour; the
/// first column from the row above, modulo 2¹⁶) and split into a low-byte and a high-byte plane, which
/// roughly halves the compressed size of smooth relief.
/// <para>
/// Heights are quantised on a lattice that is fixed per level (<see cref="HeightStep"/>), not per tile, so
/// a sample on a shared edge decodes to the same value in both tiles and neighbouring meshes meet exactly.
/// </para>
/// </summary>
public static class TerrainTileCodec
{
    public const uint Magic = 0x54545357; // "WSTT"
    public const ushort Version = 1;
    public const int HeaderSize = 64;

    /// <summary>Water depth quantisation step, m (16-bit range: 16 km).</summary>
    public const float WaterDepthStep = 0.25f;

    private const int FlagWater = 1;

    /// <summary>
    /// Height quantisation step of a level, m: 0.125 m from level 9 (tiles ≤ 39 km, 8.2 km of relief), 0.25 m
    /// above (16 km: an ocean trench and a mountain range in one tile).
    /// </summary>
    public static double HeightStep(int level) => level >= 9 ? 0.125 : 0.25;

    /// <summary>Encodes a tile into its file representation.</summary>
    public static byte[] Encode(TerrainTile tile)
    {
        ArgumentNullException.ThrowIfNull(tile);
        double step = HeightStep(tile.Id.Level);
        var heights = tile.Heights;
        double min = double.MaxValue, max = double.MinValue;
        for (int k = 0; k < TerrainGrid.SampleCount; k++)
        {
            min = Math.Min(min, heights[k]);
            max = Math.Max(max, heights[k]);
        }
        long baseUnits = (long)Math.Floor(min / step);
        if (Math.Round(max / step) - baseUnits > ushort.MaxValue)
            throw new InvalidDataException($"Tile {tile.Id}: relief {max - min:0} m exceeds the 16-bit range of {step} m steps.");

        bool water = tile.WaterDepth is not null;
        int layers = water ? 2 : 1;
        var raw = new ushort[TerrainGrid.SampleCount * layers];
        for (int k = 0; k < TerrainGrid.SampleCount; k++)
            raw[k] = (ushort)(Math.Round(heights[k] / step) - baseUnits);
        if (tile.WaterDepth is { } depth)
        {
            for (int k = 0; k < TerrainGrid.SampleCount; k++)
                raw[TerrainGrid.SampleCount + k] = (ushort)Math.Clamp(Math.Round(depth[k] / WaterDepthStep), 0, ushort.MaxValue);
        }
        var planes = new byte[raw.Length * 2];
        for (int layer = 0; layer < layers; layer++)
            Predict(raw.AsSpan(layer * TerrainGrid.SampleCount, TerrainGrid.SampleCount), planes.AsSpan(layer * TerrainGrid.SampleCount * 2, TerrainGrid.SampleCount * 2));

        var compressed = new byte[BrotliEncoder.GetMaxCompressedLength(planes.Length)];
        if (!BrotliEncoder.TryCompress(planes, compressed, out int written, quality: 9, window: 22))
            throw new InvalidOperationException("Brotli compression failed.");

        var file = new byte[HeaderSize + written];
        var h = file.AsSpan(0, HeaderSize);
        BinaryPrimitives.WriteUInt32LittleEndian(h[0..], Magic);
        BinaryPrimitives.WriteUInt16LittleEndian(h[4..], Version);
        BinaryPrimitives.WriteUInt16LittleEndian(h[6..], HeaderSize);
        h[8] = (byte)tile.Id.Level;
        h[9] = (byte)(water ? FlagWater : 0);
        BinaryPrimitives.WriteUInt16LittleEndian(h[10..], TerrainGrid.Cells);
        BinaryPrimitives.WriteUInt16LittleEndian(h[12..], TerrainGrid.Border);
        BinaryPrimitives.WriteUInt32LittleEndian(h[16..], (uint)tile.Id.X);
        BinaryPrimitives.WriteUInt32LittleEndian(h[20..], (uint)tile.Id.Y);
        BinaryPrimitives.WriteDoubleLittleEndian(h[24..], step);
        BinaryPrimitives.WriteDoubleLittleEndian(h[32..], baseUnits * step);
        BinaryPrimitives.WriteSingleLittleEndian(h[40..], WaterDepthStep);
        BinaryPrimitives.WriteSingleLittleEndian(h[44..], (float)min);
        BinaryPrimitives.WriteSingleLittleEndian(h[48..], (float)max);
        BinaryPrimitives.WriteUInt32LittleEndian(h[52..], (uint)written);
        BinaryPrimitives.WriteUInt32LittleEndian(h[56..], (uint)tile.Sources);
        compressed.AsSpan(0, written).CopyTo(file.AsSpan(HeaderSize));
        return file;
    }

    /// <summary>Header fields of a tile file.</summary>
    public readonly record struct Header(TileId Id, bool HasWater, double HeightStep, double HeightBase, float DepthStep, float MinHeight, float MaxHeight, int PayloadSize, TerrainSources Sources);

    /// <summary>Reads and validates the header (throws <see cref="InvalidDataException"/> on a foreign or newer file).</summary>
    public static Header ReadHeader(ReadOnlySpan<byte> file)
    {
        if (file.Length < HeaderSize || BinaryPrimitives.ReadUInt32LittleEndian(file) != Magic)
            throw new InvalidDataException("Not a WingSim terrain tile.");
        ushort version = BinaryPrimitives.ReadUInt16LittleEndian(file[4..]);
        if (version != Version)
            throw new InvalidDataException($"Unsupported terrain tile version {version} (expected {Version}).");
        int headerSize = BinaryPrimitives.ReadUInt16LittleEndian(file[6..]);
        if (BinaryPrimitives.ReadUInt16LittleEndian(file[10..]) != TerrainGrid.Cells || BinaryPrimitives.ReadUInt16LittleEndian(file[12..]) != TerrainGrid.Border)
            throw new InvalidDataException("Terrain tile grid does not match this build.");
        var id = new TileId(file[8], (int)BinaryPrimitives.ReadUInt32LittleEndian(file[16..]), (int)BinaryPrimitives.ReadUInt32LittleEndian(file[20..]));
        int payload = (int)BinaryPrimitives.ReadUInt32LittleEndian(file[52..]);
        if (headerSize < HeaderSize || headerSize + payload > file.Length || !id.IsValid)
            throw new InvalidDataException("Corrupt terrain tile header.");
        return new Header(id, (file[9] & FlagWater) != 0,
            BinaryPrimitives.ReadDoubleLittleEndian(file[24..]), BinaryPrimitives.ReadDoubleLittleEndian(file[32..]),
            BinaryPrimitives.ReadSingleLittleEndian(file[40..]), BinaryPrimitives.ReadSingleLittleEndian(file[44..]),
            BinaryPrimitives.ReadSingleLittleEndian(file[48..]), payload, (TerrainSources)BinaryPrimitives.ReadUInt32LittleEndian(file[56..]));
    }

    /// <summary>Decodes a tile file into pooled arrays (no managed allocation besides the tile object).</summary>
    public static TerrainTile Decode(ReadOnlySpan<byte> file)
    {
        var header = ReadHeader(file);
        int headerSize = BinaryPrimitives.ReadUInt16LittleEndian(file[6..]);
        int layers = header.HasWater ? 2 : 1;
        int rawBytes = TerrainGrid.SampleCount * 2 * layers;
        byte[] planes = ArrayPool<byte>.Shared.Rent(rawBytes);
        float[]? heights = null, depth = null;
        try
        {
            if (!BrotliDecoder.TryDecompress(file.Slice(headerSize, header.PayloadSize), planes.AsSpan(0, rawBytes), out int written) || written != rawBytes)
                throw new InvalidDataException($"Terrain tile {header.Id}: payload does not decompress to {rawBytes} bytes.");
            heights = TerrainTile.RentArray();
            Unpredict(planes.AsSpan(0, TerrainGrid.SampleCount * 2), heights, header.HeightBase, header.HeightStep);
            if (header.HasWater)
            {
                depth = TerrainTile.RentArray();
                Unpredict(planes.AsSpan(TerrainGrid.SampleCount * 2, TerrainGrid.SampleCount * 2), depth, 0, header.DepthStep);
            }
            return new TerrainTile(header.Id, heights, depth, header.Sources);
        }
        catch
        {
            TerrainTile.ReturnArray(heights);
            TerrainTile.ReturnArray(depth);
            throw;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(planes);
        }
    }

    private static void Predict(ReadOnlySpan<ushort> values, Span<byte> planes)
    {
        int n = values.Length;
        for (int j = 0; j < TerrainGrid.Stride; j++)
        {
            int row = j * TerrainGrid.Stride;
            for (int i = 0; i < TerrainGrid.Stride; i++)
            {
                int k = row + i;
                int previous = i > 0 ? values[k - 1] : j > 0 ? values[k - TerrainGrid.Stride] : 0;
                ushort delta = (ushort)(values[k] - previous);
                planes[k] = (byte)delta;
                planes[n + k] = (byte)(delta >> 8);
            }
        }
    }

    private static void Unpredict(ReadOnlySpan<byte> planes, float[] output, double baseValue, double step)
    {
        int n = TerrainGrid.SampleCount;
        ushort first = 0; // first value of the previous row
        for (int j = 0; j < TerrainGrid.Stride; j++)
        {
            int row = j * TerrainGrid.Stride;
            ushort current = 0;
            for (int i = 0; i < TerrainGrid.Stride; i++)
            {
                int k = row + i;
                ushort delta = (ushort)(planes[k] | (planes[n + k] << 8));
                current = i > 0 ? (ushort)(current + delta) : (ushort)(first + delta);
                if (i == 0)
                    first = current;
                output[k] = (float)(baseValue + current * step);
            }
        }
    }
}
