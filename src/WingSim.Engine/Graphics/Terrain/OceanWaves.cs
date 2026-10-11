using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Graphics.PackedVector;
using WingSim.Environment.Ocean;

namespace WingSim.Engine.Graphics.Terrain;

/// <summary>
/// The animated wave slopes of <see cref="OceanWaveField"/> as a 128² 16-bit texture with mips
/// (RGBA = slope x, z of cascade A, slope x, z of cascade B): the FFT runs on a worker thread one frame ahead,
/// the main thread only uploads (~170 KB), so the water costs no main-thread time beyond the copy. Slopes are stored
/// as 16-bit unsigned normalised values, slope / <see cref="SlopeRange"/> / 2 + ½ (step 6·10⁻⁵): float textures
/// (HalfVector4, Vector4) uploaded through MonoGame 3.8.4 DesktopGL read back correctly but sampled as zero in the
/// terrain shader on the GTX 1050 Ti, while normalised formats sample fine.
/// <para>
/// Mips are box averages of the slopes: a pixel that covers many waves sees their mean slope (≈ 0), and the
/// variance it lost is added back analytically in the shader from the spectrum (glint width).
/// </para>
/// </summary>
internal sealed class OceanWaves : IDisposable
{
    /// <summary>Mercator metres of one period of cascade A (and an eighth of it for B): divides the 16 384 m pattern wrap.</summary>
    public const double PatternPeriod = 2048.0 / 5;

    /// <summary>
    /// The cascades are sampled on rotated lattices with rational rotations, (4, 3)/5 for A and (12, 5)/13 for B:
    /// u = (4x + 3y)/2048, v = (−3x + 4y)/2048 and u = (12x + 5y)/1024, v = (−5x + 12y)/1024 in pattern metres. Neither
    /// is aligned with the world axes nor with the other (no grid in the glitter), their periods (409.6 m and
    /// 78.8 m) are in a ratio of 5.2, and both stay exactly periodic over the 16 384 m pattern wrap.
    /// </summary>
    public const double PatternPeriodB = 1024.0 / 13;

    private const int Size = OceanWaveField.Size;
    // A ring of textures: each upload goes to one the GPU is not sampling in the frames still in flight
    // (updating the texture of the previous frame stalled the main thread ~7 ms on the GTX 1050 Ti).
    private readonly Texture2D[] _ring = new Texture2D[3];
    private int _current;
    private readonly OceanWaveField _field = new();
    private readonly ulong[][] _back, _front;
    private readonly Thread _worker;
    private readonly object _lock = new();
    private readonly float[] _scratch = new float[Size * Size * 4];
    private double _requestTime, _requestWind, _requestDirX = 1, _requestDirZ, _requestPatch = 1;
    private bool _requested, _ready, _stop;
    private double _configuredWind = -1, _configuredDirX, _configuredDirZ, _configuredPatch;

    public OceanWaves(GraphicsDevice device)
    {
        for (int r = 0; r < _ring.Length; r++)
            _ring[r] = new Texture2D(device, Size, Size, true, SurfaceFormat.Rgba64);
        int levels = _ring[0].LevelCount;
        _back = new ulong[levels][];
        _front = new ulong[levels][];
        for (int l = 0; l < levels; l++)
        {
            int s = Math.Max(1, Size >> l);
            _back[l] = new ulong[s * s];
            _front[l] = new ulong[s * s];
            Array.Fill(_front[l], Encode(0, 0, 0, 0));
        }
        for (int l = 0; l < levels; l++)
        {
            foreach (var texture in _ring)
                texture.SetData(l, null, _front[l], 0, _front[l].Length);
        }
        _worker = new Thread(WorkerLoop) { IsBackground = true, Name = "Ocean waves", Priority = ThreadPriority.BelowNormal };
        _worker.Start();
    }

    public Texture2D Texture => _ring[_current];

    /// <summary>Largest slope magnitude stored (the shader decodes (t − ½) · 2 · range).</summary>
    public const float SlopeRange = 2f;

    private static ulong Encode(float a, float b, float c, float d) =>
        new Rgba64(Math.Clamp(a / (2 * SlopeRange) + 0.5f, 0f, 1f), Math.Clamp(b / (2 * SlopeRange) + 0.5f, 0f, 1f),
            Math.Clamp(c / (2 * SlopeRange) + 0.5f, 0f, 1f), Math.Clamp(d / (2 * SlopeRange) + 0.5f, 0f, 1f)).PackedValue;

    /// <summary>Diagnostics: uploads so far, RMS slope of the last field, wind it was built for.</summary>
    public int Uploads { get; private set; }
    public double RmsSlope { get; private set; }
    public double ConfiguredWind => _configuredWind;

    /// <summary>Unresolved slope variance and resolved cut-off of the spectrum currently shown.</summary>
    public double NyquistB => Math.PI * Size / (PatternPeriodB * _requestPatch);

    /// <summary>
    /// Main thread, once per frame: uploads the field computed for the previous request, and asks for the next
    /// one at <paramref name="time"/> (s). A patch is its pattern period in Mercator metres, i.e. that × cos(latitude)
    /// ground metres, so the waves keep their real size at any latitude.
    /// </summary>
    public void Update(double time, double wind10, double directionX, double directionZ, double latitudeDeg)
    {
        lock (_lock)
        {
            if (_ready)
            {
                for (int l = 0; l < _front.Length; l++)
                    _ring[(_current + 1) % _ring.Length].SetData(l, null, _front[l], 0, _front[l].Length);
                _current = (_current + 1) % _ring.Length;
                _ready = false;
                Uploads++;
            }
            _requestTime = time;
            _requestWind = wind10;
            _requestDirX = directionX;
            _requestDirZ = directionZ;
            _requestPatch = Math.Max(0.05, Math.Cos(latitudeDeg * Math.PI / 180)); // ground metres per pattern metre
            _requested = true;
            Monitor.Pulse(_lock);
        }
    }

    private void WorkerLoop()
    {
        while (true)
        {
            double time, wind, dx, dz, patch;
            lock (_lock)
            {
                while (!_requested && !_stop)
                    Monitor.Wait(_lock);
                if (_stop)
                    return;
                _requested = false;
                (time, wind, dx, dz, patch) = (_requestTime, _requestWind, _requestDirX, _requestDirZ, _requestPatch);
            }
            // Rebuild the amplitudes only when the sea state really changed (a new draw re-randomises the waves).
            double turn = dx * _configuredDirZ - dz * _configuredDirX;
            if (Math.Abs(wind - _configuredWind) > 0.25 || Math.Abs(turn) > 0.05 || Math.Abs(patch / _configuredPatch - 1) > 0.01)
            {
                // The wind in each cascade's rotated texture frame (see PatternPeriodB).
                _field.Configure(wind, (0.8 * dx + 0.6 * dz, -0.6 * dx + 0.8 * dz), PatternPeriod * patch,
                    ((12 * dx + 5 * dz) / 13, (-5 * dx + 12 * dz) / 13), PatternPeriodB * patch);
                (_configuredWind, _configuredDirX, _configuredDirZ, _configuredPatch) = (wind, dx, dz, patch);
            }
            _field.Update(time);
            Pack();
            lock (_lock)
            {
                for (int l = 0; l < _front.Length; l++)
                    (_front[l], _back[l]) = (_back[l], _front[l]);
                _ready = true;
            }
        }
    }

    /// <summary>Slopes with a box-filtered mip chain (into the back buffers).</summary>
    private void Pack()
    {
        var a = _field.SlopesA;
        var b = _field.SlopesB;
        for (int k = 0; k < Size * Size; k++)
        {
            _scratch[k * 4] = a[2 * k];
            _scratch[k * 4 + 1] = a[2 * k + 1];
            _scratch[k * 4 + 2] = b[2 * k];
            _scratch[k * 4 + 3] = b[2 * k + 1];
        }
        double squares = 0;
        for (int k = 0; k < Size * Size * 4; k++)
            squares += _scratch[k] * (double)_scratch[k];
        RmsSlope = Math.Sqrt(squares / (Size * Size));
        int size = Size;
        for (int level = 0; level < _back.Length; level++)
        {
            var target = _back[level];
            for (int k = 0; k < size * size; k++)
                target[k] = Encode(_scratch[k * 4], _scratch[k * 4 + 1], _scratch[k * 4 + 2], _scratch[k * 4 + 3]);
            if (size == 1)
                break;
            int half = size / 2;
            for (int j = 0; j < half; j++)
            {
                for (int i = 0; i < half; i++)
                {
                    for (int c = 0; c < 4; c++)
                    {
                        float sum = _scratch[((2 * j) * size + 2 * i) * 4 + c] + _scratch[((2 * j) * size + 2 * i + 1) * 4 + c]
                                    + _scratch[((2 * j + 1) * size + 2 * i) * 4 + c] + _scratch[((2 * j + 1) * size + 2 * i + 1) * 4 + c];
                        _scratch[(j * half + i) * 4 + c] = 0.25f * sum;
                    }
                }
            }
            size = half;
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _stop = true;
            Monitor.PulseAll(_lock);
        }
        _worker.Join(TimeSpan.FromSeconds(2));
        foreach (var texture in _ring)
            texture.Dispose();
    }
}
