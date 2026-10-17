using System.Diagnostics;
using System.Globalization;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Graphics.PackedVector;
using WingSim.Core.Mathematics;
using WingSim.Engine.Graphics;
using WingSim.Engine.Graphics.Airport;
using WingSim.Engine.Graphics.Post;
using WingSim.Environment.Celestial;

namespace WingSim.Game;

/// <summary>
/// Scripted capture runs: the <see cref="CaptureController"/> (fixed step, terrain settle, frame statistics, read-back,
/// acceptance checks) and the ColorChecker measurement scene (colour science).
/// </summary>
public sealed partial class WingSimGame
{
    private ColorCheckerScene? _colorChecker;

    /// <summary>
    /// Scripted capture runs (<c>--screenshot</c>, <c>--dump-frames</c>, <c>--benchmark</c> and the <c>--check-*</c>
    /// acceptance checks): the fixed frame step, the terrain settle, the counted frames and their statistics, the
    /// output read-back and the reports. Kept out of the application class so the frame loop only asks it for the
    /// step and hands it each finished frame; a different render host replaces the read-back, not the bookkeeping.
    /// </summary>
    /// <summary>
    /// The light the scene is lit by this frame, as illuminance and CIE xy: the sun, the clear sky's diffuse light, the
    /// diffuse light at the camera (under the clouds, the column's) and the ground (a render-audit line of the captures:
    /// research 16, FECHA 4.12).
    /// </summary>
    private string LightReport()
    {
        // The environment that glossy and wet surfaces reflect, by elevation, against the mean sky radiance at the camera
        // (E/π): the reflections' audit (a wet runway mirrors the sky a few degrees above the horizon).
        ReadOnlySpan<float> elevations = [-10f, 0f, 3f, 10f, 30f, 89f];
        Span<double> environment = stackalloc double[elevations.Length];
        _frame.ReadEnvironmentProfile(elevations, environment);
        var text = new System.Text.StringBuilder();
        text.Append(CultureInfo.InvariantCulture,
            $"Light: sun {DescribeLight(_render.SunColor)}, clear sky {DescribeLight(_render.ClearSkyAmbient * MathF.PI)}, sky at the camera {DescribeLight(_render.SkyAmbient * MathF.PI)}, ground {DescribeLight(_render.GroundAmbient * MathF.PI)}");
        if (_clouds?.Column is { } column)
            text.Append(System.Environment.NewLine).Append("Column at the camera (top down): ").Append(column.DescribeCameraColumn());
        text.Append(System.Environment.NewLine).Append("Environment (cd/m² by elevation):");
        for (int k = 0; k < elevations.Length; k++)
            text.Append(CultureInfo.InvariantCulture, $" {elevations[k]:0}° {environment[k]:0.#}");
        // The same in the direction the camera looks (what the ground in view reflects).
        var forward = -new Vector3(_render.View.M13, _render.View.M23, _render.View.M33);
        _frame.ReadEnvironmentProfile(elevations, environment, forward);
        text.Append(", ahead ±15°:");
        for (int k = 0; k < elevations.Length; k++)
            text.Append(CultureInfo.InvariantCulture, $" {elevations[k]:0}° {environment[k]:0.#}");
        var sky = _render.SkyAmbient / MathF.Max(_render.PreExposure, 1e-30f);
        text.Append(CultureInfo.InvariantCulture, $"; sky at the camera E/π {0.2126f * sky.X + 0.7152f * sky.Y + 0.0722f * sky.Z:0.#}");
        return text.ToString();
    }

    // A pre-exposed linear-sRGB illuminance as "N lux, xy (x, y)".
    private string DescribeLight(Vector3 rgb)
    {
        var c = rgb / MathF.Max(_render.PreExposure, 1e-30f);
        double X = 0.4124 * c.X + 0.3576 * c.Y + 0.1805 * c.Z;
        double Y = 0.2126 * c.X + 0.7152 * c.Y + 0.0722 * c.Z;
        double Z = 0.0193 * c.X + 0.1192 * c.Y + 0.9505 * c.Z;
        double s = Math.Max(X + Y + Z, 1e-30);
        return string.Create(CultureInfo.InvariantCulture, $"{Y:0} lux, xy ({X / s:0.000}, {Y / s:0.000})");
    }

    private sealed class CaptureController(WingSimGame game)
    {
        private readonly Stopwatch _terrainWait = new();
        private readonly Stopwatch _benchTimer = new();
        private double[,]? _frameStats; // per-frame interval, terrain CPU time, upload bytes, terrain allocations
        private TemporalStability? _stability; // --dump-frames: frame-to-frame change of the output
        private GhostTrailCheck? _ghosts;      // --check-ghosts: TAA trails over the sky
        private LampStabilityCheck? _lamps;    // --check-lamps: each lamp's energy, frame to frame
        private HalfVector4[] _hdr = [], _hdrBefore = [];
        private float[] _hdrLuminance = [];
        private int _benchFrames;
        private int _gpuWarmup; // held frames rendered after the terrain settled, with --gpu-timing

        /// <summary>
        /// With <c>--gpu-timing</c>, frames held after the terrain has settled before any frame counts. The GTX 1050 Ti
        /// idles at 139–949 MHz while the terrain streams in and needed ≈ 1.5 s of full load to reach its 1.75 GHz
        /// boost: an 8-frame capture timed its few frames during the climb, so the same scene measured 14.3–15.7 ms from
        /// run to run (night-colour). Held frames render the full scene but do not count (the first counted frame
        /// restarts every temporal sequence). They also give the content that keeps arriving after the terrain meshes
        /// settle time to arrive, so the exposure snap of the first counted frame meters the complete scene: every
        /// other scene of the regression set keeps its EV, but night-colour (5 km over São Paulo) now snaps to EV100 0.2,
        /// the value it converges to after 400 adapting frames (0.25–0.33), where the 8-frame capture without the hold
        /// caught the transient −6.3 of a snap on an incomplete scene.
        /// </summary>
        private const int GpuWarmupFrames = 150;
        private double _benchUpdateMs, _benchDrawMs; // CPU time of Update and of the frame render over the timed half

        /// <summary>Frames counted so far (the terrain settle does not count).</summary>
        public int Frames { get; private set; }

        /// <summary>The simulation is held until the terrain has streamed in.</summary>
        public bool Settling { get; set; }

        /// <summary>
        /// Time step of this frame. Capture runs (<c>--screenshot</c>, <c>--dump-frames</c>) advance a fixed 1/60 s per
        /// frame, and nothing at all while the terrain is still streaming in: the time of day, the cloud field, the
        /// weather and the exposure adaptation must not depend on how long the settle took (a 388 s settle on a loaded
        /// machine drifted the clouds and left the exposure adapted to the half-loaded view, washing the shot out).
        /// </summary>
        public double FrameStep(GameTime gameTime)
        {
            // A recorded setup preview (--ui-screenshot with --dump-frames) steps 1/60 s per frame too: in real time each
            // recorded frame took the 0.27–0.29 s of its read-back and PNG write, so the rain and the wet runway moved by
            // that much between two frames and the flicker metric followed the disk and the machine's load
            // (core-p-realwx-sbrj 7 677 ppm at 268 ms a frame, 8 912 at 293 ms, same build).
            if (game._options.UiScreenshot is not null && game._options.DumpFramesPath is not null)
                return CaptureStep;
            if (!game._options.Capture)
                return gameTime.ElapsedGameTime.TotalSeconds;
            return TerrainSettling() ? 0 : CaptureStep;
        }

        /// <summary>Capture runs: wait (up to <c>--terrain-wait</c> s) until the terrain has finished streaming in.</summary>
        public bool TerrainSettling()
        {
            if (!game._options.Capture || game._gameWorld.Globe is not { } globe)
                return false;
            if (!_terrainWait.IsRunning)
                _terrainWait.Start();
            bool streaming = !(globe.IsSettled && (game._gameWorld.City?.IsSettled ?? true)) && _terrainWait.Elapsed.TotalSeconds < game._options.TerrainWait;
            return streaming || (Frames == 0 && game._frame.Profiler is not null && _gpuWarmup < GpuWarmupFrames);
        }

        /// <summary>Screenshot runs (vsync off) report the mean frame time of their second half (GPU bound).</summary>
        public void Update()
        {
            if (!game._options.Capture)
                return;
            Settling = TerrainSettling();
            if (Settling)
            {
                if (game._gameWorld.Globe is { IsSettled: true } && game._frame.Profiler is not null)
                    _gpuWarmup++; // the GPU reaches its boost clock under the full scene before the timed frames
                return; // the frame does not count until the terrain has streamed in (and the GPU warmed up)
            }
            if (game._gameWorld.Globe is { } globe)
            {
                if (Frames == 0)
                {
                    // (The held frames metered a half-loaded scene: Draw restarted the exposure, the TAA history and the
                    // jitter sequences before this first counted frame.)
                    Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                        $"Terrain settled after {_terrainWait.Elapsed.TotalSeconds:0.0} s: {globe.Meshes.ResidentCount} meshes, finest level {globe.FinestLevelDrawn}"));
                    _frameStats = new double[game._options.ScreenshotFrames, 4];
                }
                // Hitch measurement (W1): wall-clock frame interval, terrain main-thread time, uploaded bytes.
                _frameStats![Frames, 0] = game.TargetElapsedTime.TotalMilliseconds;
                _frameStats[Frames, 1] = globe.CpuMilliseconds;
                _frameStats[Frames, 2] = globe.Meshes.LastUploadBytes;
                _frameStats[Frames, 3] = globe.AllocatedBytes;
            }
            if (Frames == game._options.ScreenshotFrames / 2)
            {
                _benchTimer.Restart();
                game._frame.Profiler?.ResetAverages();
                game._modelRenderer.ResetDrawCalls();
            }
            else if (Frames > game._options.ScreenshotFrames / 2)
            {
                _benchFrames++;
                _benchUpdateMs += game._updateMs;
                _benchDrawMs += game._frameMs;
            }

            if (++Frames >= game._options.ScreenshotFrames)
            {
                if (_benchFrames > 0)
                    Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                        $"Average frame time over {_benchFrames} frames: {_benchTimer.Elapsed.TotalMilliseconds / _benchFrames:0.00} ms (CPU: update {_benchUpdateMs / _benchFrames:0.00} ms, scene render {_benchDrawMs / _benchFrames:0.00} ms)"));
                if (_benchFrames > 0)
                {
                    // Draw-call budgets of the aircraft (research 14 E1): model-instance draws per frame, by pass.
                    var r = game._modelRenderer;
                    double n = _benchFrames;
                    int total = 0;
                    foreach (var kind in Enum.GetValues<ModelDrawKind>())
                        total += r.DrawCalls(kind);
                    Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                        $"Model draw calls per frame: {total / n:0.0} (opaque {r.DrawCalls(ModelDrawKind.Opaque) / n:0.0}, prepass {r.DrawCalls(ModelDrawKind.Prepass) / n:0.0}, glass {r.DrawCalls(ModelDrawKind.Transparent) / n:0.0}, shadow {r.DrawCalls(ModelDrawKind.Shadow) / n:0.0}, motion {r.DrawCalls(ModelDrawKind.Motion) / n:0.0})"));
                }
                var meter = game._frame.ReadMeter();
                Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                    $"Exposure: metered EV100 {meter.X:0.00} (reflected {meter.Y:0.00}, incident {meter.Z:0.00}), sky estimate {game._render.EstimatedEv100:0.00}, lamps lit {game._exteriorLights?.LitCount ?? 0}"));
                Console.WriteLine(game.LightReport());
                if (game._scenery is not null && game._scene.GetLightingFocus(game._render) is { } focus)
                {
                    // Night-lighting acceptance: what the airport's lights deliver at the aircraft (the IBL layer's input).
                    var e = game._scenery.AeronauticalIlluminance(game._render, focus.Center);
                    var far = game._scenery.AeronauticalIlluminance(game._render, focus.Center, AirportScenery.NearLightRadius);
                    Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                        $"Airport lights at the aircraft: {0.2126f * e.X + 0.7152f * e.Y + 0.0722f * e.Z:0.000} lux (linear RGB {e.X:0.000}, {e.Y:0.000}, {e.Z:0.000}), of which beyond {AirportScenery.NearLightRadius:0} m (IBL layer) {0.2126f * far.X + 0.7152f * far.Y + 0.0722f * far.Z:0.000} lux; near local lights deliver {game._scenery.NearIlluminance:0.000} lux; brightness step {game._scenery.LightBrightness:0.00}"));
                }
                if (game._options.CheckExposure is { } range)
                {
                    bool passed = meter.X >= range.Min && meter.X <= range.Max;
                    Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                        $"Exposure check {(passed ? "PASSED" : "FAILED")}: EV100 {meter.X:0.00}, expected {range.Min:0.0} to {range.Max:0.0}"));
                    if (!passed)
                        System.Environment.ExitCode = 4;
                }
                Console.WriteLine(game._frame.LocalLightGrid.Report());
                if (game._frame.Profiler is { } gpu)
                {
                    Console.WriteLine(gpu.Report());
                    if (game._pavement is { } pavement) // W3: pavement budget, and its shading work with --pavement-pixels
                    {
                        double ms = gpu.Mean(GpuSection.Pavement);
                        static (double Surfaces, double Skirts) Sum(PavementRenderer.PixelCounter c)
                        {
                            double surfaces = 0;
                            for (int k = 0; k < 4; k++)
                                surfaces += c.PerFrame((PavementMesh.Variant)k);
                            return (surfaces, c.PerFrame(PavementMesh.Variant.SkirtAsphalt) + c.PerFrame(PavementMesh.Variant.SkirtConcrete));
                        }
                        var (visible, visibleSkirts) = Sum(pavement.Visible);
                        var (raster, rasterSkirts) = Sum(pavement.Rasterized);
                        string pixels = pavement.CountPixels
                            ? string.Create(CultureInfo.InvariantCulture, $"; pixels per frame, visible / rasterized (all shaded): surfaces {visible / 1000:0.0} / {raster / 1000:0.0} k, skirts {visibleSkirts / 1000:0.0} / {rasterSkirts / 1000:0.0} k")
                            : "";
                        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                            $"Pavement: {ms:0.000} ms, budget {PavementRenderer.BudgetMs:0.00} ms (GTX 1050 Ti, High, 1600x900 runway view): {(ms <= PavementRenderer.BudgetMs ? "within" : "OVER")}{pixels}"));
                    }
                }
                ReportStability();
                if (_lamps is { } lamps && game._options.CheckLamps is { } lampLimit)
                {
                    bool passed = lamps.Frames >= 2 && lamps.CountAbove(lampLimit / 100) == 0;
                    Console.WriteLine($"{lamps.Report(lampLimit / 100)} -> {(passed ? "PASSED" : "FAILED")}");
                    Console.Write(lamps.Details(passed ? 3 : 12));
                    if (!passed)
                        System.Environment.ExitCode = 8;
                }
                if (_ghosts is { } ghosts && game._options.CheckGhosts is { } ghostLimit)
                {
                    bool passed = ghosts.Max <= ghostLimit;
                    Console.WriteLine($"{ghosts} -> {(passed ? "PASSED" : "FAILED")} (limit {ghostLimit})");
                    if (!passed)
                        System.Environment.ExitCode = 5;
                }
                Console.WriteLine(game.WeatherReport());
                if (game._gameWorld.Globe is { } terrainStats) // W1
                    Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                        $"Terrain: {terrainStats.DrawnTiles} tiles, {terrainStats.DrawCalls} draws, {terrainStats.Triangles / 1000} k triangles, finest L{terrainStats.FinestLevelDrawn}, CPU {terrainStats.CpuMilliseconds:0.00} ms, {terrainStats.AllocatedBytes} B allocated"));
                if (_frameStats is { } stats)
                    Console.WriteLine(FrameStatistics(stats));
                if (game._gameWorld.Globe is { } layeredStats && game._gameWorld.Layers is { } layerStats) // W2
                    Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                        $"Layers: {layeredStats.LayeredTiles} tiles layered, {layerStats.ImageryCount} imagery + {layerStats.SurfaceCount} surface textures ({layerStats.GpuBytes >> 20} MB, {(layerStats.CompressedImagery ? "BC1" : "RGBA8")}), imagery {layerStats.ResidentLevels()}"));
                if (game._gameWorld.City is { } cityStats) // CITY
                    Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                        $"City: {cityStats.Detail}, {cityStats.TilesSelected} tiles selected, {cityStats.DrawCalls} draws, {cityStats.Triangles / 1000} k triangles (near/mid/blocks/skyline {cityStats.LevelTriangles[0] / 1000}/{cityStats.LevelTriangles[1] / 1000}/{cityStats.LevelTriangles[2] / 1000}/{cityStats.LevelTriangles[3] / 1000} k, range factor {cityStats.RangeFactor:0.00}, view cascades {(cityStats.CastsShadows ? "on" : "off")}, {cityStats.NearCasterTriangles / 1000} k near triangles within the gate), {cityStats.ResidentMeshes} meshes ({cityStats.GpuBytes >> 20} MB: near {cityStats.LevelBytes(0).Bytes >> 20} MB/{cityStats.LevelBytes(0).Tiles}, mid {cityStats.LevelBytes(1).Bytes >> 20} MB/{cityStats.LevelBytes(1).Tiles}, far {(cityStats.LevelBytes(2).Bytes + cityStats.LevelBytes(3).Bytes) >> 20} MB/{cityStats.LevelBytes(2).Tiles}), {cityStats.AllocatedBytes} B allocated"));
                if (game._gameWorld.NightLights is { } night) // W2: skyglow sources
                    Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                        $"Night lights: L{night.Level} field v{night.Version}, {night.ValidCells} cells with data, mean {night.MeanWithin(4_000):0.000} cd/m² within 4 km, {night.MeanWithin(30_000):0.000} within 30 km (lights on)"));
                if (game._options.ScreenshotPath is { } path)
                {
                    SaveScreenshot(path);
                    if (game._colorChecker is not null)
                        ColorCheckerAnalysis(path, (float)CaptureStep);
                    if (game._options.CheckHaze)
                        CheckHazeVeil();
                    if (game._options.CheckNightColour is { } maxKelvin)
                        CheckNightColour(maxKelvin);
                }
                game.Exit();
            }
        }

        /// <summary>The <c>--dump-frames</c> frame-to-frame statistics and the <c>--check-flicker</c> verdict (exit code 7).</summary>
        public void ReportStability()
        {
            if (_stability is not { } stability)
                return;
            Console.WriteLine(stability.ToString());
            if (game._options.CheckFlicker is { } flickerLimit)
            {
                double ppm = stability.FractionAbove(8) * 1e6;
                bool passed = ppm <= flickerLimit;
                Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                    $"Flicker check {(passed ? "PASSED" : "FAILED")}: {ppm:0} ppm of pixel-frames change by > 8 levels (limit {flickerLimit:0})"));
                if (!passed)
                    System.Environment.ExitCode = 7;
            }
        }

        /// <summary>
        /// <c>--ui-screenshot</c> with <c>--dump-frames</c>: one frame of a menu screen as the user sees it (the setup
        /// preview runs in real time, not on the capture's fixed step), saved as <paramref name="path"/> and fed to the
        /// flicker metric. The caller decides when the preview has settled.
        /// </summary>
        public void RecordMenuFrame(string path)
        {
            int w = game.OutputWidth, h = game.OutputHeight;
            var pixels = ReadOutput(w, h);
            for (int i = 0; i < pixels.Length; i++)
                pixels[i].A = 255;
            (_stability ??= new TemporalStability()).Add(pixels);
            using var texture = new Texture2D(game.GraphicsDevice, w, h);
            texture.SetData(pixels);
            var full = Path.GetFullPath(path);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            using var stream = File.Create(full);
            texture.SaveAsPng(stream, w, h);
        }

        /// <summary>
        /// The finished output image (the off-screen target, else the back buffer), read back to the CPU. The one
        /// place that touches the presented image: every check and screenshot goes through it.
        /// </summary>
        private Color[] ReadOutput(int w, int h)
        {
            var pixels = new Color[w * h];
            if (game._offscreen is { } target)
                target.GetData(pixels);
            else
                game.GraphicsDevice.GetBackBufferData(pixels);
            return pixels;
        }

        /// <summary>Saves the output image (opaque) and feeds the <c>--dump-frames</c> flicker and ghost metrics.</summary>
        public void SaveScreenshot(string path)
        {
            int w = game.OutputWidth, h = game.OutputHeight;
            var pixels = ReadOutput(w, h);
            // The back buffer's alpha carries post-processing data (anti-aliasing luma), not coverage: save opaque.
            for (int i = 0; i < pixels.Length; i++)
                pixels[i].A = 255;
            // --dump-frames: flicker metric over the last two thirds of the run (TAA has converged by then).
            if (game._options.DumpFramesPath is not null && Frames >= game._options.ScreenshotFrames / 3)
            {
                (_stability ??= new TemporalStability()).Add(pixels);
                if (game._options.CheckGhosts is not null)
                    CountGhosts(pixels, w, h);
                if (game._options.CheckLamps is not null)
                    MeasureLamps();
            }
            using var texture = new Texture2D(game.GraphicsDevice, w, h);
            texture.SetData(pixels);
            var full = Path.GetFullPath(path);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            using var stream = File.Create(full);
            texture.SaveAsPng(stream, w, h);
            Console.WriteLine($"Screenshot saved: {full}");
            // The discs' exact transmittance through the clouds (N1 decision 11; FECHA 4.12: the sun through a storm).
            if (game._clouds?.BodyOpticalDepth is RenderTarget2D bodies)
            {
                var slices = new float[bodies.Width * bodies.Height];
                bodies.GetData(slices);
                double sun = 0, moon = 0;
                for (int i = 0; i < bodies.Width; i++)
                {
                    sun += slices[i];
                    moon += slices[bodies.Width + i];
                }
                Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                    $"Clouds: transmittance towards the sun's disc {Math.Exp(-sun):0.###E+0} (sun {game._skyLighting.SunElevation * MathUtil.RadToDeg:0.0}° up), the Moon's {Math.Exp(-moon):0.###E+0}"));
            }
        }

        /// <summary><c>--check-night-colour</c>: colour temperature of the lit ground (see <see cref="NightColourCheck"/>).</summary>
        private void CheckNightColour(double maxKelvin)
        {
            int w = game.OutputWidth, h = game.OutputHeight;
            var pixels = ReadOutput(w, h);
            float horizon = HazeVeilCheck.HorizonRow(game._render, h);
            int first = float.IsFinite(horizon) ? Math.Clamp((int)horizon + h / 50, 0, h) : h / 2;
            var r = NightColourCheck.Analyze(pixels, w, first, h);
            bool passed = r.LitPixels > 0 && r.Cct <= maxKelvin;
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"Night colour check {(passed ? "PASSED" : "FAILED")}: lit ground {r.LitPixels} px at {r.Cct:0} K (xy {r.X:0.000}, {r.Y:0.000}), median code {r.MedianCode:0}, limit {maxKelvin:0} K"));
            if (!passed)
                System.Environment.ExitCode = 6;
        }

        /// <summary><c>--check-ghosts</c>: ghost pixels over the sky in this frame (see <see cref="GhostTrailCheck"/>).</summary>
        private void CountGhosts(Color[] pixels, int w, int h)
        {
            var depthTarget = game._frame.Targets.LinearDepth;
            if (depthTarget.Width != w || depthTarget.Height != h)
                throw new InvalidOperationException("--check-ghosts needs render scale 1.");
            var depth = new float[w * h];
            depthTarget.GetData(depth);
            (_ghosts ??= new GhostTrailCheck(game._options.GhostBackground ?? GhostTrailCheck.SkyDepth)).Add(pixels, depth, w, h);
        }

        /// <summary>
        /// <c>--check-lamps</c>: the luminance the light sources added to this frame's HDR image (its copies after and
        /// before them, <see cref="FrameRenderer.CaptureLampLayer"/>), so the scene's own changes do not count (see
        /// <see cref="LampStabilityCheck"/>).
        /// </summary>
        private void MeasureLamps()
        {
            if (game._frame.LampLayer is not ({ } before, { } image))
                return;
            int n = image.Width * image.Height;
            if (_hdr.Length != n)
            {
                _hdr = new HalfVector4[n];
                _hdrBefore = new HalfVector4[n];
                _hdrLuminance = new float[n];
            }
            image.GetData(_hdr);
            before.GetData(_hdrBefore);
            for (int i = 0; i < n; i++)
            {
                var c = _hdr[i].ToVector4() - _hdrBefore[i].ToVector4();
                _hdrLuminance[i] = MathF.Max(0.2126f * c.X + 0.7152f * c.Y + 0.0722f * c.Z, 0f);
            }
            (_lamps ??= new LampStabilityCheck()).Add(_hdrLuminance, image.Width, image.Height);
        }

        /// <summary><c>--check-haze</c>: compares the near surfaces above and below eye level (see <see cref="HazeVeilCheck"/>).</summary>
        private void CheckHazeVeil()
        {
            int w = game.OutputWidth, h = game.OutputHeight;
            var depthTarget = game._frame.Targets.LinearDepth;
            if (depthTarget.Width != w || depthTarget.Height != h)
                throw new InvalidOperationException("--check-haze needs render scale 1.");
            var pixels = ReadOutput(w, h);
            var depth = new float[w * h];
            depthTarget.GetData(depth);
            var result = HazeVeilCheck.Analyze(pixels, depth, w, h, HazeVeilCheck.HorizonRow(game._render, h));
            Console.WriteLine($"Haze check {(result.Passed ? "PASSED" : "FAILED")}: {result.Message}");
            if (!result.Passed)
                System.Environment.ExitCode = 3;
        }

        /// <summary>Frame interval and terrain main-thread time of a capture run: mean, 99th percentile, worst (skipping the first 10 frames).</summary>
        private static string FrameStatistics(double[,] stats)
        {
            int n = stats.GetLength(0) - 10;
            if (n <= 0)
                return "";
            var frame = new double[n];
            var cpu = new double[n];
            double uploaded = 0, allocatedMax = 0;
            int allocating = 0;
            for (int i = 0; i < n; i++)
            {
                frame[i] = stats[i + 10, 0];
                cpu[i] = stats[i + 10, 1];
                uploaded += stats[i + 10, 2];
                allocatedMax = Math.Max(allocatedMax, stats[i + 10, 3]);
                allocating += stats[i + 10, 3] > 0 ? 1 : 0;
            }
            string Line(double[] v)
            {
                Array.Sort(v);
                return string.Create(CultureInfo.InvariantCulture, $"mean {v.Average():0.00} p99 {v[(int)(0.99 * (v.Length - 1))]:0.00} max {v[^1]:0.00} ms");
            }
            return string.Create(CultureInfo.InvariantCulture,
                $"Frames ({n}): interval {Line(frame)}; terrain CPU {Line(cpu)}; {uploaded / 1048576:0.0} MB of meshes uploaded; terrain allocations in {allocating} frames (max {allocatedMax:0} B)");
        }

        /// <summary>
        /// <c>--scene colorchecker</c> capture: renders the frame once per display transform into an off-screen
        /// target and writes the measurements (<c>path</c> with the extension .md) and the measurement / before
        /// images next to the screenshot. The measurement view (linear, white-balanced to the illuminant) gives
        /// each patch's scene value, from which the CPU reference predicts every other transform.
        /// </summary>
        private void ColorCheckerAnalysis(string path, float dt)
        {
            var scene = game._colorChecker!;
            var settings = game._frame.Settings;
            var saved = (settings.Tonemapper, settings.Look, settings.WhiteBalance, settings.ExposureBias);
            int w = game.GraphicsDevice.PresentationParameters.BackBufferWidth, h = game.GraphicsDevice.PresentationParameters.BackBufferHeight;
            using var target = new RenderTarget2D(game.GraphicsDevice, w, h, false, SurfaceFormat.Color, DepthFormat.None);
            var pixels = new Color[w * h];
            string stem = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, Path.GetFileNameWithoutExtension(path));

            (Rgb[] Patches, Rgb[] Panels) Capture(Tonemapper tonemapper, DisplayLook look, WhiteBalanceMode wb, float bias, string? image)
            {
                settings.Tonemapper = tonemapper;
                settings.Look = look;
                settings.WhiteBalance = wb;
                settings.ExposureBias = bias;
                // A few frames per variant so TAA converges on the new image.
                for (int i = 0; i < 8; i++)
                    game._frame.Render(game._render, game._scene, dt, target);
                target.GetData(pixels);
                if (image is not null)
                {
                    using var stream = File.Create(image);
                    target.SaveAsPng(stream, w, h);
                }
                return scene.Measure(pixels, w, h);
            }

            var text = new System.Text.StringBuilder();
            var inv = CultureInfo.InvariantCulture;
            text.Append(inv, $"# ColorChecker capture\n\nSun elevation {game._skyLighting.SunElevation * MathUtil.RadToDeg:0.0}°, visibility {game._skyLighting.VisibilityM / 1000:0} km, ");
            text.Append(inv, $"illuminance on the chart {game._render.DirectHorizontalIlluminance:0} lux direct + {game._render.DiffuseHorizontalIlluminance:0} lux sky, ");
            text.Append(inv, $"fixed exposure EV100 {settings.FixedEv100:0.00} (incident meter, C = 250). Illuminant xy ({game._render.SceneIlluminant.X:0.0000}, {game._render.SceneIlluminant.Y:0.0000}), daylight white xy ({game._render.DaylightIlluminant.X:0.0000}, {game._render.DaylightIlluminant.Y:0.0000}).\n");

            var measurement = Capture(Tonemapper.Measurement, DisplayLook.Natural, WhiteBalanceMode.Illuminant, 0, stem + "-measurement.png");
            ColorCheckerScene.Report(text, "Measurement view (linear, white balance on the illuminant)", measurement.Patches, null);
            ColorCheckerScene.ReportPanels(text, measurement.Panels);

            // Scene values under the illuminant balance → the daylight balance, for the CPU predictions.
            var x = ColorCheckerScene.SceneValues(measurement.Patches);
            var toDaylight = Colorimetry.WhiteBalance(game._render.DaylightIlluminant, 1) * Colorimetry.WhiteBalance(game._render.SceneIlluminant, 1).Inverted();
            Rgb[] Predict(Tonemapper tonemapper, PhotographicLook look, double bias) => x.Select(c =>
            {
                var v = toDaylight * new Vec3d(c.R, c.G, c.B) * Math.Pow(2, bias);
                return DisplayTransform.Apply(new Rgb(v.X, v.Y, v.Z), tonemapper, look);
            }).ToArray();

            var natural = Capture(Tonemapper.Photographic, DisplayLook.Natural, WhiteBalanceMode.Daylight, 0, stem + "-after.png");
            ColorCheckerScene.Report(text, "Default: photographic, natural look, daylight balance", natural.Patches, Predict(Tonemapper.Photographic, PhotographicLook.Natural, 0));
            var filmic = Capture(Tonemapper.Photographic, DisplayLook.Filmic, WhiteBalanceMode.Daylight, 0, null);
            ColorCheckerScene.Report(text, "Photographic, filmic look, daylight balance", filmic.Patches, Predict(Tonemapper.Photographic, PhotographicLook.Filmic, 0));
            var pbr = Capture(Tonemapper.PbrNeutral, DisplayLook.Natural, WhiteBalanceMode.Daylight, 0, null);
            ColorCheckerScene.Report(text, "Khronos PBR Neutral, daylight balance", pbr.Patches, Predict(Tonemapper.PbrNeutral, PhotographicLook.Natural, 0));
            var agx = Capture(Tonemapper.AgX, DisplayLook.Natural, WhiteBalanceMode.Daylight, 0, null);
            ColorCheckerScene.Report(text, "AgX base, daylight balance", agx.Patches, Predict(Tonemapper.AgX, PhotographicLook.Natural, 0));
            // The previous pipeline: AgX base, partial (eye) adaptation, exposure normalised to sensor saturation
            // (1 / (1.2·2^EV) instead of π·100 / (C·2^EV): −0.59 EV at the same EV100).
            float before = (float)Math.Log2(1 / 1.2 / Photometry.DisplayKey);
            var old = Capture(Tonemapper.AgX, DisplayLook.Natural, WhiteBalanceMode.Adaptive, before, stem + "-before.png");
            ColorCheckerScene.Report(text, "Before: AgX base, adaptive balance, saturation-normalised exposure", old.Patches, null);

            (settings.Tonemapper, settings.Look, settings.WhiteBalance, settings.ExposureBias) = saved;
            game.GraphicsDevice.SetRenderTarget(null);
            File.WriteAllText(stem + ".md", text.ToString());
            Console.WriteLine(text.ToString());
        }
    }
}
