using Microsoft.Xna.Framework;

namespace WingSim.Engine.Graphics;

/// <summary>
/// Flicker metric of a static scene (<c>--dump-frames</c> capture report): the distribution of the per-pixel
/// absolute luminance change between consecutive output frames, display-encoded 0–255. On a static view with TAA
/// converged, shimmer of sub-pixel edges (roof slivers, distant pavement edges, specular sparkle) is what
/// remains, concentrated in a few pixels: the 99.9th percentile tracks it, the mean tracks noise everywhere.
/// </summary>
public sealed class TemporalStability
{
    private readonly long[] _histogram = new long[256];
    private byte[]? _previous;
    private long _count;
    private double _sum;

    /// <summary>Frames compared so far.</summary>
    public int Frames { get; private set; }

    /// <summary>Adds a frame (row-major RGBA); the first one only becomes the reference.</summary>
    public void Add(ReadOnlySpan<Color> pixels)
    {
        if (_previous is null || _previous.Length != pixels.Length)
        {
            _previous = new byte[pixels.Length];
            Store(pixels);
            return;
        }
        for (int i = 0; i < pixels.Length; i++)
        {
            var c = pixels[i];
            byte y = Luma(c);
            int d = Math.Abs(y - _previous[i]);
            _histogram[d]++;
            _sum += d;
            _previous[i] = y;
        }
        _count += pixels.Length;
        Frames++;
    }

    /// <summary>Mean absolute change per pixel and frame (0–255 units).</summary>
    public double Mean => _count == 0 ? 0 : _sum / _count;

    /// <summary>Change exceeded by a fraction 1 − <paramref name="q"/> of the pixel-frames (0–255 units).</summary>
    public int Percentile(double q)
    {
        long target = (long)Math.Ceiling(q * _count);
        long seen = 0;
        for (int d = 0; d < _histogram.Length; d++)
        {
            seen += _histogram[d];
            if (seen >= target)
                return d;
        }
        return 255;
    }

    /// <summary>Fraction of pixel-frames that changed by more than <paramref name="threshold"/> levels.</summary>
    public double FractionAbove(int threshold)
    {
        if (_count == 0)
            return 0;
        long above = 0;
        for (int d = threshold + 1; d < _histogram.Length; d++)
            above += _histogram[d];
        return above / (double)_count;
    }

    public override string ToString() => string.Create(System.Globalization.CultureInfo.InvariantCulture,
        $"Temporal stability over {Frames} frame pairs: mean |Δ| {Mean:0.000}, p99 {Percentile(0.99)}, p99.9 {Percentile(0.999)}, p99.99 {Percentile(0.9999)}, > 8 levels {FractionAbove(8) * 100:0.000} % of pixels");

    private void Store(ReadOnlySpan<Color> pixels)
    {
        for (int i = 0; i < pixels.Length; i++)
            _previous![i] = Luma(pixels[i]);
    }

    private static byte Luma(Color c) => (byte)((54 * c.R + 183 * c.G + 19 * c.B + 128) >> 8);
}
