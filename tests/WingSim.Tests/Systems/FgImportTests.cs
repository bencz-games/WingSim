using WingSim.FgImport;
using WingSim.Systems.Document;

namespace WingSim.Tests.Systems;

/// <summary>
/// The importer as a whole on a small synthetic FlightGear aircraft: idempotency (research 14 A2 §4.4
/// <c>ImportIsIdempotent</c>), the interface (map inputs, pending inputs and who wrote them), the report of what JSBSim
/// and FlightGear ignore, and the errors. The A320 itself is re-imported when its source is present
/// (<c>assets/aircraft/FlightGear</c> is git-ignored) and must give the committed files byte for byte.
/// </summary>
public sealed class FgImportTests : IDisposable
{
    private static readonly string[] SyntheticFiles = ["sys-a.json", "rules.json"];

    private readonly string _root = Path.Combine(Path.GetTempPath(), "wingsim-fgimport-" + Guid.NewGuid().ToString("N"));

    public FgImportTests()
    {
        Write("FDE/test.xml", """
            <fdm_config name="test"><system file="sys-a"/></fdm_config>
            """);
        Write("Systems/sys-a.xml", """
            <system name="a">
              <property value="2">/systems/declared</property>
              <channel name="main" execrate="2">
                <switch name="/systems/y">
                  <default value="0"/>
                  <test logic="AND" value="1">/controls/x gt 0.4
                       velocities/vc-kts gt 100</test>
                  <test logic="and" value="2">/controls/x lt 0</test>
                </switch>
                <switch name="/systems/w"><defualt value="5"/><test value="3">/systems/y eq 7</test></switch>
                <sensor name="/systems/s"><input>/controls/x</input><quantization name="/systems/s-raw"><bits>8</bits><min>0</min><max>1</max></quantization></sensor>
                <fcs_function name="/systems/f"><function><product><property>/systems/declared</property><property>/systems/y</property></product></function></fcs_function>
              </channel>
            </system>
            """);
        Write("Systems/rules.xml", """
            <PropertyList>
              <filter><name>copy</name><type>gain</type><gain>2</gain><input>/systems/y</input><output>/systems/z</output></filter>
              <filter><name>bad</name><type>gain</type><input><condition><equals><property>/fmgc/mode</property><value>T/O CLB</value></equals></condition><value>1</value></input><output>/systems/q</output></filter>
              <airspeed-indicator><name>asi</name><number>0</number></airspeed-indicator>
            </PropertyList>
            """);
        Write("test-set.xml", """
            <PropertyList>
              <sim><systems><autopilot><path>Aircraft/Test/Systems/rules.xml</path></autopilot></systems></sim>
              <controls><x type="double">0.5</x></controls>
              <systems><y>4</y></systems>
            </PropertyList>
            """);
        Write("Nasal/panel.nas", """var init = func { setprop("/controls/x", 1); };""");
        Write("map.json", """
            { "schema": "wingsim.fg-property-map/1",
              "inputs": [ { "fg": "/fdm/jsbsim/velocities/vc-kts", "wingSim": "airdata.ias_kt" } ],
              "physicsPrefixes": [ "/fdm/jsbsim/velocities" ] }
            """);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, true);
    }

    private void Write(string relative, string text)
    {
        string path = Path.Combine(_root, "Test", relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private ImportOptions Options(string output, string map = "map.json") => new()
    {
        AircraftDirectory = Path.Combine(_root, "Test"),
        FdmFile = "FDE/test.xml",
        SetFile = "test-set.xml",
        MapFile = Path.Combine(_root, "Test", map),
        OutputDirectory = Path.Combine(_root, output),
        SourceName = "Test",
        Revision = "1",
    };

    [Fact]
    public void ImportIsIdempotent()
    {
        var first = AircraftImporter.Write(AircraftImporter.Import(Options("out1")), Options("out1"));
        var second = AircraftImporter.Write(AircraftImporter.Import(Options("out2")), Options("out2"));
        Assert.Equal(first.Count, second.Count);
        for (int i = 0; i < first.Count; i++)
            Assert.Equal(File.ReadAllBytes(first[i]), File.ReadAllBytes(second[i]));
    }

    [Fact]
    public void InterfaceMapsPhysicsAndListsWhatNasalWrote()
    {
        var result = AircraftImporter.Import(Options("out"));
        Assert.Empty(result.Errors);
        var input = Assert.Single(result.Interface.Inputs);
        Assert.Equal("fdm.velocities.vc_kts", input.Var);
        Assert.Equal("airdata.ias_kt", input.WingSim);
        var x = result.Interface.Pending.Single(p => p.Var == "controls.x");
        Assert.Equal("nasal", x.Writer);
        Assert.Equal(0.5, x.Initial);
        Assert.Contains("Nasal/panel.nas", x.Files!);
        // The JSBSim graph writes /systems/y; FlightGear's -set.xml value is its initial value.
        var jsb = result.Documents.Single(d => d.Document.Kind == SystemDocument.JsbsimKind).Document;
        Assert.Equal(4, jsb.Properties.Single(p => p.Name == "systems.y").Initial);
        Assert.Equal(2, jsb.Properties.Single(p => p.Name == "systems.declared").Initial);
        Assert.Equal(2, jsb.Channels[0].Execrate);
        // The rules run in their own rate group.
        Assert.Equal(60, result.Documents.Single(d => d.Document.Kind == SystemDocument.FgRulesKind).Document.BaseRateHz);
    }

    [Fact]
    public void WhatJsbsimAndFlightGearIgnoreIsIgnoredAndReported()
    {
        var result = AircraftImporter.Import(Options("out"));
        var issues = result.Context.Issues.Select(i => i.Construct).ToHashSet(StringComparer.Ordinal);
        Assert.Contains("logic", issues);                    // logic="and": JSBSim rejects the test
        Assert.Contains("switch/defualt", issues);           // a misspelt default: JSBSim's default is 0
        Assert.Contains("quantization/name", issues);        // a slash: JSBSim does not tie the count
        Assert.Contains("comparison/string", issues);        // a string comparison: rule not imported
        Assert.Contains("not-a-rule/airspeed-indicator", issues);
        var jsb = result.Documents.Single(d => d.Document.Kind == SystemDocument.JsbsimKind).Document;
        var y = jsb.Channels[0].Blocks.Single(b => b.Name == "/systems/y");
        Assert.Single(y.Tests!);
        Assert.Null(jsb.Channels[0].Blocks.Single(b => b.Name == "/systems/w").Default);
        Assert.Contains("FlightGear rules not imported | 1", result.Report, StringComparison.Ordinal);
    }

    [Fact]
    public void AGraphWriteOntoAMappedPhysicsInputIsAnError()
    {
        Write("map-conflict.json", """
            { "schema": "wingsim.fg-property-map/1",
              "inputs": [ { "fg": "/systems/y", "wingSim": "something.from.physics" } ] }
            """);
        var result = AircraftImporter.Import(Options("out", "map-conflict.json"));
        Assert.Contains(result.Errors, e => e.Contains("/systems/y", StringComparison.Ordinal));
    }

    /// <summary>
    /// FECHA 2.1: a graph write whose mechanical bus name is a WingSim variable the map knows is an error; the map's
    /// rename gives the property its own name everywhere it is used (here <c>/systems/y</c>, read by two blocks).
    /// </summary>
    [Fact]
    public void AGraphWriteNamedAsAWingSimVariableNeedsARename()
    {
        Write("map-shadow.json", """
            { "schema": "wingsim.fg-property-map/1",
              "inputs": [ { "fg": "/fdm/jsbsim/velocities/vc-kts", "wingSim": "airdata.ias_kt" },
                          { "fg": "/controls/x", "wingSim": "systems.y" } ] }
            """);
        var shadow = AircraftImporter.Import(Options("out", "map-shadow.json"));
        Assert.Contains(shadow.Errors, e => e.Contains("/systems/y is named systems.y, a WingSim variable", StringComparison.Ordinal));

        Write("map-renamed.json", """
            { "schema": "wingsim.fg-property-map/1",
              "inputs": [ { "fg": "/fdm/jsbsim/velocities/vc-kts", "wingSim": "airdata.ias_kt" },
                          { "fg": "/controls/x", "wingSim": "systems.y" } ],
              "renames": [ { "fg": "/systems/y", "var": "fg.systems.y", "note": "test" } ] }
            """);
        var renamed = AircraftImporter.Import(Options("out", "map-renamed.json"));
        Assert.Empty(renamed.Errors);
        var jsb = renamed.Documents.Single(d => d.Document.Kind == SystemDocument.JsbsimKind).Document;
        Assert.Contains(jsb.Channels[0].Blocks, b => b.Out?.Contains("fg.systems.y") == true);
        Assert.DoesNotContain(jsb.Channels[0].Blocks, b => b.Out?.Contains("systems.y") == true);
        Assert.Contains("| `/systems/y` | `fg.systems.y` | test |", renamed.Report, StringComparison.Ordinal);
    }

    /// <summary>
    /// FECHA 2.2: a string property declared as an enumeration in the map is compared by code (the rule FlightGear wrote
    /// against 'T/O CLB' is imported), the interface carries the codes for its writers, and an ordering comparison or an
    /// unknown string is refused; a node the -set.xml types as int gives the interface its type.
    /// </summary>
    [Fact]
    public void StringEnumerationsAndTypedNodesReachTheInterface()
    {
        Write("map-enum.json", """
            { "schema": "wingsim.fg-property-map/1",
              "inputs": [ { "fg": "/fdm/jsbsim/velocities/vc-kts", "wingSim": "airdata.ias_kt" } ],
              "enumerations": [ { "fg": "/fmgc/mode", "initial": "T/O CLB", "values": { "": 0, "T/O CLB": 1, "CLB": 2 }, "note": "test" } ] }
            """);
        Write("test-set-int.xml", """
            <PropertyList>
              <sim><systems><autopilot><path>Aircraft/Test/Systems/rules.xml</path></autopilot></systems></sim>
              <controls><x type="double">0.5</x></controls>
              <systems><y type="int">4</y></systems>
            </PropertyList>
            """);
        var options = Options("out", "map-enum.json");
        options.SetFile = "test-set-int.xml";
        var result = AircraftImporter.Import(options);
        Assert.Empty(result.Errors);
        Assert.DoesNotContain(result.Context.Issues, i => i.Construct == "comparison/string");
        var rules = result.Documents.Single(d => d.Document.Kind == SystemDocument.FgRulesKind).Document;
        Assert.Contains(rules.Channels[0].Blocks, b => b.Out?.Contains("systems.q") == true);
        var e = Assert.Single(result.Interface.Enumerations!);
        Assert.Equal("fmgc.mode", e.Var);
        Assert.Equal(1, e.Values["T/O CLB"]);
        Assert.Equal(1, result.Interface.Pending.Single(p => p.Var == "fmgc.mode").Initial);
        var t = Assert.Single(result.Interface.Types!);
        Assert.Equal(("systems.y", "int"), (t.Var, t.Type));

        Write("map-enum-missing.json", """
            { "schema": "wingsim.fg-property-map/1",
              "enumerations": [ { "fg": "/fmgc/mode", "values": { "": 0, "CLB": 2 } } ] }
            """);
        Assert.Throws<InvalidDataException>(() => AircraftImporter.Import(Options("out", "map-enum-missing.json")));
    }

    [Fact]
    public void TheImportedGraphLoadsAndRuns()
    {
        var options = Options("out");
        AircraftImporter.Write(AircraftImporter.Import(options), options);
        var files = SyntheticFiles.Select(f => Path.Combine(options.OutputDirectory, f));
        var graph = WingSim.Systems.Runtime.SystemGraph.Load(files, Path.Combine(options.OutputDirectory, "interface.json"));
        var bus = new WingSim.Sdk.Variables.VariableBus();
        bus.Register("airdata.ias_kt", "kt");
        graph.Register(bus);
        graph.Bind();
        bus.Freeze();
        bus["airdata.ias_kt"] = 150;
        for (int i = 0; i < 8; i++)
            graph.Step(1.0 / 240);
        Assert.Equal(1, bus["systems.y"]);
        Assert.Equal(2, bus["systems.z"]);
        Assert.Equal(2, bus["systems.f"]);
    }

    [Fact]
    public void TheCommittedA320ImportIsCurrent()
    {
        string root = RepositoryRoot();
        string a320 = System.Environment.GetEnvironmentVariable("WINGSIM_A320_DIR") ?? Path.Combine(root, "assets", "aircraft", "FlightGear", "A320-family");
        if (!Directory.Exists(a320))
            return;   // the FlightGear source is not part of the repository
        string package = Path.Combine(root, "data", "aircraft", "a320-214");
        var options = new ImportOptions
        {
            AircraftDirectory = a320,
            FdmFile = "FDE/A320-200-CFM.xml",
            SetFile = "A320-200-CFM-set.xml",
            MapFile = Path.Combine(package, "import", "fg-property-map.json"),
            OutputDirectory = Path.Combine(_root, "a320"),
            SourceName = "A320-family",
            Revision = File.ReadAllText(Path.Combine(a320, "revision.txt")).Trim(),
        };
        var result = AircraftImporter.Import(options);
        Assert.Empty(result.Errors);
        // FECHA 2.2: the FMGC rules that compare the vertical mode text are imported (the map's enumeration).
        Assert.DoesNotContain(result.Context.Issues, i => i.Construct == "comparison/string");
        foreach (string file in AircraftImporter.Write(result, options))
        {
            string committed = Path.Combine(package, "systems", Path.GetFileName(file));
            Assert.True(File.Exists(committed), $"{committed} is missing: re-run tools/fgimport");
            Assert.True(File.ReadAllBytes(file).AsSpan().SequenceEqual(File.ReadAllBytes(committed)), $"{committed} is stale: re-run tools/fgimport");
        }
    }

    private static string RepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "WingSim.sln")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("WingSim.sln not found.");
    }
}
