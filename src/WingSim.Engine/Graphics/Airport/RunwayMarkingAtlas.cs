using Microsoft.Xna.Framework.Graphics;
using WingSim.World.Airports;

namespace WingSim.Engine.Graphics.Airport;

/// <summary>
/// Signed-distance atlas of the runway markings (<see cref="RunwayMarkings"/>): one block per runway end,
/// covering that end's half of the runway (threshold to midpoint) at ~0.37 m along × ~0.3 m across. A
/// distance field interpolates exactly across straight edges, so the shader (Pavement.fx) paints sharp,
/// anti-aliased markings from the cockpit to 10 NM with one texture read, instead of evaluating dozens
/// of shapes per pixel (which also exceeded the 224 constant registers of ps_3_0 next to the lighting).
/// <para>Block 2·r is runway r's primary end, 2·r + 1 its reciprocal (mirrored: s from that end, t to its right).</para>
/// </summary>
public static class RunwayMarkingAtlas
{
    public const int AlongTexels = 4096, AcrossTexels = 160;

    /// <summary>Distances are stored in [−Range, +Range] m.</summary>
    public const double Range = 1.5;

    /// <summary>Half the atlas width across the runway, m: the runway half width plus a margin.</summary>
    public static double HalfAcross(double runwayWidth) => runwayWidth * 0.5 + 1.0;

    /// <summary>Along-track extent of a block, m (half the runway plus a margin).</summary>
    public static double AlongExtent(double runwayLength) => runwayLength * 0.5 + 2.0;

    /// <summary>Builds the R8-in-RGBA atlas: byte = 255 · (0.5 − d / (2·Range)), so 128 is the edge.</summary>
    public static byte[] Build(AirportLayout layout, out int width, out int height)
    {
        width = AlongTexels;
        height = AcrossTexels * Math.Max(1, layout.Runways.Count * 2);
        var data = new byte[width * height * 4];
        int w = width;
        for (int r = 0; r < layout.Runways.Count; r++)
        {
            var runway = layout.Runways[r];
            double length = runway.Runway.Length, rwyWidth = runway.Runway.Width;
            for (int e = 0; e < 2; e++)
            {
                var shapes = RunwayMarkings.Build(e == 0 ? runway.Primary : runway.Reciprocal, length, rwyWidth);
                int block = 2 * r + e;
                double extent = AlongExtent(length), halfAcross = HalfAcross(rwyWidth);
                // Bin the shapes by along-track texel range (each texel only tests nearby shapes).
                const int Bins = 256;
                var bins = new List<MarkingShape>[Bins];
                for (int b = 0; b < Bins; b++)
                    bins[b] = [];
                foreach (var shape in shapes)
                {
                    var (min, max) = shape.AlongRange;
                    int b0 = Math.Clamp((int)((min - Range) / extent * Bins), 0, Bins - 1);
                    int b1 = Math.Clamp((int)((max + Range) / extent * Bins), 0, Bins - 1);
                    for (int b = b0; b <= b1; b++)
                        bins[b].Add(shape);
                }
                Parallel.For(0, AcrossTexels, row =>
                {
                    double t = -halfAcross + 2 * halfAcross * (row + 0.5) / AcrossTexels;
                    int y = block * AcrossTexels + row;
                    for (int col = 0; col < w; col++)
                    {
                        double s = extent * (col + 0.5) / w;
                        var bin = bins[Math.Min((int)(s / extent * Bins), Bins - 1)];
                        double d = Range;
                        foreach (var shape in bin)
                            d = Math.Min(d, shape.Distance(s, t));
                        byte value = (byte)Math.Round(Math.Clamp(0.5 - d / (2 * Range), 0, 1) * 255);
                        int i = (y * w + col) * 4;
                        data[i] = value;
                        data[i + 1] = value;
                        data[i + 2] = value;
                        data[i + 3] = 255;
                    }
                });
            }
        }
        return data;
    }

    /// <summary>
    /// The atlas and its box-filtered mip chain, on the CPU (worker thread): averaging the encoded (clamped,
    /// linear) distance keeps the far-field coverage right where single samples of mip 0 would alias.
    /// </summary>
    public static List<(int Width, int Height, byte[] Data)> BuildMips(AirportLayout layout)
    {
        var data = Build(layout, out int width, out int height);
        var levels = new List<(int, int, byte[])> { (width, height, data) };
        while (width > 1 || height > 1)
        {
            int w2 = Math.Max(1, width / 2), h2 = Math.Max(1, height / 2);
            var next = new byte[w2 * h2 * 4];
            for (int y = 0; y < h2; y++)
            {
                for (int x = 0; x < w2; x++)
                {
                    int sum = 0;
                    for (int dy = 0; dy < 2; dy++)
                        for (int dx = 0; dx < 2; dx++)
                            sum += data[(Math.Min(y * 2 + dy, height - 1) * width + Math.Min(x * 2 + dx, width - 1)) * 4];
                    byte v = (byte)((sum + 2) / 4);
                    int i = (y * w2 + x) * 4;
                    next[i] = next[i + 1] = next[i + 2] = v;
                    next[i + 3] = 255;
                }
            }
            data = next;
            width = w2;
            height = h2;
            levels.Add((width, height, data));
        }
        return levels;
    }

    /// <summary>Uploads a mip chain built by <see cref="BuildMips"/> (main thread).</summary>
    public static Texture2D Upload(GraphicsDevice device, List<(int Width, int Height, byte[] Data)> levels)
    {
        var texture = new Texture2D(device, levels[0].Width, levels[0].Height, true, SurfaceFormat.Color);
        for (int level = 0; level < levels.Count && level < texture.LevelCount; level++)
            texture.SetData(level, null, levels[level].Data, 0, levels[level].Data.Length);
        return texture;
    }
}