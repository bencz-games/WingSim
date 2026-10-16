using WingSim.Audio.Document;
using WingSim.Audio.Mixing;
using WingSim.Audio.Model;
using WingSim.FgImport;
using WingSim.Sdk.Variables;

namespace WingSim.Tests.Audio;

/// <summary>
/// Research 14 E2 §5.2 <c>FgSoundImportSemantics</c>: <c>fgimport sounds</c> on a small synthetic FlightGear aircraft,
/// then the imported sound compiled and evaluated by <see cref="SoundEmitter"/> on a bus: the volume and the pitch equal
/// what SimGear's <c>SGXmlSound::update</c> computes (written out independently below: the product of the factors,
/// <c>type</c> functions, min/max clamps, the negative-factor "subtract" form, offsets added after the product, the volume
/// clipped at 1), the condition gates the sound, and positions, cones and distances map to WingSim's axes.
/// </summary>
public sealed class FgSoundImportTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "wingsim-fgsound-" + Guid.NewGuid().ToString("N"));

    public FgSoundImportTests()
    {
        Write("FDE/test.xml", """<fdm_config name="test"><system file="sys"/></fdm_config>""");
        Write("Systems/sys.xml", """
            <system name="sys">
              <channel name="main">
                <fcs_function name="/systems/rpm"><function><product><property>/controls/x</property><value>100</value></product></function></fcs_function>
                <fcs_function name="/systems/load"><function><product><property>/controls/x</property><value>2</value></product></function></fcs_function>
                <switch name="/systems/run"><default value="0"/><test value="1">/controls/x gt 0.1</test></switch>
              </channel>
            </system>
            """);
        Write("test-set.xml", """
            <PropertyList>
              <sim><sound><path>Aircraft/Test/Sounds/test-sound.xml</path></sound></sim>
              <controls><x type="double">0</x></controls>
            </PropertyList>
            """);
        Write("Sounds/test-sound.xml", """
            <PropertyList>
              <fx>
                <engine>
                  <name>whine</name>
                  <mode>looped</mode>
                  <path>Aircraft/Test/Sounds/tone.wav</path>
                  <condition><equals><property>/systems/run</property><value>1</value></equals></condition>
                  <volume><property>/systems/rpm</property><type>log</type><factor>0.4</factor><min>0.1</min><max>0.9</max></volume>
                  <volume><property>/systems/load</property><factor>-0.25</factor><offset>1</offset></volume>
                  <volume><offset>0.05</offset></volume>
                  <pitch><property>/systems/rpm</property><factor>0.01</factor><offset>0.3</offset></pitch>
                  <pitch><property>/systems/load</property><type>sqrt</type></pitch>
                  <position><x>-2</x><y>3</y><z>1.5</z></position>
                  <orientation><x>-1</x><y>0</y><z>0</z><inner-angle>60</inner-angle><outer-angle>180</outer-angle><outer-gain>0.2</outer-gain></orientation>
                  <reference-dist>25</reference-dist>
                  <max-dist>900</max-dist>
                  <delay-sec>0.5</delay-sec>
                </engine>
                <cockpit>
                  <name>inside</name>
                  <mode>once</mode>
                  <path>Aircraft/Test/Sounds/tone.wav</path>
                  <condition><and><property>/sim/current-view/internal</property><property>/systems/run</property></and></condition>
                </cockpit>
              </fx>
            </PropertyList>
            """);
        WingSim.Audio.Codecs.WavFile.Write16(Path.Combine(_root, "Test", "Sounds", "tone.wav"), 44100, 1,
            Enumerable.Range(0, 4410).Select(i => (short)(8000 * Math.Sin(2 * Math.PI * 441 * i / 44100.0))).ToArray());
        Write("map.json", """{ "schema": "wingsim.fg-property-map/1", "inputs": [] }""");
        Directory.CreateDirectory(Path.Combine(_root, "Package"));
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

    private SoundImporter.Result Import() => SoundImporter.Run(new SoundImportOptions
    {
        Systems = new ImportOptions
        {
            AircraftDirectory = Path.Combine(_root, "Test"),
            FdmFile = "FDE/test.xml",
            SetFile = "test-set.xml",
            MapFile = Path.Combine(_root, "Test", "map.json"),
            OutputDirectory = Path.Combine(_root, "systems"),
            SourceName = "Test",
            Revision = "1",
            Licence = "GPL-2.0-only",
        },
        PackageDirectory = Path.Combine(_root, "Package"),
        DatumX = 10,
        DatumZ = 0.5,
    });

    /// <summary>SimGear's volume (sound/xmlsound.cxx, SGXmlSound::update), written out for the three factors above.</summary>
    private static double FgVolume(double rpm, double load)
    {
        double volume = 1, offset = 0;
        double v = Math.Log10(Math.Abs(rpm) + 1e-9) * 0.4;            // type log, factor 0.4
        v = v > 0.9 ? 0.9 : v < 0.1 ? 0.1 : v;                        // max, else min
        if (v >= 0) { volume *= v; offset += 0; }
        double w = load * 0.25;                                       // factor −0.25: subtract, |factor|
        w = w < 0 ? 0 : w;                                            // min 0, no max
        w += 1;                                                       // offset 1 in the subtract form
        if (w >= 0) volume *= w;
        double c = 1;                                                 // a constant term: v = 1 · factor 1
        if (c >= 0) { volume *= c; offset += 0.05; }
        return Math.Min(1, offset + volume);
    }

    private static double FgPitch(double rpm, double load)
    {
        double pitch = 1, offset = 0;
        double p = rpm * 0.01;
        offset += 0.3;
        pitch *= p;
        double q = Math.Sqrt(Math.Abs(load));
        offset += 1;                                                  // the pitch's default offset is 1
        pitch *= q;
        return offset + pitch;
    }

    [Fact]
    public void FgSoundImportSemantics()
    {
        var result = Import();
        Assert.Empty(result.Errors);
        var doc = result.Documents["test-sound.json"];
        var whine = doc.Sounds.Single(s => s.Name == "whine");
        var inside = doc.Sounds.Single(s => s.Name == "inside");
        Assert.True(whine.Enabled, whine.Note);
        Assert.Equal(SoundMode.Loop, whine.Mode);
        Assert.Equal(SoundSpace.Exterior, whine.Space);
        Assert.Equal(SoundSpace.Cockpit, inside.Space);       // the view flag became the space
        Assert.Null(inside.Position);                          // no <position> inside: everywhere in the space
        // FlightGear x aft, y left, z up from the model origin → body x forward, y right, z down from the datum.
        Assert.Equal([-(-2 + 10), -3, -(1.5 + 0.5)], whine.Position!);
        Assert.Equal([1, 0, 0], whine.Axis!);
        Assert.Equal(60, whine.Cone!.Inner);
        Assert.Equal(180, whine.Cone.Outer);
        Assert.Equal(0.2, whine.Cone.OuterGain);
        Assert.Equal(25, whine.ReferenceDistance);
        Assert.Equal(900, whine.MaxDistance);
        Assert.Equal(0.5, whine.DelaySeconds);
        Assert.True(File.Exists(Path.Combine(_root, "Package", whine.File)), whine.File);

        // The imported sound on a bus with the graph's variables, evaluated like the game does.
        var bus = new VariableBus();
        foreach (string name in SoundEmitter.VariablesRead(whine))
            bus.Register(name, "", 0, "test");
        bus.Freeze();
        var set = new SoundSet { Directory = Path.Combine(_root, "Package") };
        set.Merge(new SoundDocument { Sounds = { whine } });
        using var bank = new SampleBank();
        var emitter = new SoundEmitter(set, bus, bank);
        Assert.Empty(emitter.Diagnostics);
        string run = SoundEmitter.VariablesRead(whine).Single(n => n.Contains("run", StringComparison.Ordinal));
        string rpmVar = SoundEmitter.VariablesRead(whine).Single(n => n.Contains("rpm", StringComparison.Ordinal));
        string loadVar = SoundEmitter.VariablesRead(whine).Single(n => n.Contains("load", StringComparison.Ordinal));
        var pose = AudioTestKit.At(default);
        double t = 0;
        // Gated: the condition is false.
        emitter.Update(t, 1 / 60.0, pose);
        Assert.False(emitter.Sounds[0].Active);
        bus[run] = 1;
        foreach (var (rpm, load) in new[] { (50.0, 0.3), (3.0, 1.0), (1e5, 0.0), (0.5, 4.0), (100.0, 2.0) })
        {
            bus[rpmVar] = rpm;
            bus[loadVar] = load;
            for (int i = 0; i < 40; i++, t += 1 / 60.0) // past delay-sec
                emitter.Update(t, 1 / 60.0, pose);
            Assert.True(emitter.Sounds[0].Active);
            Assert.Equal(FgVolume(rpm, load), emitter.Sounds[0].Volume, 6);
            Assert.Equal(FgPitch(rpm, load), emitter.Sounds[0].Pitch, 5);
        }
    }

    [Fact]
    public void ImportIsDeterministic()
    {
        Import();
        string folder = Path.Combine(_root, "Package", "sounds", "fg");
        var first = Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal)
            .Select(f => (f, File.ReadAllBytes(f))).ToList();
        Import();
        foreach (var (file, bytes) in first)
            Assert.True(bytes.AsSpan().SequenceEqual(File.ReadAllBytes(file)), file);
    }
}
