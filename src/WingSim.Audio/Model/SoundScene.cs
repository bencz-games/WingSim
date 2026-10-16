using WingSim.Audio.Document;
using WingSim.Audio.Dsp;
using WingSim.Audio.Mixing;
using WingSim.Core.Mathematics;

namespace WingSim.Audio.Model;

/// <summary>
/// What the listener hears (research 14 E2 §3): for every sound of every emitter, the state at the retarded time, the
/// geometric spreading (inverse distance beyond the reference distance, silence beyond the maximum: the distance law of
/// SimGear's OpenAL back end, <c>AL_INVERSE_DISTANCE_CLAMPED</c> with a rolloff of 1, <c>soundmgr_openal.cxx</c>), the directivity,
/// the Doppler factor (c − n·(v_L − w))/(c − n·(v_S − w)) of the exact retarded-time solution with its rate of change,
/// the stereo pan, the space rules (interior sounds only inside; exterior sounds through the wall from inside, unless
/// the package has an interior recording of them), the ground's reflection towards an outside listener and the volume
/// categories; then the voice pool: a voice per audible sound, the lowest priority × level released when the pool of
/// <see cref="Mixer.MaxVoices"/> is full. Writes the mixer's parameters once per frame; allocation-free.
/// </summary>
public sealed class SoundScene
{
    private const float Audible = 1e-5f; // −100 dB
    private const double FullScaleSine = 0.70710678118654752;
    private const double Lookahead = 0.05;

    private readonly Mixer _mixer;
    private readonly List<SoundEmitter> _emitters = [];
    private readonly VoiceSlot[] _slots = new VoiceSlot[Mixer.MaxVoices];
    private readonly int[] _free = new int[Mixer.MaxVoices];
    private readonly double[] _busDistance = new double[Mixer.MaxEmitters + 1];
    private readonly bool[] _busActive = new bool[Mixer.MaxEmitters + 1];
    private readonly GroundReflection?[] _busGround = new GroundReflection?[Mixer.MaxEmitters + 1];
    private readonly Vec3d[] _acousticCentre = new Vec3d[Mixer.MaxEmitters];
    private double[] _calibration = [];
    private double[] _candidateScore = [];
    private int[] _candidates = [];
    private int _candidateCount;
    private int _freeCount;

    /// <summary>Creates a scene that drives <paramref name="mixer"/>.</summary>
    /// <param name="mixer">The mixer.</param>
    public SoundScene(Mixer mixer)
    {
        ArgumentNullException.ThrowIfNull(mixer);
        _mixer = mixer;
        for (int v = 0; v < Mixer.MaxVoices; v++)
        {
            _free[v] = Mixer.MaxVoices - 1 - v;
            _slots[v].Emitter = -1;
            _slots[v].Generation = 0;
        }
        _freeCount = Mixer.MaxVoices;
    }

    /// <summary>Volume of each <see cref="SoundCategory"/>, 0–1.</summary>
    public float[] CategoryVolume { get; } = [1, 1, 1, 1, 1];

    /// <summary>Master volume, 0–1.</summary>
    public float MasterVolume { get; set; } = 1;

    /// <summary>Silence everything (pause, menus, focus lost); the mixer fades over one block.</summary>
    public bool Muted { get; set; }

    /// <summary>How the mixer limits the master output (playback or measurement).</summary>
    public MasterDynamics Dynamics { get; set; } = MasterDynamics.Playback;

    /// <summary>
    /// The presentation gain of playback, dB: it maps the simulated sound pressure to a comfortable output level (a
    /// cockpit is ≈ 76 dB(A) against the 110 dB SPL of digital full scale, −45 dBFS unscaled). Applied only with
    /// <see cref="MasterDynamics.Playback"/>, before the compressor and the limiter; a measurement renders the levels
    /// as computed.
    /// </summary>
    public float PlaybackGainDb { get; set; }

    /// <summary>Voices in use after the last update.</summary>
    public int VoicesInUse => Mixer.MaxVoices - _freeCount;

    /// <summary>
    /// The sounds holding a voice now, with their gain at the listener in dB (re the sound's calibrated level), loudest
    /// first: what a capture report or a diagnostic names. Allocates; not for the frame loop.
    /// </summary>
    /// <returns>Name and gain pairs.</returns>
    public List<(string Name, double GainDb)> Playing()
    {
        var list = new List<(string Name, double GainDb)>();
        foreach (var emitter in _emitters)
        {
            for (int i = 0; i < emitter.Sounds.Length; i++)
            {
                ref readonly var s = ref emitter.Sounds[i];
                if (s.Voice < 0)
                    continue;
                double g = Math.Sqrt(s.WantGainLeft * s.WantGainLeft + s.WantGainRight * s.WantGainRight);
                list.Add((emitter.Definitions[i].Name, 20 * Math.Log10(Math.Max(g, 1e-12))));
            }
        }
        list.Sort((a, b) => b.GainDb.CompareTo(a.GainDb));
        return list;
    }

    /// <summary>Audible sounds without a voice after the last update (the pool was full).</summary>
    public int Virtualised { get; private set; }

    /// <summary>The emitters (index = bus − 1).</summary>
    public IReadOnlyList<SoundEmitter> Emitters => _emitters;

    /// <summary>Adds an emitter (an aircraft); returns its index.</summary>
    /// <param name="emitter">The emitter.</param>
    /// <returns>Its index (the listener's <see cref="ListenerState.InsideEmitter"/> refers to it).</returns>
    public int Add(SoundEmitter emitter)
    {
        ArgumentNullException.ThrowIfNull(emitter);
        if (_emitters.Count >= Mixer.MaxEmitters)
            throw new InvalidOperationException($"At most {Mixer.MaxEmitters} emitters.");
        _emitters.Add(emitter);
        int index = _emitters.Count - 1;
        // Acoustic centre: the mean of the exterior sources (the bus filter's path length).
        Vec3d sum = Vec3d.Zero;
        int n = 0;
        foreach (ref readonly var s in emitter.Sounds.AsSpan())
        {
            if (s.Space == SoundSpace.Exterior && s.Positional)
            {
                sum += s.Position;
                n++;
            }
        }
        _acousticCentre[index] = n > 0 ? sum / n : Vec3d.Zero;
        int total = 0;
        foreach (var em in _emitters)
            total += em.Sounds.Length;
        _candidateScore = new double[total];
        _candidates = new int[total];
        return index;
    }

    /// <summary>Removes every emitter and silences every voice (a new aircraft).</summary>
    public void Clear()
    {
        for (int v = 0; v < Mixer.MaxVoices; v++)
        {
            if (_slots[v].State != SlotState.Free)
                Release(v, free: true);
        }
        _emitters.Clear();
        WriteParameters(0, PropagationAir.Standard);
    }

    /// <summary>
    /// Computes what the listener hears at <paramref name="time"/> and publishes it to the mixer (main thread, once per
    /// frame, after every emitter's <see cref="SoundEmitter.Update"/>).
    /// </summary>
    /// <param name="time">Simulation time, s.</param>
    /// <param name="listener">The listener.</param>
    /// <param name="air">The air along the paths.</param>
    public void Update(double time, in ListenerState listener, in PropagationAir air)
    {
        EnsureCalibration();
        CollectFinished();
        Array.Clear(_busActive);
        Virtualised = 0;
        _candidateCount = 0;
        int calibrationBase = 0;
        for (int e = 0; e < _emitters.Count; e++)
        {
            var emitter = _emitters[e];
            var sounds = emitter.Sounds;
            if (double.IsNaN(emitter.LatestTime))
            {
                calibrationBase += sounds.Length;
                continue;
            }
            bool inside = listener.InsideEmitter == e;
            // The bus's path: the listener to the acoustic centre now (the filter changes slowly).
            var (o0, n0, f0) = emitter.Locate(time);
            var pose = emitter.PoseAt(o0, n0, f0);
            var centre = pose.DatumPosition + pose.BodyToEcef.Rotate(_acousticCentre[e]);
            _busDistance[e + 1] = Vec3d.Distance(listener.Position, centre);
            _busGround[e + 1] = inside ? null : Reflection(in listener, centre);
            for (int i = 0; i < sounds.Length; i++)
                Receive(emitter, e, i, ref sounds[i], time, in listener, in air, inside, _calibration[calibrationBase + i]);
            calibrationBase += sounds.Length;
        }
        Allocate();
        WriteParameters(time, air, listener.InsideEmitter);
    }

    /// <summary>
    /// The ground under an outside listener as an image source for an emitter's acoustic centre: a flat ground at the
    /// listener's ground height, normal to its vertical.
    /// </summary>
    private static GroundReflection? Reflection(in ListenerState listener, Vec3d source)
    {
        double hr = listener.GroundHeight;
        if (!(hr > 0.01) || listener.Up.LengthSquared < 0.5)
            return null;
        var up = listener.Up;
        var ground = listener.Position - up * hr;
        var rel = source - ground;
        double hs = Math.Max(Vec3d.Dot(rel, up), 0.05);
        double d = (rel - up * Vec3d.Dot(rel, up)).Length;
        double direct = Math.Sqrt(d * d + (hs - hr) * (hs - hr));
        double reflected = Math.Sqrt(d * d + (hs + hr) * (hs + hr));
        return new GroundReflection(direct, reflected, (hs + hr) / reflected, listener.GroundFlowResistivity, BusFilter.ResolutionHz);
    }

    private void Receive(SoundEmitter emitter, int e, int index, ref CompiledSound s, double time, in ListenerState listener,
        in PropagationAir air, bool inside, double calibration)
    {
        bool interior = s.Space != SoundSpace.Exterior;
        double c = Math.Max(1, air.SpeedOfSound);
        // Silent and without a voice since before anything it emitted could still be arriving (the travel time over the
        // emitter's distance plus its size, the filter's delay and the look-ahead): nothing to hear. Most of a package's
        // sounds are off at any moment (a landing has no engine start), so this saves the retarded-time search.
        if (!s.Active && s.Voice < 0)
        {
            double window = interior ? 0 : (_busDistance[e + 1] + 100) / c + (double)Mixer.ExteriorLatencyFrames / AudioFormat.SampleRate + Lookahead;
            if (time - s.LastActiveTime > window)
            {
                s.HeardStarts = s.Starts;
                s.HeardOnceDone = s.OneShot;
                return;
            }
        }
        bool audible = interior
            ? inside && listener.Space == s.Space
            : !inside || s.Crosses;
        float volume, pitch;
        int starts;
        double startTime;
        bool active;
        double heardAt = time; // the emission time of what this block plays
        EmitterPose pose;
        if (interior)
        {
            volume = s.Volume;
            pitch = s.Pitch;
            starts = s.Starts;
            startTime = s.LastStart;
            active = s.Active;
            var (o, n, f) = emitter.Locate(time);
            pose = emitter.PoseAt(o, n, f);
        }
        else
        {
            // Retarded time: |x_L − x_S(t_e)| = (c + n·w)(t − t_e), solved by fixed-point iteration (|v|/c < 1
            // contracts it); the bus filter's group delay is paid for by hearing the emission that much later.
            double tl = time + (double)Mixer.ExteriorLatencyFrames / AudioFormat.SampleRate;
            double te = tl;
            int older = 0, newer = 0;
            double frac = 0;
            pose = default;
            for (int it = 0; it < 4; it++)
            {
                (older, newer, frac) = emitter.Locate(te);
                pose = emitter.PoseAt(older, newer, frac);
                var src = s.Positional ? pose.DatumPosition + pose.BodyToEcef.Rotate(s.Position) : listener.Position;
                var d = listener.Position - src;
                double r = d.Length;
                double cw = r > 1e-9 ? c + Vec3d.Dot(d / r, air.Wind) : c;
                te = tl - r / Math.Max(1, cw);
            }
            heardAt = te;
            emitter.SoundAt(index, older, newer, frac, te, out volume, out pitch, out starts, out startTime, out active);
            // Look ahead: a start emitted just after t_e is already in the history; scheduling it now (a negative start
            // phase is silence until then) puts it on its exact sample instead of the next frame.
            var (o2, n2, f2) = emitter.Locate(te + Lookahead);
            emitter.SoundAt(index, o2, n2, f2, te + Lookahead, out _, out _, out int laterStarts, out double laterStart, out bool laterActive);
            if (laterStarts != starts && laterStart > te)
            {
                starts = laterStarts;
                startTime = laterStart;
                active = laterActive;
            }
        }

        if (!audible || !active)
        {
            if (s.Voice >= 0)
                Stop(ref s);
            s.HeardStarts = starts;
            s.HeardOnceDone = s.OneShot;
            return;
        }
        bool newStart = starts != s.HeardStarts;
        if (newStart)
        {
            s.HeardStarts = starts;
            s.HeardOnceDone = false;
        }
        var sample = emitter.Bank.Get(s.SampleSlot);
        if (sample is null)
            return;
        double sourceRate = sample.SampleRate * sample.PitchCorrection / AudioFormat.SampleRate;
        double elapsed = heardAt - startTime;
        if (s.OneShot && !newStart && (s.HeardOnceDone || (s.Voice < 0 && elapsed * Math.Max(0, pitch) * sample.SampleRate * sample.PitchCorrection >= sample.Frames)))
        {
            s.HeardOnceDone = true;
            if (s.Voice >= 0)
                Stop(ref s);
            return;
        }

        // Geometry.
        double gain = volume * s.LevelGain * (double.IsNaN(calibration) ? 1 : calibration);
        double doppler = 1, pan = 0;
        bool exteriorPath = !interior;
        if (s.Positional)
        {
            var src = pose.DatumPosition + pose.BodyToEcef.Rotate(s.Position);
            var d = listener.Position - src;
            double r = d.Length;
            if (r > s.MaxDistance)
            {
                if (s.Voice >= 0)
                    Stop(ref s);
                if (s.OneShot)
                    s.HeardOnceDone = true;
                return;
            }
            gain *= s.ReferenceDistance / Math.Max(r, s.ReferenceDistance);
            var n = r > 1e-6 ? d / r : Vec3d.Zero;
            if (s.Axis.LengthSquared > 0)
            {
                var axis = pose.BodyToEcef.Rotate(s.Axis);
                double angle = Math.Acos(Math.Clamp(Vec3d.Dot(axis, n), -1, 1)) * (180 / Math.PI);
                gain *= Cone(angle, s.ConeInner, s.ConeOuter, s.ConeOuterGain);
                if (s.Table >= 0)
                    gain *= Math.Pow(10, emitter.TableDb(s.Table, angle) / 20);
            }
            if (exteriorPath)
            {
                var vl = listener.Velocity - air.Wind;
                var vs = pose.Velocity - air.Wind;
                double num = c - Vec3d.Dot(n, vl);
                double den = c - Vec3d.Dot(n, vs);
                doppler = Math.Clamp(num / Math.Max(den, 0.05 * c), 0.05, 20);
            }
            var local = listener.Orientation.InverseRotate(-d);
            double lateral = r > 1e-6 ? local.Y / r : 0;
            pan = Math.Clamp(lateral * r / (r + 0.3), -1, 1);
        }
        gain *= CategoryVolume[(int)s.Category];
        if (gain < Audible)
        {
            if (s.Voice >= 0)
                Stop(ref s);
            return;
        }

        // The request; the voice comes from Apply (kept) or Allocate (by score, after every sound has asked).
        double phase = elapsed * Math.Max(0, pitch) * sample.SampleRate * sample.PitchCorrection;
        if (!s.OneShot)
            phase = Math.Max(0, phase) + s.DecorrelationPhase * sample.Frames;
        else if (elapsed >= 0 && elapsed < Lookahead)
            phase = 0; // a start seen a frame late (interior sounds): late by a frame rather than without its attack
        double rate = Math.Max(0, pitch) * doppler * sourceRate;
        // The rate's slope from the previous frame: the mixer follows it between frames (a continuing voice only).
        double slope = 0;
        if (s.Voice >= 0 && !newStart && time > s.LastRateTime)
        {
            slope = (rate - s.LastRate) / (time - s.LastRateTime);
            double limit = 2 * Math.Max(rate, s.LastRate); // at most a doubling per half second: a jump is not a glide
            slope = Math.Clamp(slope, -limit, limit);
        }
        s.LastRate = rate;
        s.LastRateTime = time;
        double angleL = (pan + 1) * Math.PI / 4;
        s.WantSample = sample;
        s.WantNew = newStart;
        s.WantPhase = phase;
        s.WantRate = rate;
        s.WantRateSlope = slope;
        s.WantGainLeft = (float)(gain * Math.Cos(angleL));
        s.WantGainRight = (float)(gain * Math.Sin(angleL));
        s.WantBus = (byte)(exteriorPath ? e + 1 : 0);
        s.WantScore = Score(s.Priority, gain);
        if (exteriorPath)
            _busActive[e + 1] = true;
        if (s.Voice >= 0)
        {
            Apply(ref s, e, index, s.Voice, fresh: false);
        }
        else if (_candidateCount < _candidateScore.Length)
        {
            _candidateScore[_candidateCount] = -s.WantScore; // ascending sort = loudest first
            _candidates[_candidateCount++] = (e << 16) | index;
        }
    }

    /// <summary>Writes a sound's request into its voice slot.</summary>
    private void Apply(ref CompiledSound s, int e, int index, int voice, bool fresh)
    {
        ref var slot = ref _slots[voice];
        slot.Emitter = e;
        slot.Sound = index;
        slot.State = SlotState.Busy;
        slot.Score = s.WantScore;
        if (fresh || s.WantNew)
        {
            // Where the source is in its sample at the heard emission time: a loop that has run for minutes, or a
            // one-shot whose start fell between two frames, starts on its exact frame.
            slot.Generation++;
            slot.Parameters.StartPhase = s.WantPhase;
            slot.Parameters.AttackSeconds = s.OneShot ? 0.0015f : 0.010f;
        }
        slot.Parameters.Sample = s.WantSample;
        slot.Parameters.Generation = slot.Generation;
        slot.Parameters.Playing = true;
        slot.Parameters.Loop = !s.OneShot;
        slot.Parameters.Bus = s.WantBus;
        slot.Parameters.GainLeft = s.WantGainLeft;
        slot.Parameters.GainRight = s.WantGainRight;
        slot.Parameters.Rate = s.WantRate;
        slot.Parameters.RateSlope = s.WantRateSlope;
    }

    /// <summary>
    /// Gives free voices to the sounds that asked for one, loudest × highest priority first; when none is free, releases
    /// the weakest busy voice below the asking sound (it fades in one block and goes to the best request next frame).
    /// </summary>
    private void Allocate()
    {
        if (_candidateCount == 0)
            return;
        Array.Sort(_candidateScore, _candidates, 0, _candidateCount);
        for (int c = 0; c < _candidateCount; c++)
        {
            int e = _candidates[c] >> 16, index = _candidates[c] & 0xFFFF;
            ref var s = ref _emitters[e].Sounds[index];
            if (_freeCount > 0)
            {
                int voice = _free[--_freeCount];
                s.Voice = voice;
                Apply(ref s, e, index, voice, fresh: true);
                continue;
            }
            Virtualised++;
            int weakest = -1;
            double weakestScore = s.WantScore;
            for (int v = 0; v < Mixer.MaxVoices; v++)
            {
                if (_slots[v].State == SlotState.Busy && _slots[v].Score < weakestScore)
                {
                    weakest = v;
                    weakestScore = _slots[v].Score;
                }
            }
            if (weakest >= 0)
            {
                ref var slot = ref _slots[weakest];
                _emitters[slot.Emitter].Sounds[slot.Sound].Voice = -1;
                Release(weakest, free: false);
            }
        }
    }

    /// <summary>OpenAL's cone: full gain inside half the inner angle, the outer gain beyond half the outer angle.</summary>
    internal static double Cone(double angleDeg, double inner, double outer, double outerGain)
    {
        double hi = inner * 0.5, ho = outer * 0.5;
        if (angleDeg <= hi)
            return 1;
        if (angleDeg >= ho)
            return outerGain;
        return 1 + (outerGain - 1) * (angleDeg - hi) / Math.Max(1e-9, ho - hi);
    }

    private static double Score(int priority, double gain) => priority * 1000.0 + 20 * Math.Log10(Math.Max(gain, 1e-12));

    private void Stop(ref CompiledSound s)
    {
        Release(s.Voice, free: false);
        s.Voice = -1;
    }

    private void Release(int voice, bool free)
    {
        ref var slot = ref _slots[voice];
        slot.Parameters.Playing = false;
        if (free)
        {
            slot.State = SlotState.Free;
            slot.Parameters.Sample = null;
            slot.Emitter = -1;
            _free[_freeCount++] = voice;
        }
        else
        {
            slot.State = SlotState.Releasing;
        }
    }

    /// <summary>Frees the voices the mixer has finished: faded-out releases, and one-shots that played to their end.</summary>
    private void CollectFinished()
    {
        for (int v = 0; v < Mixer.MaxVoices; v++)
        {
            ref var slot = ref _slots[v];
            if (slot.State == SlotState.Free || _mixer.FinishedGeneration(v) != slot.Generation)
                continue;
            if (slot.State == SlotState.Busy && slot.Emitter >= 0 && slot.Emitter < _emitters.Count)
            {
                ref var owner = ref _emitters[slot.Emitter].Sounds[slot.Sound];
                if (owner.Voice == v)
                {
                    owner.Voice = -1;
                    owner.HeardOnceDone = owner.OneShot;
                }
            }
            slot.State = SlotState.Free;
            slot.Parameters.Sample = null;
            slot.Parameters.Playing = false;
            slot.Emitter = -1;
            _free[_freeCount++] = v;
        }
    }

    private void EnsureCalibration()
    {
        int total = 0;
        foreach (var e in _emitters)
            total += e.Sounds.Length;
        if (_calibration.Length != total)
        {
            _calibration = new double[total];
            Array.Fill(_calibration, double.NaN);
        }
        int b = 0;
        foreach (var e in _emitters)
        {
            var sounds = e.Sounds;
            for (int i = 0; i < sounds.Length; i++, b++)
            {
                if (!double.IsNaN(_calibration[b]) || double.IsNaN(sounds[i].LevelDb))
                    continue;
                if (e.Bank.Get(sounds[i].SampleSlot) is { Rms: > 0 } sample)
                    _calibration[b] = Math.Pow(10, (sounds[i].LevelDb - e.Set.FullScaleSplDb) / 20) * FullScaleSine / sample.Rms;
            }
        }
    }

    private void WriteParameters(double time, in PropagationAir air, int inside = -1)
    {
        var p = _mixer.BeginWrite();
        p.Time = time;
        p.MasterGain = Muted ? 0 : MasterVolume * (Dynamics == MasterDynamics.Playback ? MathF.Pow(10, PlaybackGainDb / 20) : 1);
        p.Dynamics = Dynamics;
        p.SpeedOfSound = Math.Max(1, air.SpeedOfSound);
        p.Air = new AtmosphericAbsorption.Air(air.Temperature, air.Pressure,
            AtmosphericAbsorption.MolarConcentrationFromVapour(air.VaporPressure, air.Pressure));
        for (int v = 0; v < Mixer.MaxVoices; v++)
            p.Voices[v] = _slots[v].Parameters;
        for (int b = 1; b <= Mixer.MaxEmitters; b++)
        {
            p.Buses[b].Active = _busActive[b];
            p.Buses[b].Distance = _busDistance[b];
            p.Buses[b].Wall = inside == b - 1 && b - 1 < _emitters.Count ? _emitters[b - 1].CurrentWall : null;
            p.Buses[b].Ground = _busGround[b];
        }
        _mixer.Publish();
    }

    /// <summary>A voice slot of the pool.</summary>
    private struct VoiceSlot
    {
        public SlotState State;
        public int Emitter, Sound, Generation;
        public double Score;
        public VoiceParameters Parameters;
    }

    private enum SlotState : byte
    {
        Free,
        Busy,
        Releasing,
    }
}
