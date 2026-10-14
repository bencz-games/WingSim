using WingSim.FgImport;
using WingSim.Sdk.Variables;
using WingSim.Systems.Document;
using WingSim.Systems.Runtime;

namespace WingSim.Tests.Systems;

/// <summary>
/// A small systems graph for unit tests: a JSBSim <c>&lt;system&gt;</c> or FlightGear rule file given as XML text is
/// imported by the real importer, every property it reads but does not write becomes a test input, and the graph runs
/// on its own bus.
/// </summary>
internal sealed class SystemsHarness
{
    private SystemsHarness(SystemGraph graph, VariableBus bus, SystemDocument document)
    {
        Graph = graph;
        Bus = bus;
        Document = document;
    }

    public SystemGraph Graph { get; }
    public VariableBus Bus { get; }
    public SystemDocument Document { get; }

    public double this[string name]
    {
        get => Bus[name];
        set => Bus[name] = value;
    }

    /// <summary>Imports a JSBSim system (root element <c>&lt;system&gt;</c>).</summary>
    public static SystemsHarness Jsbsim(string xml, IReadOnlyDictionary<string, double>? initial = null) => Build(xml, true, initial, 120);

    /// <summary>Imports FlightGear rules (root element <c>&lt;PropertyList&gt;</c>), run at <paramref name="rateHz"/>.</summary>
    public static SystemsHarness Rules(string xml, IReadOnlyDictionary<string, double>? initial = null, double rateHz = 60) => Build(xml, false, initial, rateHz);

    /// <summary>Imports one file with the importer's two passes.</summary>
    public static (SystemDocument Document, ImportContext Context) Import(string xml, bool jsbsim, double rateHz = 60)
    {
        string dir = Path.Combine(Path.GetTempPath(), "wingsim-a2-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string file = Path.Combine(dir, "test.xml");
        File.WriteAllText(file, xml);
        try
        {
            var ctx = new ImportContext();
            SystemDocument? doc = null;
            for (int pass = 0; pass < 2; pass++)
            {
                ctx.Naming = pass == 1;
                doc = jsbsim
                    ? new JsbsimImporter(ctx).Import(file, "test.xml", "test", "test")
                    : new FgRuleImporter(ctx, null).Import(file, "test.xml", "test", "test", rateHz);
            }
            return (doc ?? throw new InvalidOperationException("No rules in the file."), ctx);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    private static SystemsHarness Build(string xml, bool jsbsim, IReadOnlyDictionary<string, double>? initial, double rateHz)
    {
        var (doc, ctx) = Import(xml, jsbsim, rateHz);
        var written = ctx.Uses.Values.Where(u => u.Writers.Count > 0).Select(u => u.BusName).ToHashSet(StringComparer.Ordinal);
        var iface = new SystemInterfaceDocument
        {
            Pending =
            [
                .. ctx.Uses.Values.Where(u => u.Readers.Count > 0 && !written.Contains(u.BusName))
                    .Select(u => new PendingInput { Var = u.BusName, Initial = initial?.GetValueOrDefault(u.BusName) ?? 0, Writer = "test" }),
            ],
        };
        // The JSBSim specials the runtime fills when they exist.
        var bus = new VariableBus();
        var graph = new SystemGraph([doc], iface);
        graph.Register(bus);
        graph.Bind();
        bus.Freeze();
        return new SystemsHarness(graph, bus, doc);
    }

    /// <summary>One 120 Hz JSBSim frame (two 240 Hz steps).</summary>
    public void Frame()
    {
        Graph.Step(1.0 / 240);
        Graph.Step(1.0 / 240);
    }

    /// <summary>Several frames.</summary>
    public void Frames(int n)
    {
        for (int i = 0; i < n; i++)
            Frame();
    }
}
