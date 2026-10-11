using System.Buffers.Binary;
using System.IO.Compression;
using WingSim.World.Terrain.Sources;

namespace WingSim.Tests;

/// <summary>
/// Writes small GeoTIFFs for the reader and geoid tests: one band, little-endian classic TIFF, either one
/// tile (float32, deflate, optional floating-point predictor) or strips (int16, LZW, horizontal predictor),
/// with ModelPixelScale, ModelTiepoint and the raster type GeoKey.
/// </summary>
internal static class TestGeoTiff
{
    public static void WriteFloatTiled(string path, int width, int height, float[] values, double west, double north, double scale,
        bool pixelIsPoint, bool predictor, int tileSize = 16)
    {
        int tilesX = (width + tileSize - 1) / tileSize, tilesY = (height + tileSize - 1) / tileSize;
        var blocks = new List<byte[]>();
        for (int ty = 0; ty < tilesY; ty++)
        {
            for (int tx = 0; tx < tilesX; tx++)
            {
                var raw = new byte[tileSize * tileSize * 4];
                for (int r = 0; r < tileSize; r++)
                {
                    for (int c = 0; c < tileSize; c++)
                    {
                        int x = tx * tileSize + c, y = ty * tileSize + r;
                        float v = x < width && y < height ? values[y * width + x] : 0f;
                        BinaryPrimitives.WriteSingleLittleEndian(raw.AsSpan((r * tileSize + c) * 4), v);
                    }
                }
                if (predictor)
                    FloatPredict(raw, tileSize, tileSize);
                blocks.Add(Deflate(raw));
            }
        }
        Write(path, width, height, 32, 3, 8, predictor ? 3 : 1, tiled: true, tileSize, blocks, west, north, scale, pixelIsPoint);
    }

    public static void WriteInt16Strips(string path, int width, int height, short[] values, double west, double north, double scale, bool pixelIsPoint)
    {
        var blocks = new List<byte[]>();
        for (int y = 0; y < height; y++)
        {
            var raw = new byte[width * 2];
            short previous = 0;
            for (int x = 0; x < width; x++)
            {
                short v = values[y * width + x];
                BinaryPrimitives.WriteInt16LittleEndian(raw.AsSpan(x * 2), (short)(v - previous)); // horizontal predictor
                previous = v;
            }
            blocks.Add(LzwEncode(raw));
        }
        Write(path, width, height, 16, 2, 5, 2, tiled: false, 1, blocks, west, north, scale, pixelIsPoint);
    }

    private static void FloatPredict(byte[] raw, int width, int rows)
    {
        int rowBytes = width * 4;
        var tmp = new byte[rowBytes];
        for (int r = 0; r < rows; r++)
        {
            var row = raw.AsSpan(r * rowBytes, rowBytes);
            for (int k = 0; k < width; k++)
            {
                for (int b = 0; b < 4; b++)
                    tmp[b * width + k] = row[k * 4 + 3 - b]; // planes, most significant byte first
            }
            for (int i = rowBytes - 1; i > 0; i--)
                tmp[i] -= tmp[i - 1];
            tmp.CopyTo(row);
        }
    }

    private static byte[] Deflate(byte[] raw)
    {
        using var memory = new MemoryStream();
        using (var z = new ZLibStream(memory, CompressionLevel.Optimal, leaveOpen: true))
            z.Write(raw);
        return memory.ToArray();
    }

    /// <summary>TIFF LZW encoder (MSB-first codes, early change), the inverse of <see cref="LzwDecoder"/>.</summary>
    public static byte[] LzwEncode(byte[] data)
    {
        var output = new List<byte>();
        int bitBuffer = 0, bitCount = 0, width = 9, next = 258;
        var table = new Dictionary<(int, byte), int>();
        void Emit(int code)
        {
            bitBuffer = (bitBuffer << width) | code;
            bitCount += width;
            while (bitCount >= 8)
            {
                output.Add((byte)(bitBuffer >> (bitCount - 8)));
                bitCount -= 8;
                bitBuffer &= (1 << bitCount) - 1;
            }
        }
        Emit(256);
        int prefix = -1;
        foreach (byte b in data)
        {
            if (prefix < 0)
            {
                prefix = b;
                continue;
            }
            if (table.TryGetValue((prefix, b), out int code))
            {
                prefix = code;
                continue;
            }
            Emit(prefix);
            table[(prefix, b)] = next++;
            if (next >= (1 << width) && width < 12) // one entry ahead of the decoder (TIFF "early change")
                width++;
            if (next >= 4094)
            {
                Emit(256);
                table.Clear();
                next = 258;
                width = 9;
            }
            prefix = b;
        }
        if (prefix >= 0)
            Emit(prefix);
        Emit(257);
        if (bitCount > 0)
            output.Add((byte)(bitBuffer << (8 - bitCount)));
        return [.. output];
    }

    private static void Write(string path, int width, int height, int bits, int sampleFormat, int compression, int predictor,
        bool tiled, int tileOrRows, List<byte[]> blocks, double west, double north, double scale, bool pixelIsPoint)
    {
        using var file = new MemoryStream();
        using var w = new BinaryWriter(file);
        w.Write((byte)'I'); w.Write((byte)'I'); w.Write((ushort)42); w.Write(0u); // IFD offset patched below
        var offsets = new List<uint>();
        foreach (var block in blocks)
        {
            offsets.Add((uint)file.Position);
            w.Write(block);
        }
        // Out-of-line values.
        uint Place(byte[] bytes)
        {
            uint at = (uint)file.Position;
            w.Write(bytes);
            return at;
        }
        static byte[] Doubles(params double[] v)
        {
            var b = new byte[v.Length * 8];
            for (int i = 0; i < v.Length; i++)
                BinaryPrimitives.WriteDoubleLittleEndian(b.AsSpan(i * 8), v[i]);
            return b;
        }
        static byte[] Longs(IEnumerable<uint> v)
        {
            var list = v.ToList();
            var b = new byte[list.Count * 4];
            for (int i = 0; i < list.Count; i++)
                BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(i * 4), list[i]);
            return b;
        }
        uint scaleAt = Place(Doubles(scale, scale, 0));
        uint tieAt = Place(Doubles(0, 0, 0, west, north, 0));
        var keys = new ushort[] { 1, 1, 0, 1, 1025, 0, 1, (ushort)(pixelIsPoint ? 2 : 1) };
        var keyBytes = new byte[keys.Length * 2];
        for (int i = 0; i < keys.Length; i++)
            BinaryPrimitives.WriteUInt16LittleEndian(keyBytes.AsSpan(i * 2), keys[i]);
        uint keysAt = Place(keyBytes);
        uint offsetsAt = Place(Longs(offsets));
        uint countsAt = Place(Longs(blocks.Select(b => (uint)b.Length)));

        var entries = new List<(ushort Tag, ushort Type, uint Count, uint Value)>
        {
            (256, 4, 1, (uint)width), (257, 4, 1, (uint)height), (258, 3, 1, (uint)bits), (259, 3, 1, (uint)compression),
            (262, 3, 1, 1), (277, 3, 1, 1), (284, 3, 1, 1), (317, 3, 1, (uint)predictor), (339, 3, 1, (uint)sampleFormat),
        };
        if (tiled)
        {
            entries.Add((322, 3, 1, (uint)tileOrRows));
            entries.Add((323, 3, 1, (uint)tileOrRows));
            entries.Add((324, 4, (uint)offsets.Count, offsets.Count == 1 ? offsets[0] : offsetsAt));
            entries.Add((325, 4, (uint)blocks.Count, blocks.Count == 1 ? (uint)blocks[0].Length : countsAt));
        }
        else
        {
            entries.Add((273, 4, (uint)offsets.Count, offsets.Count == 1 ? offsets[0] : offsetsAt));
            entries.Add((278, 4, 1, (uint)tileOrRows));
            entries.Add((279, 4, (uint)blocks.Count, blocks.Count == 1 ? (uint)blocks[0].Length : countsAt));
        }
        entries.Add((33550, 12, 3, scaleAt));
        entries.Add((33922, 12, 6, tieAt));
        entries.Add((34735, 3, (uint)keys.Length, keysAt));
        entries.Sort((a, b) => a.Tag.CompareTo(b.Tag));

        uint ifdAt = (uint)file.Position;
        w.Write((ushort)entries.Count);
        foreach (var (tag, type, count, value) in entries)
        {
            w.Write(tag); w.Write(type); w.Write(count);
            if (type == 3 && count == 1)
            {
                w.Write((ushort)value);
                w.Write((ushort)0);
            }
            else
            {
                w.Write(value);
            }
        }
        w.Write(0u);
        w.Flush();
        var bytes = file.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), ifdAt);
        File.WriteAllBytes(path, bytes);
    }
}

/// <summary>A geographic dataset over local GeoTIFFs (tests): a file per extent, one shared row lattice.</summary>
internal sealed class LocalGeoGrid(double rowSpacing, double topRowLatitude) : GeoGridDataset("", new RasterBlockCache(16L << 20), offline: true)
{
    private readonly List<GeoRaster> _rasters = [];

    public void Add(string path) => _rasters.Add(new GeoRaster(TiffFile.Open(new LocalFileRangeReader(path), CancellationToken.None), 0, Blocks));

    public override int OverviewCount => 1;
    public override double RowSpacing(int overview) => rowSpacing;
    public override double TopRowLatitude(int overview) => topRowLatitude;

    protected override GeoRaster? RasterAt(double latitude, double longitude, int overview, CancellationToken cancellation)
    {
        foreach (var r in _rasters)
        {
            double c = (longitude - r.FirstCentreLon) / r.PixelWidth, row = (r.FirstCentreLat - latitude) / r.PixelHeight;
            if (c >= -0.5 && c <= r.Width - 0.5 && row >= -0.5 && row <= r.Height - 0.5)
                return r;
        }
        return null;
    }
}
