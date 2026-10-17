using System.Globalization;
using System.Text;
using Microsoft.Xna.Framework.Graphics;

namespace WingSim.Engine.Graphics;

/// <summary>Sections of the frame timed by <see cref="GpuProfiler"/>.</summary>
public enum GpuSection
{
    Frame,
    Scene,
    MotionVectors,
    TaaResolve,
    Overlays,
    Resample,
    Post,
    PostAntiAliasing,
    /// <summary>Globe terrain, shaded pass (inside Scene).</summary>
    Terrain,
    /// <summary>Globe terrain, depth/normal pre-pass for GTAO (inside Scene).</summary>
    TerrainPrepass,
    /// <summary>Lighting set-up: shadow cascade fit and IBL refresh when the sky changed (inside Scene).</summary>
    LightingSetup,
    /// <summary>Sun shadow maps (inside Scene).</summary>
    Shadows,
    /// <summary>Depth/normal pre-pass and GTAO (inside Scene; includes TerrainPrepass).</summary>
    AmbientOcclusion,
    /// <summary>Tiled culling of the local lights against the pre-pass depth (inside Scene).</summary>
    LightCulling,
    /// <summary>Sky and stars (inside Scene).</summary>
    Sky,
    /// <summary>Opaque geometry: pavement, terrain, aircraft, airport lights (inside Scene; includes Terrain).</summary>
    Opaque,
    /// <summary>Volumetric clouds: march, reprojection and composite (inside Scene).</summary>
    Clouds,
    /// <summary>Glass and other transparents (inside Scene).</summary>
    Transparent,
    /// <summary>Airport pavements (inside Opaque).</summary>
    Pavement,
    /// <summary>The aircraft's opaque primitives (inside Opaque).</summary>
    Aircraft,
    /// <summary>Weather medium (fog, rain, shafts): march and composite (inside Scene).</summary>
    Atmosphere,
    /// <summary>Weather overlays (precipitation particles, contrails; inside Overlays).</summary>
    WeatherOverlays,
    /// <summary>Weather medium ray march and blur (inside Atmosphere).</summary>
    AtmosphereMarch,
    /// <summary>Airport furniture: signs, windsocks, ILS, approach structures, fences, jet bridges (inside Opaque).</summary>
    Furniture,
    /// <summary>City buildings and bridges, shaded pass (inside Opaque).</summary>
    City,
    /// <summary>City buildings, depth/normal pre-pass (inside AmbientOcclusion).</summary>
    CityPrepass,
    /// <summary>City buildings in the view shadow cascades (inside Shadows).</summary>
    CityShadows,
    /// <summary>Clouds: one band of the sun's transmittance cascades (inside Clouds).</summary>
    CloudShadowCascades,
    /// <summary>Clouds: the exact transmittance towards the sun's and the Moon's discs (inside Clouds).</summary>
    CloudBodyTransmittance,
    /// <summary>Clouds: the half-resolution march of the texels due this frame through every layer (inside Clouds).</summary>
    CloudMarch,
    /// <summary>Clouds: the march of the texels outside the schedule that must be marched now (inside CloudMarch).</summary>
    CloudMarchExtra,
    /// <summary>Clouds: which texels outside the schedule must be marched now, marked in the stencil (inside CloudMarchExtra).</summary>
    CloudMarchNeed,
    /// <summary>Clouds: the half-resolution history, reprojected and blended (inside Clouds).</summary>
    CloudReconstruction,
    /// <summary>Clouds: the column map of the light under and inside the layers, every few frames (inside Clouds).</summary>
    CloudColumn,
    /// <summary>Clouds: full-resolution composite at each pixel's depth with the clouds' motion vectors, and the depth merge (inside Clouds).</summary>
    CloudComposite,
    /// <summary>Clouds: cloud depth merged into the linear depth for the TAA (inside CloudComposite).</summary>
    CloudDepthMerge,
    /// <summary>Airport buildings (inside Opaque).</summary>
    Buildings,
    /// <summary>Aeronautical lights' reflections in a wet pavement (inside Opaque; the lights themselves are in Overlays).</summary>
    AirportLights,
    /// <summary>The lamps' occlusion history: one texel per aircraft lamp and airport light (inside Overlays).</summary>
    LampVisibility,
    /// <summary>The flight setup's globe: atmosphere, surface patches and markers (instead of Scene while it is shown).</summary>
    Globe,
    /// <summary>The menus: backdrop blur and the UI batch.</summary>
    Menus,
    /// <summary>Compute work over the opaque scene (<see cref="ISceneCompute"/>; inside Scene).</summary>
    SceneCompute,
    /// <summary>The sun's disc and the Moon over the sky after the cloud composite (inside Scene).</summary>
    Discs,
}

/// <summary>
/// GPU time per frame section from GPU timestamps (<see cref="GpuTimestampPool"/>, the MonoGame fork's Vulkan timestamp
/// queries in the frame's command buffer), read back <see cref="Latency"/> frames later so the CPU never waits for the
/// GPU. Wall-clock frame times are useless to cost a 0.5 ms pass on a shared desktop GPU; GPU timestamps are not.
/// Diagnostics only (<c>--gpu-timing</c>): <see cref="TryCreate"/> returns null on a device without timestamp queries.
/// </summary>
public sealed class GpuProfiler : IDisposable
{
    private const int Latency = 4; // frames in flight before a result is read
    private static readonly int SectionCount = Enum.GetValues<GpuSection>().Length;

    private readonly GpuTimestampPool _stamps; // [frame slot][section][begin/end]
    private readonly bool[] _issued;          // [frame slot][section]
    private readonly bool[] _slotTimed;       // [frame slot]: the backend accepted this frame's timestamps
    private readonly double[] _sum;           // ms per section
    private readonly double[] _last;
    private readonly int[] _count;
    private const int MaxSamples = 512;       // per section, for the median (a few frames with a pipeline compile or a driver
    private readonly float[] _samples;        // stall moved the means by up to 1 ms between otherwise equal runs)
    // CPU time between Begin and End of each section (draw submission, driver work, CPU-side passes), ms.
    private readonly long[] _cpuBegin;
    private readonly double[] _cpuSum;
    private readonly int[] _cpuCount;
    private int _slot;
    private long _frame;

    private GpuProfiler(GpuTimestampPool stamps)
    {
        _stamps = stamps;
        _issued = new bool[Latency * SectionCount];
        _slotTimed = new bool[Latency];
        _sum = new double[SectionCount];
        _last = new double[SectionCount];
        _count = new int[SectionCount];
        _samples = new float[SectionCount * MaxSamples];
        _cpuBegin = new long[SectionCount];
        _cpuSum = new double[SectionCount];
        _cpuCount = new int[SectionCount];
    }

    /// <summary>A profiler on <paramref name="device"/>, or null when the device offers no GPU timestamps.</summary>
    public static GpuProfiler? TryCreate(GraphicsDevice device)
    {
        try
        {
            return new GpuProfiler(new GpuTimestampPool(device, Latency * SectionCount * 2));
        }
        catch (NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>Starts a frame: collects the frame issued <see cref="Latency"/> − 1 frames ago and reuses its queries.</summary>
    public void BeginFrame()
    {
        _slot = (int)(_frame % Latency);
        if (_frame >= Latency)
        {
            for (int s = 0; s < SectionCount; s++)
            {
                int i = _slot * SectionCount + s;
                if (!_issued[i] || !_stamps.TryGetNanoseconds(i * 2, out ulong begin) || !_stamps.TryGetNanoseconds(i * 2 + 1, out ulong end))
                {
                    _last[s] = 0;
                    continue;
                }
                double ms = (end - begin) * 1e-6;
                _last[s] = ms;
                if (_count[s] < MaxSamples)
                    _samples[s * MaxSamples + _count[s]] = (float)ms;
                _sum[s] += ms;
                _count[s]++;
            }
        }
        Array.Clear(_issued, _slot * SectionCount, SectionCount);
        _slotTimed[_slot] = _stamps.Reset(_slot * SectionCount * 2, SectionCount * 2);
        _frame++;
    }

    public void Begin(GpuSection section)
    {
        if (_slotTimed[_slot])
            _stamps.Write((_slot * SectionCount + (int)section) * 2);
        _cpuBegin[(int)section] = System.Diagnostics.Stopwatch.GetTimestamp();
    }

    public void End(GpuSection section)
    {
        int i = _slot * SectionCount + (int)section;
        if (_slotTimed[_slot])
        {
            _stamps.Write(i * 2 + 1);
            _issued[i] = true;
        }
        _cpuSum[(int)section] += System.Diagnostics.Stopwatch.GetElapsedTime(_cpuBegin[(int)section]).TotalMilliseconds;
        _cpuCount[(int)section]++;
    }

    /// <summary>Mean GPU time of a section since start or <see cref="ResetAverages"/>, ms (0 if it did not run).</summary>
    public double Mean(GpuSection section) => _count[(int)section] > 0 ? _sum[(int)section] / _count[(int)section] : 0;

    /// <summary>Last measured GPU time of a section, ms (0 if it did not run).</summary>
    public double Last(GpuSection section) => _last[(int)section];

    /// <summary>Clears the running averages (e.g. after warm-up frames).</summary>
    public void ResetAverages()
    {
        Array.Clear(_sum);
        Array.Clear(_count);
        Array.Clear(_cpuSum);
        Array.Clear(_cpuCount);
    }

    /// <summary>
    /// Mean and median GPU time and mean CPU (submission) time per section since start or <see cref="ResetAverages"/>, three
    /// lines (the median of the first 512 frames: the comparison between builds, which the mean's stalls blurred).
    /// </summary>
    public string Report()
    {
        var sb = new StringBuilder("GPU ms (mean):");
        for (int s = 0; s < SectionCount; s++)
        {
            if (_count[s] > 0)
                sb.Append(CultureInfo.InvariantCulture, $" {(GpuSection)s} {_sum[s] / _count[s]:0.000}");
        }
        sb.Append("\nGPU ms (median):");
        for (int s = 0; s < SectionCount; s++)
        {
            int n = Math.Min(_count[s], MaxSamples);
            if (n == 0)
                continue;
            var sorted = _samples.AsSpan(s * MaxSamples, n).ToArray();
            Array.Sort(sorted);
            double median = n % 2 == 1 ? sorted[n / 2] : 0.5 * (sorted[n / 2 - 1] + sorted[n / 2]);
            sb.Append(CultureInfo.InvariantCulture, $" {(GpuSection)s} {median:0.000}");
        }
        sb.Append("\nCPU ms (mean):");
        for (int s = 0; s < SectionCount; s++)
        {
            if (_cpuCount[s] > 0)
                sb.Append(CultureInfo.InvariantCulture, $" {(GpuSection)s} {_cpuSum[s] / _cpuCount[s]:0.000}");
        }
        return sb.ToString();
    }

    public void Dispose() => _stamps.Dispose();
}
