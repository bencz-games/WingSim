using System.Numerics;
using System.Runtime.CompilerServices;

namespace WingSim.Engine.Graphics.Clouds;

/// <summary>
/// Tileable 3D noise volumes for volumetric clouds, generated on the CPU (parallel + SIMD) and cached on
/// disk by <see cref="CloudNoiseCache"/>. Layout follows Schneider &amp; Vos, "The Real-time Volumetric
/// Cloudscapes of Horizon Zero Dawn" (SIGGRAPH 2015 Advances):
/// <list type="bullet">
/// <item>Shape (128³ RGBA8): R = Perlin–Worley, G/B/A = inverted-Worley fbm at 2×, 4× and 8× the base frequency.</item>
/// <item>Detail (32³ RGBA8): R/G/B = inverted-Worley fbm at increasing frequencies (edge erosion), A = 255.</item>
/// </list>
/// Every octave uses an integer number of lattice cells per tile and wraps its lattice indices, so the
/// volumes tile seamlessly in all three axes (sampled with wrap addressing on the GPU).
/// This type is pure C# (no MonoGame) so it can be unit tested.
/// </summary>
public static class CloudNoise
{
    /// <summary>Generator version: bump when the output changes so stale caches are discarded.</summary>
    public const int Version = 1;

    /// <summary>Side of the shape volume, texels.</summary>
    public const int ShapeSize = 128;

    /// <summary>Side of the detail volume, texels.</summary>
    public const int DetailSize = 32;

    /// <summary>Lattice cells per tile of the lowest shape frequency.</summary>
    public const int ShapeBaseCells = 4;

    /// <summary>Generates the RGBA8 shape volume (<paramref name="size"/>³ × 4 bytes, x fastest).</summary>
    public static byte[] GenerateShape(int size, int seed)
    {
        uint s = (uint)seed * 0x9e3779b9u;
        int b = ShapeBaseCells;
        // Worley F1 at the six frequencies used by the four channels (b … 32b).
        var w = new float[6][];
        Parallel.For(0, 6, i => w[i] = InvertedWorley(size, b << i, s + (uint)i * 7u + 11u));
        var perlin = PerlinFbm(size, b, 3, s + 101u);

        var data = new byte[size * size * size * 4];
        Parallel.For(0, size, z =>
        {
            int plane = z * size * size;
            for (int k = plane; k < plane + size * size; k++)
            {
                float wf0 = Fbm3(w[0][k], w[1][k], w[2][k]);
                float wf1 = Fbm3(w[1][k], w[2][k], w[3][k]);
                float wf2 = Fbm3(w[2][k], w[3][k], w[4][k]);
                float wf3 = Fbm3(w[3][k], w[4][k], w[5][k]);
                // Perlin–Worley: Perlin dilated by Worley (HZD: remap(perlin, worley − 1, 1, 0, 1)).
                float pw = Remap(perlin[k], wf0 - 1f, 1f, 0f, 1f);
                int o = k * 4;
                data[o] = ToByte(pw);
                data[o + 1] = ToByte(wf1);
                data[o + 2] = ToByte(wf2);
                data[o + 3] = ToByte(wf3);
            }
        });
        return data;
    }

    /// <summary>Generates the RGBA8 detail volume (<paramref name="size"/>³ × 4 bytes, x fastest).</summary>
    public static byte[] GenerateDetail(int size, int seed)
    {
        uint s = (uint)seed * 0x85ebca6bu + 0x51u;
        var w = new float[5][];
        Parallel.For(0, 5, i => w[i] = InvertedWorley(size, 2 << i, s + (uint)i * 13u + 3u));
        var data = new byte[size * size * size * 4];
        Parallel.For(0, size, z =>
        {
            int plane = z * size * size;
            for (int k = plane; k < plane + size * size; k++)
            {
                int o = k * 4;
                data[o] = ToByte(Fbm3(w[0][k], w[1][k], w[2][k]));
                data[o + 1] = ToByte(Fbm3(w[1][k], w[2][k], w[3][k]));
                data[o + 2] = ToByte(Fbm3(w[2][k], w[3][k], w[4][k]));
                data[o + 3] = 255;
            }
        });
        return data;
    }

    /// <summary>
    /// Rotation from world (east, altitude, south) to shape-noise coordinates (rows). The vertical maps onto the lattice
    /// diagonal (1,1,1)/√3, which keeps the trilinear texel planes from lining up with altitude, which otherwise shows as
    /// terraced contour lines on smooth cloud tops. Mirrored in Clouds.fx.
    /// </summary>
    public static readonly Vector3[] ShapeRotation =
    [
        new(0.808712f, 0.57735f, 0.112481f),
        new(-0.306944f, 0.57735f, -0.756606f),
        new(-0.501768f, 0.57735f, 0.644124f),
    ];

    /// <summary>Rotation for the detail-noise coordinates (different axis so both lattices never align).</summary>
    public static readonly Vector3[] DetailRotation =
    [
        new(0.007346f, -0.57735f, 0.816464f),
        new(0.710751f, 0.57735f, 0.40187f),
        new(-0.703405f, 0.57735f, 0.414593f),
    ];

    /// <summary>
    /// Base cloud value of a shape texel exactly as the shader computes it before the height profile:
    /// <c>remap(R, fbm(GBA) − 1, 1, 0, 1)</c> (Schneider &amp; Vos 2015).
    /// </summary>
    public static float BaseCloud(byte r, byte g, byte b, byte a)
    {
        float fbm = (g * 0.625f + b * 0.25f + a * 0.125f) / 255f;
        return Remap(r / 255f, fbm - 1f, 1f, 0f, 1f);
    }

    /// <summary>
    /// Mean base-cloud value of a shape volume (<see cref="BaseCloud"/>). The shader blends randomly offset copies of the
    /// volume around this mean so the blend keeps the value distribution the coverage calibration was made for.
    /// </summary>
    public static float BaseCloudMean(ReadOnlySpan<byte> shape)
    {
        double sum = 0;
        int n = shape.Length / 4;
        for (int k = 0; k < n; k++)
            sum += BaseCloud(shape[4 * k], shape[4 * k + 1], shape[4 * k + 2], shape[4 * k + 3]);
        return (float)(sum / Math.Max(n, 1));
    }

    /// <summary>
    /// Blend of base-cloud values read from independent copies of the shape volume, as Clouds.fx (TiledBase) blends the
    /// copies of its non-repeating tiling: <c>mean + Σ wᵢ(vᵢ − mean) / √(Σ wᵢ²)</c>, clamped to [0, 1] (Heitz &amp;
    /// Neyret 2018). Dividing by √(Σ wᵢ²) keeps the variance of the blend equal to that of one copy, so the coverage
    /// thresholds still cover the requested fraction where copies overlap; a plain weighted mean would narrow the
    /// distribution and thin or fill the clouds there. <paramref name="weights"/> sum to 1.
    /// </summary>
    public static float BlendBase(ReadOnlySpan<float> values, ReadOnlySpan<float> weights, float mean)
    {
        float sum = 0f, squares = 0f;
        for (int i = 0; i < values.Length; i++)
        {
            sum += weights[i] * (values[i] - mean);
            squares += weights[i] * weights[i];
        }
        return Math.Clamp(mean + sum / MathF.Sqrt(squares), 0f, 1f);
    }

    /// <summary>
    /// Coverage calibration: entry i is the base-cloud threshold above which a fraction i/(count−1) of the
    /// shape volume lies, i.e. <c>threshold(w) = Q(1 − w)</c>. Remapping the noise with this threshold makes
    /// the covered area equal the local coverage w of the weather model, so oktas mean what they say.
    /// </summary>
    public static float[] CoverageThresholds(ReadOnlySpan<byte> shape, int count)
    {
        const int Bins = 4096;
        var histogram = new int[Bins];
        int n = shape.Length / 4;
        for (int k = 0; k < n; k++)
        {
            float v = BaseCloud(shape[4 * k], shape[4 * k + 1], shape[4 * k + 2], shape[4 * k + 3]);
            histogram[Math.Clamp((int)(v * (Bins - 1) + 0.5f), 0, Bins - 1)]++;
        }
        var result = new float[count];
        for (int i = 0; i < count; i++)
        {
            double above = i / (double)(count - 1);           // wanted fraction above the threshold
            long target = (long)Math.Round((1.0 - above) * n); // texels at or below it
            long cumulative = 0;
            int bin = 0;
            while (bin < Bins - 1 && cumulative + histogram[bin] <= target)
                cumulative += histogram[bin++];
            result[i] = above <= 0 ? 1.0f : bin / (float)(Bins - 1);
        }
        return result;
    }

    /// <summary>
    /// Tileable 2D curl noise (RGBA8: R/G = velocity in [−1, 1] mapped to bytes) from the curl of a gradient
    /// noise fbm potential (Bridson et al. 2007). Divergence-free, so the domain warp it drives bends cloud
    /// walls into bulges without bunching the noise (used for both shape and detail, as in HZD 2015).
    /// </summary>
    public static byte[] GenerateCurl(int size, int seed)
    {
        uint s = (uint)seed * 0x27d4eb2fu + 0x165667b1u;
        var potential = new float[size * size];
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            float sum = 0, amp = 1, norm = 0;
            for (int o = 0; o < 3; o++)
            {
                int p = 4 << o;
                float k = p / (float)size;
                sum += amp * Perlin((x + 0.5f) * k, (y + 0.5f) * k, 0.5f, p, s + (uint)o * 31u);
                norm += amp;
                amp *= 0.5f;
            }
            potential[y * size + x] = sum / norm;
        }
        var vx = new float[size * size];
        var vy = new float[size * size];
        float max = 1e-6f;
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            float dpdx = potential[y * size + Wrap(x + 1, size)] - potential[y * size + Wrap(x - 1, size)];
            float dpdy = potential[Wrap(y + 1, size) * size + x] - potential[Wrap(y - 1, size) * size + x];
            int i = y * size + x;
            vx[i] = dpdy;
            vy[i] = -dpdx;
            max = MathF.Max(max, MathF.Max(MathF.Abs(vx[i]), MathF.Abs(vy[i])));
        }
        var data = new byte[size * size * 4];
        for (int i = 0; i < size * size; i++)
        {
            data[4 * i] = ToByte(vx[i] / max * 0.5f + 0.5f);
            data[4 * i + 1] = ToByte(vy[i] / max * 0.5f + 0.5f);
            data[4 * i + 2] = 128;
            data[4 * i + 3] = 255;
        }
        return data;
    }

    /// <summary>Next mip level of an RGBA8 cube (2×2×2 box filter). <paramref name="size"/> is the input side.</summary>
    public static byte[] Downsample(ReadOnlySpan<byte> level, int size)
    {
        int n = Math.Max(1, size / 2);
        var result = new byte[n * n * n * 4];
        for (int z = 0; z < n; z++)
        for (int y = 0; y < n; y++)
        for (int x = 0; x < n; x++)
        for (int c = 0; c < 4; c++)
        {
            int sum = 0;
            for (int dz = 0; dz < 2; dz++)
            for (int dy = 0; dy < 2; dy++)
            for (int dx = 0; dx < 2; dx++)
            {
                int sx = Math.Min(2 * x + dx, size - 1), sy = Math.Min(2 * y + dy, size - 1), sz = Math.Min(2 * z + dz, size - 1);
                sum += level[((sz * size + sy) * size + sx) * 4 + c];
            }
            result[((z * n + y) * n + x) * 4 + c] = (byte)((sum + 4) / 8);
        }
        return result;
    }

    /// <summary>
    /// Inverted Worley noise 1 − F1 on an <paramref name="size"/>³ grid with <paramref name="cells"/> feature
    /// cells per side (one jittered point per cell, indices wrapped → tileable). The 27 candidate points of a
    /// cell are gathered once into SoA lanes and the minimum distance is reduced with <see cref="Vector{T}"/>.
    /// </summary>
    internal static float[] InvertedWorley(int size, int cells, uint seed)
    {
        int cellCount = cells * cells * cells;
        var points = new Vector3[cellCount];
        for (int c = 0; c < cellCount; c++)
        {
            uint h = Hash((uint)c, seed);
            uint h2 = Hash(h, seed ^ 0x68e31da4u);
            uint h3 = Hash(h2, seed ^ 0xb5297a4du);
            points[c] = new Vector3(h * (1f / 4294967296f), h2 * (1f / 4294967296f), h3 * (1f / 4294967296f));
        }

        var result = new float[size * size * size];
        float scale = cells / (float)size;
        int lanes = Vector<float>.Count;
        int padded = (27 + lanes - 1) / lanes * lanes;
        Parallel.For(0, size * size, row =>
        {
            int z = row / size, y = row % size;
            Span<float> px = stackalloc float[padded];
            Span<float> py = stackalloc float[padded];
            Span<float> pz = stackalloc float[padded];
            px.Fill(1e6f);
            py.Fill(1e6f);
            pz.Fill(1e6f);
            float fy = (y + 0.5f) * scale, fz = (z + 0.5f) * scale;
            int cy = (int)fy, cz = (int)fz;
            int lastCx = -1;
            for (int x = 0; x < size; x++)
            {
                float fx = (x + 0.5f) * scale;
                int cx = (int)fx;
                if (cx != lastCx)
                {
                    int n = 0;
                    for (int dz = -1; dz <= 1; dz++)
                    for (int dy = -1; dy <= 1; dy++)
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        int ux = cx + dx, uy = cy + dy, uz = cz + dz;
                        int wx = Wrap(ux, cells), wy = Wrap(uy, cells), wz = Wrap(uz, cells);
                        var p = points[(wz * cells + wy) * cells + wx];
                        px[n] = ux + p.X;
                        py[n] = uy + p.Y;
                        pz[n] = uz + p.Z;
                        n++;
                    }
                    lastCx = cx;
                }

                var vx = new Vector<float>(fx);
                var vy = new Vector<float>(fy);
                var vz = new Vector<float>(fz);
                var best = new Vector<float>(float.MaxValue);
                for (int i = 0; i < padded; i += lanes)
                {
                    var ddx = new Vector<float>(px[i..]) - vx;
                    var ddy = new Vector<float>(py[i..]) - vy;
                    var ddz = new Vector<float>(pz[i..]) - vz;
                    best = Vector.Min(best, ddx * ddx + ddy * ddy + ddz * ddz);
                }
                float min = float.MaxValue;
                for (int i = 0; i < lanes; i++)
                    min = MathF.Min(min, best[i]);
                // F1 of a jittered grid rarely exceeds ~0.9 cells; normalise so the result spans [0, 1].
                result[(z * size + y) * size + x] = 1f - Math.Clamp(MathF.Sqrt(min) * 1.1f, 0f, 1f);
            }
        });
        return result;
    }

    /// <summary>Tileable improved-Perlin fbm (<paramref name="octaves"/> octaves from <paramref name="period"/> cells), in [0, 1].</summary>
    internal static float[] PerlinFbm(int size, int period, int octaves, uint seed)
    {
        var result = new float[size * size * size];
        Parallel.For(0, size, z =>
        {
            for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                float sum = 0, amp = 1, norm = 0;
                for (int o = 0; o < octaves; o++)
                {
                    int p = period << o;
                    float s = p / (float)size;
                    sum += amp * Perlin((x + 0.5f) * s, (y + 0.5f) * s, (z + 0.5f) * s, p, seed + (uint)o * 977u);
                    norm += amp;
                    amp *= 0.5f;
                }
                // Gradient noise is roughly ±0.7 in practice: stretch to [0, 1] with a mild contrast.
                result[(z * size + y) * size + x] = Math.Clamp(sum / norm * 0.85f + 0.5f, 0f, 1f);
            }
        });
        return result;
    }

    /// <summary>Tileable 3D improved Perlin noise (Perlin 2002 fade and gradient set), roughly in [−1, 1].</summary>
    public static float Perlin(float x, float y, float z, int period, uint seed)
    {
        int ix = (int)MathF.Floor(x), iy = (int)MathF.Floor(y), iz = (int)MathF.Floor(z);
        float fx = x - ix, fy = y - iy, fz = z - iz;
        float u = Fade(fx), v = Fade(fy), w = Fade(fz);
        float Corner(int dx, int dy, int dz) =>
            GradDot(Hash((uint)(Wrap(ix + dx, period) + Wrap(iy + dy, period) * 4099 + Wrap(iz + dz, period) * 8388593), seed),
                fx - dx, fy - dy, fz - dz);
        float x00 = Lerp(Corner(0, 0, 0), Corner(1, 0, 0), u);
        float x10 = Lerp(Corner(0, 1, 0), Corner(1, 1, 0), u);
        float x01 = Lerp(Corner(0, 0, 1), Corner(1, 0, 1), u);
        float x11 = Lerp(Corner(0, 1, 1), Corner(1, 1, 1), u);
        return Lerp(Lerp(x00, x10, v), Lerp(x01, x11, v), w);
    }

    private static float GradDot(uint h, float x, float y, float z) => (h % 12) switch
    {
        0 => x + y, 1 => -x + y, 2 => x - y, 3 => -x - y,
        4 => x + z, 5 => -x + z, 6 => x - z, 7 => -x - z,
        8 => y + z, 9 => -y + z, 10 => y - z, _ => -y - z,
    };

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float Fade(float t) => t * t * t * (t * (t * 6 - 15) + 10);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float Lerp(float a, float b, float t) => a + (b - a) * t;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float Fbm3(float a, float b, float c) => a * 0.625f + b * 0.25f + c * 0.125f;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float Remap(float v, float l0, float h0, float l1, float h1) =>
        Math.Clamp(l1 + (v - l0) * (h1 - l1) / (h0 - l0), 0f, 1f);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static byte ToByte(float v) => (byte)Math.Clamp((int)(v * 255f + 0.5f), 0, 255);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int Wrap(int a, int m)
    {
        int r = a % m;
        return r < 0 ? r + m : r;
    }

    /// <summary>lowbias32 integer hash (Chris Wellons).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static uint Hash(uint x, uint seed)
    {
        x ^= seed * 0x9e3779b9u;
        x ^= x >> 16;
        x *= 0x7feb352du;
        x ^= x >> 15;
        x *= 0x846ca68bu;
        x ^= x >> 16;
        return x;
    }
}

/// <summary>
/// Blue-noise threshold map by Ulichney's void-and-cluster method (1993, "The void-and-cluster method for
/// dither array generation"), toroidal so it tiles. Used to jitter ray-march start offsets: blue noise
/// leaves no low-frequency clumps, so the temporal filter removes the residual noise quickly.
/// </summary>
public static class BlueNoise
{
    /// <summary>Returns <paramref name="size"/>² ranks scaled to bytes (0…255), row-major.</summary>
    public static byte[] Generate(int size, int seed)
    {
        int n = size * size;
        const float Sigma = 1.5f;
        var kernel = new float[n];
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            int dx = Math.Min(x, size - x), dy = Math.Min(y, size - y);
            kernel[y * size + x] = MathF.Exp(-(dx * dx + dy * dy) / (2 * Sigma * Sigma));
        }

        var energy = new float[n];
        var on = new bool[n];
        void Toggle(int i, float sign)
        {
            on[i] = sign > 0;
            int ix = i % size, iy = i / size;
            for (int y = 0; y < size; y++)
            {
                int ky = (y - iy + size) % size * size;
                int row = y * size;
                for (int x = 0; x < size; x++)
                    energy[row + x] += sign * kernel[ky + (x - ix + size) % size];
            }
        }
        int Extreme(bool state, bool max)
        {
            int best = -1;
            float value = max ? float.MinValue : float.MaxValue;
            for (int i = 0; i < n; i++)
            {
                if (on[i] != state) continue;
                if (max ? energy[i] > value : energy[i] < value)
                {
                    value = energy[i];
                    best = i;
                }
            }
            return best;
        }

        // Initial binary pattern: ~10 % random points, relaxed by moving the tightest cluster to the largest void.
        var rng = new Random(seed);
        int initial = n / 10;
        for (int placed = 0; placed < initial;)
        {
            int i = rng.Next(n);
            if (on[i]) continue;
            Toggle(i, 1);
            placed++;
        }
        for (int iter = 0; iter < n; iter++)
        {
            int cluster = Extreme(true, true);
            Toggle(cluster, -1);
            int voidIdx = Extreme(false, false);
            Toggle(voidIdx, 1);
            if (voidIdx == cluster) break;
        }
        var prototype = (bool[])on.Clone();
        var prototypeEnergy = (float[])energy.Clone();

        var rank = new int[n];
        // Phase 1: rank the initial points by removing the tightest clusters.
        for (int r = initial - 1; r >= 0; r--)
        {
            int cluster = Extreme(true, true);
            Toggle(cluster, -1);
            rank[cluster] = r;
        }
        // Phases 2–3: fill the largest voids.
        Array.Copy(prototype, on, n);
        Array.Copy(prototypeEnergy, energy, n);
        for (int r = initial; r < n; r++)
        {
            int voidIdx = Extreme(false, false);
            Toggle(voidIdx, 1);
            rank[voidIdx] = r;
        }

        var result = new byte[n];
        for (int i = 0; i < n; i++)
            result[i] = (byte)(rank[i] * 256 / n);
        return result;
    }
}

/// <summary>
/// Disk cache for the generated noise volumes (a few seconds of CPU work on first start). Files carry a
/// small header (magic, version, size, seed, checksum); anything unexpected is regenerated.
/// </summary>
public static class CloudNoiseCache
{
    private const uint Magic = 0x4e435357; // "WSCN"

    /// <summary>Default cache directory: <c>data/cache/clouds</c>.</summary>
    public static string DefaultDirectory => Path.Combine(WingSim.Core.IO.DataPaths.Cache, "clouds");

    /// <summary>Loads <paramref name="name"/> from the cache, or generates and stores it.</summary>
    public static byte[] LoadOrGenerate(string directory, string name, int size, int seed, Func<int, int, byte[]> generate)
    {
        ArgumentNullException.ThrowIfNull(generate);
        string path = Path.Combine(directory, $"{name}-v{CloudNoise.Version}-{size}-{seed}.bin");
        int expected = size * size * size * 4;
        try
        {
            if (File.Exists(path))
            {
                using var reader = new BinaryReader(File.OpenRead(path));
                if (reader.ReadUInt32() == Magic && reader.ReadInt32() == CloudNoise.Version && reader.ReadInt32() == size
                    && reader.ReadInt32() == seed)
                {
                    ulong checksum = reader.ReadUInt64();
                    var data = reader.ReadBytes(expected);
                    if (data.Length == expected && Fnv1a(data) == checksum)
                        return data;
                }
            }
        }
        catch (IOException)
        {
            // Unreadable cache: fall through and regenerate.
        }

        var generated = generate(size, seed);
        try
        {
            Directory.CreateDirectory(directory);
            string temp = path + ".tmp";
            using (var writer = new BinaryWriter(File.Create(temp)))
            {
                writer.Write(Magic);
                writer.Write(CloudNoise.Version);
                writer.Write(size);
                writer.Write(seed);
                writer.Write(Fnv1a(generated));
                writer.Write(generated);
            }
            File.Move(temp, path, overwrite: true);
        }
        catch (IOException)
        {
            // Read-only or full disk: the noise still works, it just is not cached.
        }
        catch (UnauthorizedAccessException)
        {
            // Same as above.
        }
        return generated;
    }

    private static ulong Fnv1a(ReadOnlySpan<byte> data)
    {
        ulong h = 14695981039346656037ul;
        foreach (byte b in data)
        {
            h ^= b;
            h *= 1099511628211ul;
        }
        return h;
    }
}
