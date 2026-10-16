using System.Globalization;
using System.Text;

namespace WingSim.Engine.Graphics;

/// <summary>
/// Glitches of a run of presented frames (<c>--check-glitches</c>, read with the MonoGame fork's asynchronous capture,
/// <see cref="Microsoft.Xna.Framework.Graphics.GraphicsDevice.BeginFrameCapture"/>, so the frames in flight are not
/// serialised): black frames, frames presented without being drawn, and short excursions, where a
/// region of the image jumps and comes back within a few frames (a pavement layer missing for one frame, the sky
/// switching between two brightnesses). Smooth change, like a moving camera or the clouds drifting, never comes back
/// and is not counted. The image is split into <see cref="GridX"/> × <see cref="GridY"/> blocks whose mean luma
/// (display-encoded, 0–255) is tracked frame to frame.
/// </summary>
public sealed class FrameGlitchCheck
{
    /// <summary>Blocks across the image.</summary>
    public const int GridX = 16;

    /// <summary>Blocks down the image.</summary>
    public const int GridY = 9;

    /// <summary>Mean luma below which a frame is black (0–255).</summary>
    public const double BlackLevel = 3;

    /// <summary>
    /// Jump of a block's mean luma that starts an excursion (0–255). The owner's video showed 37 levels (pavement) and
    /// 23 (sky); temporal noise of a static view stays below 1.
    /// </summary>
    public const double JumpLevels = 8;

    /// <summary>Longest excursion counted, frames: longer ones are a change of the scene, not a glitch.</summary>
    public const int MaxExcursionFrames = 4;

    private readonly List<double[]> _blocks = [];
    private readonly List<double> _means = [];
    private readonly List<bool> _drawn = [];
    private readonly List<ulong> _numbers = [];

    /// <summary>Frames added.</summary>
    public int Frames => _means.Count;

    /// <summary>Adds a frame (row-major RGBA8) with its runtime frame number and whether anything was drawn into it.</summary>
    public void Add(ReadOnlySpan<byte> rgba, int width, int height, ulong frameNumber, bool drawn)
    {
        if (width <= 0 || height <= 0 || rgba.Length < width * height * 4)
            throw new ArgumentException("The frame is smaller than width × height × 4 bytes.", nameof(rgba));
        var sums = new double[GridX * GridY];
        var counts = new int[GridX * GridY];
        double total = 0;
        for (int y = 0; y < height; y++)
        {
            int by = Math.Min(GridY - 1, y * GridY / height);
            int row = y * width * 4;
            for (int x = 0; x < width; x++)
            {
                int i = row + x * 4;
                double luma = 0.2126 * rgba[i] + 0.7152 * rgba[i + 1] + 0.0722 * rgba[i + 2];
                int b = by * GridX + Math.Min(GridX - 1, x * GridX / width);
                sums[b] += luma;
                counts[b]++;
                total += luma;
            }
        }
        for (int b = 0; b < sums.Length; b++)
            sums[b] /= Math.Max(1, counts[b]);
        _blocks.Add(sums);
        _means.Add(total / ((double)width * height));
        _drawn.Add(drawn);
        _numbers.Add(frameNumber);
    }

    /// <summary>Indices (in the order added) of black frames.</summary>
    public IReadOnlyList<int> BlackFrames()
    {
        var list = new List<int>();
        for (int i = 0; i < _means.Count; i++)
        {
            if (_means[i] < BlackLevel)
                list.Add(i);
        }
        return list;
    }

    /// <summary>Indices of frames presented without anything drawn into the image.</summary>
    public IReadOnlyList<int> UndrawnFrames()
    {
        var list = new List<int>();
        for (int i = 0; i < _drawn.Count; i++)
        {
            if (!_drawn[i])
                list.Add(i);
        }
        return list;
    }

    /// <summary>Runtime frame numbers missing between consecutive frames added (frames not captured).</summary>
    public int MissingFrames()
    {
        int missing = 0;
        for (int i = 1; i < _numbers.Count; i++)
            missing += (int)Math.Max(0, (long)(_numbers[i] - _numbers[i - 1]) - 1);
        return missing;
    }

    /// <summary>
    /// The excursions: for each, the index of the first deviating frame, its length in frames, the block and the jump
    /// (levels, signed). Black frames and their neighbours are left out (they are reported as black frames).
    /// </summary>
    public IReadOnlyList<(int Frame, int Length, int Block, double Jump)> Excursions()
    {
        var black = new HashSet<int>(BlackFrames());
        var list = new List<(int, int, int, double)>();
        int n = _blocks.Count;
        for (int b = 0; b < GridX * GridY; b++)
        {
            int t = 1;
            while (t < n)
            {
                if (black.Contains(t) || black.Contains(t - 1))
                {
                    t++;
                    continue;
                }
                double before = _blocks[t - 1][b];
                double jump = _blocks[t][b] - before;
                if (Math.Abs(jump) <= JumpLevels)
                {
                    t++;
                    continue;
                }
                int back = -1;
                for (int u = t + 1; u < n && u <= t + MaxExcursionFrames; u++)
                {
                    if (black.Contains(u))
                        break;
                    double d = _blocks[u][b] - before;
                    if (Math.Abs(d) < JumpLevels / 2)
                    {
                        back = u;
                        break;
                    }
                    if (Math.Sign(d) != Math.Sign(jump) || Math.Abs(d) <= JumpLevels / 2)
                        break;
                }
                if (back > 0)
                {
                    list.Add((t, back - t, b, jump));
                    t = back;
                }
                else
                {
                    t++;
                }
            }
        }
        list.Sort((a, c) => a.Item1 != c.Item1 ? a.Item1.CompareTo(c.Item1) : a.Item3.CompareTo(c.Item3));
        return list;
    }

    /// <summary>Indices of the frames where at least one excursion starts.</summary>
    public IReadOnlyList<int> ExcursionFrames()
    {
        var set = new SortedSet<int>();
        foreach (var e in Excursions())
            set.Add(e.Frame);
        return [.. set];
    }

    /// <summary>Whether the run is clean: no black, undrawn or excursion frame.</summary>
    public bool Passed => BlackFrames().Count == 0 && UndrawnFrames().Count == 0 && ExcursionFrames().Count == 0;

    /// <summary>One-paragraph report for the console.</summary>
    public string Report()
    {
        var sb = new StringBuilder();
        var black = BlackFrames();
        var undrawn = UndrawnFrames();
        var excursions = Excursions();
        var frames = ExcursionFrames();
        sb.Append(CultureInfo.InvariantCulture,
            $"Glitch check {(Passed ? "PASSED" : "FAILED")}: {Frames} frames ({MissingFrames()} not captured), {black.Count} black, {undrawn.Count} undrawn, {frames.Count} with excursions ({excursions.Count} block excursions)");
        if (black.Count > 0)
            sb.Append(CultureInfo.InvariantCulture, $"\n  black frames: {string.Join(' ', black)}");
        if (undrawn.Count > 0)
            sb.Append(CultureInfo.InvariantCulture, $"\n  undrawn frames: {string.Join(' ', undrawn)}");
        if (frames.Count > 0)
        {
            sb.Append(CultureInfo.InvariantCulture, $"\n  excursion frames: {string.Join(' ', frames.Take(40))}");
            foreach (var e in excursions.OrderByDescending(e => Math.Abs(e.Jump)).Take(8))
                sb.Append(CultureInfo.InvariantCulture, $"\n  frame {e.Frame} block ({e.Block % GridX},{e.Block / GridX}) {e.Jump:+0.0;-0.0} levels for {e.Length} frame(s)");
        }
        return sb.ToString();
    }
}
