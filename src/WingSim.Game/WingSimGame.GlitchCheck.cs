using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using WingSim.Engine.Graphics;

namespace WingSim.Game;

/// <summary>
/// <c>--check-glitches</c>: records presented frames through the MonoGame fork's asynchronous capture
/// (<see cref="Microsoft.Xna.Framework.Graphics.GraphicsDevice.BeginFrameCapture"/>) while the game runs as in normal play, then reports black frames and short excursions (<see cref="FrameGlitchCheck"/>). The capture runs
/// (<c>--screenshot</c>, <c>--dump-frames</c>, <c>--check-flicker</c>) read every frame back with <c>GetData</c>, which
/// submits and waits for the frame: the frames in flight never overlap there, so races between the CPU and the GPU
/// (resources rewritten while an earlier frame still reads them) cannot show in them. This check does not wait.
/// </summary>
public sealed partial class WingSimGame
{
    private FrameGlitchCheck? _glitchCheck;
    private readonly Stopwatch _glitchClock = new();
    private byte[] _glitchFrame = new byte[4];
    private int _glitchStage; // 0 waiting for the scene, 1 settling, 2 recording, 3 done
    private int _glitchUpdates; // frames rendered while recording
    private BlockingCollection<(string Path, byte[] Rgba, int Width, int Height)>? _glitchDumps;
    private Thread? _glitchWriter;

    /// <summary>
    /// During <c>--check-glitches</c> the game ignores the keyboard and the mouse: the window opens on the user's desktop,
    /// and a pointer passing over it (hover highlights, a wheel zoom) would change the frames being judged.
    /// </summary>
    private bool GlitchInputFrozen => _options.CheckGlitches > 0;

    /// <summary>Downscale of the recorded frames (the glitches looked for are regions, not pixels).</summary>
    private const int GlitchDownscale = 2;

    private void UpdateGlitchCheck()
    {
        int wanted = _options.CheckGlitches;
        if (wanted <= 0 || _glitchStage == 3)
            return;
        switch (_glitchStage)
        {
            case 0:
                if (_options.GlitchWait < 0)
                {
                    _glitchStage = 1; // record from the first frame (start-up, loading, the preview appearing)
                    return;
                }
                bool previewReady = _mode == Mode.Flying || (_mode == Mode.Setup && _aircraft is not null && _previewTask is null);
                bool worldReady = _gameWorld.Globe is not { } globe || (globe.IsSettled && (_gameWorld.City?.IsSettled ?? true));
                if (!previewReady || !worldReady)
                {
                    if (!_glitchClock.IsRunning)
                        _glitchClock.Start();
                    if (_glitchClock.Elapsed.TotalSeconds < 600)
                        return;
                    Console.WriteLine("Glitch check: the scene did not settle within 600 s; recording anyway.");
                }
                _glitchStage = 1;
                _glitchClock.Restart();
                return;
            case 1:
                if (_glitchClock.Elapsed.TotalSeconds < _options.GlitchWait)
                    return;
                if (!GraphicsDevice.BeginFrameCapture(GlitchDownscale, 64))
                {
                    Console.WriteLine("Glitch check FAILED: the presented frames cannot be captured (no swapchain, or its format cannot be blitted).");
                    System.Environment.ExitCode = 2;
                    _glitchStage = 3;
                    Exit();
                    return;
                }
                _glitchCheck = new FrameGlitchCheck();
                if (_options.GlitchDumpPath is { } dir)
                {
                    Directory.CreateDirectory(dir);
                    _glitchDumps = new BlockingCollection<(string, byte[], int, int)>(256);
                    _glitchWriter = new Thread(WriteGlitchDumps) { IsBackground = true, Name = "Glitch dumps" };
                    _glitchWriter.Start();
                }
                _glitchStage = 2;
                _glitchClock.Restart();
                return;
            case 2:
                var check = _glitchCheck!;
                if (_options.GlitchZoom is { } zoom && _mode == Mode.Setup)
                {
                    // In and out once over the run: distance geometric in the sweep fraction.
                    // Follows the frames rendered, not the frames read back (those arrive in bursts, a few frames late).
                    double f = Math.Min(1.0, _glitchUpdates++ / (double)wanted);
                    double s = f < 0.5 ? 2 * f : 2 * (1 - f);
                    _menuCamera.Orbit.Distance = (float)(zoom.Far * Math.Pow(zoom.Near / zoom.Far, s));
                }
                while (check.Frames < wanted && TryPopGlitchFrame(out var presented))
                {
                    int w = presented.Width, h = presented.Height;
                    check.Add(_glitchFrame.AsSpan(0, presented.ByteCount), w, h, presented.Number, presented.Drawn);
                    if (_glitchDumps is { } dumps)
                    {
                        var copy = _glitchFrame.AsSpan(0, presented.ByteCount).ToArray();
                        string path = Path.Combine(_options.GlitchDumpPath!, string.Create(CultureInfo.InvariantCulture, $"frame_{check.Frames - 1:0000}.ppm"));
                        dumps.Add((path, copy, w, h));
                    }
                }
                if (check.Frames >= wanted || _glitchClock.Elapsed.TotalSeconds > 60 + wanted / 10.0)
                    FinishGlitchCheck();
                return;
        }
    }

    /// <summary>The next captured frame into <see cref="_glitchFrame"/>, grown when a frame does not fit.</summary>
    private bool TryPopGlitchFrame(out Microsoft.Xna.Framework.Graphics.PresentedFrame frame)
    {
        if (GraphicsDevice.TryPopFrame(_glitchFrame, out frame))
            return true;
        if (frame.Width <= 0 || frame.ByteCount <= _glitchFrame.Length)
            return false;
        _glitchFrame = new byte[frame.ByteCount];
        return GraphicsDevice.TryPopFrame(_glitchFrame, out frame);
    }

    private void FinishGlitchCheck()
    {
        ulong dropped = GraphicsDevice.DroppedCapturedFrames;
        GraphicsDevice.EndFrameCapture();
        _glitchDumps?.CompleteAdding();
        _glitchWriter?.Join();
        var check = _glitchCheck!;
        Console.WriteLine(check.Report());
        if (dropped > 0)
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  {dropped} frames dropped by the capture queue (the reader fell behind)."));
        bool complete = check.Frames >= _options.CheckGlitches;
        if (!complete)
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  only {check.Frames} of {_options.CheckGlitches} frames recorded before the time limit."));
        System.Environment.ExitCode = check.Passed && complete ? 0 : 1;
        _glitchStage = 3;
        Exit();
    }

    /// <summary>Writes the recorded frames as binary PPM (RGB) on a background thread.</summary>
    private void WriteGlitchDumps()
    {
        foreach (var (path, rgba, width, height) in _glitchDumps!.GetConsumingEnumerable())
        {
            using var stream = File.Create(path);
            var header = System.Text.Encoding.ASCII.GetBytes(string.Create(CultureInfo.InvariantCulture, $"P6\n{width} {height}\n255\n"));
            stream.Write(header);
            var rgb = new byte[width * height * 3];
            for (int i = 0, j = 0; i < width * height; i++, j += 3)
            {
                rgb[j] = rgba[i * 4];
                rgb[j + 1] = rgba[i * 4 + 1];
                rgb[j + 2] = rgba[i * 4 + 2];
            }
            stream.Write(rgb);
        }
    }
}
