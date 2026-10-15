using WingSim.Engine.Graphics;
using WingSim.Engine.Graphics.Lights;
using Xunit;

namespace WingSim.Tests;

/// <summary>
/// The lamps' occlusion history (research 12, "Luzes que piscam atrás de silhuetas"): the slot ranges airports claim, the
/// shader's contract with the C# side, and the check that catches a blinking lamp (<see cref="LampStabilityCheck"/>).
/// </summary>
public sealed class LampVisibilityTests
{
    [Fact]
    public void SlotsAreClaimedAboveTheAircraftsAndReturnedWhole()
    {
        var slots = new LampSlotAllocator(LampVisibility.AircraftSlots);
        int a = slots.Allocate(5000);
        int b = slots.Allocate(300);
        Assert.Equal(LampVisibility.AircraftSlots, a);
        Assert.Equal(a + 5000, b);
        Assert.Equal(b + 300, slots.End);
        slots.Release(a, 5000);
        // The freed range is reused first fit; a larger claim goes after the live one.
        Assert.Equal(a, slots.Allocate(1000));
        Assert.Equal(b + 300, slots.Allocate(6000));
        // Releasing everything merges the free list back into one range.
        slots.Release(a, 1000);
        slots.Release(b, 300);
        slots.Release(b + 300, 6000);
        Assert.Single(slots.Free);
        Assert.Equal(LampVisibility.AircraftSlots, slots.Free[0].Start);
    }

    [Fact]
    public void ReleasingUnclaimedSlotsThrows()
    {
        var slots = new LampSlotAllocator(0);
        int a = slots.Allocate(10);
        slots.Release(a, 10);
        Assert.Throws<InvalidOperationException>(() => slots.Release(a, 10));
    }

    [Fact]
    public void TheRingSpansExactlyOneJitterCycle()
    {
        // A still view averages the same jitter samples every frame only when the ring is one Halton cycle long.
        Assert.Equal(WingSim.Engine.Graphics.Post.TemporalMath.DefaultSampleCount, LampVisibility.RingLength);
        string shader = File.ReadAllText(Path.Combine(ShaderSources.Library(), "Lighting", "LampVisibility.hlsli"));
        Assert.Contains("for (uint k = 0; k < 8; k++)", shader, StringComparison.Ordinal);
        Assert.Contains($"LampStampWrap = {LampVisibility.StampWrap}.0", shader, StringComparison.Ordinal);
        // Textures are read through samplers only: MonoGame leaves a texture that is only loaded unbound.
        Assert.DoesNotContain(".Load(", shader, StringComparison.Ordinal);
    }

    private static float[] Frame(int w, int h, params (int X, int Y, float Energy)[] lamps)
    {
        var f = new float[w * h];
        foreach (var (x, y, e) in lamps)
        {
            // A small Gaussian-ish blob carrying the energy.
            f[y * w + x] = 0.5f * e;
            f[y * w + x - 1] = f[y * w + x + 1] = f[(y - 1) * w + x] = f[(y + 1) * w + x] = 0.125f * e;
        }
        return f;
    }

    [Fact]
    public void AStillLampPassesAndABlinkingOneFails()
    {
        var check = new LampStabilityCheck();
        for (int k = 0; k < 40; k++)
        {
            // Lamp A steady; lamp B hidden in every third frame (a jittered depth sample at a silhouette).
            check.Add(Frame(64, 32, (16, 16, 100f), (48, 16, k % 3 == 0 ? 0f : 80f)), 64, 32);
        }
        Assert.Equal(2, check.LampCount);
        Assert.Equal(1, check.CountAbove(0.02));
        Assert.True(check.WorstChange > 1.0);
    }

    [Fact]
    public void AFadeWithinTheLimitPasses()
    {
        var check = new LampStabilityCheck();
        for (int k = 0; k < 40; k++)
            check.Add(Frame(64, 32, (32, 16, 100f * (1 - 0.01f * Math.Max(k - 8, 0)))), 64, 32);
        Assert.Equal(1, check.LampCount);
        Assert.Equal(0, check.CountAbove(0.02));
    }
}
