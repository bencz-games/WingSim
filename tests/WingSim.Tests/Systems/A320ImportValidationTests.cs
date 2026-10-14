using System.Globalization;
using Xunit.Abstractions;

namespace WingSim.Tests.Systems;

/// <summary>
/// The imported A320 systems reproduce JSBSim (research 14 A2 §4.3–4.4): the JSBSim part of the graph replays traces
/// recorded in JSBSim 1.3.2 running the A320's own system files (<c>tools/validation/jsbsim/systems/run_jsbsim.py</c>,
/// 60 s at 120 Hz, the inputs of the system under test moved at random among the values its logic compares them with).
/// Acceptance (§4.3): logic outputs equal in every frame, continuous ones within 1e-6 of their scale. On x64 the graph
/// reproduces JSBSim to the bit; the tolerances are for other platforms' maths libraries.
/// </summary>
public sealed class A320ImportValidationTests(ITestOutputHelper output)
{
    private void Check(string trace)
    {
        var manifest = A320Systems.ReadManifest();
        var (graph, bus) = A320Systems.LoadJsbsimGraph(manifest);
        var errors = A320Systems.Replay(JsbsimTrace.Read(Path.Combine(A320Systems.DataDirectory, trace)), graph, bus);
        int exact = errors.Count(e => e.MaxAbs == 0);
        output.WriteLine($"{trace}: {errors.Count} outputs, {exact} bit-identical in every compared frame");
        foreach (var e in errors.Where(e => e.MaxAbs > 0).Take(20))
            output.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"  {e.Var}: max |Δ| {e.MaxAbs:G3} (scale {e.Scale:G3}) from frame {e.FirstFrame}{(e.Analog ? ", analog" : "")}"));
        foreach (var e in errors)
        {
            if (e.Analog)
                Assert.True(e.MaxAbs <= 1e-6 * Math.Max(1, e.Scale), $"{e.Var}: |Δ| {e.MaxAbs} from frame {e.FirstFrame}");
            else
                Assert.True(e.MaxAbs <= 1e-9 * Math.Max(1, e.Scale), $"{e.Var}: expected {e.Expected}, got {e.Actual} at frame {e.FirstFrame}");
        }
    }

    [Fact]
    public void A320HydraulicMatchesJsbsimTrace() => Check("hydraulic.trace.gz");

    [Fact]
    public void A320ElectricalMatchesJsbsimTrace() => Check("electrical.trace.gz");

    /// <summary>The CFM56-5B4 FADEC logic and limits (the engine itself is WingSim's).</summary>
    [Fact]
    public void A320FadecLogicMatchesJsbsimTrace() => Check("fadec-cfm.trace.gz");

    /// <summary>
    /// Any other trace (all 2 394 outputs of the JSBSim part, other seeds) recorded by the harness, given in
    /// <c>A2_TRACE</c>: the comparison of the import report.
    /// </summary>
    [Fact]
    public void ExternalTraceReplay()
    {
        string? path = System.Environment.GetEnvironmentVariable("A2_TRACE");
        if (path is null || !File.Exists(path))
            return;
        var manifest = A320Systems.ReadManifest();
        var (graph, bus) = A320Systems.LoadJsbsimGraph(manifest);
        var trace = JsbsimTrace.Read(path);
        var errors = A320Systems.Replay(trace, graph, bus);
        output.WriteLine($"{path}: {trace.Frames} frames, {errors.Count} outputs, {errors.Count(e => e.MaxAbs == 0)} bit-identical, " +
                         $"max |Δ| {errors.Max(e => e.MaxAbs)}, max relative {errors.Max(e => e.MaxRel)}");
        foreach (var e in errors.Where(e => e.MaxAbs > 0).OrderBy(e => e.FirstFrame).Take(60))
            output.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"{e.Var}: first frame {e.FirstFrame}, max abs {e.MaxAbs:G6}, rel {e.MaxRel:G6}, expected {e.Expected:R} actual {e.Actual:R} {(e.Analog ? "analog" : "")}"));
    }
}
