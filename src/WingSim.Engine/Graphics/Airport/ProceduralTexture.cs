using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace WingSim.Engine.Graphics.Airport;

/// <summary>
/// Small textures computed once at load (building facades, airport furniture): supersampled from a function and
/// mipmapped by box filtering in linear light, optionally with an alpha mask whose coverage is kept through the mips
/// (so a chain-link fence thins out with distance instead of vanishing at the first mip where its wires average
/// below the alpha cut-off).
/// </summary>
internal static class ProceduralTexture
{
    public static double Frac(double x) => x - Math.Floor(x);

    /// <summary>Linear colour of an sRGB byte triple.</summary>
    public static Vector3 Srgb(int r, int g, int b) => new(Linear(r), Linear(g), Linear(b));

    public static float Linear(int c)
    {
        double x = c / 255.0;
        return (float)(x <= 0.04045 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4));
    }

    private static byte Encode(float linear, bool srgb)
    {
        double x = Math.Clamp(linear, 0, 1);
        if (srgb)
            x = x <= 0.0031308 ? x * 12.92 : 1.055 * Math.Pow(x, 1 / 2.4) - 0.055;
        return (byte)Math.Round(x * 255);
    }

    /// <summary>
    /// An opaque texture from a function of (x, f) ∈ [0, 1)² (f from the bottom of the tile up), 4× supersampled.
    /// <paramref name="srgb"/>: the values are linear colours stored sRGB-encoded (base colour, emissive); otherwise
    /// data stored as is (metallic-roughness, normals).
    /// </summary>
    public static Texture2D Create(GraphicsDevice device, int width, int height, bool srgb, Func<double, double, Vector3> texel) =>
        Create(device, width, height, srgb, (x, f) => new Vector4(texel(x, f), 1), alphaCutoff: -1);

    /// <summary>
    /// A texture with alpha from a function of (x, f). With <paramref name="alphaCutoff"/> ≥ 0 each mip's alpha is
    /// rescaled so the share of texels at or above the cut-off stays that of the full-resolution level (Castaño,
    /// "Computing alpha mipmaps", 2010).
    /// </summary>
    public static Texture2D Create(GraphicsDevice device, int width, int height, bool srgb, Func<double, double, Vector4> texel, float alphaCutoff)
    {
        ArgumentNullException.ThrowIfNull(texel);
        var level = new Vector4[width * height];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                var sum = Vector4.Zero;
                for (int sy = 0; sy < 2; sy++)
                {
                    for (int sx = 0; sx < 2; sx++)
                        sum += texel((x + 0.25 + 0.5 * sx) / width, 1 - (y + 0.25 + 0.5 * sy) / height);
                }
                level[y * width + x] = sum * 0.25f;
            }
        }
        double coverage = alphaCutoff >= 0 ? Coverage(level, alphaCutoff, 1) : 0;
        var texture = new Texture2D(device, width, height, true, SurfaceFormat.Color);
        int w = width, h = height;
        for (int mip = 0; mip < texture.LevelCount; mip++)
        {
            float scale = mip > 0 && alphaCutoff >= 0 ? CoverageScale(level, alphaCutoff, coverage) : 1;
            var bytes = new Color[w * h];
            for (int i = 0; i < bytes.Length; i++)
            {
                var c = level[i];
                bytes[i] = new Color(Encode(c.X, srgb), Encode(c.Y, srgb), Encode(c.Z, srgb), Encode(c.W * scale, false));
            }
            texture.SetData(mip, null, bytes, 0, bytes.Length);
            if (mip == texture.LevelCount - 1)
                break;
            int nw = Math.Max(1, w / 2), nh = Math.Max(1, h / 2);
            var next = new Vector4[nw * nh];
            for (int y = 0; y < nh; y++)
            {
                for (int x = 0; x < nw; x++)
                {
                    int x0 = Math.Min(2 * x, w - 1), x1 = Math.Min(2 * x + 1, w - 1);
                    int y0 = Math.Min(2 * y, h - 1), y1 = Math.Min(2 * y + 1, h - 1);
                    next[y * nw + x] = (level[y0 * w + x0] + level[y0 * w + x1] + level[y1 * w + x0] + level[y1 * w + x1]) * 0.25f;
                }
            }
            level = next;
            w = nw;
            h = nh;
        }
        return texture;
    }

    /// <summary>Share of texels whose alpha × <paramref name="scale"/> reaches the cut-off.</summary>
    public static double Coverage(Vector4[] level, float cutoff, float scale)
    {
        int n = 0;
        foreach (var c in level)
        {
            if (c.W * scale >= cutoff)
                n++;
        }
        return (double)n / level.Length;
    }

    /// <summary>The alpha scale (bisection over 0.25–16) that brings a level's coverage closest to <paramref name="target"/>.</summary>
    public static float CoverageScale(Vector4[] level, float cutoff, double target)
    {
        float lo = 0.25f, hi = 16f;
        for (int i = 0; i < 20; i++)
        {
            float mid = 0.5f * (lo + hi);
            if (Coverage(level, cutoff, mid) < target)
                lo = mid;
            else
                hi = mid;
        }
        return 0.5f * (lo + hi);
    }
}
