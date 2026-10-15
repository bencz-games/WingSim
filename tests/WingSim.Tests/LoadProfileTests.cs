using WingSim.Core.Diagnostics;

namespace WingSim.Tests;

/// <summary>
/// The load profile (research 14 P1 §4) counts what the layers below the host time: phases timed with
/// <see cref="LoadProfile.Measure"/> reach the profile set by the host through tasks and parallel loops, nothing is
/// recorded without one, and the table lists every phase with its count.
/// </summary>
public sealed class LoadProfileTests
{
    [Fact]
    public async Task PhasesReachTheAmbientProfileThroughTasksAndParallelLoops()
    {
        using (LoadProfile.Measure("nobody listens"))
            Thread.Sleep(1);

        var profile = new LoadProfile("test load");
        await Task.Run(() =>
        {
            LoadProfile.Current = profile;
            using (LoadProfile.Measure("read"))
                Thread.Sleep(5);
            Parallel.For(0, 8, _ =>
            {
                using (LoadProfile.Measure("decode"))
                    Thread.Sleep(2);
            });
            profile.Mark("ready");
        });
        Assert.Null(LoadProfile.Current);   // the task's value does not leak back into the caller

        var phases = profile.Phases.ToDictionary(p => p.Name);
        Assert.Equal(["read", "decode"], profile.Phases.Select(p => p.Name));
        Assert.Equal(1, phases["read"].Count);
        Assert.Equal(8, phases["decode"].Count);
        Assert.True(phases["read"].Total >= TimeSpan.FromMilliseconds(5));
        Assert.True(phases["decode"].Total >= TimeSpan.FromMilliseconds(16));
        Assert.True(phases["decode"].From >= phases["read"].To);
        Assert.Single(profile.Marks);
        string table = profile.FormatTable();
        Assert.Contains("LOAD PROFILE test load", table, StringComparison.Ordinal);
        Assert.Contains("decode", table, StringComparison.Ordinal);
        Assert.Contains("@ ready", table, StringComparison.Ordinal);
    }
}
