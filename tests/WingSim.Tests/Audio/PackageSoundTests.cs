using WingSim.Audio.Document;
using WingSim.Audio.Mixing;
using WingSim.Audio.Model;
using Xunit.Abstractions;

namespace WingSim.Tests.Audio;

/// <summary>
/// Every installed package's sounds (research 14 E2 §4): the files merge, every enabled sound compiles on the package's
/// real bus (each variable it reads has a producer: physics, scripts, the systems graph or a declared pending input),
/// every file decodes and every generator synthesises, and the decoded audio stays within the memory budget of §6
/// (64 MB resident).
/// </summary>
public sealed class PackageSoundTests(ITestOutputHelper output)
{
    public static TheoryData<string> Packages()
    {
        var data = new TheoryData<string>();
        foreach (string dir in Directory.EnumerateDirectories(Path.Combine(AppContext.BaseDirectory, "data", "aircraft")).Order(StringComparer.Ordinal))
        {
            var package = WingSim.Packages.AircraftPackage.Load(dir);
            if (package.SoundFiles.Count > 0)
                data.Add(package.Id);
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(Packages))]
    public void EverySoundCompilesDecodesAndFits(string id)
    {
        using var sim = SimHarness.ForPackage(id);
        var package = sim.Aircraft.Package;
        var set = SoundSet.Load(package.Directory, package.SoundFiles);
        using var bank = new SampleBank();
        var emitter = new SoundEmitter(set, sim.Aircraft.Instance.Variables, bank, package.FlightDeck);
        foreach (string d in emitter.Diagnostics)
            output.WriteLine("left out: " + d);
        Assert.Empty(emitter.Diagnostics);
        for (int i = 0; i < bank.Count; i++)
            bank.LoadNow(i);
        int enabled = set.Sounds.Count(s => s.Enabled);
        output.WriteLine($"{id}: {set.Sounds.Count} sounds merged, {enabled} enabled, {emitter.Count} compiled (with control clicks), " +
                         $"{bank.Count} signals, {bank.ResidentBytes / 1048576.0:0.0} MB resident");
        Assert.True(emitter.Count >= enabled);
        Assert.True(bank.ResidentBytes <= 64L << 20, $"{bank.ResidentBytes / 1048576.0:0.0} MB of decoded audio");
        foreach (var def in set.Sounds.Where(s => s.Enabled && s.Generator is null))
            Assert.True(File.Exists(Path.Combine(package.Directory, def.File)), $"{def.Name}: {def.File}");
    }
}
