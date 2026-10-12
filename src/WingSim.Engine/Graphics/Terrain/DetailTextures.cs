using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace WingSim.Engine.Graphics.Terrain;

/// <summary>
/// Close-range detail for the imagery material: R3's CC0 photoscans (grass; grass and soil) packed into one RGBA8
/// texture each, so the layered shader needs two samplers instead of five.
/// <list type="table">
/// <item><term>RG</term><description>tangent-space normal x, y (the soil's from its height map, Sobel)</description></item>
/// <item><term>B</term><description>ambient occlusion</description></item>
/// <item><term>A</term><description>albedo luminance ÷ its mean, × ½: a ratio, so the colour stays the satellite's and
/// the photo only adds texture (mean 1 at every distance, no colour shift where it fades)</description></item>
/// </list>
/// </summary>
internal static class DetailTextures
{
    private const int Size = 1024;

    public static (Texture2D Grass, Texture2D Soil) Create(GraphicsDevice device, Func<string, Texture2D> load)
    {
        var grassAlbedo = Read(load("grass_albedo"));
        var grassNormal = Read(load("grass_n"));
        var grassOrh = Read(load("grass_orh"));
        var soilAlbedo = Read(load("grassdirt_albedo"));
        var soilOrh = Read(load("grassdirt_orh"));

        var grass = new Color[Size * Size];
        var soil = new Color[Size * Size];
        Pack(grassAlbedo, grass, (i, j, k) => (Sample(grassNormal, i, j).R, Sample(grassNormal, i, j).G, Sample(grassOrh, i, j).R));
        Pack(soilAlbedo, soil, (i, j, k) =>
        {
            // Normal from the height map: central differences, ~3 cm of relief per unit of height over 3.2 m.
            float hx = Sample(soilOrh, i + 1, j).B - Sample(soilOrh, i - 1, j).B;
            float hy = Sample(soilOrh, i, j + 1).B - Sample(soilOrh, i, j - 1).B;
            const float strength = 3.0f;
            var n = Vector3.Normalize(new Vector3(-hx * strength / 255f, hy * strength / 255f, 1));
            return ((byte)Math.Clamp((n.X * 0.5f + 0.5f) * 255, 0, 255), (byte)Math.Clamp((n.Y * 0.5f + 0.5f) * 255, 0, 255), Sample(soilOrh, i, j).R);
        });
        return (Upload(device, grass), Upload(device, soil));
    }

    private sealed class Image(Color[] pixels, int size)
    {
        public readonly Color[] Pixels = pixels;
        public readonly int Size = size;
    }

    /// <summary>Level 0 of a content texture as colours (the content pipeline ships the photos as DXT1/DXT5).</summary>
    private static Image Read(Texture2D texture)
    {
        var pixels = new Color[texture.Width * texture.Height];
        if (texture.Format == SurfaceFormat.Color)
        {
            texture.GetData(pixels);
            return new Image(pixels, texture.Width);
        }
        int blockBytes = texture.Format switch
        {
            SurfaceFormat.Dxt1 => 8,
            SurfaceFormat.Dxt5 => 16,
            _ => throw new NotSupportedException($"Detail source texture format {texture.Format}."),
        };
        var data = new byte[(texture.Width + 3) / 4 * ((texture.Height + 3) / 4) * blockBytes];
        texture.GetData(data);
        byte[] rgba;
        if (blockBytes == 8)
        {
            rgba = TextureCompression.DecompressBc1(data, texture.Width);
        }
        else
        {
            // BC3: an 8-byte alpha block, then a BC1 colour block (always four-colour).
            int blocks = (texture.Width + 3) / 4 * ((texture.Height + 3) / 4);
            var colour = new byte[blocks * 8];
            for (int b = 0; b < blocks; b++)
                Array.Copy(data, b * 16 + 8, colour, b * 8, 8);
            rgba = TextureCompression.DecompressBc1(colour, texture.Width);
        }
        for (int k = 0; k < pixels.Length; k++)
            pixels[k] = new Color(rgba[k * 4], rgba[k * 4 + 1], rgba[k * 4 + 2], (byte)255);
        return new Image(pixels, texture.Width);
    }

    /// <summary>Texel of an image at the detail grid's (i, j), wrapping (images may be 1024² or 2048²).</summary>
    private static Color Sample(Image image, int i, int j)
    {
        int scale = image.Size / Size;
        int x = ((i % Size) + Size) % Size * scale, y = ((j % Size) + Size) % Size * scale;
        return image.Pixels[y * image.Size + x];
    }

    private static void Pack(Image albedo, Color[] output, Func<int, int, int, (byte X, byte Y, byte Ao)> normal)
    {
        var luminance = new float[Size * Size];
        double mean = 0;
        int scale = albedo.Size / Size;
        for (int j = 0; j < Size; j++)
        {
            for (int i = 0; i < Size; i++)
            {
                // Box-average the albedo down to the detail grid, in linear light.
                double sum = 0;
                for (int b = 0; b < scale; b++)
                {
                    for (int a = 0; a < scale; a++)
                    {
                        var c = albedo.Pixels[(j * scale + b) * albedo.Size + i * scale + a];
                        sum += 0.2126 * Linear(c.R) + 0.7152 * Linear(c.G) + 0.0722 * Linear(c.B);
                    }
                }
                luminance[j * Size + i] = (float)(sum / (scale * scale));
                mean += luminance[j * Size + i];
            }
        }
        mean /= Size * Size;
        for (int j = 0; j < Size; j++)
        {
            for (int i = 0; i < Size; i++)
            {
                int k = j * Size + i;
                var (nx, ny, ao) = normal(i, j, k);
                byte ratio = (byte)Math.Clamp(Math.Round(luminance[k] / mean * 0.5 * 255), 0, 255);
                output[k] = new Color(nx, ny, ao, ratio);
            }
        }
    }

    private static double Linear(byte v)
    {
        double s = v / 255.0;
        return s <= 0.04045 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
    }

    private static Texture2D Upload(GraphicsDevice device, Color[] level0)
    {
        var texture = new Texture2D(device, Size, Size, true, SurfaceFormat.Color);
        var bytes = new byte[level0.Length * 4];
        for (int k = 0; k < level0.Length; k++)
        {
            bytes[k * 4] = level0[k].R;
            bytes[k * 4 + 1] = level0[k].G;
            bytes[k * 4 + 2] = level0[k].B;
            bytes[k * 4 + 3] = level0[k].A;
        }
        int size = Size;
        for (int level = 0; level < texture.LevelCount; level++)
        {
            texture.SetData(level, null, bytes, 0, bytes.Length);
            if (size == 1)
                break;
            bytes = TextureCompression.Downsample(bytes, size);
            size /= 2;
        }
        return texture;
    }
}
