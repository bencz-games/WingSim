using WingSim.Audio;
using WingSim.Audio.Analysis;
using WingSim.Audio.Document;
using WingSim.Audio.Dsp;
using WingSim.Audio.Mixing;
using WingSim.Audio.Model;
using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;

namespace WingSim.Tests.Audio;

/// <summary>
/// A package's sounds on a flying <see cref="SimHarness"/>: the same <see cref="SoundSet"/>, <see cref="SoundEmitter"/>,
/// <see cref="SoundScene"/> and <see cref="Mixer"/> as the game, rendered offline on the simulation clock for any
/// number of listeners at once (each with its own scene and mixer: a microphone on the ground, the pilot's ear). The
/// physics steps at 240 Hz and the sound model runs at 60 frames per simulated second, like the game.
/// </summary>
internal sealed class AircraftSoundRig : IDisposable
{
    private readonly SimHarness _sim;
    private readonly SoundSet _set;
    private readonly SampleBank _bank = new();
    private readonly List<Channel> _channels = [];

    private sealed record Channel(SoundEmitter Emitter, SoundScene Scene, Mixer Mixer, OfflineRecorder Recorder,
        Func<EmitterPose, ListenerState> Listener, PropagationAir Air);

    public AircraftSoundRig(SimHarness sim)
    {
        _sim = sim;
        var package = sim.Aircraft.Package;
        _set = SoundSet.Load(package.Directory, package.SoundFiles);
        FullScaleSplDb = _set.FullScaleSplDb;
    }

    /// <summary>Digital full scale of the package's calibration, dB SPL.</summary>
    public double FullScaleSplDb { get; }

    /// <summary>The first listener's emitter (diagnostics).</summary>
    public SoundEmitter? FirstEmitter => _channels.Count > 0 ? _channels[0].Emitter : null;

    /// <summary>
    /// Adds a listener, rendered from now on; returns its index. By default the levels as computed (measurement); with
    /// <see cref="MasterDynamics.Playback"/> what the speakers get: the playback gain, the compressor and the limiter.
    /// </summary>
    public int AddListener(Func<EmitterPose, ListenerState> listener, PropagationAir air,
        MasterDynamics dynamics = MasterDynamics.Measurement, float playbackGainDb = 0)
    {
        var emitter = new SoundEmitter(_set, _sim.Aircraft.Instance.Variables, _bank, _sim.Aircraft.Package.FlightDeck);
        for (int i = 0; i < _bank.Count; i++)
            _bank.LoadNow(i);
        var mixer = new Mixer();
        var scene = new SoundScene(mixer) { Dynamics = dynamics, PlaybackGainDb = playbackGainDb };
        scene.Add(emitter);
        var recorder = new OfflineRecorder(mixer, _sim.Aircraft.Time, null, keepInMemory: true);
        _channels.Add(new Channel(emitter, scene, mixer, recorder, listener, air));
        return _channels.Count - 1;
    }

    /// <summary>The aircraft's pose now.</summary>
    public EmitterPose Pose()
    {
        var s = _sim.Aircraft.State;
        return new EmitterPose
        {
            DatumPosition = s.PositionEcef - s.BodyToEcef.Rotate(_sim.Aircraft.FlightModel.Mass.Cg),
            BodyToEcef = s.BodyToEcef,
            Velocity = s.VelocityEcef,
        };
    }

    /// <summary>
    /// Flies <paramref name="seconds"/>: <paramref name="control"/> once per 1/60 s frame (simulated time since the start
    /// of this call), four physics steps, the sound of every listener; stops early when the control returns false.
    /// </summary>
    public void Fly(double seconds, Func<double, bool> control)
    {
        const int stepsPerFrame = 4;
        double frame = stepsPerFrame * _sim.StepSeconds;
        double t0 = _sim.Aircraft.Time;
        while (_sim.Aircraft.Time - t0 < seconds - 1e-9)
        {
            if (!control(_sim.Aircraft.Time - t0))
                break;
            for (int i = 0; i < stepsPerFrame; i++)
                _sim.Aircraft.Step(_sim.StepSeconds);
            Frame(frame);
        }
    }

    private void Frame(double dt)
    {
        var pose = Pose();
        double time = _sim.Aircraft.Time;
        foreach (var c in _channels)
        {
            c.Emitter.Update(time, dt, in pose);
            var listener = c.Listener(pose);
            c.Scene.Update(time, in listener, c.Air);
            c.Recorder.RenderUntil(time);
        }
    }

    /// <summary>The sounds a listener hears now, loudest first: name, space and gain (dB re its calibrated level at the ear).</summary>
    public string Audible(int listener)
    {
        var c = _channels[listener];
        var lines = new List<(double Db, string Text)>();
        for (int i = 0; i < c.Emitter.Count; i++)
        {
            ref readonly var s = ref c.Emitter.Sounds[i];
            if (s.Voice < 0)
                continue;
            double g = Math.Sqrt(s.WantGainLeft * s.WantGainLeft + s.WantGainRight * s.WantGainRight);
            double db = 20 * Math.Log10(Math.Max(g, 1e-12));
            var sample = _bank.Get(s.SampleSlot);
            double rms = sample?.Rms ?? 0;
            double spl = db + 20 * Math.Log10(Math.Max(rms, 1e-12)) + FullScaleSplDb + 3.0103;
            lines.Add((spl, FormattableString.Invariant($"{c.Emitter.Definitions[i].Name,-34} {s.Space,-9} ≈{spl,6:0.0} dB SPL (gain {db:0.0} dB, rate {s.WantRate:0.000})")));
        }
        return string.Join('\n', lines.OrderByDescending(l => l.Db).Select(l => l.Text));
    }

    /// <summary>The recorded interleaved stereo of a listener.</summary>
    public float[] Samples(int listener) => _channels[listener].Recorder.ToArray();

    /// <summary>EPNL of a listener's recording (ICAO Annex 16 App. 2), with its PNLTM and duration correction.</summary>
    public Epnl.Result Epnl(int listener)
    {
        var bands = ThirdOctave.StereoSeries(Samples(listener), AudioFormat.SampleRate, WingSim.Audio.Analysis.Epnl.BandFrequencies);
        foreach (var spectrum in bands)
        {
            for (int b = 0; b < spectrum.Length; b++)
                spectrum[b] += FullScaleSplDb + 3.0103;
        }
        return WingSim.Audio.Analysis.Epnl.Compute(bands);
    }

    /// <summary>One-third-octave SPL of a listener over [from, to) seconds of its recording, dB re 20 µPa.</summary>
    public double[] BandLevels(int listener, double from, double to)
    {
        var all = Samples(listener);
        int a = 2 * (int)(from * AudioFormat.SampleRate), b = Math.Min(all.Length, 2 * (int)(to * AudioFormat.SampleRate));
        var segment = all.AsSpan(a, b - a).ToArray();
        var series = ThirdOctave.StereoSeries(segment, AudioFormat.SampleRate, ThirdOctave.Nominal, step: 0.5, window: 1.0);
        var mean = new double[ThirdOctave.Nominal.Count];
        foreach (var s in series)
        {
            for (int i = 0; i < mean.Length; i++)
                mean[i] += Math.Pow(10, s[i] / 10) / series.Count;
        }
        for (int i = 0; i < mean.Length; i++)
            mean[i] = 10 * Math.Log10(Math.Max(mean[i], 1e-30)) + FullScaleSplDb + 3.0103;
        return mean;
    }

    /// <summary>A microphone fixed above the flat ground of the harness: <paramref name="east"/>, <paramref name="north"/> m from the airport origin, 1.2 m high over grass.</summary>
    public static Func<EmitterPose, ListenerState> Microphone(SimHarness sim, double east, double north, double height = 1.2)
    {
        var frame = new LocalTangentFrame(sim.Origin);
        var position = frame.LocalToEcef(new Vec3d(east, north, height));
        var up = frame.EnuToEcef * Vec3d.UnitZ;
        var forward = frame.EnuToEcef * Vec3d.UnitX;
        var right = Vec3d.Cross(-up, forward);
        var listener = new ListenerState
        {
            Position = position,
            Orientation = Quatd.FromMatrix(Mat3d.FromColumns(forward, right, -up)),
            InsideEmitter = -1,
            Space = SoundSpace.Exterior,
            GroundHeight = height,
            Up = up,
            GroundFlowResistivity = 200,
        };
        return _ => listener;
    }

    /// <summary>A listener riding with the aircraft at a point of the airframe (body axes from the datum), in the space there.</summary>
    public Func<EmitterPose, ListenerState> OnBoard(Vec3d datumPoint)
    {
        var space = SoundSet.SpaceAt([.. _set.Spaces], datumPoint.X, datumPoint.Y, datumPoint.Z);
        return pose => new ListenerState
        {
            Position = pose.DatumPosition + pose.BodyToEcef.Rotate(datumPoint),
            Orientation = pose.BodyToEcef,
            Velocity = pose.Velocity,
            InsideEmitter = space == SoundSpace.Exterior ? -1 : 0,
            Space = space,
            GroundHeight = double.NaN,
            Up = Vec3d.UnitZ,
            GroundFlowResistivity = 200,
        };
    }

    /// <summary>The ICAO Annex 16 reference air for noise certification: 25 °C, 70 % relative humidity, 101.325 kPa, calm.</summary>
    public static PropagationAir CertificationAir()
    {
        double t = 298.15;
        double psat = 101325 * Math.Pow(10, -6.8346 * Math.Pow(273.16 / t, 1.261) + 4.6151);
        return new PropagationAir { Temperature = t, Pressure = 101325, VaporPressure = 0.7 * psat, SpeedOfSound = Math.Sqrt(1.4 * 287.053 * t) };
    }

    /// <summary>The air at the aircraft's altitude from the harness atmosphere (cockpit measurements).</summary>
    public PropagationAir AirAtAircraft()
    {
        var a = _sim.Atmosphere.Sample(_sim["airdata.altitude_msl_m"]);
        return new PropagationAir { Temperature = a.Temperature, Pressure = a.Pressure, VaporPressure = a.VaporPressure, SpeedOfSound = a.SpeedOfSound };
    }

    public void Dispose()
    {
        foreach (var c in _channels)
            c.Recorder.Dispose();
        _bank.Dispose();
    }
}
