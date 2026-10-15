using Microsoft.Xna.Framework;

namespace WingSim.Engine.Graphics;

/// <summary>
/// Regression check for temporal ghosting over a smooth background (<c>--check-ghosts</c>, with <c>--dump-frames</c>):
/// a clear sky, a cloud base or a fog bank is smooth at the scale of a few pixels, so any background pixel far from
/// every surface that stands out of its neighbourhood is something the TAA history kept that is no longer there, such
/// as the dotted trails a rolling aircraft left when moving-object history survived on sky pixels, or the blocky ghost
/// it left on clouds. Background is read from the frame's linear depth (≥ <see cref="BackgroundDepth"/>: the sky by
/// default; with clouds the depth the clouds merge into it, km away, so a lower bound such as 500 m judges the cloud
/// base too); pixels within <see cref="Margin"/> of any nearer surface are not judged, so silhouettes and their
/// anti-aliasing do not count. Diagnostics only: it allocates its buffers once per image size.
/// </summary>
public sealed class GhostTrailCheck(float backgroundDepth = GhostTrailCheck.SkyDepth)
{
    /// <summary>Linear depth at or above which a pixel is sky (the renderer writes 1e9).</summary>
    public const float SkyDepth = 1e8f;

    /// <summary>Linear depth (m) at or above which a pixel is background and judged.</summary>
    public float BackgroundDepth { get; } = backgroundDepth;

    /// <summary>Distance (pixels) from any non-sky pixel inside which the sky is not judged.</summary>
    public const int Margin = 9;

    /// <summary>Half-size of the neighbourhood whose sky mean a pixel is compared with (15 × 15).</summary>
    public const int Radius = 7;

    /// <summary>Largest per-channel deviation (0–255) from the neighbourhood's sky mean that is not a ghost.</summary>
    public const int Threshold = 12;

    private int _width, _height;
    private int[] _near = [], _sky = [];
    private long[] _r = [], _g = [], _b = [];
    private int _frames, _max;
    private long _sum;

    /// <summary>Frames analysed.</summary>
    public int Frames => _frames;

    /// <summary>Most ghost pixels in one frame.</summary>
    public int Max => _max;

    /// <summary>Mean ghost pixels per frame.</summary>
    public double Mean => _frames == 0 ? 0 : _sum / (double)_frames;

    /// <summary>Counts the ghost pixels of one frame (row-major colours and linear depth of the same size).</summary>
    public int Add(ReadOnlySpan<Color> pixels, ReadOnlySpan<float> depth, int width, int height)
    {
        if (pixels.Length != width * height || depth.Length != width * height)
            throw new ArgumentException("Colour and depth must both be width × height.");
        Ensure(width, height);
        int stride = width + 1;
        // Integral images (one row and column of zeros in front): non-sky count, sky count, sky colour sums.
        for (int y = 0; y < height; y++)
        {
            int nearRow = 0, skyRow = 0;
            long r = 0, g = 0, b = 0;
            for (int x = 0; x < width; x++)
            {
                int i = y * width + x;
                bool sky = depth[i] >= BackgroundDepth;
                if (sky)
                {
                    skyRow++;
                    r += pixels[i].R;
                    g += pixels[i].G;
                    b += pixels[i].B;
                }
                else
                {
                    nearRow++;
                }
                int o = (y + 1) * stride + x + 1, up = y * stride + x + 1;
                _near[o] = _near[up] + nearRow;
                _sky[o] = _sky[up] + skyRow;
                _r[o] = _r[up] + r;
                _g[o] = _g[up] + g;
                _b[o] = _b[up] + b;
            }
        }
        int ghosts = 0;
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int i = y * width + x;
                if (depth[i] < BackgroundDepth || Box(_near, x, y, Margin) > 0)
                    continue;
                int n = Box(_sky, x, y, Radius);
                double mr = Box(_r, x, y, Radius) / (double)n, mg = Box(_g, x, y, Radius) / (double)n, mb = Box(_b, x, y, Radius) / (double)n;
                var c = pixels[i];
                double deviation = Math.Max(Math.Abs(c.R - mr), Math.Max(Math.Abs(c.G - mg), Math.Abs(c.B - mb)));
                if (deviation > Threshold)
                    ghosts++;
            }
        }
        _frames++;
        _sum += ghosts;
        _max = Math.Max(_max, ghosts);
        return ghosts;
    }

    public override string ToString() => string.Create(System.Globalization.CultureInfo.InvariantCulture,
        $"Ghost check over {_frames} frames: background pixels (depth ≥ {BackgroundDepth:0.#} m) off their {2 * Radius + 1}×{2 * Radius + 1} mean by > {Threshold} levels, {Margin} px clear of surfaces: mean {Mean:0.0}, max {_max} per frame");

    private void Ensure(int width, int height)
    {
        if (width == _width && height == _height)
            return;
        _width = width;
        _height = height;
        int n = (width + 1) * (height + 1);
        _near = new int[n];
        _sky = new int[n];
        _r = new long[n];
        _g = new long[n];
        _b = new long[n];
    }

    // Sum over the (2r + 1)² window around (x, y), clipped to the image.
    private int Box(int[] table, int x, int y, int r)
    {
        int x0 = Math.Max(x - r, 0), y0 = Math.Max(y - r, 0), x1 = Math.Min(x + r + 1, _width), y1 = Math.Min(y + r + 1, _height);
        int s = _width + 1;
        return table[y1 * s + x1] - table[y0 * s + x1] - table[y1 * s + x0] + table[y0 * s + x0];
    }

    private long Box(long[] table, int x, int y, int r)
    {
        int x0 = Math.Max(x - r, 0), y0 = Math.Max(y - r, 0), x1 = Math.Min(x + r + 1, _width), y1 = Math.Min(y + r + 1, _height);
        int s = _width + 1;
        return table[y1 * s + x1] - table[y0 * s + x1] - table[y1 * s + x0] + table[y0 * s + x0];
    }
}
