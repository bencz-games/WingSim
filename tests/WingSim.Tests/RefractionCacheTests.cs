using WingSim.Engine.Graphics.Atmosphere;
using WingSim.Environment.Atmosphere;
using WingSim.Environment.Celestial;

namespace WingSim.Tests;

/// <summary>
/// The refraction table at the camera is re-traced off the render thread (R-FIX item 11 follow-up): the per-frame call
/// traces only the very first table itself; climbs and new weather columns are traced on the thread pool and swapped in.
/// </summary>
public sealed class RefractionCacheTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    [Fact]
    public void FramesNeverTraceSynchronouslyAfterTheFirst()
    {
        var cache = new RefractionCache();
        var standard = AtmosphereColumn.Standard;
        var cold = AtmosphereColumn.Isa(-20, 102_000);

        var first = cache.At(standard, 0);
        Assert.Equal(1, cache.SynchronousBuilds);
        Assert.Equal(0, first.ObserverHeight);

        // A climb to 12 km at 60 frames per second and 15 m/s, through a change of weather column halfway.
        double height = 0;
        for (int frame = 0; frame < 48_000 / 60; frame++)
        {
            height += 15.0;
            var table = cache.At(frame < 400 ? standard : cold, height);
            Assert.NotNull(table);
        }
        Assert.Equal(1, cache.SynchronousBuilds);

        // Once the worker lands, the next frames hand out the table for where the camera is, in the new column.
        Assert.True(cache.WaitIdle(Timeout));
        Assert.True(cache.BackgroundBuilds > 0, "no table was re-traced");
        cache.At(cold, height);
        Assert.True(cache.WaitIdle(Timeout));
        var settled = cache.At(cold, height);
        Assert.InRange(Math.Abs(settled.ObserverHeight - height), 0, 0.01 * height);   // within the re-trace step
        Assert.Equal(1, cache.SynchronousBuilds);
        var expected = new RefractionTable(AtmosphericRefraction.FromColumn(cold), settled.ObserverHeight);
        Assert.Equal(expected.Refraction(0.01), settled.Refraction(0.01), 12);
    }

    [Fact]
    public void SmallHeightChangesKeepTheTable()
    {
        var cache = new RefractionCache();
        var table = cache.At(AtmosphereColumn.Standard, 1_000);
        for (int frame = 0; frame < 100; frame++)
            Assert.Same(table, cache.At(AtmosphereColumn.Standard, 1_000 + 0.1 * frame));   // 10 m < 20 m: no re-trace
        Assert.False(cache.Pending);
        Assert.Equal(0, cache.BackgroundBuilds);
    }

    [Fact]
    public void ANewColumnIsTracedInTheBackgroundWhileTheOldTableStays()
    {
        var cache = new RefractionCache();
        var standard = cache.At(AtmosphereColumn.Standard, 500);
        var inversion = AtmosphereColumn.Isa(5, 101_325);

        var during = cache.At(inversion, 500);
        Assert.Same(standard, during);   // the frame does not wait for the new column's profile
        Assert.True(cache.WaitIdle(Timeout));
        var after = cache.At(inversion, 500);
        Assert.NotSame(standard, after);
        Assert.Equal(1, cache.SynchronousBuilds);
        Assert.Equal(1, cache.BackgroundBuilds);
    }
}
