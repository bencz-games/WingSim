using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using WingSim.Sdk.Variables;
using WingSim.Systems.Document;
using WingSim.Systems.Runtime;

namespace WingSim.Tests.Systems;

/// <summary>
/// A reference trace of the A320 systems recorded in JSBSim by <c>tools/validation/jsbsim/systems/run_jsbsim.py</c>
/// (format in that script): input events per 120 Hz frame and the outputs, as change events or, for analog signals,
/// sampled every few frames.
/// </summary>
internal sealed class JsbsimTrace
{
    public int Frames { get; private set; }
    public Dictionary<int, List<(string Var, double Value)>> Inputs { get; } = [];
    public Dictionary<string, List<(int Frame, double Value)>> Outputs { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, int> AnalogEvery { get; } = new(StringComparer.Ordinal);

    public static JsbsimTrace Read(string path)
    {
        var trace = new JsbsimTrace();
        using var file = File.OpenRead(path);
        using var gz = new GZipStream(file, CompressionMode.Decompress);
        using var reader = new StreamReader(gz);
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            if (line.StartsWith("# frames ", StringComparison.Ordinal))
            {
                trace.Frames = int.Parse(line.Split(' ')[2], CultureInfo.InvariantCulture);
                continue;
            }
            if (line.Length == 0 || line[0] == '#')
                continue;
            string[] p = line.Split(' ');
            switch (p[0])
            {
                case "I":
                {
                    int frame = int.Parse(p[1], CultureInfo.InvariantCulture);
                    if (!trace.Inputs.TryGetValue(frame, out var list))
                        trace.Inputs[frame] = list = [];
                    list.Add((p[2], Parse(p[3])));
                    break;
                }
                case "O":
                {
                    if (!trace.Outputs.TryGetValue(p[2], out var list))
                        trace.Outputs[p[2]] = list = [];
                    list.Add((int.Parse(p[1], CultureInfo.InvariantCulture), Parse(p[3])));
                    break;
                }
                case "A":
                    trace.AnalogEvery[p[1]] = int.Parse(p[2], CultureInfo.InvariantCulture);
                    break;
            }
        }
        return trace;
    }

    private static double Parse(string s) => double.Parse(s, NumberStyles.Float, CultureInfo.InvariantCulture);
}

/// <summary>The result of replaying a trace into the imported graph: the worst error of each output.</summary>
internal sealed record SignalError(string Var, double MaxAbs, double MaxRel, int FirstFrame, double Expected, double Actual, bool Analog, double Scale);

/// <summary>Loads the JSBSim part of the imported A320 graph with every JSBSim input as a forced (pending) variable.</summary>
internal static class A320Systems
{
    public static string SystemsDirectory => Path.Combine(AppContext.BaseDirectory, "data", "aircraft", "a320-214", "systems");

    public static string DataDirectory => Path.Combine(AppContext.BaseDirectory, "Data", "A320Systems");

    public sealed record Manifest(List<string> Json, List<(string Var, string Property, double Initial)> Inputs, List<string> Outputs);

    public static Manifest ReadManifest()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(DataDirectory, "manifest.json")));
        var root = doc.RootElement;
        return new Manifest(
            [.. root.GetProperty("systems").EnumerateArray().Select(s => s.GetProperty("json").GetString()!)],
            [.. root.GetProperty("inputs").EnumerateArray().Select(i => (i.GetProperty("var").GetString()!, i.GetProperty("property").GetString()!, i.GetProperty("initial").GetDouble()))],
            [.. root.GetProperty("outputs").EnumerateArray().Select(o => o.GetProperty("var").GetString()!)]);
    }

    /// <summary>The JSBSim documents of the A320, with an interface that leaves every JSBSim input to the test.</summary>
    public static (SystemGraph Graph, VariableBus Bus) LoadJsbsimGraph(Manifest manifest)
    {
        var docs = manifest.Json.Select(j => SystemJson.ReadDocument(Path.Combine(SystemsDirectory, j))).ToList();
        var iface = new SystemInterfaceDocument
        {
            Pending = [.. manifest.Inputs.Select(i => new PendingInput { Var = i.Var, Initial = i.Initial, Writer = "trace" })],
        };
        var bus = new VariableBus();
        var graph = new SystemGraph(docs, iface);
        graph.Register(bus);
        graph.Bind();
        bus.Freeze();
        return (graph, bus);
    }

    /// <summary>Replays a trace: frame 0 after <see cref="SystemGraph.Initialize"/>, then two 240 Hz steps per 120 Hz frame.</summary>
    public static List<SignalError> Replay(JsbsimTrace trace, SystemGraph graph, VariableBus bus)
    {
        var handles = trace.Outputs.Keys.ToDictionary(k => k, k => bus.Resolve(k), StringComparer.Ordinal);
        var inputHandles = new Dictionary<string, VarHandle>(StringComparer.Ordinal);
        VarHandle Input(string var)
        {
            if (!inputHandles.TryGetValue(var, out var h))
                inputHandles[var] = h = bus.Resolve(var);
            return h;
        }
        var cursor = trace.Outputs.Keys.ToDictionary(k => k, _ => 0, StringComparer.Ordinal);
        var errors = trace.Outputs.Keys.ToDictionary(k => k, k => new SignalError(k, 0, 0, -1, 0, 0, trace.AnalogEvery.ContainsKey(k), 0), StringComparer.Ordinal);
        var scale = trace.Outputs.ToDictionary(kv => kv.Key, kv => kv.Value.Max(v => double.IsFinite(v.Value) ? Math.Abs(v.Value) : 0), StringComparer.Ordinal);

        void Compare(int frame)
        {
            foreach (var (var, records) in trace.Outputs)
            {
                int c = cursor[var];
                bool analog = trace.AnalogEvery.ContainsKey(var);
                while (c + 1 < records.Count && records[c + 1].Frame <= frame)
                    c++;
                cursor[var] = c;
                if (records[c].Frame > frame || (analog && records[c].Frame != frame))
                    continue;
                double expected = records[c].Value;
                double actual = bus[handles[var]];
                double abs = expected == actual || (double.IsNaN(expected) && double.IsNaN(actual)) ? 0 : Math.Abs(actual - expected);
                if (double.IsNaN(abs))
                    abs = double.PositiveInfinity;
                double rel = abs / Math.Max(1, Math.Abs(expected));
                var e = errors[var];
                if (abs > e.MaxAbs)
                    errors[var] = e with { MaxAbs = abs, MaxRel = Math.Max(e.MaxRel, rel), FirstFrame = e.FirstFrame < 0 ? frame : e.FirstFrame, Expected = expected, Actual = actual };
                else if (rel > e.MaxRel)
                    errors[var] = e with { MaxRel = rel };
            }
        }

        foreach (var (var, value) in trace.Inputs.GetValueOrDefault(0) ?? [])
            bus[Input(var)] = value;
        graph.Initialize();
        Compare(0);
        for (int frame = 1; frame <= trace.Frames; frame++)
        {
            if (trace.Inputs.TryGetValue(frame, out var events))
                foreach (var (var, value) in events)
                    bus[Input(var)] = value;
            graph.Step(1.0 / 240);
            graph.Step(1.0 / 240);
            Compare(frame);
        }
        return [.. errors.Values.Select(e => e with { Scale = scale[e.Var] }).OrderByDescending(e => e.MaxRel)];
    }
}
