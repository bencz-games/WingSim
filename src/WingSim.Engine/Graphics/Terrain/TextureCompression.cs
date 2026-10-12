using System.Buffers.Binary;

namespace WingSim.Engine.Graphics.Terrain;

/// <summary>
/// CPU texture preparation for the terrain layers, on worker threads (no MonoGame types): box-filtered mip chains
/// and BC1 (DXT1) block compression. A 1024² imagery tile is 4 MB as RGBA8 but 0.5 MB as BC1 (0.7 MB with
/// mips), which is what lets a few hundred tiles stay resident on a 4 GB GPU.
/// <para>
/// The BC1 encoder is a range fit: the block's colours are projected on their principal axis (power iteration
/// on the 3 × 3 covariance), the endpoints are the extreme projections inset by 1/16 of the range (Waveren
/// 2006, "Real-Time DXT Compression"), then every texel takes the nearest of the four palette entries.
/// Satellite imagery is smooth inside 4 × 4 blocks, so this is within ~1 dB of an exhaustive search.
/// </para>
/// </summary>
public static class TextureCompression
{
    /// <summary>Number of mip levels of a square texture down to 1 × 1.</summary>
    public static int MipCount(int size) => System.Numerics.BitOperations.Log2((uint)size) + 1;

    /// <summary>Halves an RGBA8 image (box filter, 2 × 2).</summary>
    public static byte[] Downsample(ReadOnlySpan<byte> rgba, int size)
    {
        int half = Math.Max(1, size / 2);
        var output = new byte[half * half * 4];
        for (int j = 0; j < half; j++)
        {
            for (int i = 0; i < half; i++)
            {
                for (int c = 0; c < 4; c++)
                {
                    int a = rgba[((2 * j) * size + 2 * i) * 4 + c], b = rgba[((2 * j) * size + Math.Min(2 * i + 1, size - 1)) * 4 + c];
                    int d = rgba[(Math.Min(2 * j + 1, size - 1) * size + 2 * i) * 4 + c], e = rgba[(Math.Min(2 * j + 1, size - 1) * size + Math.Min(2 * i + 1, size - 1)) * 4 + c];
                    output[(j * half + i) * 4 + c] = (byte)((a + b + d + e + 2) >> 2);
                }
            }
        }
        return output;
    }

    /// <summary>Byte size of one BC1 mip level.</summary>
    public static int Bc1Size(int size) => Math.Max(1, (size + 3) / 4) * Math.Max(1, (size + 3) / 4) * 8;

    /// <summary>Compresses an RGBA8 image (alpha ignored) into BC1 blocks.</summary>
    public static byte[] CompressBc1(ReadOnlySpan<byte> rgba, int size)
    {
        int blocks = Math.Max(1, (size + 3) / 4);
        var output = new byte[blocks * blocks * 8];
        Span<float> block = stackalloc float[48];
        for (int by = 0; by < blocks; by++)
        {
            for (int bx = 0; bx < blocks; bx++)
            {
                for (int y = 0; y < 4; y++)
                {
                    for (int x = 0; x < 4; x++)
                    {
                        int sx = Math.Min(bx * 4 + x, size - 1), sy = Math.Min(by * 4 + y, size - 1);
                        int s = (sy * size + sx) * 4, t = (y * 4 + x) * 3;
                        block[t] = rgba[s];
                        block[t + 1] = rgba[s + 1];
                        block[t + 2] = rgba[s + 2];
                    }
                }
                EncodeBlock(block, output.AsSpan((by * blocks + bx) * 8, 8));
            }
        }
        return output;
    }

    private static void EncodeBlock(ReadOnlySpan<float> c, Span<byte> output)
    {
        // Mean and covariance.
        float mr = 0, mg = 0, mb = 0;
        for (int k = 0; k < 16; k++)
        {
            mr += c[k * 3];
            mg += c[k * 3 + 1];
            mb += c[k * 3 + 2];
        }
        mr /= 16; mg /= 16; mb /= 16;
        float rr = 0, rg = 0, rb = 0, gg = 0, gb = 0, bb = 0;
        for (int k = 0; k < 16; k++)
        {
            float r = c[k * 3] - mr, g = c[k * 3 + 1] - mg, b = c[k * 3 + 2] - mb;
            rr += r * r; rg += r * g; rb += r * b; gg += g * g; gb += g * b; bb += b * b;
        }
        // Principal axis by power iteration from the luminance direction.
        float ar = 0.3f, ag = 0.6f, ab = 0.1f;
        for (int i = 0; i < 6; i++)
        {
            float nr = rr * ar + rg * ag + rb * ab, ng = rg * ar + gg * ag + gb * ab, nb = rb * ar + gb * ag + bb * ab;
            float len = MathF.Sqrt(nr * nr + ng * ng + nb * nb);
            if (len < 1e-6f)
                break;
            ar = nr / len; ag = ng / len; ab = nb / len;
        }
        float lo = float.MaxValue, hi = float.MinValue;
        for (int k = 0; k < 16; k++)
        {
            float p = (c[k * 3] - mr) * ar + (c[k * 3 + 1] - mg) * ag + (c[k * 3 + 2] - mb) * ab;
            lo = Math.Min(lo, p);
            hi = Math.Max(hi, p);
        }
        float inset = (hi - lo) / 16;
        lo += inset;
        hi -= inset;
        ushort e0 = Pack565(mr + ar * hi, mg + ag * hi, mb + ab * hi);
        ushort e1 = Pack565(mr + ar * lo, mg + ag * lo, mb + ab * lo);
        if (e0 < e1)
            (e0, e1) = (e1, e0);
        BinaryPrimitives.WriteUInt16LittleEndian(output, e0);
        BinaryPrimitives.WriteUInt16LittleEndian(output[2..], e1);
        if (e0 == e1)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(output[4..], 0);
            return;
        }
        // Four-colour palette (e0 > e1): p0, p1, 2/3 p0 + 1/3 p1, 1/3 p0 + 2/3 p1.
        Span<float> palette = stackalloc float[12];
        Unpack565(e0, palette[..3]);
        Unpack565(e1, palette.Slice(3, 3));
        for (int ch = 0; ch < 3; ch++)
        {
            palette[6 + ch] = (2 * palette[ch] + palette[3 + ch]) / 3;
            palette[9 + ch] = (palette[ch] + 2 * palette[3 + ch]) / 3;
        }
        uint indices = 0;
        for (int k = 0; k < 16; k++)
        {
            int best = 0;
            float bestError = float.MaxValue;
            for (int p = 0; p < 4; p++)
            {
                float dr = c[k * 3] - palette[p * 3], dg = c[k * 3 + 1] - palette[p * 3 + 1], db = c[k * 3 + 2] - palette[p * 3 + 2];
                float error = 0.3f * dr * dr + 0.59f * dg * dg + 0.11f * db * db;
                if (error < bestError)
                {
                    bestError = error;
                    best = p;
                }
            }
            indices |= (uint)best << (2 * k);
        }
        BinaryPrimitives.WriteUInt32LittleEndian(output[4..], indices);
    }

    private static ushort Pack565(float r, float g, float b)
    {
        int ri = Math.Clamp((int)MathF.Round(r * 31 / 255), 0, 31);
        int gi = Math.Clamp((int)MathF.Round(g * 63 / 255), 0, 63);
        int bi = Math.Clamp((int)MathF.Round(b * 31 / 255), 0, 31);
        return (ushort)((ri << 11) | (gi << 5) | bi);
    }

    private static void Unpack565(ushort v, Span<float> rgb)
    {
        int r = (v >> 11) & 31, g = (v >> 5) & 63, b = v & 31;
        rgb[0] = (r << 3) | (r >> 2);
        rgb[1] = (g << 2) | (g >> 4);
        rgb[2] = (b << 3) | (b >> 2);
    }

    /// <summary>Decodes BC1 blocks back to RGBA8 (tests, previews).</summary>
    public static byte[] DecompressBc1(ReadOnlySpan<byte> bc1, int size)
    {
        int blocks = Math.Max(1, (size + 3) / 4);
        var rgba = new byte[size * size * 4];
        Span<float> palette = stackalloc float[12];
        for (int by = 0; by < blocks; by++)
        {
            for (int bx = 0; bx < blocks; bx++)
            {
                var b = bc1.Slice((by * blocks + bx) * 8, 8);
                ushort e0 = BinaryPrimitives.ReadUInt16LittleEndian(b), e1 = BinaryPrimitives.ReadUInt16LittleEndian(b[2..]);
                uint indices = BinaryPrimitives.ReadUInt32LittleEndian(b[4..]);
                Unpack565(e0, palette[..3]);
                Unpack565(e1, palette.Slice(3, 3));
                for (int ch = 0; ch < 3; ch++)
                {
                    palette[6 + ch] = e0 > e1 ? (2 * palette[ch] + palette[3 + ch]) / 3 : (palette[ch] + palette[3 + ch]) / 2;
                    palette[9 + ch] = e0 > e1 ? (palette[ch] + 2 * palette[3 + ch]) / 3 : 0;
                }
                for (int k = 0; k < 16; k++)
                {
                    int x = bx * 4 + (k & 3), y = by * 4 + (k >> 2);
                    if (x >= size || y >= size)
                        continue;
                    int p = (int)((indices >> (2 * k)) & 3);
                    int t = (y * size + x) * 4;
                    rgba[t] = (byte)palette[p * 3];
                    rgba[t + 1] = (byte)palette[p * 3 + 1];
                    rgba[t + 2] = (byte)palette[p * 3 + 2];
                    rgba[t + 3] = 255;
                }
            }
        }
        return rgba;
    }
}
