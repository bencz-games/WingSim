using System.Buffers.Binary;
using System.Text;

namespace WingSim.Audio.Codecs;

/// <summary>
/// RIFF/WAVE reading and writing. Reads integer PCM of 8, 16, 24 and 32 bits and IEEE float (also inside
/// <c>WAVE_FORMAT_EXTENSIBLE</c>), converted to 16-bit; it tolerates what real files carry (odd chunk padding, trailing
/// data after the <c>data</c> chunk, a <c>data</c> size past the end of the file). Writes 16-bit PCM and 32-bit float,
/// the latter for the offline captures, which must not clip or round before they are analysed.
/// </summary>
public static class WavFile
{
    private const ushort FormatPcm = 1, FormatFloat = 3, FormatExtensible = 0xFFFE;

    /// <summary>Reads a WAV file.</summary>
    /// <param name="path">File path.</param>
    /// <returns>The decoded PCM.</returns>
    public static PcmData Read(string path)
    {
        try
        {
            return Read(File.ReadAllBytes(path));
        }
        catch (InvalidDataException ex)
        {
            throw new InvalidDataException($"{path}: {ex.Message}", ex);
        }
    }

    /// <summary>Decodes a WAV image.</summary>
    /// <param name="data">The file's bytes.</param>
    /// <returns>The decoded PCM.</returns>
    public static PcmData Read(ReadOnlySpan<byte> data)
    {
        if (data.Length < 12 || !data[..4].SequenceEqual("RIFF"u8) || !data.Slice(8, 4).SequenceEqual("WAVE"u8))
            throw new InvalidDataException("not a RIFF/WAVE file.");
        int pos = 12;
        ushort format = 0, channels = 0, bits = 0;
        int rate = 0;
        bool haveFormat = false;
        while (pos + 8 <= data.Length)
        {
            var id = data.Slice(pos, 4);
            int size = (int)Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(pos + 4, 4)), (uint)(data.Length - pos - 8));
            var body = data.Slice(pos + 8, size);
            if (id.SequenceEqual("fmt "u8))
            {
                if (size < 16)
                    throw new InvalidDataException("fmt chunk too short.");
                format = BinaryPrimitives.ReadUInt16LittleEndian(body);
                channels = BinaryPrimitives.ReadUInt16LittleEndian(body[2..]);
                rate = (int)BinaryPrimitives.ReadUInt32LittleEndian(body[4..]);
                bits = BinaryPrimitives.ReadUInt16LittleEndian(body[14..]);
                if (format == FormatExtensible && size >= 26)
                    format = BinaryPrimitives.ReadUInt16LittleEndian(body[24..]); // first two bytes of the sub-format GUID
                haveFormat = true;
            }
            else if (id.SequenceEqual("data"u8))
            {
                if (!haveFormat)
                    throw new InvalidDataException("data chunk before fmt.");
                return new PcmData(rate, channels, Convert(body, format, bits, channels));
            }
            pos += 8 + size + (size & 1);
        }
        throw new InvalidDataException("no data chunk.");
    }

    private static short[] Convert(ReadOnlySpan<byte> body, ushort format, int bits, int channels)
    {
        if (channels <= 0 || rateInvalid(bits))
            throw new InvalidDataException($"unsupported format: {channels} channels, {bits} bits.");
        int bytes = bits / 8;
        int count = body.Length / bytes / channels * channels;
        var output = new short[count];
        for (int i = 0; i < count; i++)
        {
            var s = body.Slice(i * bytes, bytes);
            output[i] = (format, bits) switch
            {
                (FormatPcm, 8) => (short)((s[0] - 128) << 8),
                (FormatPcm, 16) => BinaryPrimitives.ReadInt16LittleEndian(s),
                (FormatPcm, 24) => Round((s[0] | (s[1] << 8) | ((sbyte)s[2] << 16)) / 256.0),
                (FormatPcm, 32) => Round(BinaryPrimitives.ReadInt32LittleEndian(s) / 65536.0),
                (FormatFloat, 32) => Round(BinaryPrimitives.ReadSingleLittleEndian(s) * 32767.0),
                (FormatFloat, 64) => Round(BinaryPrimitives.ReadDoubleLittleEndian(s) * 32767.0),
                _ => throw new InvalidDataException($"unsupported WAV format tag {format} with {bits} bits."),
            };
        }
        return output;

        static bool rateInvalid(int b) => b is not (8 or 16 or 24 or 32 or 64);
    }

    private static short Round(double v) => (short)Math.Clamp(Math.Round(v), short.MinValue, short.MaxValue);

    /// <summary>Writes 16-bit PCM.</summary>
    /// <param name="path">Output path.</param>
    /// <param name="sampleRate">Sample rate, Hz.</param>
    /// <param name="channels">Channel count.</param>
    /// <param name="samples">Interleaved samples.</param>
    public static void Write16(string path, int sampleRate, int channels, ReadOnlySpan<short> samples)
    {
        using var stream = File.Create(path);
        WriteHeader(stream, FormatPcm, sampleRate, channels, 16, samples.Length * 2);
        Span<byte> b = stackalloc byte[2];
        foreach (short s in samples)
        {
            BinaryPrimitives.WriteInt16LittleEndian(b, s);
            stream.Write(b);
        }
    }

    /// <summary>Starts a 32-bit float WAV whose length is patched by <see cref="FloatWriter.Dispose"/>.</summary>
    /// <param name="path">Output path.</param>
    /// <param name="sampleRate">Sample rate, Hz.</param>
    /// <param name="channels">Channel count.</param>
    /// <returns>The streaming writer.</returns>
    public static FloatWriter CreateFloat(string path, int sampleRate, int channels) => new(path, sampleRate, channels);

    private static void WriteHeader(Stream s, ushort format, int rate, int channels, int bits, int dataBytes)
    {
        Span<byte> h = stackalloc byte[44];
        Encoding.ASCII.GetBytes("RIFF", h);
        BinaryPrimitives.WriteInt32LittleEndian(h[4..], 36 + dataBytes);
        Encoding.ASCII.GetBytes("WAVEfmt ", h[8..]);
        BinaryPrimitives.WriteInt32LittleEndian(h[16..], 16);
        BinaryPrimitives.WriteUInt16LittleEndian(h[20..], format);
        BinaryPrimitives.WriteUInt16LittleEndian(h[22..], (ushort)channels);
        BinaryPrimitives.WriteInt32LittleEndian(h[24..], rate);
        BinaryPrimitives.WriteInt32LittleEndian(h[28..], rate * channels * bits / 8);
        BinaryPrimitives.WriteUInt16LittleEndian(h[32..], (ushort)(channels * bits / 8));
        BinaryPrimitives.WriteUInt16LittleEndian(h[34..], (ushort)bits);
        Encoding.ASCII.GetBytes("data", h[36..]);
        BinaryPrimitives.WriteInt32LittleEndian(h[40..], dataBytes);
        s.Write(h);
    }

    /// <summary>A 32-bit float WAV written block by block (offline audio captures).</summary>
    public sealed class FloatWriter : IDisposable
    {
        private readonly FileStream _stream;
        private readonly byte[] _buffer = new byte[AudioFormat.BlockSamples * 4];
        private long _dataBytes;
        private bool _closed;

        internal FloatWriter(string path, int sampleRate, int channels)
        {
            _stream = File.Create(path);
            WriteHeader(_stream, FormatFloat, sampleRate, channels, 32, 0);
        }

        /// <summary>Samples written so far (all channels).</summary>
        public long SamplesWritten => _dataBytes / 4;

        /// <summary>Appends interleaved samples.</summary>
        /// <param name="samples">Samples.</param>
        public void Write(ReadOnlySpan<float> samples)
        {
            ObjectDisposedException.ThrowIf(_closed, this);
            while (samples.Length > 0)
            {
                int n = Math.Min(samples.Length, _buffer.Length / 4);
                for (int i = 0; i < n; i++)
                    BinaryPrimitives.WriteSingleLittleEndian(_buffer.AsSpan(i * 4), samples[i]);
                _stream.Write(_buffer, 0, n * 4);
                _dataBytes += n * 4;
                samples = samples[n..];
            }
        }

        /// <summary>Patches the RIFF and data sizes and closes the file (once; later calls do nothing).</summary>
        public void Dispose()
        {
            if (_closed)
                return;
            _closed = true;
            Span<byte> b = stackalloc byte[4];
            _stream.Position = 4;
            BinaryPrimitives.WriteInt32LittleEndian(b, (int)Math.Min(int.MaxValue, 36 + _dataBytes));
            _stream.Write(b);
            _stream.Position = 40;
            BinaryPrimitives.WriteInt32LittleEndian(b, (int)Math.Min(int.MaxValue, _dataBytes));
            _stream.Write(b);
            _stream.Dispose();
        }
    }
}
