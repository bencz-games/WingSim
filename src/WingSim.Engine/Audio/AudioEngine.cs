using WingSim.Audio.Document;
using WingSim.Audio.Mixing;
using WingSim.Audio.Model;
using WingSim.Core.Mathematics;
using WingSim.Engine.Graphics;
using WingSim.Engine.Settings;
using WingSim.Physics.Contact;

namespace WingSim.Engine.Audio;

/// <summary>
/// The simulator's sound (research 14 E2 §2): one mixer and one scene for the session, the current aircraft's sounds as
/// its emitter, and either the device (<see cref="AudioOutput"/>, real time) or an offline recorder (a WAV rendered on
/// the simulation clock: captures and analyses). Once per frame the host passes the aircraft's interpolated pose, the
/// listener (built from the camera by <see cref="ListenerFromCamera"/>) and the air; the sound model runs on the bus and
/// the scene publishes the voices. Everything aircraft-specific comes from the package's sound files.
/// </summary>
public sealed class AudioEngine : IDisposable
{
    private readonly Action<string> _log;
    private AudioOutput? _output;
    private OfflineRecorder? _recorder;
    private AircraftSounds? _sounds;
    private Vec3d _lastListener;
    private double _lastListenerTime = double.NaN;
    private readonly System.Diagnostics.Stopwatch _clock = new();

    /// <summary>Creates a silent engine (no device yet).</summary>
    /// <param name="log">Log sink.</param>
    public AudioEngine(Action<string> log)
    {
        ArgumentNullException.ThrowIfNull(log);
        _log = log;
        Mixer = new Mixer();
        Scene = new SoundScene(Mixer);
    }

    /// <summary>The mixer.</summary>
    public Mixer Mixer { get; }

    /// <summary>The scene.</summary>
    public SoundScene Scene { get; }

    /// <summary>
    /// The playback gain at the default listening level, dB: it puts the A320's flight deck in cruise (≈ 76 dB(A) in
    /// the simulation, −45 dBFS against the 110 dB SPL of full scale) at −20 LUFS (EBU R 128's −23 LUFS programme loudness plus 3 LU, as games play louder than broadcast),
    /// measured through the playback chain by <c>PlaybackLoudnessTests</c>. Presentation only (<see cref="SoundScene.PlaybackGainDb"/>).
    /// </summary>
    public const float CalibrationGainDb = 9.3f;

    /// <summary>The device output, if one is open.</summary>
    public AudioOutput? Output => _output;

    /// <summary>The offline recorder, if recording.</summary>
    public OfflineRecorder? Recorder => _recorder;

    /// <summary>The current aircraft's sounds.</summary>
    public AircraftSounds? Sounds => _sounds;

    /// <summary>CPU time of the last <see cref="Update"/>'s sound model and scene (main thread; without an offline recording's mixing), ms.</summary>
    public double LastUpdateMilliseconds { get; private set; }

    /// <summary>The listener of the last update.</summary>
    public ListenerState Listener { get; private set; } = ListenerState.Outside;

    /// <summary>Opens the audio device (once); false when there is none (the game runs silent).</summary>
    /// <returns>Whether a device plays the sound.</returns>
    public bool StartDevice()
    {
        if (_recorder is not null)
            throw new InvalidOperationException("The engine is recording offline.");
        _output ??= AudioOutput.TryStart(Mixer, _log);
        return _output is not null;
    }

    /// <summary>Renders to a WAV on the simulation clock instead of a device (measurement dynamics: no compression).</summary>
    /// <param name="startTime">Simulation time of the first sample, s.</param>
    /// <param name="path">The float WAV to write.</param>
    /// <returns>The recorder.</returns>
    public OfflineRecorder StartRecording(double startTime, string path)
    {
        if (_output is not null)
            throw new InvalidOperationException("The engine plays to a device.");
        _recorder?.Dispose();
        Scene.Dynamics = MasterDynamics.Measurement;
        _recorder = new OfflineRecorder(Mixer, startTime, path);
        return _recorder;
    }

    /// <summary>Ends an offline recording: closes its WAV (no effect when not recording).</summary>
    public void StopRecording()
    {
        _recorder?.Dispose();
        _recorder = null;
    }

    /// <summary>Makes <paramref name="sounds"/> the scene's only emitter (a new aircraft; null = none).</summary>
    /// <param name="sounds">The aircraft's sounds.</param>
    public void SetAircraft(AircraftSounds? sounds)
    {
        if (ReferenceEquals(sounds, _sounds))
            return;
        Scene.Clear();
        _sounds = sounds;
        if (sounds is not null)
            Scene.Add(sounds.Emitter);
        _lastListenerTime = double.NaN;
    }

    /// <summary>A new flight (a placement): the history and the sound states start again.</summary>
    public void ResetFlight()
    {
        _sounds?.Emitter.Reset();
        _lastListenerTime = double.NaN;
    }

    /// <summary>Applies the user's settings (volumes, compressor).</summary>
    /// <param name="settings">The settings.</param>
    public void Apply(AudioSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        Scene.MasterVolume = settings.Enabled ? settings.Master : 0;
        Scene.PlaybackGainDb = CalibrationGainDb + settings.ListeningLevelDb;
        Scene.CategoryVolume[(int)SoundCategory.Engines] = settings.Engines;
        Scene.CategoryVolume[(int)SoundCategory.Environment] = settings.Environment;
        Scene.CategoryVolume[(int)SoundCategory.Cockpit] = settings.Cockpit;
        Scene.CategoryVolume[(int)SoundCategory.Warnings] = settings.Warnings;
        Scene.CategoryVolume[(int)SoundCategory.Atc] = settings.Atc;
        if (_recorder is null)
            Scene.Dynamics = settings.Compressor ? MasterDynamics.Playback : MasterDynamics.Measurement;
    }

    /// <summary>
    /// One frame: the aircraft's sound logic on its bus at simulation time <paramref name="time"/>, the scene for the
    /// listener, and, when recording, the blocks up to that time.
    /// </summary>
    /// <param name="time">Simulation time of the frame (interpolated between steps), s.</param>
    /// <param name="dt">Simulation time since the last frame, s (0 while paused).</param>
    /// <param name="pose">The aircraft at <paramref name="time"/>.</param>
    /// <param name="listener">The listener.</param>
    /// <param name="air">The air at the listener.</param>
    /// <param name="muted">Silence (menus, pause, loading).</param>
    public void Update(double time, double dt, in EmitterPose pose, in ListenerState listener, in PropagationAir air, bool muted)
    {
        _clock.Restart();
        Scene.Muted = muted;
        _sounds?.Emitter.Update(time, dt, in pose);
        var l = listener;
        // The listener's velocity (Doppler of a moving camera), from its positions; a jump is a camera cut, not a speed.
        if (!double.IsNaN(_lastListenerTime) && time > _lastListenerTime)
        {
            var v = (l.Position - _lastListener) / (time - _lastListenerTime);
            l.Velocity = v.Length < 400 ? v : Vec3d.Zero;
        }
        else if (!double.IsNaN(_lastListenerTime))
        {
            l.Velocity = Listener.Velocity;
        }
        if (dt > 0 || double.IsNaN(_lastListenerTime))
        {
            _lastListener = l.Position;
            _lastListenerTime = time;
        }
        Listener = l;
        Scene.Update(time, in l, in air);
        LastUpdateMilliseconds = _clock.Elapsed.TotalMilliseconds;
        // An offline recording renders here, on the main thread; in real time the mixer runs on the output's thread.
        _recorder?.RenderUntil(time);
    }

    /// <summary>
    /// The listener at a camera: its position and axes (from the render-space view of <paramref name="camera"/>), the
    /// airframe space it is in (the package's listener volumes, through <paramref name="pose"/>), and the ground under it
    /// (height, vertical, and the flow resistivity of its surface for the ground reflection).
    /// </summary>
    /// <param name="camera">The frame's camera (after <c>Apply</c>).</param>
    /// <param name="space">The render space.</param>
    /// <param name="pose">The aircraft now.</param>
    /// <param name="ground">The ground provider, or null (no reflection).</param>
    /// <returns>The listener (velocity filled in by <see cref="Update"/>).</returns>
    public ListenerState ListenerFromCamera(RenderContext camera, RenderSpace space, in EmitterPose pose, IGroundProvider? ground)
    {
        ArgumentNullException.ThrowIfNull(camera);
        ArgumentNullException.ThrowIfNull(space);
        var c = camera.CameraPosition;
        var anchor = space.Anchor;
        var position = anchor.LocalToEcef(new Vec3d(c.X, -c.Z, c.Y));
        var view = camera.View;
        Vec3d ToEcef(double x, double y, double z) => anchor.EnuToEcef * new Vec3d(x, -z, y);
        var right = ToEcef(view.M11, view.M21, view.M31).Normalized();
        var up = ToEcef(view.M12, view.M22, view.M32).Normalized();
        var forward = Vec3d.Cross(up, right).Normalized(); // right-handed: forward × right = down
        var down = Vec3d.Cross(forward, right);
        var listenerToEcef = Quatd.FromMatrix(Mat3d.FromColumns(forward, right, down));
        var inBody = pose.BodyToEcef.InverseRotate(position - pose.DatumPosition);
        var spaceAt = _sounds?.Emitter.SpaceAt(inBody) ?? SoundSpace.Exterior;
        double height = double.NaN, resistivity = 200;
        var vertical = Vec3d.UnitZ;
        if (ground is not null)
        {
            var g = ground.Query(position);
            height = g.HeightAboveGround;
            vertical = g.NormalEcef;
            resistivity = FlowResistivity(g.Surface);
        }
        return new ListenerState
        {
            Position = position,
            Orientation = listenerToEcef,
            InsideEmitter = spaceAt != SoundSpace.Exterior && _sounds is not null ? 0 : -1,
            Space = spaceAt,
            GroundHeight = spaceAt == SoundSpace.Exterior ? height : double.NaN,
            Up = vertical,
            GroundFlowResistivity = resistivity,
        };
    }

    /// <summary>
    /// Effective flow resistivity of a surface for the Delany–Bazley ground, kPa·s/m² (Embleton, Piercy &amp; Daigle
    /// 1983; Attenborough 1988): grass 200, dirt 1 000, gravel 500, pavement and water effectively rigid.
    /// </summary>
    /// <param name="surface">The surface.</param>
    /// <returns>σ, kPa·s/m².</returns>
    public static double FlowResistivity(SurfaceType surface) => surface switch
    {
        SurfaceType.Grass => 200,
        SurfaceType.Dirt => 1_000,
        SurfaceType.Gravel => 500,
        SurfaceType.Water => 1e6,
        _ => 30_000,
    };

    /// <summary>Stops the device or closes the recording.</summary>
    public void Dispose()
    {
        _output?.Dispose();
        _output = null;
        _recorder?.Dispose();
        _recorder = null;
    }
}
