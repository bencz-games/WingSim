namespace WingSim.Engine.Graphics.Models;

/// <summary>
/// Builds the RGBA8 image of a <see cref="TextureSource"/>: decodes the base (glTF image or file; white
/// when neither), then overwrites single channels with the grey value of channel files (separate AO /
/// roughness / metallic maps → ORM, opacity → alpha), resampling them bilinearly when their size differs,
/// and flips green for DirectX normal maps. CPU only, so it runs on worker threads and in tests.
/// </summary>
public static class TextureComposer
{
    /// <param name="source">What to compose.</param>
    /// <param name="gltfImage">Encoded bytes of a glTF image by logical index.</param>
    public static MipLevel Compose(TextureSource source, Func<int, byte[]> gltfImage)
    {
        MipLevel? baseImage = null;
        if (source.GltfImage >= 0)
            baseImage = MipChainBuilder.Decode(gltfImage(source.GltfImage));
        else if (source.File is { } file)
            baseImage = MipChainBuilder.Decode(File.ReadAllBytes(file));

        var channels = new (string? File, int Channel)[] { (source.RedFile, 0), (source.GreenFile, 1), (source.BlueFile, 2), (source.AlphaFile, 3) };
        var decoded = new MipLevel?[4];
        int width = baseImage?.Width ?? 0, height = baseImage?.Height ?? 0;
        for (int c = 0; c < 4; c++)
        {
            if (channels[c].File is not { } f)
                continue;
            var img = MipChainBuilder.Decode(File.ReadAllBytes(f));
            decoded[c] = img;
            if (baseImage is null)
            {
                width = Math.Max(width, img.Width);
                height = Math.Max(height, img.Height);
            }
        }
        if (width == 0 || height == 0)
            throw new InvalidDataException($"texture source '{source}' has no image");

        byte[] rgba;
        if (baseImage is { } b)
        {
            rgba = b.Rgba;
        }
        else
        {
            rgba = new byte[width * height * 4];
            Array.Fill(rgba, (byte)255);
        }

        for (int c = 0; c < 4; c++)
        {
            if (decoded[c] is not { } img)
                continue;
            var resized = img.Width == width && img.Height == height ? img : Resize(img, width, height);
            var src = resized.Rgba;
            for (int i = 0; i < width * height; i++)
                rgba[4 * i + c] = src[4 * i]; // grey maps: R = G = B
        }

        if (source.FlipGreen)
        {
            for (int i = 0; i < width * height; i++)
                rgba[4 * i + 1] = (byte)(255 - rgba[4 * i + 1]);
        }
        return new MipLevel(width, height, rgba);
    }

    /// <summary>Bilinear resampling (texel centres aligned), used to match channel maps to the base size.</summary>
    public static MipLevel Resize(MipLevel src, int width, int height)
    {
        var dst = new byte[width * height * 4];
        var s = src.Rgba;
        int sw = src.Width, sh = src.Height;
        float sx = sw / (float)width, sy = sh / (float)height;
        Parallel.For(0, height, y =>
        {
            float fy = Math.Clamp((y + 0.5f) * sy - 0.5f, 0, sh - 1);
            int y0 = (int)fy, y1 = Math.Min(y0 + 1, sh - 1);
            float ty = fy - y0;
            for (int x = 0; x < width; x++)
            {
                float fx = Math.Clamp((x + 0.5f) * sx - 0.5f, 0, sw - 1);
                int x0 = (int)fx, x1 = Math.Min(x0 + 1, sw - 1);
                float tx = fx - x0;
                for (int c = 0; c < 4; c++)
                {
                    float top = s[(y0 * sw + x0) * 4 + c] * (1 - tx) + s[(y0 * sw + x1) * 4 + c] * tx;
                    float bottom = s[(y1 * sw + x0) * 4 + c] * (1 - tx) + s[(y1 * sw + x1) * 4 + c] * tx;
                    dst[(y * width + x) * 4 + c] = (byte)(top * (1 - ty) + bottom * ty + 0.5f);
                }
            }
        });
        return new MipLevel(width, height, dst);
    }
}
