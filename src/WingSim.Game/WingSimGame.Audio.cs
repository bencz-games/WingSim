using System.Globalization;
using WingSim.Audio;
using WingSim.Audio.Analysis;
using WingSim.Audio.Dsp;
using WingSim.Audio.Model;
using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;
using WingSim.Engine.Audio;
using WingSim.Engine.Cameras;
using WingSim.Engine.Graphics;

namespace WingSim.Game;

/// <summary>
/// Sound (research 14 E2): the session's <see cref="AudioEngine"/>, fed once per frame with the aircraft's interpolated
/// pose, the listener at the active camera and the air there; the device in normal play, nothing in automation (unless
/// <c>--sound</c>), or an offline WAV on the simulation clock with <c>--audio-capture</c>. Muted on the setup screen,
/// while loading, and while paused, in the pause menu or by the pause key (unless the settings keep it).
/// </summary>
public sealed partial class WingSimGame
{
    private AudioEngine? _audio;
    private readonly RenderContext _audioCamera = new();
    private Vec3d? _audioFixedListener;
    private double _audioUpdateMsSum, _audioUpdateMsMax;
    private int _audioFrames;

    /// <summary>Creates the engine and opens the device (normal play) or nothing (automation).</summary>
    private void InitialiseAudio()
    {
        _audio = new AudioEngine(Console.WriteLine);
        _audio.Apply(_settings.Audio);
        if (_options.AudioCapturePath is null && (!_options.Automation || _options.Sound))
            _audio.StartDevice();
    }

    /// <summary>The audio part of the per-frame update (after the session advanced and the camera moved).</summary>
    /// <param name="dt">Simulation time since the last frame, s (0 while paused).</param>
    private void UpdateAudio(double dt)
    {
        if (_audio is null || _aircraft is null || _mode == Mode.Loading)
            return;
        if (_audio.Recorder is null)
            _audio.Apply(_settings.Audio);
        // Both pauses freeze the simulation: the pause menu and the in-flight pause key (owner, 2026-10-16: the engines
        // kept running in the key pause with the setting off).
        bool paused = _mode == Mode.Paused || (_mode == Mode.Flying && _paused);
        bool muted = _mode == Mode.Setup || (paused && !_settings.Audio.PlayWhilePaused);
        var pose = AudioPose(out double time);
        ListenerState listener;
        if (_audioFixedListener is { } fixedPoint)
        {
            var g = _gameWorld.Ground.Query(fixedPoint);
            var up = g.NormalEcef;
            // A fixed listener faces up the runway: its own axes do not matter for the level, only for the pan.
            var forward = Vec3d.Cross(up, Vec3d.UnitZ).LengthSquared > 1e-6 ? Vec3d.Cross(Vec3d.UnitZ, up).Normalized() : Vec3d.UnitX;
            var right = Vec3d.Cross(-up, forward).Normalized();
            listener = new ListenerState
            {
                Position = fixedPoint,
                Orientation = Quatd.FromMatrix(Mat3d.FromColumns(forward, right, -up)),
                InsideEmitter = -1,
                Space = WingSim.Audio.Document.SoundSpace.Exterior,
                GroundHeight = g.HeightAboveGround,
                Up = up,
                GroundFlowResistivity = AudioEngine.FlowResistivity(g.Surface),
            };
        }
        else
        {
            ActiveCamera.Apply(_audioCamera);
            // Every camera rides with the aircraft (cockpit, chase, tail, orbit): its listener moves with the aircraft, a
            // chase plane in formation. Zooming and orbiting move a virtual microphone, not an observer through the air,
            // so they add no Doppler (a position-difference velocity made a zoom shift every pitch by up to 13 %).
            listener = _audio.ListenerFromCamera(_audioCamera, _space, in pose, _gameWorld.Ground) with { Velocity = pose.Velocity };
        }
        var air = AudioAir(listener.Position);
        _audio.Update(time, dt, in pose, in listener, in air, muted);
        _audioUpdateMsSum += _audio.LastUpdateMilliseconds;
        _audioUpdateMsMax = Math.Max(_audioUpdateMsMax, _audio.LastUpdateMilliseconds);
        _audioFrames++;
    }

    private readonly System.Diagnostics.Stopwatch _audioCheckClock = new();
    private int _audioCheckStage; // 0 waiting for the flight, 1 warming up, 2 measuring, 3 done
    private double _audioCheckFrameSum, _audioCheckFrameMax, _audioCheckPresentSum;
    private int _audioCheckFrames;
    private long _audioCheckLastTicks;

    /// <summary>
    /// <c>--check-audio-device</c>: once flying, 2 s for the device and the scene to settle, then the stream measured for
    /// the requested wall-clock seconds while the game runs as in normal play: blocks played against the 100 per second
    /// the device needs, underruns, mix time, peak level and frame time. Exit code 0 when it played, 6 when it did not.
    /// </summary>
    private void UpdateAudioDeviceCheck()
    {
        double seconds = _options.CheckAudioDevice;
        if (seconds <= 0 || _audioCheckStage == 3 || _mode != Mode.Flying)
            return;
        var output = _audio?.Output;
        if (output is null)
        {
            Console.WriteLine("Audio device check FAILED: no output device opened (see the AUDIO line above).");
            FinishAudioDeviceCheck(6);
            return;
        }
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        switch (_audioCheckStage)
        {
            case 0:
                _audioCheckClock.Restart();
                _audioCheckStage = 1;
                return;
            case 1:
                if (_audioCheckClock.Elapsed.TotalSeconds < 2)
                    return;
                output.ResetStatistics();
                _audioCheckClock.Restart();
                _audioCheckLastTicks = now;
                _audioCheckStage = 2;
                return;
        }
        double frameMs = (now - _audioCheckLastTicks) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        _audioCheckLastTicks = now;
        _audioCheckFrameSum += frameMs;
        _audioCheckFrameMax = Math.Max(_audioCheckFrameMax, frameMs);
        _audioCheckPresentSum += _presentMs;
        _audioCheckFrames++;
        double elapsed = _audioCheckClock.Elapsed.TotalSeconds;
        if (elapsed < seconds && output.Failure is null)
            return;
        var (mixMean, mixMax, peak) = output.Statistics();
        long blocks = output.BlocksSubmitted, underruns = output.Underruns;
        double expected = elapsed / AudioFormat.BlockSeconds;
        double frameMean = _audioCheckFrameSum / Math.Max(1, _audioCheckFrames);
        double presentMean = _audioCheckPresentSum / Math.Max(1, _audioCheckFrames);
        bool smooth = frameMean <= 50;
        bool played = output.Failure is null && blocks >= 0.98 * expected && underruns == 0 && peak > 1e-4 && smooth;
        Console.WriteLine(
            FormattableString.Invariant($"Audio device check {(played ? "passed" : "FAILED")}: {elapsed:0.0} s streamed, {blocks} blocks of 10 ms ({blocks / expected * 100:0.0} % of real time), ") +
            FormattableString.Invariant($"{underruns} underruns, mix {mixMean:0.000} ms mean / {mixMax:0.000} ms max per block, peak {20 * Math.Log10(Math.Max(peak, 1e-9)):0.0} dBFS, ") +
            FormattableString.Invariant($"frame {frameMean:0.0} ms mean / {_audioCheckFrameMax:0.0} ms max ({presentMean:0.0} ms of it presenting), {_audio!.Scene.VoicesInUse} voices") +
            (output.Failure is { } failure ? $"; the stream stopped: {failure}" : ""));
        if (!smooth)
        {
            Console.WriteLine(presentMean > 0.5 * frameMean
                ? "Audio device check: the frames wait in Present (the swapchain): the compositor is not showing the window (under XWayland a covered window presents at 1 Hz), not the sound."
                : "Audio device check: the frames are slow outside Present: the game's update or draw.");
        }
        FinishAudioDeviceCheck(played ? 0 : 6);
    }

    private void FinishAudioDeviceCheck(int exitCode)
    {
        _audioCheckStage = 3;
        System.Environment.ExitCode = exitCode;
        Exit();
    }

    /// <summary>The aircraft between its last two physics states, as the renderer draws it, and that instant.</summary>
    private EmitterPose AudioPose(out double time)
    {
        double a = _session.Alpha;
        var prev = _aircraft!.PreviousState;
        var cur = _aircraft.State;
        var cg = Vec3d.Lerp(prev.PositionEcef, cur.PositionEcef, a);
        var attitude = Quatd.Slerp(prev.BodyToEcef, cur.BodyToEcef, a);
        time = _aircraft.Time - (1 - a) * _session.Clock.Step;
        return new EmitterPose
        {
            DatumPosition = cg - attitude.Rotate(_aircraft.FlightModel.Mass.Cg),
            BodyToEcef = attitude,
            Velocity = Vec3d.Lerp(prev.VelocityEcef, cur.VelocityEcef, a),
        };
    }

    /// <summary>The air at the listener (the weather in force) and the mean wind at the aircraft.</summary>
    private PropagationAir AudioAir(Vec3d listenerEcef)
    {
        var geo = Wgs84.EcefToGeodetic(listenerEcef);
        double msl = geo.Height - _gameWorld.GeoidUndulation(geo.Latitude, geo.Longitude);
        var sample = _aircraft!.FlightModel.Weather.Snapshot.Atmosphere.Sample(msl);
        var aircraftGeo = _aircraft.State.Geodetic;
        var windNed = _aircraft.FlightModel.AtmosphereCoupling.WindCoupling.SmoothWindNed;
        return new PropagationAir
        {
            Temperature = sample.Temperature,
            Pressure = sample.Pressure,
            VaporPressure = sample.VaporPressure,
            SpeedOfSound = sample.SpeedOfSound,
            Wind = Wgs84.NedToEcef(aircraftGeo.Latitude, aircraftGeo.Longitude).Rotate(windNed),
        };
    }

    /// <summary>
    /// <c>--audio-listener ground:ALONG,SIDE,HEIGHT</c>: the point ALONG metres down the runway from the take-off
    /// position, SIDE metres to its right, HEIGHT metres above the ground there.
    /// </summary>
    private Vec3d? FixedAudioListener()
    {
        string spec = _options.AudioListener;
        if (!spec.StartsWith("ground:", StringComparison.Ordinal))
            return null;
        var parts = spec["ground:".Length..].Split(',');
        if (parts.Length != 3)
            throw new ArgumentException($"--audio-listener ground: expects ALONG,SIDE,HEIGHT, got '{spec}'.");
        double along = double.Parse(parts[0], CultureInfo.InvariantCulture);
        double side = double.Parse(parts[1], CultureInfo.InvariantCulture);
        double height = double.Parse(parts[2], CultureInfo.InvariantCulture);
        var airports = _gameWorld.Airports;
        var centre = airports.TakeoffPosition(along);
        var frame = new LocalTangentFrame(centre);
        double h = airports.StartHeading;
        var point = frame.LocalToEcef(new Vec3d(Math.Cos(h) * side, -Math.Sin(h) * side, 0));
        var g = _gameWorld.Ground.Query(point);
        return point + g.NormalEcef * (height - g.HeightAboveGround);
    }

    /// <summary>
    /// <c>--audio-capture</c>: the scripted run of <c>--sim-seconds</c> with the sound rendered on the simulation clock
    /// (60 frames per simulated second, the session's 240 Hz steps between them), the A-weighted level printed every
    /// second; returns when done.
    /// </summary>
    private void RunAudioCapture()
    {
        string path = _options.AudioCapturePath!;
        var aircraft = _aircraft!;
        _audioFixedListener = FixedAudioListener();
        var recorder = _audio!.StartRecording(aircraft.Time, path);
        _audio.Scene.MasterVolume = 1;
        for (int c = 0; c < _audio.Scene.CategoryVolume.Length; c++)
            _audio.Scene.CategoryVolume[c] = 1;
        _audio.ResetFlight();
        double fullScale = _audio.Sounds?.Emitter.Set.FullScaleSplDb ?? WingSim.Audio.Document.SoundSet.DefaultFullScaleSplDb;
        Console.WriteLine($"AUDIO capture → {path}: listener {_options.AudioListener}, camera {_cameras[_camera].Name}, {_options.SimSeconds:0} s, " +
                          $"full scale {fullScale:0} dB SPL");
        int stepsPerFrame = Math.Max(1, (int)Math.Round(1.0 / 60 / _session.Clock.Step));
        double frameDt = stepsPerFrame * _session.Clock.Step;
        int frames = (int)Math.Round(_options.SimSeconds / frameDt);
        var scriptFrame = _options.ScriptedKeys.Count > 0 ? new Engine.Input.Bindings.InputFrame(_bindings) : null;
        var pendingSets = _options.TimedSets.OrderBy(s => s.Time).ToList();
        int nextSet = 0;
        double start = aircraft.Time;
        var window = new List<float>(AudioFormat.SampleRate * 2 * 2);
        int reported = 0;
        var meter = _options.AudioSweep is null ? null : new WindowMeter(_options.AudioSweepTone.Low, _options.AudioSweepTone.High);
        double sweepTime = 0;
        recorder.Monitor = block =>
        {
            if (meter is not null && meter.Add(block, out var w))
            {
                var (distance, angle) = SweepAt(sweepTime);
                Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                    $"SWEEP t {sweepTime,6:0.0} s  distance {distance,6:0.0} m  angle {angle,5:0}°  LAeq {w.LaeqDbfs + fullScale + 3.01,6:0.0} dB(A)  centroid {w.CentroidHz,6:0} Hz  tone {w.ToneHz,7:0.0} Hz  step {w.MaxStepDb,5:0.00} dB"));
            }
            foreach (float x in block)
                window.Add(x);
            if (window.Count >= AudioFormat.SampleRate * 2)
            {
                ReportAudioSecond(++reported, window, fullScale);
                window.Clear();
            }
        };
        _mode = Mode.Flying;
        for (int f = 0; f < frames; f++)
        {
            double t = aircraft.Time - start;
            while (nextSet < pendingSets.Count && pendingSets[nextSet].Time <= t + 1e-9)
            {
                aircraft.Instance.Variables[pendingSets[nextSet].Name] = pendingSets[nextSet].Value;
                nextSet++;
            }
            if (scriptFrame is not null)
            {
                scriptFrame.Update(new Microsoft.Xna.Framework.Input.KeyboardState(ScriptedKeysDown(t)), -1);
                _flightInput!.Update(scriptFrame, frameDt);
            }
            for (int s = 0; s < stepsPerFrame; s++)
                _session.StepOnce();
            aircraft.Frame(frameDt);
            UpdateAnchor();
            UpdatePose();
            sweepTime = t;
            ApplyAudioSweep(t);
            ActiveCamera.Update(_pose, frameDt);
            UpdateAudio(frameDt);
        }
        _audio.StopRecording();
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"AUDIO capture done: {recorder.Blocks} blocks ({recorder.Blocks * AudioFormat.BlockSeconds:0.0} s), sound model {_audioUpdateMsSum / Math.Max(1, _audioFrames):0.000} ms mean, {_audioUpdateMsMax:0.000} ms max per frame"));
    }

    /// <summary>The scripted camera of <c>--audio-sweep</c> at time <paramref name="t"/>: distance (m) and angle from straight ahead (deg).</summary>
    private (double Distance, double AngleDeg) SweepAt(double t)
    {
        if (_options.AudioSweep == "zoom")
        {
            double u = t < 20 ? t / 20 : t < 40 ? 1 - (t - 20) / 20 : 0;
            return (300 * Math.Pow(15.0 / 300, Math.Clamp(u, 0, 1)), 45);
        }
        double v = t < 30 ? t / 30 : t < 60 ? 1 - (t - 30) / 30 : 0;
        return (20, -80 + 160 * Math.Clamp(v, 0, 1));
    }

    /// <summary>Puts the orbit camera where the sweep is at <paramref name="t"/> (nose-relative, so the aircraft's heading does not matter).</summary>
    private void ApplyAudioSweep(double t)
    {
        if (_options.AudioSweep is not { } sweep || ActiveCamera is not AircraftOrbitCamera orbit)
            return;
        var (distance, angleDeg) = SweepAt(t);
        var target = Vec3d.Zero;
        if (sweep.StartsWith("orbit:", StringComparison.Ordinal))
        {
            var xyz = sweep["orbit:".Length..].Split(',').Select(v => double.Parse(v, CultureInfo.InvariantCulture)).ToArray();
            target = _pose.PointRender(new Vec3d(xyz[0], xyz[1], xyz[2])) - _pose.CgRender;
        }
        orbit.TargetOffset = target;
        // The direction from the target to the camera: the nose, turned by the angle about the vertical (left negative).
        var nose = _pose.Forward;
        double heading = Math.Atan2(nose.X, -nose.Z);
        double a = heading + angleDeg * Math.PI / 180;
        // The camera looks back along that direction: yaw of its forward vector (OrbitCamera: forward(yaw) = (sin, ·, −cos)).
        orbit.Orbit.Yaw = (float)MathUtil.WrapPi(a + Math.PI);
        orbit.Orbit.Pitch = 0.05f;
        orbit.Orbit.Distance = (float)distance;
    }

    /// <summary>One line per second of an audio capture: the flight state and the level at the listener.</summary>
    private void ReportAudioSecond(int second, List<float> window, double fullScale)
    {
        var samples = window.ToArray();
        var bands = ThirdOctave.StereoSeries(samples, AudioFormat.SampleRate, ThirdOctave.Nominal, step: 1, window: 1);
        if (bands.Count == 0)
            return;
        double lz = 0;
        foreach (double b in bands[0])
            lz += Math.Pow(10, b / 10);
        double laeq = ThirdOctave.AWeightedLevel(bands[0]) + fullScale + 3.01;
        double lzeq = 10 * Math.Log10(Math.Max(lz, 1e-30)) + fullScale + 3.01;
        var v = _aircraft!.Instance.Variables;
        double Var(string name) => v.TryResolve(name, out var h) ? v[h] : double.NaN;
        var l = _audio!.Listener;
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"AUDIO t {second,4} s  LAeq {laeq,6:0.0} dB(A)  LZeq {lzeq,6:0.0} dB  space {l.Space,-8} voices {_audio.Scene.VoicesInUse,3}  " +
            $"N1 {Var("engines.1.n1_pct"),5:0.0}/{Var("engines.2.n1_pct"),5:0.0}  IAS {Var("airdata.ias_kt"),5:0.0} kt  AGL {Var("airdata.height_agl_m") * 3.2808,6:0} ft  " +
            $"gear {Var("gear.position"),4:0.00}  flap {Var("surfaces.flap.L.deg"),4:0}"));
        var playing = _audio.Scene.Playing();
        if (playing.Count > 0)
        {
            Console.WriteLine("AUDIO        loudest: " + string.Join(", ", playing.Take(6).Select(p =>
                string.Create(CultureInfo.InvariantCulture, $"{p.Name} {p.GainDb:0} dB"))));
        }
    }
}
