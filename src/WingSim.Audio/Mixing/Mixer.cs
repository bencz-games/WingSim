using WingSim.Audio.Dsp;

namespace WingSim.Audio.Mixing;

/// <summary>
/// The software mixer (research 14 E2 decision 1). The main thread publishes a <see cref="MixerParameters"/> per frame;
/// the audio thread (or an offline render) calls <see cref="Render"/> for blocks of <see cref="AudioFormat.BlockFrames"/>
/// frames. Each voice reads its 16-bit sample with 4-point Hermite interpolation at any rate (no pitch limit: Doppler and
/// the FlightGear pitch curves multiply freely), ramps its gains and rate linearly across the block (no zipper noise),
/// and adds into its bus; each emitter bus then runs its path filter (<see cref="BusFilter"/>: air absorption, airframe
/// transmission loss); the buses sum into the master, which a soft limiter keeps below full scale. Nothing allocates
/// after construction, on either thread.
/// </summary>
public sealed class Mixer
{
    /// <summary>Voice pool size (research 14 E2 §2).</summary>
    public const int MaxVoices = 128;

    /// <summary>Emitters with their own path filter (the user's aircraft; AI traffic later).</summary>
    public const int MaxEmitters = 4;

    /// <summary>Delay of the emitter buses (their FIR's group delay), frames.</summary>
    public const int ExteriorLatencyFrames = BusFilter.Latency;

    private const float StopRampSeconds = 0.010f;

    // Parameter exchange: three buffers, the index of the newest published one plus a fresh flag in _exchange.
    private readonly MixerParameters[] _buffers = [new(), new(), new()];
    private int _exchange = 1;
    private int _write;
    private int _read = 2;
    private MixerParameters _current;
    private bool _haveParameters;

    // Voice state, owned by the rendering thread.
    private readonly VoiceState[] _voices = new VoiceState[MaxVoices];
    private readonly int[] _finished = new int[MaxVoices];

    private readonly float[][] _buses = new float[MaxEmitters + 1][];
    private readonly BusFilter[] _filters = new BusFilter[MaxEmitters + 1];
    private readonly int[] _sinceDesign = new int[MaxEmitters + 1];
    private readonly double[] _alpha = new double[BusFilter.FftSize / 2 + 1];
    private AtmosphericAbsorption.Air _alphaAir;
    private float _master = 1;
    private long _framesRendered;

    /// <summary>Creates a silent mixer.</summary>
    public Mixer()
    {
        for (int b = 0; b <= MaxEmitters; b++)
            _buses[b] = new float[AudioFormat.BlockSamples];
        UpdateAbsorption(AtmosphericAbsorption.Air.Reference);
        for (int b = 1; b <= MaxEmitters; b++)
            _filters[b] = new BusFilter(_alpha);
        _current = _buffers[_read];
        for (int v = 0; v < MaxVoices; v++)
            _finished[v] = -1;
    }

    /// <summary>
    /// Simulation time of the first frame of the next block. In exact mode (offline renders) it advances by the
    /// block length from <see cref="SetClock"/>; otherwise each new parameter set snaps it to its own time, the
    /// real-time convention: what the main thread just computed is what plays next.
    /// </summary>
    public double BlockTime { get; private set; }

    /// <summary>Whether <see cref="BlockTime"/> runs on the sample clock (offline) instead of snapping.</summary>
    public bool ExactClock { get; private set; }

    /// <summary>Frames rendered since construction.</summary>
    public long FramesRendered => Interlocked.Read(ref _framesRendered);

    /// <summary>Puts the mixer on the sample clock, the first frame of the next block at <paramref name="time"/> (offline).</summary>
    /// <param name="time">Simulation time, s.</param>
    public void SetClock(double time)
    {
        BlockTime = time;
        ExactClock = true;
    }

    /// <summary>The parameter set to fill this frame (main thread). Every used field must be written: it is not cleared.</summary>
    /// <returns>The back buffer.</returns>
    public MixerParameters BeginWrite() => _buffers[_write];

    /// <summary>Hands the buffer from <see cref="BeginWrite"/> to the rendering thread (lock-free).</summary>
    public void Publish()
    {
        int previous = Interlocked.Exchange(ref _exchange, _write | 4);
        _write = previous & 3;
    }

    /// <summary>
    /// The last <see cref="VoiceParameters.Generation"/> of voice <paramref name="voice"/> that played to its end (a
    /// one-shot sample finished, or a stopped voice faded out), −1 before any. Read on the main thread.
    /// </summary>
    /// <param name="voice">Voice slot.</param>
    /// <returns>The generation.</returns>
    public int FinishedGeneration(int voice) => Volatile.Read(ref _finished[voice]);

    /// <summary>Renders one block of interleaved stereo (rendering thread). Allocation-free.</summary>
    /// <param name="output">Exactly <see cref="AudioFormat.BlockSamples"/> samples.</param>
    public void Render(Span<float> output)
    {
        if (output.Length != AudioFormat.BlockSamples)
            throw new ArgumentException($"A block is {AudioFormat.BlockSamples} samples.", nameof(output));
        if ((Volatile.Read(ref _exchange) & 4) != 0)
        {
            int previous = Interlocked.Exchange(ref _exchange, _read);
            _read = previous & 3;
            _current = _buffers[_read];
            _haveParameters = true;
            if (!ExactClock)
                BlockTime = _current.Time;
        }
        for (int b = 0; b <= MaxEmitters; b++)
            Array.Clear(_buses[b]);
        if (_haveParameters)
        {
            var p = _current;
            if (p.Air != _alphaAir)
                UpdateAbsorption(p.Air);
            for (int v = 0; v < MaxVoices; v++)
                RenderVoice(v, in p.Voices[v], p.Time);
            for (int b = 1; b <= MaxEmitters; b++)
            {
                ref readonly var bus = ref p.Buses[b];
                if (!bus.Active)
                    continue;
                var filter = _filters[b];
                bool wallChanged = bus.Wall != filter.Transmission;
                double rel = Math.Abs(bus.Distance - filter.Distance) / Math.Max(10, bus.Distance);
                if (wallChanged || (++_sinceDesign[b] >= 4 && rel > 0.002))
                {
                    filter.Design(bus.Distance, bus.Wall);
                    _sinceDesign[b] = 0;
                }
                filter.Process(_buses[b]);
            }
        }
        float target = _haveParameters ? _current.MasterGain : 0;
        float master = _master, step = (target - master) / AudioFormat.BlockFrames;
        for (int i = 0; i < AudioFormat.BlockFrames; i++)
        {
            float l = 0, r = 0;
            for (int b = 0; b <= MaxEmitters; b++)
            {
                l += _buses[b][2 * i];
                r += _buses[b][2 * i + 1];
            }
            master += step;
            output[2 * i] = SoftClip(l * master);
            output[2 * i + 1] = SoftClip(r * master);
        }
        _master = target;
        BlockTime += AudioFormat.BlockSeconds;
        Interlocked.Add(ref _framesRendered, AudioFormat.BlockFrames);
    }

    /// <summary>
    /// Linear to 0.8 of full scale, then a tanh knee that reaches full scale only asymptotically: the warnings stay
    /// intelligible over a loud cockpit instead of wrapping or hard clipping.
    /// </summary>
    private static float SoftClip(float x)
    {
        const float knee = 0.8f;
        float a = MathF.Abs(x);
        if (a <= knee)
            return x;
        float y = knee + (1 - knee) * MathF.Tanh((a - knee) / (1 - knee));
        return MathF.CopySign(y, x);
    }

    private void UpdateAbsorption(AtmosphericAbsorption.Air air)
    {
        _alphaAir = air;
        for (int k = 0; k < _alpha.Length; k++)
            _alpha[k] = air.DbPerMetre((double)k * AudioFormat.SampleRate / BusFilter.FftSize);
        for (int b = 1; b <= MaxEmitters; b++)
        {
            if (_filters[b] is { } f)
                f.Design(Math.Max(0, f.Distance), f.Transmission);
        }
    }

    private void RenderVoice(int index, in VoiceParameters p, double paramsTime)
    {
        ref var s = ref _voices[index];
        var sample = p.Sample;
        if (sample is null)
        {
            s.Sounding = false;
            return;
        }
        if (p.Playing && (p.Generation != s.Generation || sample != s.Sample))
        {
            s.Generation = p.Generation;
            s.Sample = sample;
            s.Phase = p.StartPhase + p.Rate * (BlockTime - paramsTime) * AudioFormat.SampleRate;
            if (p.Loop && s.Phase >= sample.Frames)
                s.Phase %= sample.Frames;
            s.Rate = p.Rate;
            s.GainLeft = s.GainRight = 0;
            s.Sounding = s.Phase < sample.Frames;
            s.Ended = false;
            s.Attack = p.AttackSeconds;
            if (!s.Sounding)
            {
                Volatile.Write(ref _finished[index], s.Generation);
                return;
            }
        }
        else if (!s.Sounding || p.Generation != s.Generation)
        {
            return;
        }
        float targetL = p.Playing ? p.GainLeft : 0, targetR = p.Playing ? p.GainRight : 0;
        int frames = AudioFormat.BlockFrames;
        // A start ramps over its attack (shorter than a block for one-shots), a stop over 10 ms.
        int ramp = frames;
        if (s.Attack > 0)
        {
            ramp = Math.Clamp((int)(s.Attack * AudioFormat.SampleRate), 1, frames);
            s.Attack = 0;
        }
        else if (!p.Playing)
        {
            ramp = Math.Min(frames, (int)(StopRampSeconds * AudioFormat.SampleRate));
        }
        float gl = s.GainLeft, gr = s.GainRight;
        float dgl = (targetL - gl) / ramp, dgr = (targetR - gr) / ramp;
        double rate = s.Rate, drate = (p.Rate - rate) / frames;
        double phase = s.Phase;
        var data = sample.Data;
        int length = sample.Frames;
        bool loop = p.Loop;
        var bus = _buses[Math.Min((int)p.Bus, MaxEmitters)];
        const float scale = 1f / 32768f;
        bool ended = false;
        if (sample.Channels == 1)
        {
            for (int i = 0; i < frames; i++)
            {
                if (i < ramp)
                {
                    gl += dgl;
                    gr += dgr;
                }
                if (phase >= 0)
                {
                    int ip = (int)phase;
                    float t = (float)(phase - ip);
                    // data[ip + Lead - 1 .. ip + Lead + 2]: frames ip-1 .. ip+2.
                    float y = Hermite(data[ip], data[ip + 1], data[ip + 2], data[ip + 3], t) * scale;
                    bus[2 * i] += y * gl;
                    bus[2 * i + 1] += y * gr;
                }
                phase += rate;
                rate += drate;
                if (phase >= length)
                {
                    if (loop)
                    {
                        phase -= length * Math.Floor(phase / length);
                    }
                    else
                    {
                        ended = true;
                        break;
                    }
                }
            }
        }
        else
        {
            for (int i = 0; i < frames; i++)
            {
                if (i < ramp)
                {
                    gl += dgl;
                    gr += dgr;
                }
                if (phase >= 0)
                {
                    int ip = (int)phase;
                    float t = (float)(phase - ip);
                    int o = 2 * ip;
                    float yl = Hermite(data[o], data[o + 2], data[o + 4], data[o + 6], t) * scale;
                    float yr = Hermite(data[o + 1], data[o + 3], data[o + 5], data[o + 7], t) * scale;
                    bus[2 * i] += yl * gl;
                    bus[2 * i + 1] += yr * gr;
                }
                phase += rate;
                rate += drate;
                if (phase >= length)
                {
                    if (loop)
                    {
                        phase -= length * Math.Floor(phase / length);
                    }
                    else
                    {
                        ended = true;
                        break;
                    }
                }
            }
        }
        s.Phase = phase;
        s.Rate = p.Rate;
        s.GainLeft = targetL;
        s.GainRight = targetR;
        if (ended || !p.Playing)
        {
            s.Sounding = false;
            s.Ended = true;
            Volatile.Write(ref _finished[index], s.Generation);
        }
    }

    /// <summary>4-point, 3rd-order Hermite (Catmull–Rom) interpolation between x1 and x2.</summary>
    private static float Hermite(float x0, float x1, float x2, float x3, float t)
    {
        float c1 = 0.5f * (x2 - x0);
        float c2 = x0 - 2.5f * x1 + 2f * x2 - 0.5f * x3;
        float c3 = 0.5f * (x3 - x0) + 1.5f * (x1 - x2);
        return ((c3 * t + c2) * t + c1) * t + x1;
    }

    /// <summary>Per-voice state of the rendering thread.</summary>
    private struct VoiceState
    {
        public Sample? Sample;
        public int Generation;
        public double Phase;
        public double Rate;
        public float GainLeft, GainRight;
        public float Attack;
        public bool Sounding;
        public bool Ended;
    }

    /// <summary>The bus filter of emitter bus <paramref name="bus"/> (tests).</summary>
    /// <param name="bus">1..<see cref="MaxEmitters"/>.</param>
    /// <returns>The filter.</returns>
    internal BusFilter FilterOf(int bus) => _filters[bus];
}
