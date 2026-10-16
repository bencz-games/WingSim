using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using WingSim.Audio.Dsp;

namespace WingSim.Audio.Mixing;

/// <summary>
/// The software mixer (research 14 E2 decision 1). The main thread publishes a <see cref="MixerParameters"/> per frame;
/// the audio thread (or an offline render) calls <see cref="Render"/> for blocks of <see cref="AudioFormat.BlockFrames"/>
/// frames. Each voice reads its 16-bit sample with 4-point Hermite interpolation at any rate (no pitch limit: Doppler and
/// the FlightGear pitch curves multiply freely), follows its rate along the published slope and ramps its gains linearly
/// across the block (no zipper noise), and adds into its bus; each emitter bus then runs its path filter
/// (<see cref="BusFilter"/>: air absorption, airframe transmission loss, ground reflection); the buses sum into the
/// master, which a slow compressor and a soft limiter keep in range for playback (<see cref="MasterDynamics"/>). Nothing
/// allocates after construction, on either thread.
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

    // Playback dynamics: threshold, ratio, attack and release of the master compressor (per block of 10 ms).
    private const float CompressorThreshold = 0.25f; // −12 dBFS
    private const float CompressorRatio = 4f;
    private const float CompressorAttack = 0.5f;     // share of the gap closed per block going down (≈ 15 ms)
    private const float CompressorRelease = 0.02f;   // going back up (≈ 0.5 s)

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
    private double _speedOfSound = 340.294;
    private float _master = 1;
    private float _compressorGain = 1;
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

    /// <summary>Gain of the master compressor in the last block (1 = not compressing).</summary>
    public float CompressorGain => _compressorGain;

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
            _speedOfSound = p.SpeedOfSound;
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
                if (NeedsDesign(filter, in bus, ++_sinceDesign[b]))
                {
                    filter.Design(bus.Distance, bus.Wall, bus.Ground, _speedOfSound);
                    _sinceDesign[b] = 0;
                }
                filter.Process(_buses[b]);
            }
        }
        float target = _haveParameters ? _current.MasterGain : 0;
        bool measure = _haveParameters && _current.Dynamics == MasterDynamics.Measurement;
        float master = _master, step = (target - master) / AudioFormat.BlockFrames;
        float peak = 0;
        for (int i = 0; i < AudioFormat.BlockFrames; i++)
        {
            float l = 0, r = 0;
            for (int b = 0; b <= MaxEmitters; b++)
            {
                l += _buses[b][2 * i];
                r += _buses[b][2 * i + 1];
            }
            master += step;
            output[2 * i] = l * master;
            output[2 * i + 1] = r * master;
            peak = MathF.Max(peak, MathF.Max(MathF.Abs(output[2 * i]), MathF.Abs(output[2 * i + 1])));
        }
        _master = target;
        if (!measure)
            ApplyPlaybackDynamics(output, peak);
        BlockTime += AudioFormat.BlockSeconds;
        Interlocked.Add(ref _framesRendered, AudioFormat.BlockFrames);
    }

    /// <summary>Whether a bus's filter is out of date: the wall changed, or (every 4 blocks) the path moved.</summary>
    private static bool NeedsDesign(BusFilter filter, in BusParameters bus, int sinceDesign)
    {
        if (bus.Wall != filter.Transmission || bus.Ground.HasValue != filter.Ground.HasValue)
            return true;
        if (sinceDesign < 4)
            return false;
        if (Math.Abs(bus.Distance - filter.Distance) / Math.Max(10, bus.Distance) > 0.002)
            return true;
        if (bus.Ground is { } g && filter.Ground is { } f)
        {
            // The interference comb moves with the path difference: redesign when it shifted by a twentieth of a period at 4 kHz.
            double shift = Math.Abs((g.Reflected - g.Direct) - (f.Reflected - f.Direct));
            return shift > 0.004 || Math.Abs(g.CosIncidence - f.CosIncidence) > 0.01;
        }
        return false;
    }

    /// <summary>
    /// The master compressor of playback: the gain follows the block's peak above the threshold at the ratio, closing on
    /// it fast and releasing slowly, ramped across the block; then a soft limiter. A take-off beside the engines plays
    /// loud but not clipped, a quiet cockpit at its own level.
    /// </summary>
    private void ApplyPlaybackDynamics(Span<float> output, float peak)
    {
        float wanted = 1;
        if (peak > CompressorThreshold)
        {
            float overDb = 20 * MathF.Log10(peak / CompressorThreshold);
            wanted = MathF.Pow(10, -overDb * (1 - 1 / CompressorRatio) / 20);
        }
        float start = _compressorGain;
        float end = start + (wanted - start) * (wanted < start ? CompressorAttack : CompressorRelease);
        float step = (end - start) / AudioFormat.BlockFrames;
        float g = start;
        for (int i = 0; i < AudioFormat.BlockFrames; i++)
        {
            g += step;
            output[2 * i] = SoftClip(output[2 * i] * g);
            output[2 * i + 1] = SoftClip(output[2 * i + 1] * g);
        }
        _compressorGain = end;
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
                f.Design(Math.Max(0, f.Distance), f.Transmission, f.Ground, _speedOfSound);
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
            double startRate = Math.Max(0, p.Rate + p.RateSlope * (BlockTime - paramsTime));
            s.Phase = p.StartPhase + 0.5 * (p.Rate + startRate) * (BlockTime - paramsTime) * AudioFormat.SampleRate;
            if (p.Loop && s.Phase >= sample.Frames)
                s.Phase %= sample.Frames;
            s.Rate = startRate;
            s.GainLeft = s.GainRight = 0;
            s.Sounding = s.Phase < sample.Frames;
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
        const int frames = AudioFormat.BlockFrames;
        float targetL = p.Playing ? p.GainLeft : 0, targetR = p.Playing ? p.GainRight : 0;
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
        double endRate = p.Playing
            ? Math.Max(0, p.Rate + p.RateSlope * (BlockTime + AudioFormat.BlockSeconds - paramsTime))
            : s.Rate;
        var state = new RenderState
        {
            Phase = s.Phase,
            Rate = s.Rate,
            RateStep = (endRate - s.Rate) / frames,
            GainLeft = s.GainLeft,
            GainRight = s.GainRight,
            StepLeft = (targetL - s.GainLeft) / ramp,
            StepRight = (targetR - s.GainRight) / ramp,
        };
        var bus = _buses[Math.Min((int)p.Bus, MaxEmitters)];
        int length = sample.Frames;
        bool loop = p.Loop;
        bool ended = false;
        int i = 0;
        while (i < frames)
        {
            int segmentEnd = i < ramp ? ramp : frames;
            if (i == ramp)
                state.StepLeft = state.StepRight = 0;
            // Frames that cannot reach the end of the sample at the fastest rate of the block: no checks.
            int safe = 0;
            if (state.Phase >= 0)
            {
                double fastest = Math.Max(state.Rate, endRate) + 1e-9;
                safe = (int)Math.Min(segmentEnd - i, Math.Floor((length - 1 - state.Phase) / fastest));
            }
            if (safe > 0)
            {
                if (sample.Channels == 1)
                    MixMono(sample.Data, bus, ref state, i, i + safe);
                else
                    MixStereo(sample.Data, bus, ref state, i, i + safe);
                i += safe;
                continue;
            }
            // One checked frame: before the start, at the loop seam or at the end.
            if (state.Phase >= 0)
            {
                if (sample.Channels == 1)
                    MixMono(sample.Data, bus, ref state, i, i + 1);
                else
                    MixStereo(sample.Data, bus, ref state, i, i + 1);
            }
            else
            {
                // Before the start: silence, except the last frame before it, which interpolates into the first frame
                // (frames −2 and −1 are silence for a one-shot, the loop's end for a loop).
                state.GainLeft += state.StepLeft;
                state.GainRight += state.StepRight;
                if (state.Phase > -1)
                    MixLeadIn(sample, loop, bus, ref state, i);
                state.Phase += state.Rate;
                state.Rate += state.RateStep;
            }
            i++;
            if (state.Phase >= length)
            {
                if (loop)
                {
                    state.Phase -= length * Math.Floor(state.Phase / length);
                }
                else
                {
                    ended = true;
                    break;
                }
            }
        }
        s.Phase = state.Phase;
        s.Rate = endRate;
        s.GainLeft = targetL;
        s.GainRight = targetR;
        if (ended || !p.Playing)
        {
            s.Sounding = false;
            Volatile.Write(ref _finished[index], s.Generation);
        }
    }

    /// <summary>The running state of a voice inside a block.</summary>
    private struct RenderState
    {
        public double Phase, Rate, RateStep;
        public float GainLeft, GainRight, StepLeft, StepRight;
    }

    /// <summary>
    /// One output frame whose source position is in (−1, 0): between frame −1 and the first frame. A one-shot is silent
    /// before its start; a loop continues from its last frames (the lead guard holds the last frame).
    /// </summary>
    private static void MixLeadIn(Sample sample, bool loop, float[] bus, ref RenderState st, int i)
    {
        const float scale = 1f / 32768f;
        var d = sample.Data;
        float t = (float)(st.Phase + 1);
        int c = sample.Channels;
        int last = sample.Frames - 1;
        for (int ch = 0; ch < 2; ch++)
        {
            int k = c == 1 ? 0 : ch;
            // Frames −2, −1, 0, 1 (data index of frame f is (f + Lead)·c + k).
            float xm2 = loop && last >= 1 ? d[(last - 1 + Sample.Lead) * c + k] : 0;
            float xm1 = loop ? d[k] : 0;
            float x0 = d[Sample.Lead * c + k];
            float x1 = d[(Sample.Lead + 1) * c + k];
            float y = Hermite(xm2, xm1, x0, x1, t) * scale;
            bus[2 * i + ch] += y * (ch == 0 ? st.GainLeft : st.GainRight);
        }
    }

    /// <summary>Fixed-point scale of the source position inside the loops: 32 fractional bits.</summary>
    private const double PositionScale = 4294967296.0;

    /// <summary>
    /// Mono frames [from, to) into the stereo bus; the caller guarantees the reads stay inside the guards. The position
    /// runs in 32.32 fixed point inside the loop (one integer add per frame instead of a double add and a double → int
    /// conversion; the step's resolution, 2⁻³² frame, drifts by 10⁻⁷ frame over a block) and goes back to the double
    /// phase at the end, where the next block continues.
    /// </summary>
    private static void MixMono(short[] data, float[] busArray, ref RenderState st, int from, int to)
    {
        const float scale = 1f / 32768f;
        const float fraction = (float)(1 / PositionScale);
        ref short d = ref MemoryMarshal.GetArrayDataReference(data);
        ref float bus = ref MemoryMarshal.GetArrayDataReference(busArray);
        long position = (long)(st.Phase * PositionScale);
        long step = (long)(st.Rate * PositionScale), dstep = (long)(st.RateStep * PositionScale);
        float gl = st.GainLeft, gr = st.GainRight, dgl = st.StepLeft, dgr = st.StepRight;
        for (int i = from; i < to; i++)
        {
            gl += dgl;
            gr += dgr;
            int ip = (int)(position >> 32);
            float t = (uint)position * fraction;
            // Guards: data[ip .. ip + 3] are frames ip − 1 .. ip + 2 (Sample.Lead = 1).
            ref short q = ref Unsafe.Add(ref d, ip);
            float y = Hermite(q, Unsafe.Add(ref q, 1), Unsafe.Add(ref q, 2), Unsafe.Add(ref q, 3), t) * scale;
            ref float o = ref Unsafe.Add(ref bus, 2 * i);
            o += y * gl;
            Unsafe.Add(ref o, 1) += y * gr;
            position += step;
            step += dstep;
        }
        Finish(ref st, position, to - from);
        st.GainLeft = gl;
        st.GainRight = gr;
    }

    /// <summary>Stereo frames [from, to) into the bus (32.32 fixed-point position, as <see cref="MixMono"/>).</summary>
    private static void MixStereo(short[] data, float[] busArray, ref RenderState st, int from, int to)
    {
        const float scale = 1f / 32768f;
        const float fraction = (float)(1 / PositionScale);
        ref short d = ref MemoryMarshal.GetArrayDataReference(data);
        ref float bus = ref MemoryMarshal.GetArrayDataReference(busArray);
        long position = (long)(st.Phase * PositionScale);
        long step = (long)(st.Rate * PositionScale), dstep = (long)(st.RateStep * PositionScale);
        float gl = st.GainLeft, gr = st.GainRight, dgl = st.StepLeft, dgr = st.StepRight;
        for (int i = from; i < to; i++)
        {
            gl += dgl;
            gr += dgr;
            int ip = (int)(position >> 32);
            float t = (uint)position * fraction;
            ref short q = ref Unsafe.Add(ref d, 2 * ip);
            float yl = Hermite(q, Unsafe.Add(ref q, 2), Unsafe.Add(ref q, 4), Unsafe.Add(ref q, 6), t) * scale;
            float yr = Hermite(Unsafe.Add(ref q, 1), Unsafe.Add(ref q, 3), Unsafe.Add(ref q, 5), Unsafe.Add(ref q, 7), t) * scale;
            ref float o = ref Unsafe.Add(ref bus, 2 * i);
            o += yl * gl;
            Unsafe.Add(ref o, 1) += yr * gr;
            position += step;
            step += dstep;
        }
        Finish(ref st, position, to - from);
        st.GainLeft = gl;
        st.GainRight = gr;
    }

    /// <summary>The double phase and rate after <paramref name="frames"/> frames of a fixed-point loop.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Finish(ref RenderState st, long position, int frames)
    {
        st.Phase = position / PositionScale;
        st.Rate += frames * st.RateStep;
    }

    /// <summary>4-point, 3rd-order Hermite (Catmull–Rom) interpolation between x1 and x2.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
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
    }

    /// <summary>The bus filter of emitter bus <paramref name="bus"/> (tests).</summary>
    /// <param name="bus">1..<see cref="MaxEmitters"/>.</param>
    /// <returns>The filter.</returns>
    internal BusFilter FilterOf(int bus) => _filters[bus];
}
