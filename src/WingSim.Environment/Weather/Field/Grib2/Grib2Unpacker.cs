using System.Buffers.Binary;

namespace WingSim.Environment.Weather.Field.Grib2;

/// <summary>
/// Unpacking of GRIB2 data sections (WMO-No. 306 data representation templates 5.0, 5.2, 5.3, 5.42 and data templates
/// 7.0, 7.2, 7.3, 7.42). Every scheme stores integers X and restores Y = (R + X·2^E)/10^D, R a 32-bit IEEE float and E,
/// D sign-and-magnitude integers.
/// </summary>
/// <remarks>
/// <para><b>5.0 simple packing:</b> X are consecutive <i>n</i>-bit unsigned integers (n = 0: every value is R).</para>
/// <para><b>5.2 complex packing</b> (Glahn 1994, the NCEP "second-order" grouping): the values are split into NG groups,
/// each with a reference (n bits), a width and a length; a value is the group reference plus a width-bit integer. Missing
/// values (management 1 or 2) are the all-ones (primary) or all-ones-minus-one (secondary) code of the group width.</para>
/// <para><b>5.3</b> adds spatial differencing of order 1 or 2 before the grouping: the first one or two values and the
/// minimum difference are stored in front of the groups and the original integers are rebuilt by cumulative sums over the
/// non-missing points. GFS 0.25° files use 5.3 with second-order differencing.</para>
/// <para><b>5.42 CCSDS</b> (ECMWF Open Data since 2023): X are compressed with the CCSDS 121.0-B-3 adaptive Rice coder
/// (<see cref="AecDecoder"/>).</para>
/// </remarks>
internal static class Grib2Unpacker
{
    public static bool Supports(int template) => template is 0 or 2 or 3 or 42;

    public static void Unpack(int template, ReadOnlySpan<byte> section5, ReadOnlySpan<byte> data, Span<float> values)
    {
        float r = BinaryPrimitives.ReadSingleBigEndian(section5.Slice(11, 4));
        int e = Grib2Reader.SignedInt16(section5.Slice(15, 2));
        int d = Grib2Reader.SignedInt16(section5.Slice(17, 2));
        int nbits = section5[19];
        double scale = Math.Pow(2, e);
        double decimalScale = Math.Pow(10, -d);
        switch (template)
        {
            case 0:
                UnpackSimple(data, nbits, r, scale, decimalScale, values);
                break;
            case 2:
            case 3:
                UnpackComplex(template, section5, data, nbits, r, scale, decimalScale, values);
                break;
            case 42:
                UnpackCcsds(section5, data, nbits, r, scale, decimalScale, values);
                break;
            default:
                throw new NotSupportedException($"GRIB2 data representation template 5.{template} is not supported.");
        }
    }

    private static void UnpackSimple(ReadOnlySpan<byte> data, int nbits, float r, double scale, double decimalScale, Span<float> values)
    {
        if (nbits == 0)
        {
            values.Fill((float)(r * decimalScale));
            return;
        }
        if ((long)nbits * values.Length > (long)data.Length * 8)
            throw new InvalidDataException("GRIB2 simple packing: data section shorter than the values it should hold.");
        var bits = new BitReader(data);
        for (int i = 0; i < values.Length; i++)
            values[i] = (float)((r + bits.Read(nbits) * scale) * decimalScale);
    }

    private static void UnpackComplex(int template, ReadOnlySpan<byte> s5, ReadOnlySpan<byte> data, int nbits, float r, double scale,
        double decimalScale, Span<float> values)
    {
        int missingManagement = s5[22];
        int groups = (int)BinaryPrimitives.ReadUInt32BigEndian(s5.Slice(31, 4));
        int widthReference = s5[35];
        int widthBits = s5[36];
        uint lengthReference = BinaryPrimitives.ReadUInt32BigEndian(s5.Slice(37, 4));
        int lengthIncrement = s5[41];
        uint lastLength = BinaryPrimitives.ReadUInt32BigEndian(s5.Slice(42, 4));
        int lengthBits = s5[46];
        int order = 0, descriptorOctets = 0;
        if (template == 3)
        {
            order = s5[47];
            descriptorOctets = s5[48];
            if (order is not (1 or 2))
                throw new NotSupportedException($"GRIB2 spatial differencing of order {order} is not supported.");
        }
        int n = values.Length;
        if (groups <= 0)
        {
            values.Fill((float)(r * decimalScale));
            return;
        }

        var bits = new BitReader(data);
        long first = 0, second = 0, minimum = 0;
        if (template == 3 && descriptorOctets > 0)
        {
            int width = descriptorOctets * 8;
            first = bits.ReadSigned(width);
            if (order == 2)
                second = bits.ReadSigned(width);
            minimum = bits.ReadSigned(width);
        }
        bits.AlignToByte();

        var references = new long[groups];
        for (int g = 0; g < groups; g++)
            references[g] = (long)bits.Read(nbits);
        bits.AlignToByte();
        var widths = new int[groups];
        for (int g = 0; g < groups; g++)
            widths[g] = widthReference + (int)bits.Read(widthBits);
        bits.AlignToByte();
        var lengths = new int[groups];
        long total = 0;
        for (int g = 0; g < groups; g++)
        {
            // Every group's scaled length is in the stream, the last one too; its true length replaces it.
            ulong scaled = bits.Read(lengthBits);
            lengths[g] = g == groups - 1 ? (int)lastLength : (int)(lengthReference + scaled * (ulong)lengthIncrement);
            total += lengths[g];
        }
        bits.AlignToByte();
        if (total != n)
            throw new InvalidDataException($"GRIB2 complex packing: groups hold {total} values, the field has {n}.");

        // Integers of the non-missing points in order; missing points flagged (1 primary, 2 secondary).
        var integers = new long[n];
        byte[]? missing = missingManagement != 0 ? new byte[n] : null;
        int present = 0, index = 0;
        long referenceMissing1 = (1L << nbits) - 1, referenceMissing2 = referenceMissing1 - 1;
        for (int g = 0; g < groups; g++)
        {
            int width = widths[g], length = lengths[g];
            long reference = references[g];
            if (width > 0)
            {
                if (width > 62)
                    throw new InvalidDataException($"GRIB2 complex packing: group width {width} bits.");
                long missing1 = (1L << width) - 1, missing2 = missing1 - 1;
                for (int k = 0; k < length; k++, index++)
                {
                    long x = (long)bits.Read(width);
                    if (missing is not null && x == missing1)
                        missing[index] = 1;
                    else if (missingManagement == 2 && x == missing2)
                        missing![index] = 2;
                    else
                        integers[present++] = x + reference;
                }
            }
            else
            {
                byte flag = 0;
                if (missing is not null && reference == referenceMissing1)
                    flag = 1;
                else if (missingManagement == 2 && reference == referenceMissing2)
                    flag = 2;
                for (int k = 0; k < length; k++, index++)
                {
                    if (flag != 0)
                        missing![index] = flag;
                    else
                        integers[present++] = reference;
                }
            }
        }

        if (template == 3)
        {
            // Undo the spatial differencing over the non-missing points (WMO-No. 306, template 5.3 notes).
            if (order == 1)
            {
                if (present > 0)
                    integers[0] = first;
                for (int i = 1; i < present; i++)
                    integers[i] = integers[i] + minimum + integers[i - 1];
            }
            else
            {
                if (present > 0)
                    integers[0] = first;
                if (present > 1)
                    integers[1] = second;
                for (int i = 2; i < present; i++)
                    integers[i] = integers[i] + minimum + 2 * integers[i - 1] - integers[i - 2];
            }
        }

        int next = 0;
        for (int i = 0; i < n; i++)
        {
            if (missing is not null && missing[i] != 0)
                values[i] = float.NaN;
            else
                values[i] = (float)((r + integers[next++] * scale) * decimalScale);
        }
    }

    private static void UnpackCcsds(ReadOnlySpan<byte> s5, ReadOnlySpan<byte> data, int nbits, float r, double scale, double decimalScale,
        Span<float> values)
    {
        if (nbits == 0)
        {
            values.Fill((float)(r * decimalScale));
            return;
        }
        int flags = s5[21];
        int blockSize = s5[22];
        int referenceInterval = BinaryPrimitives.ReadUInt16BigEndian(s5.Slice(23, 2));
        var integers = new uint[values.Length];
        AecDecoder.Decode(data, nbits, flags, blockSize, referenceInterval, integers);
        for (int i = 0; i < values.Length; i++)
            values[i] = (float)((r + integers[i] * scale) * decimalScale);
    }
}

/// <summary>Big-endian bit stream over a byte span (most significant bit first), as every GRIB2 packing uses.</summary>
internal ref struct BitReader
{
    private readonly ReadOnlySpan<byte> _data;
    private long _bit;

    public BitReader(ReadOnlySpan<byte> data)
    {
        _data = data;
        _bit = 0;
    }

    /// <summary>Bits consumed so far.</summary>
    public readonly long Position => _bit;

    /// <summary>An unsigned integer of <paramref name="count"/> bits (0–64).</summary>
    public ulong Read(int count)
    {
        if (count == 0)
            return 0;
        if (_bit + count > (long)_data.Length * 8)
            throw new InvalidDataException("GRIB2: read past the end of the data section.");
        ulong value = 0;
        int remaining = count;
        while (remaining > 0)
        {
            int byteIndex = (int)(_bit >> 3);
            int bitInByte = (int)(_bit & 7);
            int take = Math.Min(8 - bitInByte, remaining);
            int b = _data[byteIndex];
            int chunk = (b >> (8 - bitInByte - take)) & ((1 << take) - 1);
            value = (value << take) | (uint)chunk;
            remaining -= take;
            _bit += take;
        }
        return value;
    }

    /// <summary>A sign-and-magnitude integer of <paramref name="count"/> bits (sign bit first).</summary>
    public long ReadSigned(int count)
    {
        bool negative = Read(1) != 0;
        long magnitude = (long)Read(count - 1);
        return negative ? -magnitude : magnitude;
    }

    /// <summary>Skips to the next octet boundary.</summary>
    public void AlignToByte() => _bit = (_bit + 7) & ~7L;
}
