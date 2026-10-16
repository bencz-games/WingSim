namespace WingSim.Audio.Codecs;

/// <summary>
/// A complete FLAC decoder (RFC 9639): STREAMINFO, every frame header form, constant/verbatim/fixed/LPC subframes,
/// wasted bits, Rice and Rice2 residuals with escape partitions and the three stereo decorrelations. The packages'
/// sounds are stored as FLAC (lossless, about half the size of WAV) and decoded once at load; the output is 16-bit
/// (deeper streams are rounded, shallower ones scaled up). Frame CRCs are not checked: the files are versioned data,
/// and a corrupt one fails on its structure.
/// </summary>
public static class FlacDecoder
{
    /// <summary>Decodes a FLAC file.</summary>
    /// <param name="path">File path.</param>
    /// <returns>The decoded PCM.</returns>
    public static PcmData Read(string path)
    {
        try
        {
            return Decode(File.ReadAllBytes(path));
        }
        catch (Exception ex) when (ex is InvalidDataException or IndexOutOfRangeException)
        {
            throw new InvalidDataException($"{path}: {ex.Message}", ex);
        }
    }

    /// <summary>Decodes a FLAC image.</summary>
    /// <param name="data">The file's bytes.</param>
    /// <returns>The decoded PCM.</returns>
    public static PcmData Decode(byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (data.Length < 42 || data[0] != 'f' || data[1] != 'L' || data[2] != 'a' || data[3] != 'C')
            throw new InvalidDataException("not a FLAC stream.");
        var r = new BitReader(data, 4);
        int sampleRate = 0, channels = 0, bps = 0;
        long totalSamples = 0;
        int maxBlock = 0;
        bool last;
        do
        {
            last = r.Read(1) == 1;
            int type = (int)r.Read(7);
            int length = (int)r.Read(24);
            int start = r.BytePosition;
            if (type == 0)
            {
                r.Read(16); // min block size
                maxBlock = (int)r.Read(16);
                r.Read(24);
                r.Read(24);
                sampleRate = (int)r.Read(20);
                channels = (int)r.Read(3) + 1;
                bps = (int)r.Read(5) + 1;
                totalSamples = (long)r.Read(36);
            }
            r.SeekByte(start + length);
        } while (!last);
        if (sampleRate == 0 || channels == 0)
            throw new InvalidDataException("missing STREAMINFO.");

        var output = new List<short>(totalSamples > 0 ? (int)Math.Min(totalSamples * channels, int.MaxValue / 2) : 1 << 16);
        var buffers = new long[channels][];
        for (int c = 0; c < channels; c++)
            buffers[c] = new long[Math.Max(maxBlock, 16)];
        while (r.BytePosition + 2 < data.Length)
        {
            if (!DecodeFrame(ref r, buffers, bps, out int blockSize, out int frameChannels))
                break;
            int shift = bps - 16;
            for (int i = 0; i < blockSize; i++)
            {
                for (int c = 0; c < frameChannels; c++)
                {
                    long v = buffers[c][i];
                    v = shift > 0 ? (v + (1L << (shift - 1))) >> shift : v << -shift;
                    output.Add((short)Math.Clamp(v, short.MinValue, short.MaxValue));
                }
            }
            if (totalSamples > 0 && output.Count >= totalSamples * channels)
                break;
        }
        int count = totalSamples > 0 ? (int)Math.Min(output.Count, totalSamples * channels) : output.Count;
        return new PcmData(sampleRate, channels, output.GetRange(0, count).ToArray());
    }

    private static bool DecodeFrame(ref BitReader r, long[][] buffers, int streamBps, out int blockSize, out int channels)
    {
        blockSize = 0;
        channels = 0;
        r.AlignToByte();
        // Sync: 0b11111111111110 then a reserved bit and the blocking strategy.
        if (r.Peek(14) != 0x3FFE)
            return false;
        r.Read(16);
        int blockCode = (int)r.Read(4);
        int rateCode = (int)r.Read(4);
        int assignment = (int)r.Read(4);
        int sizeCode = (int)r.Read(3);
        r.Read(1);
        ReadUtf8Number(ref r);
        blockSize = blockCode switch
        {
            1 => 192,
            >= 2 and <= 5 => 576 << (blockCode - 2),
            6 => (int)r.Read(8) + 1,
            7 => (int)r.Read(16) + 1,
            >= 8 => 256 << (blockCode - 8),
            _ => throw new InvalidDataException("reserved block size."),
        };
        switch (rateCode)
        {
            case 12: r.Read(8); break;
            case 13 or 14: r.Read(16); break;
        }
        r.Read(8); // CRC-8
        int bps = sizeCode switch
        {
            0 => streamBps,
            1 => 8,
            2 => 12,
            4 => 16,
            5 => 20,
            6 => 24,
            7 => 32,
            _ => throw new InvalidDataException("reserved sample size."),
        };
        channels = assignment < 8 ? assignment + 1 : 2;
        if (channels > buffers.Length)
            throw new InvalidDataException("more channels than STREAMINFO declares.");
        for (int c = 0; c < channels; c++)
        {
            if (buffers[c].Length < blockSize)
                buffers[c] = new long[blockSize];
            bool side = (assignment == 8 && c == 1) || (assignment == 9 && c == 0) || (assignment == 10 && c == 1);
            DecodeSubframe(ref r, buffers[c], blockSize, bps + (side ? 1 : 0));
        }
        var a = buffers[0];
        var b = channels > 1 ? buffers[1] : buffers[0];
        switch (assignment)
        {
            case 8: // left/side
                for (int i = 0; i < blockSize; i++)
                    b[i] = a[i] - b[i];
                break;
            case 9: // side/right
                for (int i = 0; i < blockSize; i++)
                    a[i] += b[i];
                break;
            case 10: // mid/side
                for (int i = 0; i < blockSize; i++)
                {
                    long mid = (a[i] << 1) | (b[i] & 1);
                    long sideV = b[i];
                    a[i] = (mid + sideV) >> 1;
                    b[i] = (mid - sideV) >> 1;
                }
                break;
        }
        r.AlignToByte();
        r.Read(16); // CRC-16
        return true;
    }

    private static void ReadUtf8Number(ref BitReader r)
    {
        uint first = r.Read(8);
        int extra = 0;
        for (uint mask = 0x80; (first & mask) != 0 && mask > 1; mask >>= 1)
            extra++;
        for (int i = 1; i < extra; i++)
            r.Read(8);
    }

    private static void DecodeSubframe(ref BitReader r, long[] s, int n, int bps)
    {
        r.Read(1);
        int type = (int)r.Read(6);
        int wasted = 0;
        if (r.Read(1) == 1)
        {
            wasted = 1;
            while (r.Read(1) == 0)
                wasted++;
        }
        bps -= wasted;
        if (type == 0)
        {
            long v = r.ReadSigned(bps);
            for (int i = 0; i < n; i++)
                s[i] = v;
        }
        else if (type == 1)
        {
            for (int i = 0; i < n; i++)
                s[i] = r.ReadSigned(bps);
        }
        else if (type is >= 8 and <= 12)
        {
            int order = type - 8;
            for (int i = 0; i < order; i++)
                s[i] = r.ReadSigned(bps);
            DecodeResidual(ref r, s, n, order);
            for (int i = order; i < n; i++)
            {
                s[i] += order switch
                {
                    0 => 0,
                    1 => s[i - 1],
                    2 => 2 * s[i - 1] - s[i - 2],
                    3 => 3 * s[i - 1] - 3 * s[i - 2] + s[i - 3],
                    _ => 4 * s[i - 1] - 6 * s[i - 2] + 4 * s[i - 3] - s[i - 4],
                };
            }
        }
        else if (type >= 32)
        {
            int order = type - 31;
            for (int i = 0; i < order; i++)
                s[i] = r.ReadSigned(bps);
            int precision = (int)r.Read(4) + 1;
            if (precision == 16)
                throw new InvalidDataException("invalid LPC precision.");
            int shift = (int)r.ReadSigned(5);
            Span<long> coef = stackalloc long[32];
            for (int j = 0; j < order; j++)
                coef[j] = r.ReadSigned(precision);
            DecodeResidual(ref r, s, n, order);
            for (int i = order; i < n; i++)
            {
                long sum = 0;
                for (int j = 0; j < order; j++)
                    sum += coef[j] * s[i - 1 - j];
                s[i] += shift >= 0 ? sum >> shift : sum << -shift;
            }
        }
        else
        {
            throw new InvalidDataException($"reserved subframe type {type}.");
        }
        if (wasted > 0)
        {
            for (int i = 0; i < n; i++)
                s[i] <<= wasted;
        }
    }

    private static void DecodeResidual(ref BitReader r, long[] s, int n, int order)
    {
        int method = (int)r.Read(2);
        if (method > 1)
            throw new InvalidDataException("reserved residual coding method.");
        int paramBits = method == 0 ? 4 : 5;
        int escape = (1 << paramBits) - 1;
        int partitionOrder = (int)r.Read(4);
        int partitions = 1 << partitionOrder;
        int perPartition = n >> partitionOrder;
        int i = order;
        for (int p = 0; p < partitions; p++)
        {
            int count = p == 0 ? perPartition - order : perPartition;
            int k = (int)r.Read(paramBits);
            if (k == escape)
            {
                int bits = (int)r.Read(5);
                for (int j = 0; j < count; j++)
                    s[i++] = bits == 0 ? 0 : r.ReadSigned(bits);
            }
            else
            {
                for (int j = 0; j < count; j++)
                {
                    ulong q = r.ReadUnary();
                    ulong u = (q << k) | (k > 0 ? r.Read(k) : 0);
                    s[i++] = (long)(u >> 1) ^ -(long)(u & 1);
                }
            }
        }
    }

    /// <summary>MSB-first bit reader over a byte array.</summary>
    private struct BitReader(byte[] data, int bytePosition)
    {
        private readonly byte[] _data = data;
        private int _byte = bytePosition;
        private int _bit;

        public readonly int BytePosition => _byte + (_bit > 0 ? 1 : 0);

        public void SeekByte(int position)
        {
            _byte = position;
            _bit = 0;
        }

        public void AlignToByte()
        {
            if (_bit != 0)
            {
                _bit = 0;
                _byte++;
            }
        }

        public uint Read(int bits)
        {
            uint v = 0;
            while (bits > 0)
            {
                int available = 8 - _bit;
                int take = Math.Min(available, bits);
                uint chunk = (uint)(_data[_byte] >> (available - take)) & ((1u << take) - 1);
                v = (v << take) | chunk;
                _bit += take;
                bits -= take;
                if (_bit == 8)
                {
                    _bit = 0;
                    _byte++;
                }
            }
            return v;
        }

        public readonly uint Peek(int bits)
        {
            var copy = this;
            return copy.Read(bits);
        }

        public long ReadSigned(int bits)
        {
            if (bits == 0)
                return 0;
            ulong v = 0;
            for (int i = 0; i < bits; i += 16)
            {
                int n = Math.Min(16, bits - i);
                v = (v << n) | Read(n);
            }
            int shift = 64 - bits;
            return (long)(v << shift) >> shift;
        }

        public ulong ReadUnary()
        {
            ulong q = 0;
            while (true)
            {
                // Skip whole zero bytes fast.
                if (_bit == 0 && _data[_byte] == 0)
                {
                    q += 8;
                    _byte++;
                    continue;
                }
                if (Read(1) == 1)
                    return q;
                q++;
            }
        }
    }
}
