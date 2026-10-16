using Microsoft.Xna.Framework;

namespace WingSim.Engine.Graphics;

/// <summary>
/// Regression check for the aerial-perspective "veil": in the <c>debug-haze</c> lighting view every lit surface
/// is the same grey before the atmosphere, and over a few hundred metres the atmosphere changes it by well
/// under 1 %. So the near surfaces (aircraft, runway) must read the same just above and just below the
/// camera's eye level; a bug that adds the ground-path in-scatter below the horizon (the first one was a shader
/// compiler turning 2/R into 0.0) makes the lower half markedly brighter. Used by <c>--check-haze</c> on the real GPU.
/// </summary>
public static class HazeVeilCheck
{
    /// <summary>Result: mean luminance (display-encoded 0..1) of the near pixels above and below eye level.</summary>
    public readonly record struct Result(double Above, double Below, int AboveCount, int BelowCount, bool Passed, string Message);

    /// <summary>Largest allowed relative difference between the two sides.</summary>
    public const double Tolerance = 0.06;

    /// <summary>Fewest near pixels each side needs for a meaningful comparison.</summary>
    public const int MinPixels = 400;

    /// <summary>
    /// Screen row of the camera's eye level (the horizontal through the camera) in an image of
    /// <paramref name="height"/> rows, from the unjittered view-projection of <paramref name="ctx"/>.
    /// </summary>
    public static float HorizonRow(RenderContext ctx, int height)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        var v = ctx.View;
        var forward = new Vector3(-v.M13, 0f, -v.M33);
        if (forward.LengthSquared() < 1e-8f)
            return float.NaN; // looking straight up or down
        forward = Vector3.Normalize(forward) * 1000f;
        var clip = Vector4.Transform(new Vector4(forward, 1f), ctx.UnjitteredViewProjection);
        return clip.W <= 0 ? float.NaN : (1f - clip.Y / clip.W) * 0.5f * height;
    }

    /// <summary>
    /// Compares the near pixels (view depth below <paramref name="nearDepth"/> m) in bands of
    /// <paramref name="band"/> rows above and below <paramref name="horizonRow"/> (a 3-pixel gap each side): the
    /// veil is strongest just below eye level, where the ground-path in-scatter is the horizon's. <paramref name="pixels"/> and
    /// <paramref name="depth"/> are row-major, top row first, same size.
    /// </summary>
    public static Result Analyze(ReadOnlySpan<Color> pixels, ReadOnlySpan<float> depth, int width, int height, float horizonRow, float nearDepth = 300f, int band = 80)
    {
        if (pixels.Length != width * height || depth.Length != width * height)
            throw new ArgumentException("Image and depth must be width × height.");
        if (float.IsNaN(horizonRow))
            return new Result(0, 0, 0, 0, false, "the camera looks straight up or down: no eye level on screen");
        double sumAbove = 0, sumBelow = 0;
        int above = 0, below = 0;
        for (int y = 0; y < height; y++)
        {
            float dy = y - horizonRow;
            int side = dy < -3 && dy >= -band ? -1 : dy > 3 && dy <= band ? 1 : 0;
            if (side == 0)
                continue;
            for (int x = 0; x < width; x++)
            {
                int i = y * width + x;
                if (depth[i] >= nearDepth)
                    continue;
                var c = pixels[i];
                double l = (0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B) / 255.0;
                if (side < 0)
                {
                    sumAbove += l;
                    above++;
                }
                else
                {
                    sumBelow += l;
                    below++;
                }
            }
        }
        if (above < MinPixels || below < MinPixels)
            return new Result(0, 0, above, below, false, $"the near geometry does not straddle eye level ({above} px above, {below} px below)");
        double a = sumAbove / above, b = sumBelow / below;
        double difference = Math.Abs(b - a) / Math.Max(a, 1e-3);
        bool passed = difference <= Tolerance;
        return new Result(a, b, above, below, passed,
            string.Create(System.Globalization.CultureInfo.InvariantCulture,
                $"near surfaces: {a:0.000} above eye level ({above} px), {b:0.000} below ({below} px), difference {difference:P1} (limit {Tolerance:P0})"));
    }
}
