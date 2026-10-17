using WingSim.Engine.Graphics.Clouds;
using WingSim.Environment.Weather;

namespace WingSim.Tests;

/// <summary>
/// Cloud model (shared with physics) and the renderer's offline noise: tileability, determinism, coverage
/// calibration and per-genus profiles (docs/research/05 §4, docs/research/03 §7.1).
/// </summary>
public class CloudTests
{
    private const int Size = 32;
    private static readonly Lazy<byte[]> Shape = new(() => CloudNoise.GenerateShape(Size, 3));

    // ---- Noise volumes ------------------------------------------------------------------------------

    /// <summary>Mean |Δ| across the wrap seam vs. between interior neighbours, per channel and axis.</summary>
    private static double SeamRatio(byte[] data, int size, int channel, int axis)
    {
        double seam = 0, interior = 0;
        int seamCount = 0, interiorCount = 0;
        int Index(int x, int y, int z) => ((z * size + y) * size + x) * 4 + channel;
        for (int a = 0; a < size; a++)
        for (int b = 0; b < size; b++)
        for (int i = 0; i < size; i++)
        {
            int j = (i + 1) % size;
            int p = axis switch { 0 => Index(i, a, b), 1 => Index(a, i, b), _ => Index(a, b, i) };
            int q = axis switch { 0 => Index(j, a, b), 1 => Index(a, j, b), _ => Index(a, b, j) };
            double d = Math.Abs(data[p] - data[q]);
            if (j == 0) { seam += d; seamCount++; }
            else { interior += d; interiorCount++; }
        }
        return seam / seamCount / (interior / interiorCount + 1e-9);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void ShapeNoiseTilesSeamlesslyOnEveryAxis(int axis)
    {
        // A seam would show as a jump much larger than the typical neighbour difference.
        for (int channel = 0; channel < 4; channel++)
            Assert.InRange(SeamRatio(Shape.Value, Size, channel, axis), 0.5, 1.5);
    }

    [Fact]
    public void DetailNoiseTilesSeamlessly()
    {
        var detail = CloudNoise.GenerateDetail(16, 3);
        for (int axis = 0; axis < 3; axis++)
        for (int channel = 0; channel < 3; channel++)
            Assert.InRange(SeamRatio(detail, 16, channel, axis), 0.5, 1.5);
    }

    [Fact]
    public void PerlinNoiseIsPeriodic()
    {
        for (int i = 0; i < 50; i++)
        {
            float x = i * 0.37f, y = i * 0.11f + 0.3f, z = i * 0.23f;
            Assert.Equal(CloudNoise.Perlin(x, y, z, 8, 5), CloudNoise.Perlin(x + 8, y - 8, z + 16, 8, 5), 4);
        }
    }

    [Fact]
    public void NoiseIsDeterministicPerSeed()
    {
        Assert.Equal(Shape.Value, CloudNoise.GenerateShape(Size, 3));
        Assert.NotEqual(Shape.Value, CloudNoise.GenerateShape(Size, 4));
    }

    [Fact]
    public void ShapeNoiseUsesTheFullRange()
    {
        var data = Shape.Value;
        for (int channel = 0; channel < 4; channel++)
        {
            int min = 255, max = 0;
            for (int i = channel; i < data.Length; i += 4)
            {
                min = Math.Min(min, data[i]);
                max = Math.Max(max, data[i]);
            }
            Assert.True(max - min > 120, $"channel {channel} spans only {min}..{max}");
        }
    }

    [Fact]
    public void CoverageThresholdsCoverTheRequestedFraction()
    {
        // threshold(w): the fraction of the volume whose base-cloud value lies above it equals w, so the
        // rendered cloud area matches the weather model's local coverage (oktas mean what they say).
        var data = Shape.Value;
        var thresholds = CloudNoise.CoverageThresholds(data, 33);
        Assert.Equal(1f, thresholds[0]);
        for (int i = 1; i < thresholds.Length; i++)
            Assert.True(thresholds[i] <= thresholds[i - 1], "thresholds must decrease with coverage");

        int n = data.Length / 4;
        foreach (int i in new[] { 8, 16, 24 })
        {
            double w = i / 32.0;
            int above = 0;
            for (int k = 0; k < n; k++)
                if (CloudNoise.BaseCloud(data[4 * k], data[4 * k + 1], data[4 * k + 2], data[4 * k + 3]) > thresholds[i])
                    above++;
            Assert.InRange(above / (double)n, w - 0.03, w + 0.03);
        }
    }

    [Fact]
    public void BlendedCopiesKeepTheCalibratedCoverage()
    {
        // Where the shader's non-repeating tiling overlaps two or three independent copies of the shape volume, the
        // variance-preserving blend must still put a fraction w of the area above threshold(w). Pairs and triples of
        // independent texels stand for the copies (measured error ≤ 0.01; a plain weighted mean is off by up to 0.09).
        var data = Shape.Value;
        var thresholds = CloudNoise.CoverageThresholds(data, 33);
        float mean = CloudNoise.BaseCloudMean(data);
        int n = data.Length / 4;
        float Base(int k) => CloudNoise.BaseCloud(data[4 * k], data[4 * k + 1], data[4 * k + 2], data[4 * k + 3]);
        var rng = new Random(5);
        const int Samples = 200_000;
        Span<float> values = stackalloc float[3];
        foreach (var weights in new[] { new[] { 0.5f, 0.5f, 0f }, new[] { 0.75f, 0.25f, 0f }, new[] { 1f / 3, 1f / 3, 1f / 3 } })
        {
            foreach (int i in new[] { 4, 8, 16, 24, 28 })
            {
                double w = i / 32.0;
                int above = 0;
                for (int s = 0; s < Samples; s++)
                {
                    for (int c = 0; c < 3; c++)
                        values[c] = Base(rng.Next(n));
                    if (CloudNoise.BlendBase(values, weights, mean) > thresholds[i])
                        above++;
                }
                Assert.InRange(above / (double)Samples, w - 0.03, w + 0.03);
            }
        }
    }

    [Fact]
    public void CurlNoiseIsTileableAndCentred()
    {
        var curl = CloudNoise.GenerateCurl(32, 2);
        double mean = 0;
        for (int i = 0; i < 32 * 32; i++)
            mean += curl[4 * i] / 255.0 - 0.5;
        Assert.InRange(mean / (32 * 32), -0.08, 0.08);
        // Seam check on the x component along x.
        double seam = 0, interior = 0;
        for (int y = 0; y < 32; y++)
        for (int x = 0; x < 32; x++)
        {
            double d = Math.Abs(curl[4 * (y * 32 + x)] - curl[4 * (y * 32 + (x + 1) % 32)]);
            if (x == 31) seam += d / 32;
            else interior += d / (31 * 32);
        }
        Assert.InRange(seam / interior, 0.4, 1.6);
    }

    [Fact]
    public void BlueNoiseIsAFlatPermutation()
    {
        var noise = BlueNoise.Generate(32, 1);
        var histogram = new int[256];
        foreach (byte b in noise)
            histogram[b]++;
        // 1024 ranks scaled to bytes: every value appears exactly four times.
        Assert.All(histogram, count => Assert.Equal(4, count));
    }

    // ---- Shared cloud model -------------------------------------------------------------------------

    [Fact]
    public void WeatherMapIsDeterministicAndTileable()
    {
        var a = new CloudWeatherMap(11);
        var b = new CloudWeatherMap(11);
        var c = new CloudWeatherMap(12);
        Assert.True(a.Rgba.SequenceEqual(b.Rgba));
        Assert.False(a.Rgba.SequenceEqual(c.Rgba));
        for (int channel = 0; channel < 4; channel++)
            Assert.Equal(a.Sample(channel, 0.123, 0.456), a.Sample(channel, 1.123, -0.544), 12);
    }

    [Theory]
    [InlineData("cu", 2)]
    [InlineData("cu", 4)]
    [InlineData("sc", 6)]
    [InlineData("ac", 3)]
    public void LocalCoverageAveragesToTheReportedOktas(string type, int oktas)
    {
        var clouds = CloudLayers.Parse($"{type}:{oktas}:1500:2500", seed: 5);
        double sum = 0;
        int n = 0;
        for (int j = 0; j < 120; j++)
        for (int i = 0; i < 120; i++)
        {
            sum += clouds.LocalCoverage(0, i * 997.0, j * 1013.0);
            n++;
        }
        Assert.InRange(sum / n, oktas / 8.0 - 0.07, oktas / 8.0 + 0.07);
    }

    /// <summary>
    /// A weather transition changes a layer's wind: the field carries on from where it had drifted (integrated drift),
    /// instead of jumping by Δwind × time as with wind × time (research 08 §9.3). Physics and renderer read the same offset.
    /// </summary>
    [Fact]
    public void DriftCarriesOnAcrossAWindChange()
    {
        var slow = new CloudLayers([new CloudLayer(CloudType.Cumulus, 4, 1500, 2500, WindEast: 10, WindNorth: -2) { FieldSlot = 0 }], seed: 3);
        var fast = new CloudLayers([new CloudLayer(CloudType.Cumulus, 4, 1500, 2500, WindEast: 25, WindNorth: 5) { FieldSlot = 0 }], seed: 3);
        const double t = 3600;
        var continued = fast.ContinueDrift(slow, t);

        // At the hand-over the field is where the slow wind left it (36 km east), not where 25 m/s × 1 h would put it.
        Assert.Equal(slow.FieldOffset(0, t), continued.FieldOffset(0, t));
        Assert.Equal(36_000, continued.FieldOffset(0, t).East, 9);
        for (int i = 0; i < 20; i++)
            Assert.Equal(slow.LocalCoverage(0, i * 977.0, i * -613.0, t), continued.LocalCoverage(0, i * 977.0, i * -613.0, t), 12);
        // Then it moves with the new wind.
        var later = continued.FieldOffset(0, t + 10);
        Assert.Equal(36_000 + 250, later.East, 9);
        Assert.Equal(-7_200 + 50, later.North, 9);

        // A layer with no predecessor (another slot) starts its own drift at the hand-over.
        var other = new CloudLayers([new CloudLayer(CloudType.Altocumulus, 3, 4000, 4500, WindEast: 15) { FieldSlot = 3 }], seed: 3).ContinueDrift(slow, t);
        Assert.Equal((0.0, 0.0), other.FieldOffset(0, t));
    }

    [Fact]
    public void OvercastDeckIsCloudEverywhere()
    {
        var clouds = CloudLayers.Parse("st:ovc:300:700", seed: 2);
        for (int i = 0; i < 50; i++)
            Assert.Equal(1.0, clouds.LocalCoverage(0, i * 731.0, i * -517.0), 9);
    }

    [Fact]
    public void ProfilesAreZeroOutsideTheLayerAndShapedPerGenus()
    {
        foreach (CloudType type in Enum.GetValues<CloudType>())
        {
            var p = CloudLayers.Profile(type);
            Assert.Equal(0, p.Height(-0.01));
            Assert.Equal(0, p.Height(1.01));
            Assert.Equal(0, p.Height(0.0), 6);
            Assert.True(p.Height(1.0) < 0.05, $"{type} must end at the top");
            double peak = 0;
            for (double h = 0; h <= 1; h += 0.01)
                peak = Math.Max(peak, p.Height(h));
            Assert.InRange(peak, 0.99, 1.0);
        }
        // Cumulus rounds off from mid-height (dome); stratus is a flat sheet that stays dense higher up.
        var cu = CloudLayers.Profile(CloudType.Cumulus);
        var st = CloudLayers.Profile(CloudType.Stratus);
        Assert.True(cu.Height(0.7) < 0.5);
        Assert.True(st.Height(0.7) > 0.95);
        // Flat Cu base: dense within the lowest 10 % of the layer.
        Assert.True(cu.Height(0.1) > 0.95);
    }

    [Fact]
    public void InCloudVisibilityAndWaterContentMatchPublishedRanges()
    {
        // Stratus deck, overcast: σ = 0.0625 1/m → Koschmieder visibility 3.912/σ ≈ 63 m and LWC ≈ 0.25 g/m³
        // (St/Sc 0.1–0.5 g/m³, docs/research/03 §7.1; Kunkel 1984, β = 144.7·LWC^0.88 km⁻¹, gives ~93 m for this LWC
        // with the larger droplets of fog).
        var clouds = CloudLayers.Parse("st:ovc:300:700", seed: 2);
        Assert.True(clouds.IsInCloud(100, 200, 500));
        Assert.InRange(clouds.Visibility(100, 200, 500), 50, 120);
        Assert.InRange(clouds.LiquidWaterContent(100, 200, 500) * 1000, 0.1, 0.5);
        Assert.False(clouds.IsInCloud(100, 200, 250));
        Assert.Equal(double.PositiveInfinity, clouds.Visibility(100, 200, 900));
    }

    [Fact]
    public void ParsingHandlesMetarCoverageAndRejectsBadInput()
    {
        var clouds = CloudLayers.Parse("ac:3:4500:5000, cu:SCT:1500:2500,ci:2:9000:9500");
        Assert.Equal(2, clouds.Volumetric.Length);
        Assert.Equal(CloudType.Cumulus, clouds.Volumetric[0].Type); // sorted by base
        Assert.Equal(4, clouds.Volumetric[0].CoverageOktas);
        Assert.NotNull(clouds.Cirrus);
        Assert.Throws<FormatException>(() => CloudLayers.Parse("xx:4:1000:2000"));
        Assert.Throws<FormatException>(() => CloudLayers.Parse("cu:9:1000:2000"));
        Assert.Throws<ArgumentException>(() => CloudLayers.Parse("cu:4:1000:2000,sc:4:1500:2500"));
        Assert.Throws<ArgumentException>(() => CloudLayers.Parse("cu:4:2000:1000"));
    }

    [Fact]
    public void EachGenusScattersWithItsOwnDropletSize()
    {
        // The phase of each layer comes from twice its genus' effective radius (the radius the extinction uses), inside
        // the 5–50 µm range of the Jendersie & d'Eon 2023 fit: larger convective droplets scatter more forward.
        double st = 2e6 * CloudLayers.Profile(CloudType.Stratus).EffectiveRadius;
        double cb = 2e6 * CloudLayers.Profile(CloudType.Cumulonimbus).EffectiveRadius;
        Assert.InRange(st, 5, 50);
        Assert.InRange(cb, 5, 50);
        var stratus = CloudRenderer.PhaseParameters(st);
        var storm = CloudRenderer.PhaseParameters(cb);
        Assert.True(storm.X > stratus.X, $"g_HG {stratus.X:0.0000} (stratus) vs {storm.X:0.0000} (cumulonimbus)");
        Assert.InRange(stratus.X, 0.95f, 1f);
        Assert.InRange(stratus.W, 0f, 1f);
    }
}
