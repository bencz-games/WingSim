using System.Diagnostics;
using System.Globalization;
using Microsoft.Xna.Framework.Graphics;
using WingSim.Engine.Graphics;
using WingSim.Engine.Graphics.Compute;

namespace WingSim.Game;

/// <summary>
/// <c>--check-compute</c>: the acceptance of phase R2.0 (research 14 R2 §5) in the running game, in normal play (vsync and
/// frames in flight as configured; no capture step). Once the scene has settled, <see cref="ComputeProbe"/> joins the
/// frame and:
/// <list type="number">
/// <item>a compute shader writes an image the frame samples, checked bit for bit (<see cref="ComputeProbe.Verify"/>);</item>
/// <item>a 64 MB structured buffer is uploaded from a worker thread while the frames go on (16 times in a row), and the frame intervals, the
/// CPU time of the frames and their GPU time are compared with the frames before and after (a stall is an interval
/// beyond both twice the median before and the longest before);</item>
/// <item>the frames then read the new buffer, checked again, and the whole buffer is read back and compared;</item>
/// <item>for comparison, the same 64 MB uploaded on the render thread, between two frames (the hitch the worker avoids),
/// and checked the same way.</item>
/// </list>
/// Exit code 0 when everything matched and no frame stalled, 9 otherwise.
/// </summary>
public sealed partial class WingSimGame
{
    private enum ComputeCheckStage { WaitScene, Correctness, Baseline, Upload, Switched, After, RenderThreadUpload, RenderThreadVerify, Done }

    private const int ComputeCheckTimedFrames = 240;   // frames timed before and after the upload
    private const int ComputeCheckSettleFrames = 3;    // frames the probe runs before a verification
    private const int ComputeCheckUploads = 16;        // worker uploads in a row (one takes about two frames)

    private ComputeCheckStage _computeStage;
    private ComputeProbe? _computeProbe;
    private StructuredBuffer? _patternA;
    private StructuredBuffer? _patternB;
    private uint[]? _patternData;
    private Task<double[]>? _patternUpload;
    private readonly Stopwatch _computeClock = new();
    private long _computeLastStamp;
    private int _computeFrames;
    private bool _computeFailed;
    private double _renderThreadUploadMs;
    private readonly List<ComputeFrameSample> _computeBefore = [];
    private readonly List<ComputeFrameSample> _computeDuring = [];
    private readonly List<ComputeFrameSample> _computeAfter = [];
    private readonly List<ComputeFrameSample> _computeRenderThread = [];

    // The interval between two presented frames, the CPU time of the frame's draw calls, of its Update and of its
    // presentation, and the GPU time of a frame (the profiler's, a few frames late).
    private readonly record struct ComputeFrameSample(double IntervalMs, double CpuMs, double UpdateMs, double PresentMs, double GpuMs);

    /// <summary>The value of element <paramref name="index"/> of the pattern uploaded with <paramref name="seed"/>.</summary>
    private static uint PatternValue(uint index, uint seed) => ComputeProbe.ProbeHash(index, seed, 0x51ED27u);

    private static uint[] FillPattern(uint[] data, uint seed)
    {
        for (uint i = 0; i < data.Length; i++)
            data[i] = PatternValue(i, seed);
        return data;
    }

    /// <summary>After each presented frame while <c>--check-compute</c> runs.</summary>
    private void UpdateComputeCheck()
    {
        if (!_options.CheckCompute || _computeStage == ComputeCheckStage.Done)
            return;
        long now = Stopwatch.GetTimestamp();
        var sample = new ComputeFrameSample(
            _computeLastStamp == 0 ? 0 : Stopwatch.GetElapsedTime(_computeLastStamp, now).TotalMilliseconds,
            _frameMs,
            _updateMs,
            _presentMs,
            _frame.Profiler?.Last(GpuSection.Frame) ?? 0);
        _computeLastStamp = now;
        _computeFrames++;

        switch (_computeStage)
        {
            case ComputeCheckStage.WaitScene:
                bool worldReady = _gameWorld.Globe is not { } globe || (globe.IsSettled && (_gameWorld.City?.IsSettled ?? true));
                if (!_computeClock.IsRunning)
                    _computeClock.Start();
                if (_mode != Mode.Flying || (!worldReady && _computeClock.Elapsed.TotalSeconds < 600))
                    return;
                if (!worldReady)
                    Console.WriteLine("Compute check: the scene did not settle within 600 s; checking anyway.");
                StartComputeProbe();
                Enter(ComputeCheckStage.Correctness);
                return;

            case ComputeCheckStage.Correctness:
                if (_computeFrames < ComputeCheckSettleFrames)
                    return;
                VerifyCompute("pattern A, uploaded from the render thread before the first frame", 1, _patternA!);
                // Pattern B's data is made now, outside the timed frames.
                FillPattern(_patternData!, 2);
                Enter(ComputeCheckStage.Baseline);
                return;

            case ComputeCheckStage.Baseline:
                if (_computeFrames > 1) // the first interval includes the verification's read-backs
                    _computeBefore.Add(sample);
                if (_computeBefore.Count < ComputeCheckTimedFrames)
                    return;
                var buffer = _patternB!;
                var data = _patternData!;
                _patternUpload = Task.Run(() =>
                {
                    var times = new double[ComputeCheckUploads];
                    for (int i = 0; i < times.Length; i++)
                    {
                        long workerStart = Stopwatch.GetTimestamp();
                        buffer.SetData(data);
                        times[i] = Stopwatch.GetElapsedTime(workerStart).TotalMilliseconds;
                    }
                    return times;
                });
                Enter(ComputeCheckStage.Upload);
                return;

            case ComputeCheckStage.Upload:
                _computeDuring.Add(sample);
                if (!_patternUpload!.IsCompleted)
                    return;
                if (_patternUpload.IsFaulted)
                {
                    Console.WriteLine($"Compute check FAILED: the upload threw {_patternUpload.Exception!.GetBaseException()}");
                    _computeFailed = true;
                    FinishComputeCheck();
                    return;
                }
                // Every frame submitted from now on sees the new contents: the frames switch to it.
                _computeProbe!.Pattern = _patternB;
                Enter(ComputeCheckStage.Switched);
                return;

            case ComputeCheckStage.Switched:
                if (_computeFrames < ComputeCheckSettleFrames)
                    return;
                VerifyCompute("pattern B, uploaded from a worker thread while the frames ran", 2, _patternB!);
                Enter(ComputeCheckStage.After);
                return;

            case ComputeCheckStage.After:
                if (_computeFrames > 1)
                    _computeAfter.Add(sample);
                if (_computeAfter.Count < ComputeCheckTimedFrames)
                    return;
                // The same upload on the render thread, between two frames: the next frame's interval carries it.
                FillPattern(_patternData!, 3);
                long renderStart = Stopwatch.GetTimestamp();
                _patternA!.SetData(_patternData!);
                _renderThreadUploadMs = Stopwatch.GetElapsedTime(renderStart).TotalMilliseconds;
                _computeProbe!.Pattern = _patternA;
                Enter(ComputeCheckStage.RenderThreadUpload);
                return;

            case ComputeCheckStage.RenderThreadUpload:
                _computeRenderThread.Add(sample);
                if (_computeFrames < 2)
                    return;
                Enter(ComputeCheckStage.RenderThreadVerify);
                return;

            case ComputeCheckStage.RenderThreadVerify:
                if (_computeFrames < ComputeCheckSettleFrames)
                    return;
                VerifyCompute("pattern A again, uploaded from the render thread between frames", 3, _patternA!);
                FinishComputeCheck();
                return;
        }
    }

    private void Enter(ComputeCheckStage stage)
    {
        _computeStage = stage;
        _computeFrames = 0;
    }

    private void StartComputeProbe()
    {
        _computeProbe = new ComputeProbe(GraphicsDevice, Content.Load<Effect>("Shaders/ComputeCheck"));
        _patternA = new StructuredBuffer(GraphicsDevice, sizeof(uint), ComputeProbePatternElements, BufferShaderAccess.Read);
        _patternB = new StructuredBuffer(GraphicsDevice, sizeof(uint), ComputeProbePatternElements, BufferShaderAccess.Read);
        _patternData = FillPattern(new uint[ComputeProbePatternElements], 1);
        _patternA.SetData(_patternData);
        _computeProbe.Pattern = _patternA;
        _frame.SceneCompute = _computeProbe;
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"Compute check: probe in the frame, two structured buffers of {ComputeProbePatternElements * (long)sizeof(uint) >> 20} MB."));
    }

    /// <summary>64 MB of uint: the upload the acceptance of R2.0 names (a BVH of that size, research 14 R2 §4).</summary>
    private const int ComputeProbePatternElements = 64 << 20 >> 2;

    private void VerifyCompute(string what, uint seed, StructuredBuffer buffer)
    {
        var result = _computeProbe!.Verify(i => PatternValue(i, seed));
        Console.WriteLine($"Compute check, {what}: {result}");
        _computeFailed |= !result.Passed;

        // The whole buffer back, element by element: the upload wrote every byte where it belongs.
        var back = new uint[buffer.ElementCount];
        buffer.GetData<uint>(back);
        int wrong = 0;
        long firstWrong = -1;
        for (uint i = 0; i < back.Length; i++)
        {
            if (back[i] != PatternValue(i, seed) && wrong++ == 0)
                firstWrong = i;
        }
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"  buffer read back: {back.Length} elements, {wrong} wrong{(wrong > 0 ? $" (first at {firstWrong})" : "")}"));
        _computeFailed |= wrong > 0;
    }

    private void FinishComputeCheck()
    {
        Console.WriteLine(Describe("before the upload", _computeBefore));
        Console.WriteLine(Describe(string.Create(CultureInfo.InvariantCulture,
            $"during the worker's {ComputeCheckUploads} uploads ({(_patternUpload is { IsCompletedSuccessfully: true } upload ? $"mean {upload.Result.Average():0.0}, max {upload.Result.Max():0.0}" : "none")} ms each on the worker)"), _computeDuring));
        Console.WriteLine(Describe("after the upload", _computeAfter));
        Console.WriteLine(Describe(string.Create(CultureInfo.InvariantCulture,
            $"render-thread upload ({_renderThreadUploadMs:0.0} ms on the render thread; first frame carries it)"), _computeRenderThread));

        bool stalled = false;
        if (_computeBefore.Count > 0 && _computeDuring.Count > 0)
        {
            double median = Percentile(_computeBefore, s => s.IntervalMs, 0.5);
            double longest = Percentile(_computeBefore, s => s.IntervalMs, 1.0);
            double limit = Math.Max(2 * median, longest);
            int over = _computeDuring.Count(s => s.IntervalMs > limit);
            stalled = over > 0;
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"Compute check: stall limit {limit:0.00} ms (max of 2 × median {median:0.00} and longest {longest:0.00} before): {over} of {_computeDuring.Count} frames during the upload above it."));
        }
        if (_frame.Profiler is { } profiler)
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"Compute check: probe GPU time (mean) {profiler.Mean(GpuSection.SceneCompute):0.000} ms"));

        bool passed = !_computeFailed && !stalled && _computeDuring.Count > 0;
        Console.WriteLine(passed ? "Compute check PASSED" : "Compute check FAILED");
        System.Environment.ExitCode = passed ? 0 : 9;
        DisposeComputeCheck();
        _computeStage = ComputeCheckStage.Done;
        Exit();
    }

    private void DisposeComputeCheck()
    {
        _frame.SceneCompute = null;
        _computeProbe?.Dispose();
        _patternA?.Dispose();
        _patternB?.Dispose();
        _computeProbe = null;
        _patternA = null;
        _patternB = null;
        _patternData = null;
    }

    private static string Describe(string phase, List<ComputeFrameSample> samples)
    {
        if (samples.Count == 0)
            return $"  {phase}: no frames";
        return string.Create(CultureInfo.InvariantCulture,
            $"  {phase}: {samples.Count} frames; interval median {Percentile(samples, s => s.IntervalMs, 0.5):0.00} p95 {Percentile(samples, s => s.IntervalMs, 0.95):0.00} max {Percentile(samples, s => s.IntervalMs, 1.0):0.00} ms; " +
            $"draw CPU median {Percentile(samples, s => s.CpuMs, 0.5):0.00} max {Percentile(samples, s => s.CpuMs, 1.0):0.00} ms; " +
            $"update max {Percentile(samples, s => s.UpdateMs, 1.0):0.00} ms; present median {Percentile(samples, s => s.PresentMs, 0.5):0.00} max {Percentile(samples, s => s.PresentMs, 1.0):0.00} ms; GPU median {Percentile(samples, s => s.GpuMs, 0.5):0.00} max {Percentile(samples, s => s.GpuMs, 1.0):0.00} ms");
    }

    private static double Percentile(List<ComputeFrameSample> samples, Func<ComputeFrameSample, double> value, double p)
    {
        var sorted = samples.Select(value).OrderBy(v => v).ToArray();
        return sorted[Math.Clamp((int)Math.Ceiling(p * sorted.Length) - 1, 0, sorted.Length - 1)];
    }
}
