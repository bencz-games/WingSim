using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;

namespace WingSim.World.Terrain.Sources;

/// <summary>Sample format of a TIFF image (tag 339).</summary>
public enum TiffSampleFormat
{
    UnsignedInteger = 1,
    SignedInteger = 2,
    IeeeFloatingPoint = 3,
}

/// <summary>
/// One image of a TIFF file (an IFD: the full-resolution raster or one of a COG's overviews), read block by
/// block. Supports what elevation GeoTIFFs use: classic TIFF and BigTIFF, either byte order, tiles or
/// strips, one band of 8/16/32-bit integers or 32/64-bit floats, no compression, LZW or Deflate, and the
/// horizontal (2) and floating-point (3) predictors.
/// </summary>
public sealed class TiffImage
{
    internal TiffImage(TiffFile file) => File = file;

    public TiffFile File { get; }
    public int Width { get; internal set; }
    public int Height { get; internal set; }
    public int BitsPerSample { get; internal set; } = 1;
    public TiffSampleFormat SampleFormat { get; internal set; } = TiffSampleFormat.UnsignedInteger;
    public int Compression { get; internal set; } = 1;
    public int Predictor { get; internal set; } = 1;
    public int SamplesPerPixel { get; internal set; } = 1;

    /// <summary>Block size: the tile size, or (width × rows per strip) for stripped images.</summary>
    public int BlockWidth { get; internal set; }
    public int BlockHeight { get; internal set; }
    public bool Tiled { get; internal set; }
    internal long[] Offsets { get; set; } = [];
    internal long[] ByteCounts { get; set; } = [];

    public int BlocksAcross => (Width + BlockWidth - 1) / BlockWidth;
    public int BlocksDown => (Height + BlockHeight - 1) / BlockHeight;

    /// <summary>Reads and decodes one block into row-major floats of <see cref="BlockWidth"/> × <see cref="BlockHeight"/>.</summary>
    public float[] ReadBlock(int blockX, int blockY, CancellationToken cancellation)
    {
        int index = blockY * BlocksAcross + blockX;
        if ((uint)index >= (uint)Offsets.Length)
            throw new ArgumentOutOfRangeException(nameof(blockX), $"Block ({blockX}, {blockY}) outside {File.Location}.");
        int bytesPerSample = BitsPerSample / 8;
        int expected = BlockWidth * BlockHeight * bytesPerSample * SamplesPerPixel; // chunky (interleaved) samples: band 0 is extracted below
        var output = new float[BlockWidth * BlockHeight];
        if (ByteCounts[index] == 0)
            return output; // sparse block (GDAL): all zero / nodata
        var compressed = File.Reader.Read(Offsets[index], checked((int)ByteCounts[index]), cancellation);
        var raw = Decompress(compressed, expected);
        if (raw.Length < expected)
            Array.Resize(ref raw, expected); // last strip may be short
        ApplyPredictor(raw, bytesPerSample);
        Convert(raw, output, bytesPerSample);
        return output;
    }

    private byte[] Decompress(byte[] data, int expected)
    {
        switch (Compression)
        {
            case 1:
                return data;
            case 5:
                return LzwDecoder.Decode(data, expected);
            case 8:
            case 32946:
            {
                using var input = new MemoryStream(data);
                using var z = new ZLibStream(input, CompressionMode.Decompress);
                var raw = new byte[expected];
                int read = 0;
                while (read < expected)
                {
                    int n = z.Read(raw, read, expected - read);
                    if (n == 0)
                        break;
                    read += n;
                }
                return raw;
            }
            default:
                throw new NotSupportedException($"TIFF compression {Compression} in {File.Location} is not supported.");
        }
    }

    private void ApplyPredictor(byte[] raw, int bytesPerSample)
    {
        int width = BlockWidth * SamplesPerPixel;
        switch (Predictor)
        {
            case 1:
                return;
            case 2:
                for (int row = 0; row < BlockHeight; row++)
                {
                    int start = row * width * bytesPerSample;
                    switch (bytesPerSample)
                    {
                        case 1:
                            for (int i = SamplesPerPixel; i < width; i++)
                                raw[start + i] += raw[start + i - SamplesPerPixel];
                            break;
                        case 2:
                            for (int i = SamplesPerPixel; i < width; i++)
                            {
                                var span = raw.AsSpan(start + i * 2, 2);
                                ushort sum = (ushort)(ReadU16(span) + ReadU16(raw.AsSpan(start + (i - SamplesPerPixel) * 2, 2)));
                                WriteU16(span, sum);
                            }
                            break;
                        case 4:
                            for (int i = SamplesPerPixel; i < width; i++)
                            {
                                var span = raw.AsSpan(start + i * 4, 4);
                                uint sum = ReadU32(span) + ReadU32(raw.AsSpan(start + (i - SamplesPerPixel) * 4, 4));
                                WriteU32(span, sum);
                            }
                            break;
                        default:
                            throw new NotSupportedException($"Horizontal predictor on {BitsPerSample}-bit samples.");
                    }
                }
                return;
            case 3:
            {
                // Floating-point predictor (TIFF Technical Note 3): bytes differenced along the row, after
                // splitting each value into byte planes, most significant first.
                int rowBytes = width * bytesPerSample;
                var tmp = new byte[rowBytes];
                for (int row = 0; row < BlockHeight; row++)
                {
                    var span = raw.AsSpan(row * rowBytes, rowBytes);
                    for (int i = 1; i < rowBytes; i++)
                        span[i] += span[i - 1];
                    span.CopyTo(tmp);
                    for (int k = 0; k < width; k++)
                    {
                        for (int b = 0; b < bytesPerSample; b++)
                        {
                            // Plane 0 holds the most significant byte; store the value in the file's byte order.
                            int target = File.LittleEndian ? bytesPerSample - 1 - b : b;
                            span[k * bytesPerSample + target] = tmp[b * width + k];
                        }
                    }
                }
                return;
            }
            default:
                throw new NotSupportedException($"TIFF predictor {Predictor} in {File.Location} is not supported.");
        }
    }

    private void Convert(byte[] raw, float[] output, int bytesPerSample)
    {
        int n = output.Length;
        int stride = SamplesPerPixel; // band 0 only
        for (int k = 0; k < n; k++)
        {
            var s = raw.AsSpan(k * stride * bytesPerSample, bytesPerSample);
            output[k] = (SampleFormat, bytesPerSample) switch
            {
                (TiffSampleFormat.IeeeFloatingPoint, 4) => BitConverter.Int32BitsToSingle((int)ReadU32(s)),
                (TiffSampleFormat.IeeeFloatingPoint, 8) => (float)BitConverter.Int64BitsToDouble((long)ReadU64(s)),
                (TiffSampleFormat.SignedInteger, 1) => (sbyte)s[0],
                (TiffSampleFormat.SignedInteger, 2) => (short)ReadU16(s),
                (TiffSampleFormat.SignedInteger, 4) => (int)ReadU32(s),
                (_, 1) => s[0],
                (_, 2) => ReadU16(s),
                (_, 4) => ReadU32(s),
                _ => throw new NotSupportedException($"{BitsPerSample}-bit {SampleFormat} samples in {File.Location}."),
            };
        }
    }

    private ushort ReadU16(ReadOnlySpan<byte> s) => File.LittleEndian ? BinaryPrimitives.ReadUInt16LittleEndian(s) : BinaryPrimitives.ReadUInt16BigEndian(s);
    private uint ReadU32(ReadOnlySpan<byte> s) => File.LittleEndian ? BinaryPrimitives.ReadUInt32LittleEndian(s) : BinaryPrimitives.ReadUInt32BigEndian(s);
    private ulong ReadU64(ReadOnlySpan<byte> s) => File.LittleEndian ? BinaryPrimitives.ReadUInt64LittleEndian(s) : BinaryPrimitives.ReadUInt64BigEndian(s);

    private void WriteU16(Span<byte> s, ushort v)
    {
        if (File.LittleEndian) BinaryPrimitives.WriteUInt16LittleEndian(s, v);
        else BinaryPrimitives.WriteUInt16BigEndian(s, v);
    }

    private void WriteU32(Span<byte> s, uint v)
    {
        if (File.LittleEndian) BinaryPrimitives.WriteUInt32LittleEndian(s, v);
        else BinaryPrimitives.WriteUInt32BigEndian(s, v);
    }
}

/// <summary>
/// A TIFF/GeoTIFF file opened through an <see cref="IRangeReader"/>: the image directory (all IFDs) and the
/// GeoTIFF georeferencing of the first image. Only the header and the blocks actually needed are read, which
/// is what makes Cloud-Optimized GeoTIFFs usable over HTTP.
/// </summary>
public sealed class TiffFile
{
    private const int HeaderChunk = 64 * 1024;
    private byte[] _head = [];

    private TiffFile(IRangeReader reader) => Reader = reader;

    public IRangeReader Reader { get; }
    public string Location => Reader.Location;
    public bool LittleEndian { get; private set; }
    public bool BigTiff { get; private set; }

    /// <summary>The images: [0] full resolution, then the overviews (COG order: decreasing size).</summary>
    public IReadOnlyList<TiffImage> Images { get; private set; } = [];

    /// <summary>ModelPixelScale (x, y), degrees per pixel for geographic rasters.</summary>
    public (double X, double Y) PixelScale { get; private set; }

    /// <summary>ModelTiepoint: raster (i, j) ↔ model (x, y).</summary>
    public (double I, double J, double X, double Y) Tiepoint { get; private set; }

    /// <summary>GTRasterTypeGeoKey: true for PixelIsPoint (the tiepoint is a pixel centre), false for PixelIsArea (a pixel corner).</summary>
    public bool PixelIsPoint { get; private set; }

    /// <summary>GDAL_NODATA value, or NaN.</summary>
    public double NoData { get; private set; } = double.NaN;

    public static TiffFile Open(IRangeReader reader, CancellationToken cancellation)
    {
        var file = new TiffFile(reader);
        file.Parse(cancellation);
        return file;
    }

    private void Parse(CancellationToken cancellation)
    {
        _head = Reader.Read(0, HeaderChunk, cancellation);
        if (_head.Length < 16)
            throw new InvalidDataException($"{Location}: not a TIFF file.");
        LittleEndian = _head[0] == (byte)'I' && _head[1] == (byte)'I';
        if (!LittleEndian && !(_head[0] == (byte)'M' && _head[1] == (byte)'M'))
            throw new InvalidDataException($"{Location}: not a TIFF file.");
        int magic = U16(_head, 2);
        BigTiff = magic == 43;
        if (magic != 42 && !BigTiff)
            throw new InvalidDataException($"{Location}: not a TIFF file (magic {magic}).");
        long ifd = BigTiff ? (long)U64(_head, 8) : U32(_head, 4);
        var images = new List<TiffImage>();
        while (ifd != 0 && images.Count < 32)
        {
            ifd = ReadIfd(ifd, images, cancellation);
            cancellation.ThrowIfCancellationRequested();
        }
        if (images.Count == 0)
            throw new InvalidDataException($"{Location}: no images.");
        Images = images;
    }

    private long ReadIfd(long offset, List<TiffImage> images, CancellationToken cancellation)
    {
        int countSize = BigTiff ? 8 : 2, entrySize = BigTiff ? 20 : 12, nextSize = BigTiff ? 8 : 4;
        var countBytes = Bytes(offset, countSize, cancellation);
        long count = BigTiff ? (long)U64(countBytes, 0) : U16(countBytes, 0);
        var entries = Bytes(offset + countSize, checked((int)(count * entrySize + nextSize)), cancellation);
        var image = new TiffImage(this);
        bool isFirst = images.Count == 0;
        int rowsPerStrip = int.MaxValue;
        long[]? stripOffsets = null, stripCounts = null;
        for (int e = 0; e < count; e++)
        {
            int o = e * entrySize;
            int tag = U16(entries, o);
            int type = U16(entries, o + 2);
            long n = BigTiff ? (long)U64(entries, o + 4) : U32(entries, o + 4);
            int valueOffset = o + (BigTiff ? 12 : 8);
            switch (tag)
            {
                case 256: image.Width = (int)Values(entries, valueOffset, type, n, cancellation)[0]; break;
                case 257: image.Height = (int)Values(entries, valueOffset, type, n, cancellation)[0]; break;
                case 258: image.BitsPerSample = (int)Values(entries, valueOffset, type, n, cancellation)[0]; break;
                case 259: image.Compression = (int)Values(entries, valueOffset, type, n, cancellation)[0]; break;
                case 273: stripOffsets = Longs(entries, valueOffset, type, n, cancellation); break;
                case 277: image.SamplesPerPixel = (int)Values(entries, valueOffset, type, n, cancellation)[0]; break;
                case 278: rowsPerStrip = (int)Math.Min(int.MaxValue, Values(entries, valueOffset, type, n, cancellation)[0]); break;
                case 279: stripCounts = Longs(entries, valueOffset, type, n, cancellation); break;
                case 284:
                    if (Values(entries, valueOffset, type, n, cancellation)[0] != 1 && image.SamplesPerPixel > 1)
                        throw new NotSupportedException($"{Location}: planar TIFF layout.");
                    break;
                case 317: image.Predictor = (int)Values(entries, valueOffset, type, n, cancellation)[0]; break;
                case 322: image.BlockWidth = (int)Values(entries, valueOffset, type, n, cancellation)[0]; image.Tiled = true; break;
                case 323: image.BlockHeight = (int)Values(entries, valueOffset, type, n, cancellation)[0]; break;
                case 324: image.Offsets = Longs(entries, valueOffset, type, n, cancellation); break;
                case 325: image.ByteCounts = Longs(entries, valueOffset, type, n, cancellation); break;
                case 339: image.SampleFormat = (TiffSampleFormat)(int)Values(entries, valueOffset, type, n, cancellation)[0]; break;
                case 33550 when isFirst:
                {
                    var v = Values(entries, valueOffset, type, n, cancellation);
                    PixelScale = (v[0], v[1]);
                    break;
                }
                case 33922 when isFirst:
                {
                    var v = Values(entries, valueOffset, type, n, cancellation);
                    Tiepoint = (v[0], v[1], v[3], v[4]);
                    break;
                }
                case 34735 when isFirst:
                {
                    var v = Values(entries, valueOffset, type, n, cancellation);
                    for (int k = 4; k + 3 < v.Length; k += 4)
                    {
                        if ((int)v[k] == 1025 && (int)v[k + 1] == 0)
                            PixelIsPoint = (int)v[k + 3] == 2;
                    }
                    break;
                }
                case 42113 when isFirst:
                {
                    var raw = RawValue(entries, valueOffset, type, n, cancellation);
                    var text = System.Text.Encoding.ASCII.GetString(raw).TrimEnd('\0', ' ');
                    if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double nd))
                        NoData = nd;
                    break;
                }
            }
        }
        if (!image.Tiled)
        {
            image.BlockWidth = image.Width;
            image.BlockHeight = Math.Min(rowsPerStrip, image.Height);
            image.Offsets = stripOffsets ?? throw new InvalidDataException($"{Location}: no strip offsets.");
            image.ByteCounts = stripCounts ?? throw new InvalidDataException($"{Location}: no strip byte counts.");
        }
        if (image.BitsPerSample % 8 != 0)
            throw new NotSupportedException($"{Location}: {image.BitsPerSample}-bit samples.");
        images.Add(image);
        int next = checked((int)(count * entrySize));
        return BigTiff ? (long)U64(entries, next) : U32(entries, next);
    }

    private static int TypeSize(int type) => type switch
    {
        1 or 2 or 6 or 7 => 1,
        3 or 8 => 2,
        4 or 9 or 11 or 13 => 4,
        5 or 10 or 12 or 16 or 17 or 18 => 8,
        _ => 1,
    };

    private byte[] RawValue(byte[] entries, int valueOffset, int type, long n, CancellationToken cancellation)
    {
        int size = checked((int)(TypeSize(type) * n));
        int inline = BigTiff ? 8 : 4;
        if (size <= inline)
            return entries.AsSpan(valueOffset, size).ToArray();
        long pointer = BigTiff ? (long)U64(entries, valueOffset) : U32(entries, valueOffset);
        return Bytes(pointer, size, cancellation);
    }

    private double[] Values(byte[] entries, int valueOffset, int type, long n, CancellationToken cancellation)
    {
        var raw = RawValue(entries, valueOffset, type, n, cancellation);
        var values = new double[n];
        int size = TypeSize(type);
        for (int k = 0; k < n; k++)
        {
            int o = k * size;
            values[k] = type switch
            {
                1 or 7 => raw[o],
                6 => (sbyte)raw[o],
                3 => U16(raw, o),
                8 => (short)U16(raw, o),
                4 or 13 => U32(raw, o),
                9 => (int)U32(raw, o),
                5 => (double)U32(raw, o) / Math.Max(1u, U32(raw, o + 4)),
                10 => (double)(int)U32(raw, o) / Math.Max(1, (int)U32(raw, o + 4)),
                11 => BitConverter.Int32BitsToSingle((int)U32(raw, o)),
                12 => BitConverter.Int64BitsToDouble((long)U64(raw, o)),
                16 or 18 => U64(raw, o),
                17 => (long)U64(raw, o),
                _ => raw[o],
            };
        }
        return values;
    }

    private long[] Longs(byte[] entries, int valueOffset, int type, long n, CancellationToken cancellation)
    {
        var raw = RawValue(entries, valueOffset, type, n, cancellation);
        var values = new long[n];
        int size = TypeSize(type);
        for (int k = 0; k < n; k++)
            values[k] = size switch { 2 => U16(raw, k * 2), 4 => U32(raw, k * 4), _ => (long)U64(raw, k * 8) };
        return values;
    }

    /// <summary>Bytes from the cached head of the file when possible, otherwise a range read.</summary>
    private byte[] Bytes(long offset, int count, CancellationToken cancellation)
    {
        if (offset + count <= _head.Length)
            return _head.AsSpan((int)offset, count).ToArray();
        var bytes = Reader.Read(offset, count, cancellation);
        if (bytes.Length < count)
            throw new InvalidDataException($"{Location}: truncated at {offset}.");
        return bytes;
    }

    private ushort U16(byte[] b, int o) => LittleEndian ? BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(o)) : BinaryPrimitives.ReadUInt16BigEndian(b.AsSpan(o));
    private uint U32(byte[] b, int o) => LittleEndian ? BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(o)) : BinaryPrimitives.ReadUInt32BigEndian(b.AsSpan(o));
    private ulong U64(byte[] b, int o) => LittleEndian ? BinaryPrimitives.ReadUInt64LittleEndian(b.AsSpan(o)) : BinaryPrimitives.ReadUInt64BigEndian(b.AsSpan(o));
}

/// <summary>TIFF LZW (MSB-first codes, "early change" code-width switch; TIFF 6.0 §13).</summary>
public static class LzwDecoder
{
    private const int Clear = 256, End = 257;

    public static byte[] Decode(ReadOnlySpan<byte> input, int expected)
    {
        var output = new byte[expected];
        int written = 0;
        // Dictionary as (prefix code, last byte, length) triples; strings are rebuilt backwards.
        var prefix = new int[4096];
        var suffix = new byte[4096];
        var length = new int[4096];
        for (int i = 0; i < 256; i++)
        {
            prefix[i] = -1;
            suffix[i] = (byte)i;
            length[i] = 1;
        }
        int next = 258, width = 9, previous = -1;
        long bitPos = 0, totalBits = (long)input.Length * 8;
        while (bitPos + width <= totalBits && written < expected)
        {
            int code = 0;
            for (int b = 0; b < width; b++, bitPos++)
                code = (code << 1) | ((input[(int)(bitPos >> 3)] >> (7 - (int)(bitPos & 7))) & 1);
            if (code == End)
                break;
            if (code == Clear)
            {
                next = 258;
                width = 9;
                previous = -1;
                continue;
            }
            int emit;
            if (code < next)
            {
                emit = code;
                if (previous >= 0 && next < 4096)
                {
                    prefix[next] = previous;
                    suffix[next] = FirstByte(code, prefix, suffix);
                    length[next] = length[previous] + 1;
                    next++;
                }
            }
            else
            {
                if (previous < 0 || code != next)
                    throw new InvalidDataException("Corrupt LZW stream.");
                prefix[next] = previous;
                suffix[next] = FirstByte(previous, prefix, suffix);
                length[next] = length[previous] + 1;
                emit = next;
                next++;
            }
            // Write the string of `emit` backwards into place.
            int len = length[emit];
            int end = Math.Min(written + len, expected);
            int c = emit;
            for (int k = written + len - 1; k >= written; k--)
            {
                if (k < end)
                    output[k] = suffix[c];
                c = prefix[c];
            }
            written = end;
            previous = emit;
            if (next + 1 >= (1 << width) && width < 12)
                width++;
        }
        return output;
    }

    private static byte FirstByte(int code, int[] prefix, byte[] suffix)
    {
        while (prefix[code] >= 0)
            code = prefix[code];
        return suffix[code];
    }
}
