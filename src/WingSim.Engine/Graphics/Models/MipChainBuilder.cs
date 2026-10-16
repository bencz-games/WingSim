using System.Numerics;
using StbImageSharp;

namespace WingSim.Engine.Graphics.Models;

/// <summary>One level of a mip chain: tightly packed RGBA8 rows.</summary>
public readonly record struct MipLevel(int Width, int Height, byte[] Rgba);

/// <summary>
/// Decodes embedded PNG/JPEG images and builds full mip chains on the CPU: every level is block-compressed on the CPU
/// at load (<see cref="BlockCompressor"/>), MonoGame's API generates mips only for render targets, and the colour maps
/// are filtered in linear light and stored encoded (the shaders decode them), as the textures of the rest of the scene
/// are. Each
/// <see cref="TextureKind"/> is filtered the way it is interpreted:
/// <list type="bullet">
/// <item><b>sRGB colour</b>: averaged in linear light (decode → box filter → exact sRGB encode); averaging
/// the encoded values would darken every minified edge between light and dark paint.</item>
/// <item><b>Linear data</b>: plain box filter.</item>
/// <item><b>Normal maps</b>: the unit normals of the full-resolution map are averaged without renormalising;
/// the shortening of that mean, |n̄| = r, measures how much the normals disagree inside the texel footprint.
/// Each level stores the renormalised direction in RGB and the equivalent GGX roughness widening in A:
/// fitting a von Mises–Fisher lobe, κ = r(3 − r²)/(1 − r²) (Banerjee et al. 2005), whose per-axis slope
/// variance 1/κ adds α² += 2/κ (Toksvig 2005; Han et al. 2007). glTF ignores the alpha of normal maps, so
/// the channel is free. Level 0 stores 0: its texels are single normals.</item>
/// </list>
/// </summary>
public static class MipChainBuilder
{
    /// <summary>α² widening that A = 1 encodes in a normal map's alpha channel (shader: Material.fxh).</summary>
    public const float NormalVarianceRange = 0.25f;

    private static readonly float[] SrgbToLinearLut = BuildDecodeLut();
    private const int EncodeLutSize = 16384;
    private static readonly byte[] LinearToSrgbLut = BuildEncodeLut();

    /// <summary>Decodes a PNG or JPEG (any channel count, 8 or 16 bit) into RGBA8.</summary>
    public static MipLevel Decode(byte[] encoded)
    {
        var image = ImageResult.FromMemory(encoded, ColorComponents.RedGreenBlueAlpha);
        return new MipLevel(image.Width, image.Height, image.Data);
    }

    /// <summary>Number of levels MonoGame allocates for a mipmapped texture of this size.</summary>
    public static int LevelCount(int width, int height)
    {
        int levels = 1;
        for (int size = Math.Max(width, height); size > 1; size >>= 1)
            levels++;
        return levels;
    }

    /// <summary>Builds the full chain down to 1×1. Level 0 is <paramref name="top"/> (normal maps: renormalised copy).</summary>
    public static MipLevel[] Build(MipLevel top, TextureKind kind)
    {
        var levels = new MipLevel[LevelCount(top.Width, top.Height)];
        if (kind == TextureKind.Normal)
        {
            BuildNormal(top, levels);
            return levels;
        }
        levels[0] = top;
        for (int i = 1; i < levels.Length; i++)
            levels[i] = Downsample(levels[i - 1], kind == TextureKind.SrgbColor);
        return levels;
    }

    /// <summary>Exact sRGB electro-optical transfer function (IEC 61966-2-1), encoded value in [0, 1].</summary>
    public static float SrgbToLinear(float c) => c <= 0.04045f ? c / 12.92f : MathF.Pow((c + 0.055f) / 1.055f, 2.4f);

    /// <summary>Inverse of <see cref="SrgbToLinear"/>.</summary>
    public static float LinearToSrgb(float l) => l <= 0.0031308f ? l * 12.92f : 1.055f * MathF.Pow(l, 1f / 2.4f) - 0.055f;

    /// <summary>α² widening for a mean of unit normals of length <paramref name="r"/> (see the class remarks).</summary>
    public static float NormalVariance(float r)
    {
        if (r >= 0.9999f)
            return 0f;
        r = Math.Max(r, 0f);
        float kappa = r * (3f - r * r) / (1f - r * r);
        return kappa <= 2f / NormalVarianceRange ? NormalVarianceRange : 2f / kappa;
    }

    private static MipLevel Downsample(MipLevel src, bool srgb)
    {
        int w = Math.Max(1, src.Width >> 1), h = Math.Max(1, src.Height >> 1);
        var dst = new byte[w * h * 4];
        var s = src.Rgba;
        int sw = src.Width, sh = src.Height;
        Parallel.For(0, h, y =>
        {
            int y0 = Math.Min(2 * y, sh - 1), y1 = Math.Min(2 * y + 1, sh - 1);
            for (int x = 0; x < w; x++)
            {
                int x0 = Math.Min(2 * x, sw - 1), x1 = Math.Min(2 * x + 1, sw - 1);
                int a = (y0 * sw + x0) * 4, b = (y0 * sw + x1) * 4, c = (y1 * sw + x0) * 4, d = (y1 * sw + x1) * 4;
                int o = (y * w + x) * 4;
                for (int ch = 0; ch < 3; ch++)
                {
                    if (srgb)
                    {
                        float l = 0.25f * (SrgbToLinearLut[s[a + ch]] + SrgbToLinearLut[s[b + ch]] + SrgbToLinearLut[s[c + ch]] + SrgbToLinearLut[s[d + ch]]);
                        dst[o + ch] = LinearToSrgbLut[(int)(l * (EncodeLutSize - 1) + 0.5f)];
                    }
                    else
                    {
                        dst[o + ch] = (byte)((s[a + ch] + s[b + ch] + s[c + ch] + s[d + ch] + 2) >> 2);
                    }
                }
                dst[o + 3] = (byte)((s[a + 3] + s[b + 3] + s[c + 3] + s[d + 3] + 2) >> 2); // alpha is linear coverage
            }
        });
        return new MipLevel(w, h, dst);
    }

    private static void BuildNormal(MipLevel top, MipLevel[] levels)
    {
        int w = top.Width, h = top.Height;
        // Level 0: decoded unit normals (8-bit quantisation leaves them slightly off unit length).
        var mean = new Vector3[w * h];
        var bytes = new byte[w * h * 4];
        var src = top.Rgba;
        Parallel.For(0, h, y =>
        {
            for (int x = 0; x < w; x++)
            {
                int i = y * w + x;
                var n = new Vector3(src[4 * i] / 127.5f - 1f, src[4 * i + 1] / 127.5f - 1f, src[4 * i + 2] / 127.5f - 1f);
                float len = n.Length();
                n = len > 1e-6f ? n / len : Vector3.UnitZ;
                mean[i] = n;
                Store(bytes, i, n, 0f);
            }
        });
        levels[0] = new MipLevel(w, h, bytes);

        for (int level = 1; level < levels.Length; level++)
        {
            int pw = w, ph = h;
            var prev = mean;
            w = Math.Max(1, w >> 1);
            h = Math.Max(1, h >> 1);
            var next = new Vector3[w * h];
            var data = new byte[w * h * 4];
            int cw = w;
            Parallel.For(0, h, y =>
            {
                int y0 = Math.Min(2 * y, ph - 1), y1 = Math.Min(2 * y + 1, ph - 1);
                for (int x = 0; x < cw; x++)
                {
                    int x0 = Math.Min(2 * x, pw - 1), x1 = Math.Min(2 * x + 1, pw - 1);
                    var m = 0.25f * (prev[y0 * pw + x0] + prev[y0 * pw + x1] + prev[y1 * pw + x0] + prev[y1 * pw + x1]);
                    int i = y * cw + x;
                    next[i] = m;
                    float r = m.Length();
                    Store(data, i, r > 1e-6f ? m / r : Vector3.UnitZ, NormalVariance(r));
                }
            });
            mean = next;
            levels[level] = new MipLevel(w, h, data);
        }
    }

    private static void Store(byte[] data, int i, Vector3 n, float variance)
    {
        data[4 * i] = ToByte(n.X * 0.5f + 0.5f);
        data[4 * i + 1] = ToByte(n.Y * 0.5f + 0.5f);
        data[4 * i + 2] = ToByte(n.Z * 0.5f + 0.5f);
        data[4 * i + 3] = ToByte(variance / NormalVarianceRange);
    }

    private static byte ToByte(float v) => (byte)Math.Clamp((int)(v * 255f + 0.5f), 0, 255);

    private static float[] BuildDecodeLut()
    {
        var lut = new float[256];
        for (int i = 0; i < 256; i++)
            lut[i] = SrgbToLinear(i / 255f);
        return lut;
    }

    private static byte[] BuildEncodeLut()
    {
        var lut = new byte[EncodeLutSize];
        for (int i = 0; i < EncodeLutSize; i++)
            lut[i] = ToByte(LinearToSrgb(i / (float)(EncodeLutSize - 1)));
        return lut;
    }
}
