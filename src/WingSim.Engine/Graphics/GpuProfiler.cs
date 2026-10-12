using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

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
    /// <summary>Lighting set-up: IBL refresh and cloud shadow map (inside Scene).</summary>
    LightingSetup,
    /// <summary>Sun shadow maps (inside Scene).</summary>
    Shadows,
    /// <summary>Depth/normal pre-pass and GTAO (inside Scene; includes TerrainPrepass).</summary>
    AmbientOcclusion,
    /// <summary>Sky, stars and Moon (inside Scene).</summary>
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
}

/// <summary>
/// GPU time per frame section from OpenGL timestamp queries (<c>glQueryCounter(GL_TIMESTAMP)</c>, GL 3.3),
/// read back three frames later so the CPU never waits for the GPU. Wall-clock frame times are useless to
/// cost a 0.5 ms pass on a shared desktop GPU; GPU timestamps are not. MonoGame exposes no timer queries,
/// so the entry points come from <c>SDL_GL_GetProcAddress</c> of the SDL2 library DesktopGL already
/// loaded. Diagnostics only (<c>--gpu-timing</c>): <see cref="TryCreate"/> returns null elsewhere.
/// </summary>
public sealed unsafe class GpuProfiler : IDisposable
{
    private const uint GlTimestamp = 0x8E28;
    private const uint GlQueryResult = 0x8866;
    private const int Latency = 4; // frames in flight before a result is read
    private static readonly int SectionCount = Enum.GetValues<GpuSection>().Length;

    private readonly delegate* unmanaged<int, uint*, void> _genQueries;
    private readonly delegate* unmanaged<int, uint*, void> _deleteQueries;
    private readonly delegate* unmanaged<uint, uint, void> _queryCounter;
    private readonly delegate* unmanaged<uint, uint, ulong*, void> _getQueryObjectUi64;
    private readonly uint[] _queries;          // [frame slot][section][begin/end]
    private readonly bool[] _issued;           // [frame slot][section]
    private readonly double[] _sum;            // ms per section
    private readonly double[] _last;
    private readonly int[] _count;
    // CPU time between Begin and End of each section (draw submission, driver work, CPU-side passes), ms.
    private readonly long[] _cpuBegin;
    private readonly double[] _cpuSum;
    private readonly int[] _cpuCount;
    private int _slot;
    private long _frame;

    private GpuProfiler(nint gen, nint delete, nint counter, nint get)
    {
        _genQueries = (delegate* unmanaged<int, uint*, void>)gen;
        _deleteQueries = (delegate* unmanaged<int, uint*, void>)delete;
        _queryCounter = (delegate* unmanaged<uint, uint, void>)counter;
        _getQueryObjectUi64 = (delegate* unmanaged<uint, uint, ulong*, void>)get;
        _queries = new uint[Latency * SectionCount * 2];
        _issued = new bool[Latency * SectionCount];
        _sum = new double[SectionCount];
        _last = new double[SectionCount];
        _count = new int[SectionCount];
        _cpuBegin = new long[SectionCount];
        _cpuSum = new double[SectionCount];
        _cpuCount = new int[SectionCount];
        fixed (uint* q = _queries)
            _genQueries(_queries.Length, q);
    }

    /// <summary>A profiler on the current GL context, or null when the entry points are unavailable.</summary>
    public static GpuProfiler? TryCreate()
    {
        string[] names = ["libSDL2-2.0.so.0", "SDL2.dll", "libSDL2-2.0.0.dylib", "libSDL2.so"];
        foreach (var name in names)
        {
            if (!NativeLibrary.TryLoad(name, out var sdl))
                continue;
            if (!NativeLibrary.TryGetExport(sdl, "SDL_GL_GetProcAddress", out var getProcAddress))
                return null;
            var get = (delegate* unmanaged<byte*, nint>)getProcAddress;
            nint Proc(string function)
            {
                var bytes = Encoding.ASCII.GetBytes(function + "\0");
                fixed (byte* p = bytes)
                    return get(p);
            }
            nint gen = Proc("glGenQueries"), delete = Proc("glDeleteQueries"), counter = Proc("glQueryCounter"), result = Proc("glGetQueryObjectui64v");
            return gen == 0 || delete == 0 || counter == 0 || result == 0 ? null : new GpuProfiler(gen, delete, counter, result);
        }
        return null;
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
                if (!_issued[i])
                {
                    _last[s] = 0;
                    continue;
                }
                ulong begin, end;
                _getQueryObjectUi64(_queries[i * 2], GlQueryResult, &begin);
                _getQueryObjectUi64(_queries[i * 2 + 1], GlQueryResult, &end);
                double ms = (end - begin) * 1e-6;
                _last[s] = ms;
                _sum[s] += ms;
                _count[s]++;
            }
        }
        Array.Clear(_issued, _slot * SectionCount, SectionCount);
        _frame++;
    }

    public void Begin(GpuSection section)
    {
        _queryCounter(_queries[(_slot * SectionCount + (int)section) * 2], GlTimestamp);
        _cpuBegin[(int)section] = System.Diagnostics.Stopwatch.GetTimestamp();
    }

    public void End(GpuSection section)
    {
        int i = _slot * SectionCount + (int)section;
        _queryCounter(_queries[i * 2 + 1], GlTimestamp);
        _issued[i] = true;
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

    /// <summary>Mean GPU and CPU (submission) time per section since start or <see cref="ResetAverages"/>, two lines.</summary>
    public string Report()
    {
        var sb = new StringBuilder("GPU ms (mean):");
        for (int s = 0; s < SectionCount; s++)
        {
            if (_count[s] > 0)
                sb.Append(CultureInfo.InvariantCulture, $" {(GpuSection)s} {_sum[s] / _count[s]:0.000}");
        }
        sb.Append("\nCPU ms (mean):");
        for (int s = 0; s < SectionCount; s++)
        {
            if (_cpuCount[s] > 0)
                sb.Append(CultureInfo.InvariantCulture, $" {(GpuSection)s} {_cpuSum[s] / _cpuCount[s]:0.000}");
        }
        return sb.ToString();
    }

    public void Dispose()
    {
        fixed (uint* q = _queries)
            _deleteQueries(_queries.Length, q);
    }
}
