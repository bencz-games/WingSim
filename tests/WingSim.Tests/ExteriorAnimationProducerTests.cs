using WingSim.Environment.Atmosphere;
using WingSim.Environment.Weather;
using WingSim.Packages;
using WingSim.Simulation;
using WingSim.World;
using Xunit.Abstractions;

namespace WingSim.Tests;

/// <summary>
/// The exterior model moves with what WingSim simulates (E1 phase 2, the owner's A320 test flight: the flaps and slats
/// were bound to the imported FlightGear graph's flap position, which its pending Nasal inputs held at zero). Every
/// variable an exterior animation reads (every part but the flight deck) must be produced by WingSim — physics, a
/// package script, a package or cockpit input, a systems-graph export — never by an imported systems graph's own
/// state; <c>AircraftInstance.Create</c> refuses the package otherwise, as it refuses an unproduced graph input.
/// </summary>
public sealed class ExteriorAnimationProducerTests(ITestOutputHelper output)
{
    public static TheoryData<string> Packages()
    {
        var data = new TheoryData<string>();
        foreach (string dir in AircraftPackage.FindInstalled(Path.Combine(AppContext.BaseDirectory, "data", "aircraft")))
            data.Add(Path.GetFileName(dir));
        return data;
    }

    [Theory]
    [MemberData(nameof(Packages))]
    public void ExteriorAnimationsReadWingSimVariables(string id)
    {
        using var harness = new PackageHarness(id);
        var owners = harness.Aircraft.Instance.Variables.Variables.ToDictionary(v => v.Name, v => v.Owner, StringComparer.Ordinal);
        var read = harness.Package.ExteriorAnimationVariables().Distinct().ToList();
        var bad = read.Where(v => !owners.TryGetValue(v, out string? owner) || owner.StartsWith("systems:", StringComparison.Ordinal)).ToList();
        output.WriteLine($"{id}: {read.Count} exterior animation variables; producers "
                         + string.Join(", ", read.GroupBy(v => owners.GetValueOrDefault(v, "none").Split(':')[0]).Select(g => $"{g.Key} {g.Count()}")));
        Assert.True(bad.Count == 0, $"{id}: exterior animations read " + string.Join(", ", bad.Select(v => $"{v} ({owners.GetValueOrDefault(v, "missing")})")));
    }

    /// <summary>The rule bites: the A320 with one flap bound to the graph's flap position (what phase 1 shipped) does not load.</summary>
    [Fact]
    public void AGraphVariableInTheExteriorIsALoadError()
    {
        string source = Path.Combine(AppContext.BaseDirectory, "data", "aircraft", "a320-214");
        string scratch = Path.Combine(Path.GetTempPath(), $"wingsim-graphvar-{System.Environment.ProcessId}");
        string copy = Path.Combine(scratch, "a320-214"); // the folder name is the package id
        try
        {
            CopyPackage(source, copy);
            string animations = Path.Combine(copy, "animations.json");
            string text = File.ReadAllText(animations);
            int at = text.IndexOf("\"bindings\": [", StringComparison.Ordinal) + "\"bindings\": [".Length;
            File.WriteAllText(animations, text.Insert(at,
                "\n  { \"node\": \"flap_L_in\", \"rotate\": { \"var\": \"fdm.fcs.flap_pos_norm\", \"scale\": 40 }, \"part\": \"airframe\" },"));
            var world = new FlatAirportWorld(PackageHarness.Airport, fieldElevation: 0);
            var package = AircraftPackage.Load(copy);
            var ex = Assert.Throws<PackageException>(() => AircraftEntity.Create(package, world, new AtmosphereModel(), new WindModel()));
            output.WriteLine(ex.Message);
            Assert.Contains("fdm.fcs.flap_pos_norm", ex.Message, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(scratch))
                Directory.Delete(scratch, recursive: true);
        }
    }

    /// <summary>Copies a package folder, linking the large glTF files instead of copying them.</summary>
    private static void CopyPackage(string source, string target)
    {
        foreach (string dir in Directory.EnumerateDirectories(source, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(Path.Combine(target, Path.GetRelativePath(source, dir)));
        Directory.CreateDirectory(target);
        foreach (string file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            string to = Path.Combine(target, Path.GetRelativePath(source, file));
            if (file.EndsWith(".glb", StringComparison.OrdinalIgnoreCase))
                File.CreateSymbolicLink(to, file);
            else
                File.Copy(file, to);
        }
    }
}
