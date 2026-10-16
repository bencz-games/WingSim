namespace WingSim.Tests;

public sealed class ZzDumpBusTemp
{
    [Fact]
    public void DumpA320AndB737Bus()
    {
        foreach (var id in new[] { "a320-214", "b737-max8" })
        {
            using var h = new PackageHarness(id);
            var vars = h.Aircraft.Instance.Variables.Variables;
            File.WriteAllLines($"/tmp/claude-1000/-home-bencz-programming-WingSim/f5cd69ab-30b5-4a46-b151-575fcd7755c2/scratchpad/bus-{id}.txt",
                vars.Select(v => $"{v.Name}\t{v.Unit}\t{v.Owner}\t{v.Description}"));
        }
    }
}
