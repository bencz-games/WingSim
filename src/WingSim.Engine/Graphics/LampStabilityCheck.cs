using System.Globalization;

namespace WingSim.Engine.Graphics;

/// <summary>
/// Regression check for lamps that blink on a still scene (<c>--check-lamps</c>, with <c>--still-lights</c>): every lamp's
/// visible energy in the HDR image, frame after frame. Lamps drawn after the anti-aliasing resolve were hidden or shown by
/// a single jittered depth sample (a runway light behind the fin, the tail light on its cone, distant lights over ground
/// seen at a grazing angle) and blinked from frame to frame; <see cref="Lights.LampVisibility"/> averages their occlusion
/// over the jitter cycle. The check works on the scene-referred image (pre-exposed radiance, before bloom and the display
/// transform, so nothing clips): over the first <see cref="DetectionFrames"/> frames it finds the lamps (local maxima of the
/// per-pixel maximum well above the scene), then sums each lamp's energy in a (2·<see cref="Radius"/> + 1)² window every
/// frame and reports the largest frame-to-frame change relative to the lamp's mean energy. A lamp hidden in the detection
/// frames' maximum is never seen at all, so blinking lamps are always found. Diagnostics only: buffers are allocated once.
/// </summary>
public sealed class LampStabilityCheck
{
    /// <summary>Frames whose per-pixel maximum finds the lamps (one jitter cycle: a blinking lamp shows in some of them).</summary>
    public const int DetectionFrames = Post.TemporalMath.DefaultSampleCount;

    /// <summary>Half-size of the window summed per lamp, px (holds the sharp image of a lamp within ~40 m).</summary>
    public const int Radius = 4;

    /// <summary>A lamp's peak is at least this many times the median of the image's maxima.</summary>
    public const float PeakOverMedian = 40f;

    /// <summary>A lamp's peak is at least this many times the mean of its window's border (a point, not a lit surface).</summary>
    public const float PeakOverBorder = 4f;

    /// <summary>
    /// Smallest peak taken for a lamp, pre-exposed radiance (display white is ≈ 1 at the metered exposure): the faint tails
    /// of distant halos below it are invisible, and their fp16 differences are noise.
    /// </summary>
    public const float MinimumPeak = 0.05f;

    private int _width, _height, _frames;
    private float[] _max = [];
    private int[] _lamps = [];
    private double[] _previous = [], _sum = [], _worst = [];
    private readonly List<double[]> _series = []; // per measured frame: every lamp's energy
    private int _measured;

    /// <summary>Lamps found.</summary>
    public int LampCount => _lamps.Length;

    /// <summary>Frames measured after the detection.</summary>
    public int Frames => _measured;

    /// <summary>Adds a frame: <paramref name="luminance"/> is the HDR image's luminance, row-major, <paramref name="width"/> × <paramref name="height"/>.</summary>
    public void Add(ReadOnlySpan<float> luminance, int width, int height)
    {
        if (luminance.Length != width * height)
            throw new ArgumentException("The luminance does not match the size.", nameof(luminance));
        if (_frames == 0)
        {
            _width = width;
            _height = height;
            _max = new float[width * height];
        }
        else if (width != _width || height != _height)
        {
            throw new ArgumentException("The image size changed during the check.", nameof(width));
        }
        _frames++;
        if (_frames <= DetectionFrames)
        {
            for (int i = 0; i < luminance.Length; i++)
                _max[i] = MathF.Max(_max[i], luminance[i]);
            if (_frames == DetectionFrames)
                Detect();
            return;
        }
        var energies = new double[_lamps.Length];
        _series.Add(energies);
        for (int k = 0; k < _lamps.Length; k++)
        {
            double e = WindowSum(luminance, _lamps[k]);
            energies[k] = e;
            if (_measured > 0)
                _worst[k] = Math.Max(_worst[k], Math.Abs(e - _previous[k]));
            _previous[k] = e;
            _sum[k] += e;
        }
        _measured++;
    }

    /// <summary>Largest frame-to-frame change of a lamp's energy, relative to its mean (0–1); 0 before two measured frames.</summary>
    public double WorstChange => _measured < 2 ? 0 : Change(WorstLamp);

    /// <summary>Index into the lamps of the one with the largest relative change.</summary>
    private int WorstLamp
    {
        get
        {
            int worst = 0;
            for (int k = 1; k < _lamps.Length; k++)
            {
                if (Change(k) > Change(worst))
                    worst = k;
            }
            return worst;
        }
    }

    /// <summary>Lamps whose largest relative frame-to-frame change exceeds <paramref name="limit"/>.</summary>
    public int CountAbove(double limit)
    {
        int n = 0;
        for (int k = 0; k < _lamps.Length; k++)
            n += Change(k) > limit ? 1 : 0;
        return n;
    }

    /// <summary>The <paramref name="count"/> least stable lamps, one line each: position, mean energy, worst change, and the energy series.</summary>
    public string Details(int count)
    {
        var order = new int[_lamps.Length];
        for (int k = 0; k < order.Length; k++)
            order[k] = k;
        Array.Sort(order, (a, b) => Change(b).CompareTo(Change(a)));
        var text = new System.Text.StringBuilder();
        for (int r = 0; r < Math.Min(count, order.Length); r++)
        {
            int k = order[r];
            text.Append(CultureInfo.InvariantCulture, $"  lamp x {_lamps[k] % _width} y {_lamps[k] / _width}: mean {_sum[k] / Math.Max(_measured, 1):0.###}, worst {Change(k) * 100:0.0} %, series");
            foreach (var frame in _series)
                text.Append(CultureInfo.InvariantCulture, $" {frame[k]:0.###}");
            text.AppendLine();
        }
        return text.ToString();
    }

    /// <summary>One line: lamps, the worst change and where, and the count above <paramref name="limit"/> (0–1).</summary>
    public string Report(double limit)
    {
        if (_lamps.Length == 0 || _measured < 2)
            return "Lamp stability: no lamps measured";
        int w = WorstLamp;
        return string.Create(CultureInfo.InvariantCulture,
            $"Lamp stability over {_measured} frames: {_lamps.Length} lamps, worst frame-to-frame energy change {Change(w) * 100:0.00} % (lamp at x {_lamps[w] % _width}, y {_lamps[w] / _width}), {CountAbove(limit)} above {limit * 100:0.#} %");
    }

    private double Change(int k) => _sum[k] > 0 ? _worst[k] / (_sum[k] / _measured) : 0;

    private void Detect()
    {
        // The median of the maxima stands for the lit scene; lamps are far above it.
        var sorted = (float[])_max.Clone();
        Array.Sort(sorted);
        float floor = MathF.Max(sorted[sorted.Length / 2] * PeakOverMedian, MinimumPeak);
        var found = new List<int>();
        for (int y = Radius; y < _height - Radius; y++)
        {
            for (int x = Radius; x < _width - Radius; x++)
            {
                int i = y * _width + x;
                float v = _max[i];
                if (v < floor || !IsPeak(x, y, v) || v < PeakOverBorder * BorderMean(x, y))
                    continue;
                found.Add(i);
            }
        }
        // Two lamps whose windows overlap would share energy: keep the brighter one of each overlapping pair.
        found.Sort((a, b) => _max[b].CompareTo(_max[a]));
        var kept = new List<int>();
        foreach (int i in found)
        {
            bool overlaps = false;
            foreach (int j in kept)
            {
                if (Math.Abs(i % _width - j % _width) <= 2 * Radius && Math.Abs(i / _width - j / _width) <= 2 * Radius)
                {
                    overlaps = true;
                    break;
                }
            }
            if (!overlaps)
                kept.Add(i);
        }
        _lamps = [.. kept];
        _previous = new double[_lamps.Length];
        _sum = new double[_lamps.Length];
        _worst = new double[_lamps.Length];
    }

    private bool IsPeak(int x, int y, float v)
    {
        for (int dy = -2; dy <= 2; dy++)
        {
            for (int dx = -2; dx <= 2; dx++)
            {
                if ((dx != 0 || dy != 0) && _max[(y + dy) * _width + x + dx] > v)
                    return false;
            }
        }
        return true;
    }

    private float BorderMean(int x, int y)
    {
        double sum = 0;
        int n = 0;
        for (int d = -Radius; d <= Radius; d++)
        {
            sum += _max[(y - Radius) * _width + x + d] + _max[(y + Radius) * _width + x + d]
                 + _max[(y + d) * _width + x - Radius] + _max[(y + d) * _width + x + Radius];
            n += 4;
        }
        return (float)(sum / n);
    }

    private double WindowSum(ReadOnlySpan<float> luminance, int centre)
    {
        int cx = centre % _width, cy = centre / _width;
        double sum = 0;
        for (int y = cy - Radius; y <= cy + Radius; y++)
        {
            for (int x = cx - Radius; x <= cx + Radius; x++)
                sum += luminance[y * _width + x];
        }
        return sum;
    }
}
