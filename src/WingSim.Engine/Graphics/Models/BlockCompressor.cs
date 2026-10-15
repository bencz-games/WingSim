namespace WingSim.Engine.Graphics.Models;

/// <summary>
/// CPU encoder of the GPU block-compression formats MonoGame exposes (BC1 = DXT1, BC3 = DXT5), used at model load for
/// packages that ask for it (<c>model.json</c> <c>textureCompression: "bc"</c>, research 14 E1 §3.2): the package keeps
/// small PNG/JPEG images and the GPU holds 4–8× less (a 4096² colour map with mips: 89 MB as RGBA8, 11 MB as BC1).
/// <para>
/// Colour endpoints by range fit along the principal axis of the block (power iteration on the 3×3 covariance, the
/// classic "PCA" fit of Waveren 2006 / stb_dxt), inset by 1/16 of the range, then one least-squares refinement of the
/// endpoints for the chosen indices (Castaño 2007); indices by nearest palette colour. A block that is (nearly) one colour
/// is also tried as that colour at 2/3 between two endpoints chosen per channel (the "optimal single colour" tables of
/// stb_dxt, after Ryg 2008), and the encoding with the smaller error wins: the plain 5:6:5 rounding of a dark grey tints
/// it (R and B step by 8 levels, G by 4), which showed as pink, green and blue squares on the A320's flight-deck floor
/// (R-FIX item 8). Alpha (BC3) by the min/max range
/// with eight interpolated levels. The colour is encoded in the stored encoding (sRGB values for colour maps: the shader
/// decodes after filtering, as with the uncompressed textures). Deterministic and allocation-free per block; blocks run
/// in parallel by row.
/// </para>
/// </summary>
public static class BlockCompressor
{
    /// <summary>Bytes of one BC1 block (4×4 texels).</summary>
    public const int Bc1BlockBytes = 8;

    /// <summary>Bytes of one BC3 block.</summary>
    public const int Bc3BlockBytes = 16;

    /// <summary>Whether a texture of this size can be block-compressed here (every level a whole number of blocks at the top).</summary>
    public static bool Supports(int width, int height) => width >= 4 && height >= 4 && width % 4 == 0 && height % 4 == 0;

    /// <summary>Whether any texel of an RGBA8 image is not fully opaque (BC3 then, else BC1).</summary>
    public static bool HasAlpha(ReadOnlySpan<byte> rgba)
    {
        for (int i = 3; i < rgba.Length; i += 4)
        {
            if (rgba[i] != 255)
                return true;
        }
        return false;
    }

    /// <summary>Encodes one RGBA8 level as BC1 (<paramref name="alpha"/> false) or BC3. Levels below 4 texels pad by clamping.</summary>
    public static byte[] Encode(MipLevel level, bool alpha)
    {
        int bw = Math.Max(1, (level.Width + 3) / 4), bh = Math.Max(1, (level.Height + 3) / 4);
        int blockBytes = alpha ? Bc3BlockBytes : Bc1BlockBytes;
        var output = new byte[bw * bh * blockBytes];
        var src = level.Rgba;
        int w = level.Width, h = level.Height;
        Parallel.For(0, bh, by =>
        {
            Span<byte> block = stackalloc byte[64];
            for (int bx = 0; bx < bw; bx++)
            {
                for (int y = 0; y < 4; y++)
                {
                    int sy = Math.Min(by * 4 + y, h - 1);
                    for (int x = 0; x < 4; x++)
                    {
                        int sx = Math.Min(bx * 4 + x, w - 1);
                        int s = (sy * w + sx) * 4;
                        int d = (y * 4 + x) * 4;
                        block[d] = src[s];
                        block[d + 1] = src[s + 1];
                        block[d + 2] = src[s + 2];
                        block[d + 3] = src[s + 3];
                    }
                }
                var dst = output.AsSpan((by * bw + bx) * blockBytes, blockBytes);
                if (alpha)
                {
                    EncodeAlpha(block, dst[..8]);
                    EncodeColor(block, dst[8..]);
                }
                else
                {
                    EncodeColor(block, dst);
                }
            }
        });
        return output;
    }

    // Per 8-bit value, the 5-bit (6-bit) endpoint pair whose 2/3 : 1/3 blend decodes closest to it.
    private static readonly (byte A, byte B)[] Single5 = SingleColorTable(5), Single6 = SingleColorTable(6);

    private static (byte A, byte B)[] SingleColorTable(int bits)
    {
        int levels = 1 << bits;
        var table = new (byte A, byte B)[256];
        for (int v = 0; v < 256; v++)
        {
            int bestError = int.MaxValue;
            for (int a = 0; a < levels; a++)
            {
                int ea = Expand(a, bits);
                for (int b = 0; b < levels; b++)
                {
                    int eb = Expand(b, bits);
                    int error = Math.Abs((2 * ea + eb + 1) / 3 - v) * 256 + Math.Abs(ea - eb);   // then the closer pair
                    if (error < bestError)
                    {
                        bestError = error;
                        table[v] = ((byte)a, (byte)b);
                    }
                }
            }
        }
        return table;
    }

    private static int Expand(int value, int bits) => bits == 5 ? (value << 3) | (value >> 2) : (value << 2) | (value >> 4);

    /// <summary>BC1 colour block (always the four-colour mode).</summary>
    private static void EncodeColor(ReadOnlySpan<byte> block, Span<byte> dst)
    {
        Span<byte> pca = stackalloc byte[8];
        EncodeColorPca(block, pca);
        // The block's mean colour at 2/3 between per-channel optimal endpoints: exact to a level for a flat block.
        int mr = 0, mg = 0, mb = 0;
        for (int i = 0; i < 16; i++)
        {
            mr += block[4 * i];
            mg += block[4 * i + 1];
            mb += block[4 * i + 2];
        }
        mr = (mr + 8) / 16; mg = (mg + 8) / 16; mb = (mb + 8) / 16;
        ushort a = (ushort)((Single5[mr].A << 11) | (Single6[mg].A << 5) | Single5[mb].A);
        ushort b = (ushort)((Single5[mr].B << 11) | (Single6[mg].B << 5) | Single5[mb].B);
        Span<byte> single = stackalloc byte[8];
        int index = 2;   // 2/3 a + 1/3 b
        if (a < b)
        {
            (a, b) = (b, a);
            index = 3;   // the same blend with the endpoints swapped
        }
        else if (a == b)
        {
            index = 0;
        }
        single[0] = (byte)a; single[1] = (byte)(a >> 8);
        single[2] = (byte)b; single[3] = (byte)(b >> 8);
        byte row = (byte)(index | (index << 2) | (index << 4) | (index << 6));
        for (int k = 4; k < 8; k++)
            single[k] = row;
        (BlockError(block, single) < BlockError(block, pca) ? single : pca).CopyTo(dst);
    }

    // Weighted squared error of a BC1 colour block against the source texels (the index search's weights).
    private static int BlockError(ReadOnlySpan<byte> block, ReadOnlySpan<byte> encoded)
    {
        ushort c0 = (ushort)(encoded[0] | (encoded[1] << 8)), c1 = (ushort)(encoded[2] | (encoded[3] << 8));
        Span<int> pal = stackalloc int[12];
        Unpack565(c0, pal[..3]);
        Unpack565(c1, pal.Slice(3, 3));
        for (int c = 0; c < 3; c++)
        {
            pal[6 + c] = c0 > c1 ? (2 * pal[c] + pal[3 + c] + 1) / 3 : (pal[c] + pal[3 + c]) / 2;
            pal[9 + c] = c0 > c1 ? (pal[c] + 2 * pal[3 + c] + 1) / 3 : 0;
        }
        int error = 0;
        for (int i = 0; i < 16; i++)
        {
            int k = (encoded[4 + i / 4] >> (2 * (i % 4))) & 3;
            int dr = block[4 * i] - pal[3 * k], dg = block[4 * i + 1] - pal[3 * k + 1], db = block[4 * i + 2] - pal[3 * k + 2];
            error += 3 * dr * dr + 4 * dg * dg + 2 * db * db;
        }
        return error;
    }

    /// <summary>BC1 colour block by the principal-axis fit (always the four-colour mode).</summary>
    private static void EncodeColorPca(ReadOnlySpan<byte> block, Span<byte> dst)
    {
        // Mean and covariance.
        float mr = 0, mg = 0, mb = 0;
        for (int i = 0; i < 16; i++)
        {
            mr += block[4 * i];
            mg += block[4 * i + 1];
            mb += block[4 * i + 2];
        }
        mr /= 16; mg /= 16; mb /= 16;
        float crr = 0, crg = 0, crb = 0, cgg = 0, cgb = 0, cbb = 0;
        for (int i = 0; i < 16; i++)
        {
            float r = block[4 * i] - mr, g = block[4 * i + 1] - mg, b = block[4 * i + 2] - mb;
            crr += r * r; crg += r * g; crb += r * b; cgg += g * g; cgb += g * b; cbb += b * b;
        }
        // Principal axis by power iteration from the (1, 1, 1) direction.
        float ar = 1, ag = 1, ab = 1;
        for (int k = 0; k < 6; k++)
        {
            float nr = crr * ar + crg * ag + crb * ab;
            float ng = crg * ar + cgg * ag + cgb * ab;
            float nb = crb * ar + cgb * ag + cbb * ab;
            float len = MathF.Sqrt(nr * nr + ng * ng + nb * nb);
            if (len < 1e-6f)
                break;
            ar = nr / len; ag = ng / len; ab = nb / len;
        }
        float tMin = float.MaxValue, tMax = float.MinValue;
        for (int i = 0; i < 16; i++)
        {
            float t = (block[4 * i] - mr) * ar + (block[4 * i + 1] - mg) * ag + (block[4 * i + 2] - mb) * ab;
            tMin = Math.Min(tMin, t);
            tMax = Math.Max(tMax, t);
        }
        float inset = (tMax - tMin) / 16f;
        tMin += inset;
        tMax -= inset;
        Span<float> e0 = stackalloc float[3];
        Span<float> e1 = stackalloc float[3];
        e0[0] = mr + ar * tMax; e0[1] = mg + ag * tMax; e0[2] = mb + ab * tMax;
        e1[0] = mr + ar * tMin; e1[1] = mg + ag * tMin; e1[2] = mb + ab * tMin;

        Span<byte> indices = stackalloc byte[16];
        ushort c0 = To565(e0), c1 = To565(e1);
        ChooseIndices(block, c0, c1, indices);
        // One least-squares refinement of the endpoints for these indices (weights 1, 2/3, 1/3, 0 on e0).
        Refine(block, indices, e0, e1);
        ushort r0 = To565(e0), r1 = To565(e1);
        if (r0 != r1 || c0 == c1)
        {
            c0 = r0;
            c1 = r1;
        }
        if (c0 < c1)
            (c0, c1) = (c1, c0);
        if (c0 == c1)
        {
            indices.Clear();
        }
        else
        {
            ChooseIndices(block, c0, c1, indices);
        }
        dst[0] = (byte)c0; dst[1] = (byte)(c0 >> 8);
        dst[2] = (byte)c1; dst[3] = (byte)(c1 >> 8);
        for (int row = 0; row < 4; row++)
        {
            int bits = 0;
            for (int x = 0; x < 4; x++)
                bits |= indices[row * 4 + x] << (2 * x);
            dst[4 + row] = (byte)bits;
        }
    }

    private static void ChooseIndices(ReadOnlySpan<byte> block, ushort c0, ushort c1, Span<byte> indices)
    {
        Span<int> pal = stackalloc int[12];
        Unpack565(c0, pal[..3]);
        Unpack565(c1, pal.Slice(3, 3));
        for (int c = 0; c < 3; c++)
        {
            pal[6 + c] = (2 * pal[c] + pal[3 + c] + 1) / 3;
            pal[9 + c] = (pal[c] + 2 * pal[3 + c] + 1) / 3;
        }
        // Palette order in the block: 0 = c0, 1 = c1, 2 = 2/3 c0 + 1/3 c1, 3 = 1/3 c0 + 2/3 c1.
        for (int i = 0; i < 16; i++)
        {
            int best = 0, bestError = int.MaxValue;
            for (int k = 0; k < 4; k++)
            {
                int dr = block[4 * i] - pal[3 * k], dg = block[4 * i + 1] - pal[3 * k + 1], db = block[4 * i + 2] - pal[3 * k + 2];
                int error = 3 * dr * dr + 4 * dg * dg + 2 * db * db;   // rough luminance weighting
                if (error < bestError)
                {
                    bestError = error;
                    best = k;
                }
            }
            indices[i] = (byte)best;
        }
    }

    private static void Refine(ReadOnlySpan<byte> block, ReadOnlySpan<byte> indices, Span<float> e0, Span<float> e1)
    {
        // Minimise Σ |w_i e0 + (1 − w_i) e1 − p_i|² over e0, e1 (2×2 normal equations per channel).
        float aa = 0, ab = 0, bb = 0;
        Span<float> ap = stackalloc float[3];
        Span<float> bp = stackalloc float[3];
        for (int i = 0; i < 16; i++)
        {
            float w = indices[i] switch { 0 => 1f, 1 => 0f, 2 => 2f / 3f, _ => 1f / 3f };
            float v = 1f - w;
            aa += w * w; ab += w * v; bb += v * v;
            for (int c = 0; c < 3; c++)
            {
                ap[c] += w * block[4 * i + c];
                bp[c] += v * block[4 * i + c];
            }
        }
        float det = aa * bb - ab * ab;
        if (Math.Abs(det) < 1e-6f)
            return;
        for (int c = 0; c < 3; c++)
        {
            e0[c] = (bb * ap[c] - ab * bp[c]) / det;
            e1[c] = (aa * bp[c] - ab * ap[c]) / det;
        }
    }

    private static ushort To565(ReadOnlySpan<float> c)
    {
        int r = Math.Clamp((int)MathF.Round(c[0] * 31f / 255f), 0, 31);
        int g = Math.Clamp((int)MathF.Round(c[1] * 63f / 255f), 0, 63);
        int b = Math.Clamp((int)MathF.Round(c[2] * 31f / 255f), 0, 31);
        return (ushort)((r << 11) | (g << 5) | b);
    }

    private static void Unpack565(ushort c, Span<int> rgb)
    {
        int r = (c >> 11) & 31, g = (c >> 5) & 63, b = c & 31;
        rgb[0] = (r << 3) | (r >> 2);
        rgb[1] = (g << 2) | (g >> 4);
        rgb[2] = (b << 3) | (b >> 2);
    }

    /// <summary>BC3 alpha block: eight-level mode between the block's min and max alpha.</summary>
    private static void EncodeAlpha(ReadOnlySpan<byte> block, Span<byte> dst)
    {
        int lo = 255, hi = 0;
        for (int i = 0; i < 16; i++)
        {
            lo = Math.Min(lo, block[4 * i + 3]);
            hi = Math.Max(hi, block[4 * i + 3]);
        }
        dst[0] = (byte)hi;
        dst[1] = (byte)lo;
        ulong bits = 0;
        if (hi != lo)
        {
            Span<int> levels = stackalloc int[8];
            levels[0] = hi;
            levels[1] = lo;
            for (int k = 1; k < 7; k++)
                levels[k + 1] = ((7 - k) * hi + k * lo + 3) / 7;
            for (int i = 0; i < 16; i++)
            {
                int a = block[4 * i + 3], best = 0, bestError = int.MaxValue;
                for (int k = 0; k < 8; k++)
                {
                    int e = Math.Abs(levels[k] - a);
                    if (e < bestError)
                    {
                        bestError = e;
                        best = k;
                    }
                }
                bits |= (ulong)best << (3 * i);
            }
        }
        for (int k = 0; k < 6; k++)
            dst[2 + k] = (byte)(bits >> (8 * k));
    }

    /// <summary>Decodes a BC1 or BC3 level back to RGBA8 (tests and diagnostics).</summary>
    public static byte[] Decode(byte[] data, int width, int height, bool alpha)
    {
        int bw = Math.Max(1, (width + 3) / 4), bh = Math.Max(1, (height + 3) / 4);
        int blockBytes = alpha ? Bc3BlockBytes : Bc1BlockBytes;
        var rgba = new byte[width * height * 4];
        Span<int> pal = stackalloc int[12];
        Span<int> alphas = stackalloc int[8];
        for (int by = 0; by < bh; by++)
        {
            for (int bx = 0; bx < bw; bx++)
            {
                var b = data.AsSpan((by * bw + bx) * blockBytes, blockBytes);
                var c = alpha ? b[8..] : b;
                ushort c0 = (ushort)(c[0] | (c[1] << 8)), c1 = (ushort)(c[2] | (c[3] << 8));
                Unpack565(c0, pal[..3]);
                Unpack565(c1, pal.Slice(3, 3));
                for (int k = 0; k < 3; k++)
                {
                    pal[6 + k] = c0 > c1 ? (2 * pal[k] + pal[3 + k] + 1) / 3 : (pal[k] + pal[3 + k]) / 2;
                    pal[9 + k] = c0 > c1 ? (pal[k] + 2 * pal[3 + k] + 1) / 3 : 0;
                }
                ulong abits = 0;
                if (alpha)
                {
                    alphas[0] = b[0];
                    alphas[1] = b[1];
                    for (int k = 1; k < 7; k++)
                        alphas[k + 1] = b[0] > b[1] ? ((7 - k) * b[0] + k * b[1] + 3) / 7 : k < 5 ? ((5 - k) * b[0] + k * b[1] + 2) / 5 : k == 5 ? 0 : 255;
                    for (int k = 0; k < 6; k++)
                        abits |= (ulong)b[2 + k] << (8 * k);
                }
                for (int y = 0; y < 4; y++)
                {
                    for (int x = 0; x < 4; x++)
                    {
                        int px = bx * 4 + x, py = by * 4 + y;
                        if (px >= width || py >= height)
                            continue;
                        int idx = (c[4 + y] >> (2 * x)) & 3;
                        int o = (py * width + px) * 4;
                        rgba[o] = (byte)pal[3 * idx];
                        rgba[o + 1] = (byte)pal[3 * idx + 1];
                        rgba[o + 2] = (byte)pal[3 * idx + 2];
                        rgba[o + 3] = alpha ? (byte)alphas[(int)((abits >> (3 * (y * 4 + x))) & 7)] : (byte)255;
                    }
                }
            }
        }
        return rgba;
    }
}
