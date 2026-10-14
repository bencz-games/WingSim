using System.Globalization;
using Xunit.Abstractions;

namespace WingSim.Tests.Systems;

/// <summary>
/// The imported A320 systems reproduce JSBSim (research 14 A2 §4): the JSBSim part of the graph replays traces recorded
/// in JSBSim 1.3.2 running the A320's own system files (<c>tools/validation/jsbsim/systems/run_jsbsim.py</c>).
/// </summary>
public sealed class A320ImportValidationTests(ITestOutputHelper output)
{
    [Fact]
    public void DiagnosticReplay()
    {
        string? path = System.Environment.GetEnvironmentVariable("A2_TRACE");
        if (path is null || !File.Exists(path))
            return;
        var manifest = A320Systems.ReadManifest();
        var (graph, bus) = A320Systems.LoadJsbsimGraph(manifest);
        var trace = JsbsimTrace.Read(path);
        var errors = A320Systems.Replay(trace, graph, bus);
        int bad = errors.Count(e => e.MaxAbs > 0);
        output.WriteLine($"{errors.Count} outputs, {bad} with any difference");
        foreach (var e in errors.Where(e => e.MaxAbs > 0).OrderBy(e => e.FirstFrame).Take(60))
            output.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"{e.Var}: first frame {e.FirstFrame}, max abs {e.MaxAbs:G6}, rel {e.MaxRel:G6}, expected {e.Expected:R} actual {e.Actual:R} {(e.Analog ? "analog" : "")}"));
    }
}
