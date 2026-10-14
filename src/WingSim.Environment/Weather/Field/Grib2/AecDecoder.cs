namespace WingSim.Environment.Weather.Field.Grib2;

/// <summary>
/// Decoder of the CCSDS 121.0-B-3 lossless "Adaptive Entropy Coder" (the Rice coder of the CCSDS Blue Book "Lossless
/// Data Compression", 2020), as GRIB2 template 5.42 carries it (WMO-No. 306; ECMWF Open Data since 2023). Written from
/// the standard; the behaviour on the GRIB2 options (unsigned samples, MSB-first, optional preprocessing and RSI padding)
/// matches the reference implementation libaec (DLR, BSD-2) that ecCodes uses.
/// </summary>
/// <remarks>
/// <para>The stream is a sequence of coded data sets (CDS), one per block of J samples (J = 8–64). Each starts with an
/// option identifier of 3, 4 or 5 bits (by sample width):</para>
/// <list type="bullet">
/// <item>0: low entropy, then one bit: a run of zero blocks (counted by a fundamental-sequence code; the value 4 means "to
/// the end of the 64-block segment or of the RSI") or the second extension (pairs (d₀, d₁) coded as one FS value
/// β(β+1)/2 + d₁ with β = d₀ + d₁);</item>
/// <item>1 … 2ⁿ−2: split-sample option with k = id − 1: every sample's high part as an FS code (a run of zeros ended by a
/// one), then every sample's k low bits;</item>
/// <item>2ⁿ−1: the block uncompressed.</item>
/// </list>
/// <para>With preprocessing, the first block of each reference sample interval (RSI) starts with the raw reference
/// sample and every other sample is the mapped prediction error δ of the unit-delay predictor: δ ≤ 2θ maps to
/// ±δ/2 around the previous value, θ = min(x, x_max − x); larger values are the distance from the nearer bound.</para>
/// </remarks>
internal static class AecDecoder
{
    private const int FlagSigned = 1;
    private const int FlagPreprocess = 8;
    private const int FlagRestricted = 16;
    private const int FlagPadRsi = 32;
    private const int RemainderOfSegment = 5;

    /// <summary>Decodes <paramref name="output"/>.Length samples.</summary>
    public static void Decode(ReadOnlySpan<byte> data, int bitsPerSample, int flags, int blockSize, int rsi, Span<uint> output)
    {
        if ((flags & FlagSigned) != 0)
            throw new NotSupportedException("CCSDS/AEC signed samples are not supported (GRIB2 packs unsigned integers).");
        if (bitsPerSample is < 1 or > 32)
            throw new InvalidDataException($"CCSDS/AEC: {bitsPerSample} bits per sample.");
        if (blockSize is not (8 or 16 or 32 or 64) || rsi <= 0)
            throw new InvalidDataException($"CCSDS/AEC: block size {blockSize}, RSI {rsi}.");
        bool preprocess = (flags & FlagPreprocess) != 0;
        int idLength = bitsPerSample > 16 ? 5 : bitsPerSample > 8 ? 4 : 3;
        if ((flags & FlagRestricted) != 0 && bitsPerSample <= 4)
            idLength = bitsPerSample <= 2 ? 1 : 2;
        int uncompressed = (1 << idLength) - 1;
        uint xmax = bitsPerSample == 32 ? uint.MaxValue : (1u << bitsPerSample) - 1;

        var bits = new BitReader(data);
        int rsiSamples = rsi * blockSize;
        var buffer = new uint[rsiSamples];
        int produced = 0;
        uint last = 0;
        while (produced < output.Length)
        {
            int used = 0;
            while (used < rsiSamples && produced + used < output.Length)
            {
                int reference = preprocess && used == 0 ? 1 : 0;
                int id = (int)bits.Read(idLength);
                if (id == 0)
                {
                    bool secondExtension = bits.Read(1) != 0;
                    if (reference == 1)
                        buffer[used++] = (uint)bits.Read(bitsPerSample);
                    if (secondExtension)
                    {
                        used = SecondExtension(ref bits, buffer, used, blockSize, reference);
                    }
                    else
                    {
                        int blocks = FundamentalSequence(ref bits) + 1;
                        int blocksDone = (used - reference) / blockSize;
                        if (blocks == RemainderOfSegment)
                            blocks = Math.Min(rsi - blocksDone, 64 - (blocksDone % 64));
                        else if (blocks > RemainderOfSegment)
                            blocks--;
                        int zeros = blocks * blockSize - reference;
                        if (used + zeros > rsiSamples)
                            throw new InvalidDataException("CCSDS/AEC: zero-block run past the end of the RSI.");
                        buffer.AsSpan(used, zeros).Clear();
                        used += zeros;
                    }
                }
                else if (id == uncompressed)
                {
                    for (int i = 0; i < blockSize; i++)
                        buffer[used++] = (uint)bits.Read(bitsPerSample);
                }
                else
                {
                    int k = id - 1;
                    if (reference == 1)
                        buffer[used++] = (uint)bits.Read(bitsPerSample);
                    int count = blockSize - reference;
                    for (int i = 0; i < count; i++)
                        buffer[used + i] = (uint)FundamentalSequence(ref bits) << k;
                    if (k > 0)
                    {
                        for (int i = 0; i < count; i++)
                            buffer[used + i] |= (uint)bits.Read(k);
                    }
                    used += count;
                }
            }

            int take = Math.Min(used, output.Length - produced);
            if (preprocess)
            {
                last = buffer[0];
                output[produced] = last;
                for (int i = 1; i < take; i++)
                {
                    uint d = buffer[i];
                    uint theta = last < xmax - last ? last : xmax - last;
                    uint half = (d >> 1) + (d & 1);
                    if (half <= theta)
                        last = (d & 1) == 0 ? last + (d >> 1) : last - ((d >> 1) + 1);
                    else
                        last = last < xmax - last ? d : xmax - d;
                    output[produced + i] = last;
                }
            }
            else
            {
                buffer.AsSpan(0, take).CopyTo(output[produced..]);
            }
            produced += take;
            if ((flags & FlagPadRsi) != 0)
                bits.AlignToByte();
        }
    }

    /// <summary>A fundamental-sequence code: the number of zero bits before the next one bit.</summary>
    private static int FundamentalSequence(ref BitReader bits)
    {
        int zeros = 0;
        while (bits.Read(1) == 0)
        {
            if (++zeros > 1 << 20)
                throw new InvalidDataException("CCSDS/AEC: runaway fundamental sequence.");
        }
        return zeros;
    }

    private static int SecondExtension(ref BitReader bits, uint[] buffer, int used, int blockSize, int reference)
    {
        int i = reference;
        while (i < blockSize)
        {
            int m = FundamentalSequence(ref bits);
            // m = β(β + 1)/2 + d₁ with β = d₀ + d₁: the largest β with β(β + 1)/2 ≤ m.
            int beta = (int)((Math.Sqrt(8.0 * m + 1) - 1) / 2);
            while ((beta + 1) * (beta + 2) / 2 <= m)
                beta++;
            while (beta * (beta + 1) / 2 > m)
                beta--;
            int d1 = m - beta * (beta + 1) / 2;
            if ((i & 1) == 0)
            {
                buffer[used++] = (uint)(beta - d1);
                i++;
            }
            buffer[used++] = (uint)d1;
            i++;
        }
        return used;
    }
}
