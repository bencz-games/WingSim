using System.Diagnostics;
using System.Globalization;
using WingSim.Sdk.Variables;
using WingSim.Systems.Document;
using WingSim.Systems.Runtime;
using Xunit.Abstractions;

namespace WingSim.Tests.Systems;

/// <summary>The whole imported A320 graph (JSBSim systems, FlightGear rules, interface) on one bus (research 14 A2 §4.4).</summary>
public sealed class A320GraphTests(ITestOutputHelper output)
{
    /// <summary>Every systems file of the package in execution order: JSBSim first (FDM order), then the rules.</summary>
    internal static List<string> PackageFiles()
    {
        // The interface's source order is the import order; the JSBSim manifest gives the JSBSim part.
        var manifest = A320Systems.ReadManifest();
        var files = manifest.Json.Select(j => Path.Combine(A320Systems.SystemsDirectory, j)).ToList();
        foreach (string rules in new[] { "a320-fbw-rules", "fmgc-drivers", "fmgc-roll-yaw", "fmgc-pitch", "fmgc-thrust", "core-rules", "upper-ecam", "lower-ecam", "pfd", "cfm56-sound", "sound-common", "ecam-proprules" })
            files.Add(Path.Combine(A320Systems.SystemsDirectory, rules + ".json"));
        return files;
    }

    /// <summary>The package graph on a bus where the WingSim side of the interface (the A320 flight model's variables) exists.</summary>
    internal static (SystemGraph Graph, VariableBus Bus) LoadPackageGraph()
    {
        var graph = SystemGraph.Load(PackageFiles(), Path.Combine(A320Systems.SystemsDirectory, "interface.json"));
        var bus = new VariableBus();
        foreach (var input in graph.Interface.Inputs)
            bus.Register(input.WingSim, "", 0, "test: A320 flight model");
        foreach (var export in graph.Interface.Exports)
            bus.Register(export.WingSim, "", 0, "test: A320 package (exported surface and gear positions)");
        graph.Register(bus);
        graph.Bind();
        bus.Freeze();
        return (graph, bus);
    }

    [Fact]
    public void SystemGraphAllocatesNothing()
    {
        var (graph, bus) = LoadPackageGraph();
        graph.Initialize();
        var n1 = bus.Resolve("engines.1.n2_pct");
        int step = 0;
        long bytes = AllocationAssert.SteadyState(() =>
        {
            for (int i = 0; i < 2400; i++)
            {
                bus[n1] = 20 + 0.01 * (step++ % 6000);
                graph.Step(1.0 / 240);
            }
        });
        Assert.Equal(0, bytes);
    }

    /// <summary>A reset is a fresh graph: the same inputs after <see cref="SystemGraph.Reset"/> give a new graph's bits.</summary>
    [Fact]
    public void ResetGivesTheBitsOfAFreshGraph()
    {
        static void Fly(SystemGraph graph, VariableBus bus, int steps)
        {
            var n2 = bus.Resolve("engines.1.n2_pct");
            var ias = bus.Resolve("airdata.ias_kt");
            for (int i = 0; i < steps; i++)
            {
                bus[n2] = Math.Min(100, i * 0.02);
                bus[ias] = Math.Max(0, (i - 2000) * 0.05);
                graph.Step(1.0 / 240);
            }
        }
        var (a, busA) = LoadPackageGraph();
        var (b, busB) = LoadPackageGraph();
        a.Initialize();
        Fly(a, busA, 3000);
        // The physics is placed again too (its variables back to rest), then the graph resets.
        busA["engines.1.n2_pct"] = 0;
        busA["airdata.ias_kt"] = 0;
        a.Reset();
        Fly(a, busA, 4000);
        b.Initialize();
        Fly(b, busB, 4000);
        var va = busA.Values;
        var vb = busB.Values;
        int different = 0;
        for (int i = 0; i < va.Length; i++)
            if (BitConverter.DoubleToInt64Bits(va[i]) != BitConverter.DoubleToInt64Bits(vb[i]))
                different++;
        Assert.Equal(0, different);
    }

    [Fact]
    public void WholeA320SetCostPerSimulatedSecond()
    {
        var (graph, bus) = LoadPackageGraph();
        graph.Initialize();
        var stats = graph.Statistics;
        output.WriteLine($"{stats.Documents} files, {stats.Channels} channels, {stats.Blocks} blocks ({stats.EventDriven} event-driven), {stats.CodeLength} bytecode ints, {stats.Outputs} outputs, {stats.Pending} pending");
        var n2 = bus.Resolve("engines.1.n2_pct");
        // Warm-up long enough for tiered compilation to reach its optimised code.
        for (int i = 0; i < 240 * 120; i++)
            graph.Step(1.0 / 240);
        const int Steps = 240 * 30;
        var sw = Stopwatch.StartNew();
        for (int i = 0; i < Steps; i++)
        {
            bus[n2] = 60 + 10 * Math.Sin(i * 1e-3);
            graph.Step(1.0 / 240);
        }
        sw.Stop();
        double usPerStep = sw.Elapsed.TotalMicroseconds / Steps;
        double msPerSecond = usPerStep * 240 / 1000;
        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{usPerStep:F2} µs per 240 Hz step, {msPerSecond:F3} ms of CPU per simulated second"));

        // The JSBSim part alone (the rules are the difference).
        var (jsb, jsbBus) = A320Systems.LoadJsbsimGraph(A320Systems.ReadManifest());
        jsb.Initialize();
        for (int i = 0; i < 240 * 120; i++)
            jsb.Step(1.0 / 240);
        sw.Restart();
        for (int i = 0; i < Steps; i++)
            jsb.Step(1.0 / 240);
        sw.Stop();
        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"JSBSim part: {sw.Elapsed.TotalMicroseconds / Steps:F2} µs per step ({jsb.Statistics.Blocks} blocks)"));
        _ = jsbBus;
        // Research 14 A2 §5 estimated < 1 ms per simulated second for ~25 000 block evaluations per second; the A320 runs
        // ~167 000 (60 channels at 120 Hz), measured at ~5 ms in Release (~30 ns per block) when every block ran every
        // frame. With the event-driven evaluation (FECHA 2.4) ≈ 0.9 ms in Release. A regression guard that holds in the
        // Debug build with the whole suite running in parallel on a shared machine (a 10x regression fails it).
        Assert.True(msPerSecond < 150, $"{msPerSecond} ms per simulated second");
    }
}
