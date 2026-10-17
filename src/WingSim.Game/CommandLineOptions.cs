using System.Globalization;
using WingSim.Engine.Graphics.Post;
using WingSim.Engine.Settings;

namespace WingSim.Game;

/// <summary>
/// Command line switches, for automation and tests: people use the flight-setup menu. Without <c>--fly</c> (or a
/// capture switch) the simulator opens on the flight-setup screen, with any explicit option (aircraft, start,
/// time, date, weather, airport) preselected. Scripted visual checks look like
/// <c>--set controls.flaps.lever=8 --sim-seconds 30 --orbit 220,15,55 --screenshot out.png</c>.
/// </summary>
public sealed class CommandLineOptions
{
    private readonly HashSet<string> _given = new(StringComparer.Ordinal);

    /// <summary>True when the switch (e.g. <c>--aircraft</c>) was on the command line.</summary>
    public bool Given(string option) => _given.Contains(option);

    /// <summary>
    /// <c>--aircraft</c>: package id (folder under <c>data/aircraft</c>). Without it the setup opens on the last flight's
    /// aircraft (automation: the first installed package); the simulator has no built-in default type.
    /// </summary>
    public string? Aircraft { get; private set; }

    /// <summary><c>--fly</c>: skip the flight-setup screen and start flying with the command-line set-up.</summary>
    public bool Fly { get; private set; }

    /// <summary><c>--airport</c>: airport for the flight, ICAO, IATA or OurAirports ident (default: SBGR, São Paulo/Guarulhos).</summary>
    public string? Airport { get; private set; }

    /// <summary><c>--weather</c>: weather preset id from <c>data/weather</c> (default with --fly: the historic --clouds sky).</summary>
    public string? Weather { get; private set; }

    /// <summary>
    /// <c>--scenario FILE</c>: a <c>*.scenario.json</c> whose start, time, weather and load set up the flight, and which runs
    /// from the first placement for flight (research 14 A1 §4.2, FECHA 3.2).
    /// </summary>
    public string? Scenario { get; private set; }

    /// <summary>
    /// <c>--ui-screenshot screen</c>: opens a menu screen (see <see cref="UiScreens"/>), waits for the preview to settle,
    /// saves it to <c>--screenshot</c> (default <c>ui-&lt;screen&gt;.png</c>) and exits.
    /// </summary>
    public string? UiScreenshot { get; private set; }

    /// <summary>
    /// <c>--ui-search TEXT</c>: what <c>--ui-screenshot setup-location-search</c> types in the airport search (default
    /// "guarulhos"); for <c>reposition-airport</c>, the airport the pause menu repositions to (default LOWI).
    /// </summary>
    public string? UiSearch { get; private set; }

    /// <summary>Screens <c>--ui-screenshot</c> accepts.</summary>
    public static readonly string[] UiScreens =
    [
        "setup-aircraft", "setup-takeoff", "setup-takeoff-oat", "setup-fuel", "setup-loadsheet", "setup-location", "setup-location-search", "setup-location-runway", "setup-globe", "setup-globe-region", "setup-globe-close", "setup-globe-airport", "setup-globe-pick", "setup-globe-search", "setup-globe-terrain", "setup-globe-keys", "setup-time", "setup-time-change", "setup-weather", "setup-weather-clouds",
        "setup-weather-wind", "loading", "pause", "pause-weather", "pause-reposition", "pause-engines", "pause-failures", "pause-fuel", "pause-loadsheet", "pause-scenarios", "pause-scenarios-saved", "settings-graphics",
        "settings-controls", "settings-axes", "settings-keyboard", "settings-engine-keys", "settings-lever-axes", "settings-units", "settings-sound", "settings-interface", "quit", "change-aircraft",
        "fly-during-preview", "rapid-select-fly", "change-sequence", "reposition-airport",
    ];

    /// <summary>
    /// Automation run (<c>--fly</c>, captures, UI screenshots): user settings are neither read nor written, so results
    /// do not depend on the machine's saved preferences.
    /// </summary>
    public bool Automation => Fly || Capture || UiScreenshot is not null || (CheckGlitches > 0 && !GlitchAsUser) || CheckCompute;

    /// <summary><c>--list-aircraft</c>: print the installed packages and exit.</summary>
    public bool ListAircraft { get; private set; }

    /// <summary>runway | parking | approach | cruise</summary>
    public string Start { get; private set; } = "runway";

    /// <summary>Local solar time of day at the airport, hours (e.g. 18.25 = 18:15).</summary>
    public double TimeOfDay { get; private set; } = 14.0;

    /// <summary>Calendar date (UTC) of the session; null = today. Fixes the Moon phase for repeatable screenshots.</summary>
    public DateTime? Date { get; private set; }

    /// <summary>
    /// Time offset of the flashing exterior lights, s (null = free running). Lets a screenshot catch a
    /// strobe or beacon flash: the flash clock starts at this value.
    /// </summary>
    public double? LightsClock { get; private set; }

    /// <summary>
    /// <c>--still-lights</c>: the flash clocks of the aircraft's lamps and of the airport's flashing lights stand still, so a
    /// still scene stays still (lamp stability checks, <c>--check-lamps</c>): a flash is a change, not a blink.
    /// </summary>
    public bool StillLights { get; private set; }

    /// <summary>chase | tail | cockpit | orbit</summary>
    public string Camera { get; private set; } = "chase";
    public string? ScreenshotPath { get; private set; }
    public int ScreenshotFrames { get; private set; } = 8;
    public double SimSeconds { get; private set; }

    /// <summary>
    /// <c>--trace S</c>: during <c>--sim-seconds</c>, print the flight state (position along/across the start heading,
    /// heading, speeds, controls) every S seconds of simulated time, for automated flight checks in the real world.
    /// </summary>
    public double TraceInterval { get; private set; }

    /// <summary>
    /// <c>--keys T:KEY:D,...</c>: during <c>--sim-seconds</c>, hold keyboard KEY (a MonoGame <c>Keys</c> name, e.g. Down)
    /// from T for D seconds of simulated time, through the real input path (bindings → FlightInput at 60 Hz), so
    /// what a player does with the keys can be reproduced and traced headless.
    /// </summary>
    public List<(double Start, Microsoft.Xna.Framework.Input.Keys Key, double Duration)> ScriptedKeys { get; } = [];

    /// <summary><c>--keyboard-pitch spring|hold</c>: override the keyboard pitch mode of the settings (automation).</summary>
    public Engine.Input.KeyboardPitchMode? KeyboardPitch { get; private set; }

    /// <summary>
    /// <c>--set VAR=VALUE</c> (repeatable): bus writes before a <c>--sim-seconds</c> run, or once flying in a pause-menu
    /// <c>--ui-screenshot</c> (e.g. <c>failures.engine.2.fire=1</c> for the instructor page).
    /// </summary>
    public List<(string Name, double Value)> Sets { get; } = [];

    /// <summary>
    /// <c>--set-at T:VAR=VALUE,…</c> (repeatable): bus writes at simulated time T of a <c>--sim-seconds</c> run, through
    /// the same path as <c>--set</c> (an engine start, a gear lever, a failure at a given second).
    /// </summary>
    public List<(double Time, string Name, double Value)> TimedSets { get; } = [];

    /// <summary><c>--cold-and-dark</c>: after a ground placement, everything off (engines stopped), for start sequences.</summary>
    public bool ColdAndDark { get; private set; }

    /// <summary>
    /// <c>--audio-capture PATH</c> (research 14 E2): the <c>--sim-seconds</c> run renders the simulator's sound on the
    /// simulation clock into a 32-bit float WAV (no device, no compression) heard at the listener of
    /// <see cref="AudioListener"/>, prints the A-weighted level every second and exits. Nothing plays on the speakers.
    /// </summary>
    public string? AudioCapturePath { get; private set; }

    /// <summary>
    /// <c>--audio-listener camera|ground:ALONG,SIDE,HEIGHT</c>: where an audio capture listens: the active camera
    /// (<c>--camera</c>, default), or a fixed point ALONG metres down the runway from the take-off position, SIDE metres
    /// to its right, HEIGHT metres above the ground (a spectator, a noise microphone).
    /// </summary>
    public string AudioListener { get; private set; } = "camera";

    /// <summary><c>--sound</c>: play the sound on the audio device during an automation run (off by default: captures are silent).</summary>
    public bool Sound { get; private set; }

    /// <summary>
    /// <c>--check-audio-device [S]</c> (research 14 E2): flies from the command line with the audio device open (as a
    /// normal session does, not offline), streams the simulator's sound for S seconds of wall-clock time (default 10)
    /// and reports the blocks played, the underruns, the mix time, the peak level and the frame time with the share spent
    /// presenting; exit code 0 when the device opened and played every block without running dry at a normal frame time
    /// (mean ≤ 50 ms), 6 otherwise. The window is hidden unless <c>--show-window</c>.
    /// </summary>
    public double CheckAudioDevice { get; private set; }

    /// <summary>
    /// <c>--audio-sweep zoom|orbit:X,Y,Z</c> (research 14 E2): during <c>--audio-capture</c> the orbit camera moves on a
    /// script and the capture reports every 100 ms the level, the spectral centroid, the frequency of the strongest
    /// peak in the tone band (<see cref="AudioSweepTone"/>) and the largest level step between 10 ms blocks. <c>zoom</c>:
    /// 45° off the nose, the distance from 300 m to 15 m in 20 s and back (geometric). <c>orbit:X,Y,Z</c>: around the
    /// point X,Y,Z (body axes from the package datum, m: an engine) at 20 m, from 80° left of straight ahead to 80° right
    /// in 30 s and back.
    /// </summary>
    public string? AudioSweep { get; private set; }

    /// <summary><c>--audio-sweep-tone LO,HI</c>: the band, Hz, in which a sweep reports the strongest peak (default 300,3000).</summary>
    public (double Low, double High) AudioSweepTone { get; private set; } = (300, 3000);

    public (float YawDeg, float PitchDeg, float Distance)? Orbit { get; private set; }

    /// <summary>
    /// <c>--head YAW,PITCH[,ZOOM]</c>: the cockpit camera's head pose, degrees (positive pitch looks up) and field-of-view
    /// scale, for cockpit captures framed like a user's view (the panel, the windscreen).
    /// </summary>
    public (float YawDeg, float PitchDeg, float Zoom)? Head { get; private set; }

    /// <summary>
    /// <c>--orbit-rate DEG_PER_S</c>: turns the orbit camera about the aircraft at this rate (sim time, so capture runs
    /// are reproducible): a moving-camera scene for the temporal checks (clouds and TAA under motion, --check-flicker).
    /// </summary>
    public float? OrbitRate { get; private set; }

    /// <summary>
    /// <c>--orbit-shake DEG</c>: shakes the orbit camera in yaw and pitch by about this amplitude (two incommensurate
    /// sines near 7 and 12 Hz, sim time): the view jitter of severe turbulence, reproducibly, for the temporal checks.
    /// </summary>
    public float? OrbitShake { get; private set; }

    /// <summary>
    /// <c>--lamp-test</c>: every cockpit lamp and annunciator lit at full brightness (research 14 E1: the lamp-buffer check),
    /// whatever the electrical state.
    /// </summary>
    public bool LampTest { get; private set; }

    /// <summary>
    /// <c>--fov DEG</c>: vertical field of view of the external cameras, degrees (default 55). A narrow field from far
    /// away with <c>--orbit 0,89.9,D</c> gives a near-orthographic plan view with a known scale, for measuring sizes.
    /// </summary>
    public float FieldOfViewDeg { get; private set; } = DefaultFieldOfViewDeg;

    public const float DefaultFieldOfViewDeg = 55f;

    /// <summary>
    /// <c>--parked a320-214</c>: other packages parked next to the flown aircraft, each settled on its own gear, to
    /// compare sizes on the same apron or runway (scale checks). See <see cref="ParkedLayout"/>.
    /// </summary>
    public List<string> Parked { get; } = [];

    /// <summary>
    /// <c>--parked-layout abeam|trail</c>: <c>abeam</c> (default) parks them to the right of the flown aircraft, noses on
    /// one line, 7.5 m between wingtips (ICAO code D–F stand clearance); <c>trail</c> lines them up ahead of it on its
    /// heading (on a runway centre line), 15 m from tail to nose.
    /// </summary>
    public string ParkedLayout { get; private set; } = "abeam";

    /// <summary>Orbit target offset from the aircraft reference point, render axes (east, up, south), metres.</summary>
    public (double X, double Y, double Z)? Target { get; private set; }
    public int Width { get; private set; } = 1600;
    public int Height { get; private set; } = 900;

    // ---- Clouds (workstream E) -------------------------------------------------------------------------
    /// <summary>
    /// Cloud layers, <c>type:oktas:base:top[,...]</c> in metres MSL (see <c>CloudLayers.Parse</c>); null with
    /// <c>--clouds none</c>. The default is a fair-weather sky (scattered cumulus ~1000 m above the airfield,
    /// a few cirrus), so a plain run from the IDE shows the full renderer.
    /// </summary>
    public string? Clouds { get; private set; } = DefaultClouds;

    /// <summary>
    /// <c>--cloud-reference ROWS[:history]</c>: the clouds marched at full resolution, every pixel every frame, without a
    /// history (<c>CloudRendererSettings.ResolutionDivisor</c> 1, <c>MarchBlockTexels</c> 1, <c>TemporalHistory</c> off: no lag
    /// behind the motion; with <c>:history</c> kept, for a still camera, where it averages the march noise out), with the
    /// noise level of detail chosen for ROWS screen rows (<c>CloudRendererSettings.DetailRows</c>; 450 = the game's
    /// half-resolution march at 900 rows, so the reference shows the same clouds and only the reconstruction differs):
    /// the ground truth the half-resolution reconstruction's edges and grain are measured against
    /// (tools/parity/cloudedges.py). About 16 times the march cost. Null without the switch.
    /// </summary>
    public int? CloudReferenceRows { get; private set; }

    /// <summary>Whether the <c>--cloud-reference</c> reconstruction keeps its history (<c>ROWS:history</c>).</summary>
    public bool CloudReferenceHistory { get; private set; }

    public const string DefaultClouds = "cu:sct:1600:2600,ci:2:9000:9500";

    /// <summary>Seed of the procedural cloud weather map.</summary>
    public int CloudSeed { get; private set; } = 1;

    // ---- Airports (workstream W3) -----------------------------------------------------------------------
    /// <summary><c>--runway 10L</c>: start runway direction (default: SBGR 10L, else the airport's main runway).</summary>
    public string? Runway { get; private set; }

    /// <summary><c>--gate 301</c>: start at this OSM parking position or gate (implies <c>--start parking</c>).</summary>
    public string? Gate { get; private set; }

    /// <summary><c>--view-airport</c>: the orbit camera circles the start airport's reference point instead of the aircraft.</summary>
    public bool ViewAirport { get; private set; }

    /// <summary><c>--osm off</c>: no network for OpenStreetMap or OurAirports (cached data and synthesised taxiways only).</summary>
    public bool Osm { get; private set; } = true;

    /// <summary><c>--runway-condition dry|wet|water[:mm]|slush[:mm]|ice</c>: condition reported at the start airport.</summary>
    public WingSim.World.Airports.AirportRunwayCondition? RunwayCondition { get; private set; }

    /// <summary>
    /// <c>--metar "…"</c>: the session weather decoded from a METAR (wind, visibility, RVR, weather, clouds,
    /// T/Td, QNH, runway state). Overrides <see cref="Clouds"/>.
    /// </summary>
    public string? Metar { get; private set; }

    /// <summary><c>--real-weather</c>: live METAR/TAF and winds aloft around the airport (cached, offline fallback).</summary>
    public bool RealWeather { get; private set; }

    /// <summary>
    /// <c>--weather-snapshot DIR</c>: real weather frozen in a copy of the weather cache (METARs, TAFs, winds aloft and the
    /// <c>gfs</c>/<c>ecmwf</c> field subsets, e.g. <c>data/cache/parity/weather/sbrj-2026-10-16T0609Z</c>), read offline:
    /// no request leaves the machine and nothing in DIR is written or trimmed. Implies <see cref="RealWeather"/>. The
    /// owner's real weather changes every hour; a capture scene of it must replay the same weather on any day (FECHA 4.13).
    /// </summary>
    public string? WeatherSnapshot { get; private set; }

    /// <summary>
    /// <c>--weather-field gfs|ecmwf|off</c>: the global model behind real weather (research 14 B1): the 4D field each
    /// aircraft samples at its own position, corrected by the METARs (default: the menu's choice, GFS).
    /// </summary>
    public string? WeatherField { get; private set; }

    /// <summary><c>--upper-rh pct</c>: relative humidity over ice at cruise levels (contrail persistence above 100).</summary>
    public double? UpperAirIceHumidity { get; private set; }

    /// <summary><c>--weather-change "metar" --weather-change-at s --weather-change-time s</c>: scripted in-flight weather change.</summary>
    public string? WeatherChange { get; private set; }
    public double WeatherChangeAt { get; private set; }
    public double WeatherChangeDuration { get; private set; } = 60;

    /// <summary>Aerodrome lighting panel: automatic (dusk to dawn), or forced on/off (<c>--airport-lights on</c>).</summary>
    public WingSim.World.Airports.AirportLightingMode AirportLighting { get; private set; }

    /// <summary>Hide the debug HUD (clean screenshots).</summary>
    public bool NoHud { get; private set; }

    /// <summary>
    /// <c>--hidden-window</c> / <c>--show-window</c>: whether the game window stays hidden. Captures and UI screenshots
    /// (which render to off-screen targets) hide it by default, so automation never opens a window over the user's
    /// desktop (the owner's video of 2026-10-14 showed an agent's capture window covering his game); other runs show it
    /// unless <c>--hidden-window</c> is given. <c>--check-audio-device</c> hides it too: under XWayland a mapped window
    /// the compositor does not draw (covered by the user's other windows) presents once a second, which would measure
    /// the desktop, not the game. Needs the runtime fork (<c>MG_HIDDEN_WINDOW</c>, monogame/runtime change 18).
    /// </summary>
    public bool HiddenWindow => _hiddenWindow ?? (Capture || UiScreenshot is not null || CheckAudioDevice > 0);

    private bool? _hiddenWindow;

    /// <summary>
    /// Synchronise presentation with the display refresh (no tearing; caps the frame rate at the monitor's
    /// rate, e.g. 60 fps). Physics runs at a fixed 240 Hz either way. Off with <c>--vsync off</c> or F11.
    /// </summary>
    public bool VSync { get; private set; } = true;

    // ---- Anti-aliasing (workstream AA) ------------------------------------------------------------------
    /// <summary><c>--aa taa|smaa|fxaa|off</c> (F3 cycles at run time).</summary>
    public AntiAliasingMode AntiAliasing { get; private set; } = AntiAliasingMode.Taa;

    /// <summary><c>--upscaler auto|taau|fsr1</c>: how a render scale below 1 reaches the output.</summary>
    public Upscaler Upscaler { get; private set; } = Upscaler.Auto;

    /// <summary><c>--render-scale</c>: scene resolution relative to the window, 0.5–4 (above 1 = supersampling; 4 for reference captures).</summary>
    public float RenderScale { get; private set; } = 1f;

    /// <summary>
    /// <c>--dump-frames dir</c>: saves every frame of a scripted run as <c>dir/frame_NNN.png</c> (with
    /// <c>--frames N</c>), simulating and rendering with a fixed 1/60 s step so runs with different
    /// settings show the same instants (temporal stability and AA comparisons). With <c>--ui-screenshot</c> it records the
    /// menu screen as the user sees it (the setup preview behind the panels, in real time): <c>--frames N</c> frames once
    /// the preview and its terrain have settled, with the same flicker metric (<c>--check-flicker</c>).
    /// </summary>
    public string? DumpFramesPath { get; private set; }

    /// <summary><c>--gpu-timing</c>: GPU time per frame section (timestamp queries); printed at the end of capture runs, shown in the HUD.</summary>
    public bool GpuTiming { get; private set; }

    /// <summary>
    /// <c>--pipeline-statistics</c>: the driver's statistics (registers, instructions, spills...) of the cloud passes'
    /// pipelines, printed once per pass (monogame/issues/012; the runtime's <c>MG_PIPELINE_STATISTICS</c>).
    /// </summary>
    public bool PipelineStatistics { get; private set; }

    /// <summary><c>--globe-all-markers</c>: the flight setup's globe shows every airport class at any range (a stress measurement of the markers and labels).</summary>
    public bool GlobeAllMarkers { get; private set; }

    /// <summary>
    /// <c>--pavement-pixels</c>: counts the pavement's fragments per shader variant (visible, and rasterized with the
    /// depth test off — all of which Pavement.fx shades) for the capture report; the counting pass costs frame time.
    /// </summary>
    public bool PavementPixels { get; private set; }

    /// <summary>
    /// <c>--check-haze</c>: renders the <c>debug-haze</c> view with eye level through the aircraft and exits with code 3
    /// if the near surfaces differ above and below it (the below-horizon veil; <see cref="WingSim.Engine.Graphics.HazeVeilCheck"/>).
    /// </summary>
    public bool CheckHaze { get; private set; }

    /// <summary>
    /// <c>--check-exposure min:max</c>: after the capture, exits with code 4 if the automatic exposure's adapted
    /// EV100 lies outside [min, max] (the exposure test scenes in ARCHITECTURE.md, "Cor, exposição").
    /// </summary>
    public (float Min, float Max)? CheckExposure { get; private set; }

    /// <summary>
    /// <c>--check-ghosts max</c>: with <c>--dump-frames</c>, counts the sky pixels that stand out of a smooth sky
    /// away from every surface (TAA ghost trails, <see cref="WingSim.Engine.Graphics.GhostTrailCheck"/>) over the
    /// measured frames and exits with code 5 if a frame has more than <c>max</c>. Forces render scale 1.
    /// </summary>
    public int? CheckGhosts { get; private set; }

    /// <summary>
    /// <c>--ghost-background METRES</c>: with <c>--check-ghosts</c>, judge every pixel at least this far (the cloud base or
    /// a fog bank behind the aircraft, whose depth the clouds merge into the frame's), not only the sky.
    /// </summary>
    public float? GhostBackground { get; private set; }

    /// <summary>
    /// <c>--check-flicker maxPpm</c>: with <c>--dump-frames</c>, exits with code 7 if more than <c>maxPpm</c> parts
    /// per million of the measured pixel-frames change by more than 8 levels between consecutive frames (the
    /// <see cref="WingSim.Engine.Graphics.TemporalStability"/> report). On the static start view
    /// (<c>--benchmark clear</c>) the blast-pad chevrons speckling with every jitter offset measured 470–940 ppm,
    /// fixed 50.
    /// </summary>
    public double? CheckFlicker { get; private set; }

    /// <summary>
    /// <c>--check-lamps maxPercent</c>: with <c>--dump-frames</c> (and <c>--still-lights</c>, so flashes do not count),
    /// exits with code 8 if any lamp's visible energy in the HDR image changes by more than <c>maxPercent</c> % between
    /// consecutive frames (<see cref="WingSim.Engine.Graphics.LampStabilityCheck"/>). The A320 parked at SBGR at night,
    /// seen from behind with runway lights behind the fin and wing, had lamps blinking on and off (one jittered depth
    /// sample decided each lamp) before the occlusion history (<see cref="WingSim.Engine.Graphics.Lights.LampVisibility"/>).
    /// </summary>
    public double? CheckLamps { get; private set; }

    /// <summary>
    /// <c>--check-glitches N</c>: records N presented frames without synchronising (the MonoGame fork's asynchronous
    /// frame capture, <see cref="Microsoft.Xna.Framework.Graphics.GraphicsDevice.BeginFrameCapture"/>) once the scene has settled, on the flight-setup
    /// screen or, with <c>--fly</c>, in flight, and fails on black frames and on regions that jump and come back
    /// (<see cref="WingSim.Engine.Graphics.FrameGlitchCheck"/>). The game runs as in normal play: the back buffer, vsync
    /// and the frames in flight as configured, no fixed capture step.
    /// </summary>
    public int CheckGlitches { get; private set; }

    /// <summary>
    /// <c>--glitch-as-user</c>: <c>--check-glitches</c> runs with the user's saved settings and everything a normal session
    /// does (aircraft thumbnails captured on the setup screen, the saved window size), to reproduce what the user sees.
    /// </summary>
    public bool GlitchAsUser { get; private set; }

    /// <summary>
    /// <c>--glitch-zoom FAR,NEAR</c>: during <c>--check-glitches</c> the setup screen's orbit camera sweeps from FAR to
    /// NEAR metres and back (geometrically) over the recorded frames: what switches on near the aircraft (the flight
    /// deck, local lights, finer levels of detail) is exercised the way a user zooming in does.
    /// </summary>
    public (float Far, float Near)? GlitchZoom { get; private set; }

    /// <summary>
    /// <c>--check-compute</c>: the acceptance of the MonoGame fork's compute path (research 14 R2, phase R2.0) in the running
    /// game: flies (<c>--fly</c>) with GPU timing, and once the scene has settled a compute shader writes an image the frame
    /// samples (checked bit for bit) and a 64 MB structured buffer is uploaded from a worker thread while the frames go on
    /// (frame intervals, CPU and GPU times before, during and after; <c>WingSimGame.ComputeCheck.cs</c>). Exit code 9 on a
    /// mismatch or a stalled frame.
    /// </summary>
    public bool CheckCompute { get; private set; }

    /// <summary><c>--glitch-dump DIR</c>: also writes the frames of <c>--check-glitches</c> as DIR/frame_NNNN.ppm.</summary>
    public string? GlitchDumpPath { get; private set; }

    /// <summary><c>--glitch-wait S</c>: seconds between the scene settling and the first recorded frame (default 2; negative: record from the first frame).</summary>
    public double GlitchWait { get; private set; } = 2;

    /// <summary>
    /// <c>--check-night-colour maxKelvin</c>: after the capture, the colour temperature of the lit pixels below the
    /// horizon (<see cref="WingSim.Engine.Graphics.NightColourCheck"/>); exits with code 6 above <c>maxKelvin</c>.
    /// </summary>
    public double? CheckNightColour { get; private set; }

    /// <summary>
    /// <c>--benchmark clear|fog</c>: the performance reference capture, the view a flight starts with (the default chase
    /// camera lined up on SBGR 10L) at High, 1600×900, 240 frames with GPU timing, by clear day (11:00) or in the fog
    /// preset (07:30); any of those can still be overridden on the command line. The capture report prints the
    /// GPU and CPU times per section.
    /// </summary>
    public string? Benchmark { get; private set; }

    /// <summary><c>--quality low|medium|high|ultra</c>: graphics preset (automation runs default to high and ignore the user's settings).</summary>
    public QualityPreset? Quality { get; private set; }

    /// <summary><c>--glare camera|eye</c>: halos of lamps (null = the user's setting; automation runs: camera).</summary>
    public WingSim.Engine.Graphics.Lights.LightGlare? Glare { get; private set; }

    /// <summary><c>--sharpen 0..1</c>: contrast-adaptive sharpening after the TAA resolve (null = default).</summary>
    public float? Sharpen { get; private set; }

    /// <summary>Scripted flight capture: <c>--screenshot</c> or <c>--dump-frames</c> without <c>--ui-screenshot</c> (vsync off, exits after <c>--frames</c>).</summary>
    public bool Capture => UiScreenshot is null && (ScreenshotPath is not null || DumpFramesPath is not null);

    /// <summary>Lighting switches, e.g. <c>noshadows,noao</c> or <c>debug-ao</c> (see <c>LightingSettings.Apply</c>).</summary>
    public string Lighting { get; private set; } = "";

    /// <summary>
    /// Model viewer: renders this .glb standing on the runway (orbit camera, no physics, no animation)
    /// instead of the aircraft package's model. For checking assets and materials.
    /// </summary>
    public string? ModelPath { get; private set; }

    // ---- World (workstream W1) -----------------------------------------------------------------------
    /// <summary><c>--terrain real|flat</c>: the streamed globe (default) or R3's flat airfield.</summary>
    public bool RealTerrain { get; private set; } = true;

    /// <summary><c>--world-data dir</c>: terrain data directory (default: the platform data directory).</summary>
    public string? WorldData { get; private set; }

    /// <summary><c>--offline</c>: never download terrain; use only tiles already on disk.</summary>
    public bool Offline { get; private set; }

    /// <summary>
    /// <c>--position lat,lon[,altitudeFt[,headingDeg]]</c>: start anywhere on Earth, in the air at that altitude
    /// above mean sea level (default 10 000 ft), instead of at the airport.
    /// </summary>
    public (double LatDeg, double LonDeg, double AltitudeFt, double HeadingDeg)? Position { get; private set; }

    /// <summary><c>--terrain-wait seconds</c>: capture runs wait (up to this long) for the terrain to finish streaming.</summary>
    public double TerrainWait { get; private set; } = 180;

    // ---- Colour and exposure (colour-science workstream) ------------------------------------------------
    /// <summary><c>--scene colorchecker</c>: the colour-validation scene (clear sky, sun at 60°, chart on the runway; see <c>ColorCheckerScene</c>).</summary>
    public string? Scene { get; private set; }

    /// <summary><c>--tonemap photographic|pbr|agx|measurement</c> (null = default; F10 cycles).</summary>
    public Tonemapper? Tonemap { get; private set; }

    /// <summary><c>--look natural|filmic</c>.</summary>
    public DisplayLook? Look { get; private set; }

    /// <summary><c>--white-balance daylight|adaptive|illuminant</c>.</summary>
    public WhiteBalanceMode? WhiteBalance { get; private set; }

    /// <summary><c>--exposure EV100</c>: fixed (manual) exposure; null = automatic.</summary>
    public float? FixedEv100 { get; private set; }

    /// <summary><c>--visibility km</c>: meteorological visibility of the aerosol haze (default 50 km).</summary>
    public double? VisibilityKm { get; private set; }

    /// <summary><c>--wind DIR/KT</c>: surface wind (METAR style, true direction it blows from, knots); drives the gear's air and the water's waves.</summary>
    public (double FromDeg, double Knots)? SurfaceWind { get; private set; }

    /// <summary><c>--layers on|off</c>: the W2 terrain layers (imagery, land cover, water, night lights); off = W1's procedural material.</summary>
    public bool TerrainLayers { get; private set; } = true;

    /// <summary><c>--city off|low|medium|high|ultra</c>: 3D city detail (overrides the preset's).</summary>
    public CityDetail? City { get; private set; }

    private static T ParseEnum<T>(string option, string value) where T : struct, Enum
    {
        if (Enum.TryParse<T>(value.Replace("-", "", StringComparison.Ordinal), ignoreCase: true, out var result))
            return result;
        if (typeof(T) == typeof(Tonemapper) && value.Equals("pbr", StringComparison.OrdinalIgnoreCase))
            return (T)(object)Tonemapper.PbrNeutral;
        throw new ArgumentException($"{option}: unknown value '{value}' (expected {string.Join('|', Enum.GetNames<T>()).ToLowerInvariant()}).");
    }

    public static CommandLineOptions Parse(string[] args)
    {
        var o = new CommandLineOptions();
        for (int i = 0; i < args.Length; i++)
        {
            string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"Missing value after {args[i]}");
            o._given.Add(args[i]);
            switch (args[i])
            {
                case "--aircraft": o.Aircraft = Next(); break;
                case "--fly": o.Fly = true; break;
                case "--airport": o.Airport = Next(); break;
                case "--weather": o.Weather = Next(); break;
                case "--scenario": o.Scenario = Next(); break;
                case "--ui-screenshot":
                    string screen = Next();
                    if (Array.IndexOf(UiScreens, screen) < 0)
                        throw new ArgumentException($"--ui-screenshot expects one of {string.Join(", ", UiScreens)}; got '{screen}'.");
                    o.UiScreenshot = screen;
                    break;
                case "--list-aircraft": o.ListAircraft = true; break;
                case "--start":
                    o.Start = Next();
                    if (o.Start is not ("runway" or "approach" or "cruise" or "parking"))
                        throw new ArgumentException($"--start expects runway|parking|approach|cruise, got '{o.Start}'.");
                    break;
                case "--camera": o.Camera = Next(); break;
                case "--time":
                    var hm = Next().Split(':');
                    o.TimeOfDay = int.Parse(hm[0], CultureInfo.InvariantCulture) + (hm.Length > 1 ? int.Parse(hm[1], CultureInfo.InvariantCulture) / 60.0 : 0);
                    break;
                case "--date":
                    o.Date = DateTime.ParseExact(Next(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal).Date;
                    break;
                case "--lights-clock": o.LightsClock = double.Parse(Next(), CultureInfo.InvariantCulture); break;
                case "--still-lights": o.StillLights = true; break;
                case "--screenshot": o.ScreenshotPath = Next(); break;
                case "--frames": o.ScreenshotFrames = int.Parse(Next(), CultureInfo.InvariantCulture); break;
                case "--sim-seconds": o.SimSeconds = double.Parse(Next(), CultureInfo.InvariantCulture); break;
                case "--trace": o.TraceInterval = double.Parse(Next(), CultureInfo.InvariantCulture); break;
                case "--keys":
                    foreach (var item in Next().Split(',', StringSplitOptions.RemoveEmptyEntries))
                    {
                        var p = item.Split(':');
                        if (p.Length != 3 || !Enum.TryParse<Microsoft.Xna.Framework.Input.Keys>(p[1], true, out var key))
                            throw new ArgumentException($"--keys expects T:KEY:DURATION items, got '{item}'.");
                        o.ScriptedKeys.Add((double.Parse(p[0], CultureInfo.InvariantCulture), key, double.Parse(p[2], CultureInfo.InvariantCulture)));
                    }
                    break;
                case "--keyboard-pitch":
                    o.KeyboardPitch = Next() switch
                    {
                        "spring" => Engine.Input.KeyboardPitchMode.Spring,
                        "hold" => Engine.Input.KeyboardPitchMode.Hold,
                        var v => throw new ArgumentException($"--keyboard-pitch expects spring|hold, got '{v}'."),
                    };
                    break;
                case "--set":
                    foreach (var pair in Next().Split(',', StringSplitOptions.RemoveEmptyEntries))
                    {
                        var kv = pair.Split('=', 2);
                        o.Sets.Add((kv[0].Trim(), double.Parse(kv[1], CultureInfo.InvariantCulture)));
                    }
                    break;
                case "--set-at":
                    foreach (var item in Next().Split(',', StringSplitOptions.RemoveEmptyEntries))
                    {
                        int colon = item.IndexOf(':', StringComparison.Ordinal);
                        var kv = colon > 0 ? item[(colon + 1)..].Split('=', 2) : [];
                        if (kv.Length != 2)
                            throw new ArgumentException($"--set-at expects T:VAR=VALUE items, got '{item}'.");
                        o.TimedSets.Add((double.Parse(item[..colon], CultureInfo.InvariantCulture), kv[0].Trim(),
                            double.Parse(kv[1], CultureInfo.InvariantCulture)));
                    }
                    break;
                case "--cold-and-dark": o.ColdAndDark = true; break;
                case "--audio-capture": o.AudioCapturePath = Next(); break;
                case "--audio-listener":
                    o.AudioListener = Next();
                    if (o.AudioListener != "camera" && !o.AudioListener.StartsWith("ground:", StringComparison.Ordinal))
                        throw new ArgumentException($"--audio-listener expects camera or ground:ALONG,SIDE,HEIGHT, got '{o.AudioListener}'.");
                    break;
                case "--sound": o.Sound = true; break;
                case "--audio-sweep":
                    o.AudioSweep = Next();
                    if (o.AudioSweep != "zoom" && !o.AudioSweep.StartsWith("orbit:", StringComparison.Ordinal))
                        throw new ArgumentException($"--audio-sweep expects zoom or orbit:X,Y,Z, got '{o.AudioSweep}'.");
                    break;
                case "--audio-sweep-tone":
                {
                    var band = Next().Split(',').Select(v => double.Parse(v, CultureInfo.InvariantCulture)).ToArray();
                    o.AudioSweepTone = (band[0], band[1]);
                    break;
                }
                case "--check-audio-device":
                    o.CheckAudioDevice = i + 1 < args.Length && double.TryParse(args[i + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out _)
                        ? Math.Max(1, double.Parse(Next(), CultureInfo.InvariantCulture)) : 10;
                    o.Fly = true;
                    o.Sound = true;
                    break;
                case "--orbit-rate": o.OrbitRate = float.Parse(Next(), CultureInfo.InvariantCulture); break;
                case "--orbit-shake": o.OrbitShake = float.Parse(Next(), CultureInfo.InvariantCulture); break;
                case "--lamp-test": o.LampTest = true; break;
                case "--head":
                {
                    var head = Next().Split(',').Select(s => float.Parse(s, CultureInfo.InvariantCulture)).ToArray();
                    o.Head = (head[0], head[1], head.Length > 2 ? head[2] : 1f);
                    break;
                }
                case "--orbit":
                    var parts = Next().Split(',').Select(s => float.Parse(s, CultureInfo.InvariantCulture)).ToArray();
                    o.Orbit = (parts[0], parts[1], parts[2]);
                    break;
                case "--target":
                    var xyz = Next().Split(',').Select(s => double.Parse(s, CultureInfo.InvariantCulture)).ToArray();
                    o.Target = (xyz[0], xyz[1], xyz[2]);
                    break;
                case "--parked":
                    o.Parked.AddRange(Next().Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
                    break;
                case "--parked-layout":
                    o.ParkedLayout = Next();
                    if (o.ParkedLayout is not ("abeam" or "trail"))
                        throw new ArgumentException($"--parked-layout expects abeam|trail, got '{o.ParkedLayout}'.");
                    break;
                case "--fov":
                    float fov = float.Parse(Next(), CultureInfo.InvariantCulture);
                    if (!(fov is >= 0.5f and <= 120f))
                        throw new ArgumentException($"--fov must be within 0.5–120 degrees, got {fov}.");
                    o.FieldOfViewDeg = fov;
                    break;
                case "--size":
                    var wh = Next().Split('x');
                    o.Width = int.Parse(wh[0], CultureInfo.InvariantCulture);
                    o.Height = int.Parse(wh[1], CultureInfo.InvariantCulture);
                    break;
                case "--clouds":
                    string clouds = Next();
                    o.Clouds = clouds.Equals("none", StringComparison.OrdinalIgnoreCase) ? null : clouds;
                    break;
                case "--cloud-reference":
                    {
                        var reference = Next().Split(':');
                        o.CloudReferenceRows = int.Parse(reference[0], CultureInfo.InvariantCulture);
                        o.CloudReferenceHistory = reference.Length > 1 && reference[1] == "history";
                        if (reference.Length > 2 || (reference.Length == 2 && !o.CloudReferenceHistory))
                            throw new ArgumentException("--cloud-reference expects ROWS or ROWS:history.");
                        break;
                    }
                case "--cloud-seed": o.CloudSeed = int.Parse(Next(), CultureInfo.InvariantCulture); break;
                case "--metar": o.Metar = Next(); break;
                case "--real-weather": o.RealWeather = true; break;
                case "--weather-snapshot":
                    o.WeatherSnapshot = Path.GetFullPath(Next());
                    if (!Directory.Exists(o.WeatherSnapshot))
                        throw new ArgumentException($"--weather-snapshot: no directory '{o.WeatherSnapshot}'.");
                    o.RealWeather = true;
                    break;
                case "--weather-field":
                    o.WeatherField = Next().ToLowerInvariant();
                    if (o.WeatherField is not ("gfs" or "ecmwf" or "off"))
                        throw new ArgumentException("--weather-field takes gfs, ecmwf or off.");
                    break;
                case "--upper-rh": o.UpperAirIceHumidity = double.Parse(Next(), CultureInfo.InvariantCulture); break;
                case "--weather-change": o.WeatherChange = Next(); break;
                case "--weather-change-at": o.WeatherChangeAt = double.Parse(Next(), CultureInfo.InvariantCulture); break;
                case "--weather-change-time": o.WeatherChangeDuration = double.Parse(Next(), CultureInfo.InvariantCulture); break;
                case "--no-hud": o.NoHud = true; break;
                case "--hidden-window": o._hiddenWindow = true; break;
                case "--show-window": o._hiddenWindow = false; break;
                case "--vsync":
                    string vsync = Next();
                    o.VSync = vsync.ToUpperInvariant() switch
                    {
                        "ON" or "1" or "TRUE" => true,
                        "OFF" or "0" or "FALSE" => false,
                        _ => throw new ArgumentException($"--vsync expects on|off, got '{vsync}'."),
                    };
                    break;
                case "--airport-lights":
                    o.AirportLighting = Next().ToLowerInvariant() switch
                    {
                        "on" => WingSim.World.Airports.AirportLightingMode.On,
                        "off" => WingSim.World.Airports.AirportLightingMode.Off,
                        _ => WingSim.World.Airports.AirportLightingMode.Automatic,
                    };
                    break;
                case "--runway": o.Runway = Next(); break;
                case "--ui-search": o.UiSearch = Next(); break;
                case "--gate": o.Gate = Next(); break;
                case "--view-airport": o.ViewAirport = true; break;
                case "--osm":
                    string osm = Next();
                    o.Osm = osm.ToUpperInvariant() switch
                    {
                        "ON" or "1" or "TRUE" => true,
                        "OFF" or "0" or "FALSE" => false,
                        _ => throw new ArgumentException($"--osm expects on|off, got '{osm}'."),
                    };
                    break;
                case "--runway-condition": o.RunwayCondition = ParseRunwayCondition(Next()); break;
                case "--lighting": o.Lighting = Next(); break;
                case "--model": o.ModelPath = Next(); break;
                case "--terrain":
                    string terrain = Next();
                    o.RealTerrain = terrain.ToUpperInvariant() switch
                    {
                        "REAL" => true,
                        "FLAT" => false,
                        _ => throw new ArgumentException($"--terrain expects real|flat, got '{terrain}'."),
                    };
                    break;
                case "--world-data": o.WorldData = Next(); break;
                case "--offline": o.Offline = true; break;
                case "--terrain-wait": o.TerrainWait = double.Parse(Next(), CultureInfo.InvariantCulture); break;
                case "--wind":
                {
                    var wind = Next().Split('/');
                    if (wind.Length != 2)
                        throw new ArgumentException("--wind expects DIR/KT, e.g. 120/15.");
                    o.SurfaceWind = (double.Parse(wind[0], CultureInfo.InvariantCulture), double.Parse(wind[1], CultureInfo.InvariantCulture));
                    break;
                }
                case "--layers": o.TerrainLayers = Next() != "off"; break;
                case "--city": o.City = ParseEnum<CityDetail>("--city", Next()); break;
                case "--position":
                {
                    var v = Next().Split(',').Select(s => double.Parse(s, CultureInfo.InvariantCulture)).ToArray();
                    if (v.Length < 2)
                        throw new ArgumentException("--position expects lat,lon[,altitudeFt[,headingDeg]].");
                    o.Position = (v[0], v[1], v.Length > 2 ? v[2] : 10_000, v.Length > 3 ? v[3] : 0);
                    break;
                }
                case "--aa": o.AntiAliasing = AntiAliasingModes.Parse(Next()); break;
                case "--upscaler": o.Upscaler = Upscalers.Parse(Next()); break;
                case "--render-scale":
                    float scale = float.Parse(Next(), CultureInfo.InvariantCulture);
                    if (!(scale >= PostSettings.MinRenderScale && scale <= PostSettings.MaxReferenceRenderScale))
                        throw new ArgumentException($"--render-scale must be within {PostSettings.MinRenderScale}–{PostSettings.MaxReferenceRenderScale}, got {scale}.");
                    o.RenderScale = scale;
                    break;
                case "--dump-frames": o.DumpFramesPath = Next(); break;
                case "--gpu-timing": o.GpuTiming = true; break;
                case "--pipeline-statistics": o.PipelineStatistics = true; break;
                case "--globe-all-markers": o.GlobeAllMarkers = true; break;
                case "--pavement-pixels": o.PavementPixels = true; o.GpuTiming = true; break;
                case "--quality": o.Quality = ParseEnum<QualityPreset>("--quality", Next()); break;
                case "--glare": o.Glare = ParseEnum<WingSim.Engine.Graphics.Lights.LightGlare>("--glare", Next()); break;
                case "--sharpen": o.Sharpen = Math.Clamp(float.Parse(Next(), CultureInfo.InvariantCulture), 0f, 1f); break;
                case "--scene":
                    o.Scene = Next().ToLowerInvariant();
                    if (o.Scene != "colorchecker")
                        throw new ArgumentException($"--scene: unknown scene '{o.Scene}' (expected colorchecker).");
                    o.Clouds = null; // clear sky
                    break;
                case "--tonemap": o.Tonemap = ParseEnum<Tonemapper>("--tonemap", Next()); break;
                case "--look": o.Look = ParseEnum<DisplayLook>("--look", Next()); break;
                case "--white-balance": o.WhiteBalance = ParseEnum<WhiteBalanceMode>("--white-balance", Next()); break;
                case "--exposure": o.FixedEv100 = float.Parse(Next(), CultureInfo.InvariantCulture); break;
                case "--visibility": o.VisibilityKm = double.Parse(Next(), CultureInfo.InvariantCulture); break;
                case "--check-haze": o.CheckHaze = true; break;
                case "--benchmark":
                    o.Benchmark = Next().ToLowerInvariant();
                    if (o.Benchmark is not ("clear" or "fog"))
                        throw new ArgumentException($"--benchmark: expected clear or fog, got '{o.Benchmark}'.");
                    break;
                case "--check-night-colour": o.CheckNightColour = double.Parse(Next(), CultureInfo.InvariantCulture); break;
                case "--check-ghosts": o.CheckGhosts = int.Parse(Next(), CultureInfo.InvariantCulture); break;
                case "--ghost-background": o.GhostBackground = float.Parse(Next(), CultureInfo.InvariantCulture); break;
                case "--check-flicker": o.CheckFlicker = double.Parse(Next(), CultureInfo.InvariantCulture); break;
                case "--check-lamps": o.CheckLamps = double.Parse(Next(), CultureInfo.InvariantCulture); break;
                case "--check-glitches": o.CheckGlitches = Math.Max(3, int.Parse(Next(), CultureInfo.InvariantCulture)); break;
                case "--glitch-dump": o.GlitchDumpPath = Next(); break;
                case "--check-compute": o.CheckCompute = true; o.Fly = true; o.GpuTiming = true; break;
                case "--glitch-as-user": o.GlitchAsUser = true; break;
                case "--glitch-zoom":
                    {
                        var zoom = Next().Split(',');
                        o.GlitchZoom = (float.Parse(zoom[0], CultureInfo.InvariantCulture), float.Parse(zoom[1], CultureInfo.InvariantCulture));
                        break;
                    }
                case "--glitch-wait": o.GlitchWait = double.Parse(Next(), CultureInfo.InvariantCulture); break;
                case "--check-exposure":
                    {
                        var r = Next().Split(':');
                        if (r.Length != 2)
                            throw new ArgumentException("--check-exposure expects min:max (EV100).");
                        o.CheckExposure = (float.Parse(r[0], CultureInfo.InvariantCulture), float.Parse(r[1], CultureInfo.InvariantCulture));
                        break;
                    }
                default:
                    throw new ArgumentException($"Unknown option '{args[i]}'.");
            }
        }
        if (o.Benchmark is { } benchmark)
        {
            bool fog = benchmark == "fog";
            if (!o.Given("--airport")) o.Airport = "SBGR";
            if (!o.Given("--runway")) o.Runway = "10L";
            if (!o.Given("--weather")) o.Weather = fog ? "fog" : "clear";
            if (!o.Given("--time")) o.TimeOfDay = fog ? 7.5 : 11.0;
            if (!o.Given("--date")) o.Date = new DateTime(2026, 10, 11, 0, 0, 0, DateTimeKind.Utc);
            if (!o.Given("--quality")) o.Quality = QualityPreset.High;
            if (!o.Given("--frames")) o.ScreenshotFrames = 240;
            if (!o.Given("--terrain-wait")) o.TerrainWait = 300;
            if (!o.Given("--size")) (o.Width, o.Height) = (1600, 900);
            o.GpuTiming = true;
            o.NoHud = true;
            o.ScreenshotPath ??= $"benchmark-{benchmark}.png";
        }
        if (o.CheckFlicker is not null && o.DumpFramesPath is null)
            throw new ArgumentException("--check-flicker needs --dump-frames.");
        if (o.CheckLamps is not null && o.DumpFramesPath is null)
            throw new ArgumentException("--check-lamps needs --dump-frames.");
        if (o.CheckGhosts is not null)
        {
            if (o.DumpFramesPath is null)
                throw new ArgumentException("--check-ghosts needs --dump-frames.");
            o.RenderScale = 1f; // colour and linear depth at the same size
        }
        if (o.CheckHaze)
        {
            // The aerial-perspective regression view: clear sky, every surface one grey (debug-haze), camera at
            // the aircraft's height so eye level cuts through it (unless --orbit says otherwise).
            o.ScreenshotPath ??= "haze-check.png";
            o.Lighting = o.Lighting.Length == 0 ? "debug-haze" : o.Lighting + ",debug-haze";
            o.Clouds = null;
            o.Orbit ??= (200f, 1f, 45f);
            o.RenderScale = 1f;
        }
        return o;
    }

    /// <summary>
    /// Runway condition from a contaminant name and an optional depth in mm (RWYCC per the ICAO RCAM: wet 5,
    /// water or slush deeper than 3 mm 2, ice 1).
    /// </summary>
    private static WingSim.World.Airports.AirportRunwayCondition ParseRunwayCondition(string spec)
    {
        var parts = spec.Split(':');
        double depth = parts.Length > 1 ? double.Parse(parts[1], CultureInfo.InvariantCulture) : 0;
        return parts[0].ToUpperInvariant() switch
        {
            "DRY" => WingSim.World.Airports.AirportRunwayCondition.Dry,
            "WET" => new(5, depth, 0.5),
            "WATER" => new(depth > 3 ? 2 : 5, Math.Max(depth, 3), 1.0),
            "SLUSH" => new(depth > 3 ? 2 : 5, Math.Max(depth, 3), 0.8),
            "ICE" => new(1, 0, 0.3),
            _ => throw new ArgumentException($"--runway-condition expects dry|wet|water|slush|ice[:mm], got '{spec}'."),
        };
    }
}
