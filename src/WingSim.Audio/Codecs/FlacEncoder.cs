namespace WingSim.Audio.Codecs;

/// <summary>
/// A small, deterministic FLAC encoder for 16-bit PCM (the sound importer's output): blocks of 4096 frames, channels
/// coded independently, each subframe the cheapest of constant, verbatim and the fixed predictors of order 0–4, with
/// the residual Rice-coded in the partitioning (order 0–8) that costs the fewest bits. No LPC: about 5–10 % larger than
/// <c>flac -8</c>, but the same input always gives the same bytes on every machine (the importer must be idempotent),
/// and no external tool is needed. STREAMINFO carries no MD5 (all zeros = unknown, as RFC 9639 allows).
/// </summary>
public static class FlacEncoder
{
    private const int BlockSize = 4096;

    /// <summary>Encodes 16-bit PCM to a FLAC image.</summary>
    /// <param name="pcm">The audio.</param>
    /// <returns>The FLAC bytes.</returns>
    public static byte[] Encode(PcmData pcm)
    {
        ArgumentNullException.ThrowIfNull(pcm);
        if (pcm.Channels is < 1 or > 8)
            throw new ArgumentException("FLAC holds 1 to 8 channels.", nameof(pcm));
        var w = new BitWriter();
        w.WriteBytes("fLaC"u8);
        // STREAMINFO, the only (last) metadata block.
        w.Write(1, 1);
        w.Write(0, 7);
        w.Write(34, 24);
        int frames = pcm.Frames;
        int lastBlock = frames % BlockSize;
        w.Write((uint)(frames > BlockSize || lastBlock == 0 ? BlockSize : Math.Max(16, lastBlock)), 16);
        w.Write(BlockSize, 16);
        w.Write(0, 24);
        w.Write(0, 24);
        w.Write((uint)pcm.SampleRate, 20);
        w.Write((uint)(pcm.Channels - 1), 3);
        w.Write(15, 5);
        w.Write((ulong)frames >> 32, 4);
        w.Write((uint)frames, 32);
        for (int i = 0; i < 16; i++)
            w.Write(0, 8);

        var channel = new int[BlockSize];
        var residual = new int[BlockSize];
        int frameNumber = 0;
        for (int start = 0; start < frames; start += BlockSize, frameNumber++)
        {
            int n = Math.Min(BlockSize, frames - start);
            int headerStart = w.ByteLength;
            w.Write(0x3FFE, 14);
            w.Write(0, 1);
            w.Write(0, 1); // fixed block size: the header carries the frame number
            if (n == BlockSize)
            {
                w.Write(12, 4); // 256 << 4 = 4096
            }
            else
            {
                w.Write(7, 4); // 16-bit (n - 1) after the frame number
            }
            w.Write(0, 4); // sample rate from STREAMINFO
            w.Write((uint)(pcm.Channels - 1), 4);
            w.Write(4, 3); // 16 bits per sample
            w.Write(0, 1);
            WriteUtf8(w, (uint)frameNumber);
            if (n != BlockSize)
                w.Write((uint)(n - 1), 16);
            w.Write(Crc8(w.Bytes, headerStart, w.ByteLength - headerStart), 8);
            for (int c = 0; c < pcm.Channels; c++)
            {
                for (int i = 0; i < n; i++)
                    channel[i] = pcm.Samples[(start + i) * pcm.Channels + c];
                WriteSubframe(w, channel.AsSpan(0, n), residual);
            }
            w.AlignToByte();
            w.Write(Crc16(w.Bytes, headerStart, w.ByteLength - headerStart), 16);
        }
        return w.ToArray();
    }

    private static void WriteSubframe(BitWriter w, ReadOnlySpan<int> s, int[] residual)
    {
        const int bps = 16;
        int n = s.Length;
        bool constant = true;
        for (int i = 1; i < n && constant; i++)
            constant = s[i] == s[0];
        if (constant)
        {
            w.Write(0, 1);
            w.Write(0, 6);
            w.Write(0, 1);
            w.WriteSigned(s[0], bps);
            return;
        }
        long bestBits = (long)n * bps;
        int bestOrder = -1, bestPartition = 0;
        for (int order = 0; order <= 4 && order < n; order++)
        {
            Residual(s, order, residual);
            var (bits, partition) = BestPartitioning(residual.AsSpan(0, n), order);
            bits += order * bps;
            if (bits < bestBits)
            {
                bestBits = bits;
                bestOrder = order;
                bestPartition = partition;
            }
        }
        w.Write(0, 1);
        if (bestOrder < 0)
        {
            w.Write(1, 6);
            w.Write(0, 1);
            foreach (int v in s)
                w.WriteSigned(v, bps);
            return;
        }
        w.Write((uint)(8 + bestOrder), 6);
        w.Write(0, 1);
        for (int i = 0; i < bestOrder; i++)
            w.WriteSigned(s[i], bps);
        Residual(s, bestOrder, residual);
        WriteResidual(w, residual.AsSpan(0, n), bestOrder, bestPartition);
    }

    private static void Residual(ReadOnlySpan<int> s, int order, int[] e)
    {
        for (int i = order; i < s.Length; i++)
        {
            e[i] = order switch
            {
                0 => s[i],
                1 => s[i] - s[i - 1],
                2 => s[i] - 2 * s[i - 1] + s[i - 2],
                3 => s[i] - 3 * s[i - 1] + 3 * s[i - 2] - s[i - 3],
                _ => s[i] - 4 * s[i - 1] + 6 * s[i - 2] - 4 * s[i - 3] + s[i - 4],
            };
        }
    }

    private static uint ZigZag(int v) => (uint)((v << 1) ^ (v >> 31));

    private static (long Bits, int Partition) BestPartitioning(ReadOnlySpan<int> e, int order)
    {
        int n = e.Length;
        long best = long.MaxValue;
        int bestPartition = 0;
        for (int p = 0; p <= 8; p++)
        {
            if ((n & ((1 << p) - 1)) != 0 || (n >> p) <= order)
                break;
            long bits = 2 + 4;
            int per = n >> p;
            for (int q = 0; q < (1 << p); q++)
            {
                int from = q == 0 ? order : q * per;
                int to = (q + 1) * per;
                bits += 5 + PartitionBits(e[from..to], out _);
            }
            if (bits < best)
            {
                best = bits;
                bestPartition = p;
            }
        }
        return (best, bestPartition);
    }

    /// <summary>Bits of one partition at its best Rice parameter (Rice2: parameters 0–30).</summary>
    private static long PartitionBits(ReadOnlySpan<int> e, out int parameter)
    {
        long sum = 0;
        foreach (int v in e)
            sum += ZigZag(v);
        // The optimum is near log2 of the mean; try a neighbourhood exactly.
        double mean = e.Length > 0 ? (double)sum / e.Length : 0;
        int guess = mean > 1 ? (int)Math.Floor(Math.Log2(mean)) : 0;
        long best = long.MaxValue;
        parameter = 0;
        for (int k = Math.Max(0, guess - 1); k <= Math.Min(30, guess + 2); k++)
        {
            long bits = (long)e.Length * (k + 1);
            foreach (int v in e)
                bits += ZigZag(v) >> k;
            if (bits < best)
            {
                best = bits;
                parameter = k;
            }
        }
        return best;
    }

    private static void WriteResidual(BitWriter w, ReadOnlySpan<int> e, int order, int partitionOrder)
    {
        w.Write(1, 2); // Rice2: 5-bit parameters
        w.Write((uint)partitionOrder, 4);
        int per = e.Length >> partitionOrder;
        for (int q = 0; q < (1 << partitionOrder); q++)
        {
            int from = q == 0 ? order : q * per;
            int to = (q + 1) * per;
            var part = e[from..to];
            PartitionBits(part, out int k);
            w.Write((uint)k, 5);
            foreach (int v in part)
            {
                uint u = ZigZag(v);
                w.WriteUnary(u >> k);
                if (k > 0)
                    w.Write(u & ((1u << k) - 1), k);
            }
        }
    }

    private static void WriteUtf8(BitWriter w, uint v)
    {
        if (v < 0x80)
        {
            w.Write(v, 8);
            return;
        }
        int extra = v < 0x800 ? 1 : v < 0x10000 ? 2 : v < 0x200000 ? 3 : v < 0x4000000 ? 4 : 5;
        uint lead = (0xFF00u >> (extra + 1)) & 0xFF;
        w.Write(lead | (v >> (6 * extra)), 8);
        for (int i = extra - 1; i >= 0; i--)
            w.Write(0x80 | ((v >> (6 * i)) & 0x3F), 8);
    }

    private static uint Crc8(List<byte> bytes, int start, int count)
    {
        uint crc = 0;
        for (int i = start; i < start + count; i++)
        {
            crc ^= bytes[i];
            for (int b = 0; b < 8; b++)
                crc = (crc & 0x80) != 0 ? ((crc << 1) ^ 0x07) & 0xFF : (crc << 1) & 0xFF;
        }
        return crc;
    }

    private static uint Crc16(List<byte> bytes, int start, int count)
    {
        uint crc = 0;
        for (int i = start; i < start + count; i++)
        {
            crc ^= (uint)bytes[i] << 8;
            for (int b = 0; b < 8; b++)
                crc = (crc & 0x8000) != 0 ? ((crc << 1) ^ 0x8005) & 0xFFFF : (crc << 1) & 0xFFFF;
        }
        return crc;
    }

    /// <summary>MSB-first bit writer.</summary>
    private sealed class BitWriter
    {
        private ulong _acc;
        private int _bits;

        public List<byte> Bytes { get; } = new(1 << 20);

        public int ByteLength => Bytes.Count;

        public void WriteBytes(ReadOnlySpan<byte> b)
        {
            foreach (byte x in b)
                Write(x, 8);
        }

        public void Write(ulong value, int bits)
        {
            while (bits > 0)
            {
                int take = Math.Min(bits, 32);
                bits -= take;
                ulong chunk = (value >> bits) & ((1UL << take) - 1);
                _acc = (_acc << take) | chunk;
                _bits += take;
                while (_bits >= 8)
                {
                    _bits -= 8;
                    Bytes.Add((byte)(_acc >> _bits));
                }
            }
        }

        public void WriteSigned(int value, int bits) => Write((ulong)value & ((1UL << bits) - 1), bits);

        public void WriteUnary(uint zeros)
        {
            while (zeros >= 32)
            {
                Write(0, 32);
                zeros -= 32;
            }
            Write(1, (int)zeros + 1);
        }

        public void AlignToByte()
        {
            if (_bits > 0)
                Write(0, 8 - _bits);
        }

        public byte[] ToArray() => [.. Bytes];
    }
}
