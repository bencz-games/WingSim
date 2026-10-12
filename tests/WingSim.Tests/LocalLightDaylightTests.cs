using WingSim.Engine.Graphics.Lights;
using Xunit;

namespace WingSim.Tests;

public sealed class LocalLightDaylightTests
{
    private static LocalLight Lamp(float candela) => new()
    {
        Position = new System.Numerics.Vector3(0, -3, 20),
        Axis = new System.Numerics.Vector3(0, 0, 1),
        Color = new System.Numerics.Vector3(candela, candela, candela),
        CoreWeight = 1f,
        SpillWeight = 0f,
        Flux = candela,
        CosCutoff = -1f,
    };

    [Fact]
    public void DaylightDropsLampsThatCannotBeSeen()
    {
        // 100 000 lux of daylight: a 400 kcd landing light adds 16 % at 5 m, a 100 cd nav light 0.004 %.
        LocalLight[] lights = [Lamp(400_000), Lamp(100)];
        Span<int> selected = stackalloc int[4];
        float minimum = LocalLightBudget.MinimumVisibleIntensity(100_000);
        Assert.Equal(25_000, minimum, 3);
        Assert.Equal(1, LocalLightBudget.Select(lights, selected, minimum));
        Assert.Equal(0, selected[0]);
    }

    [Fact]
    public void AtNightEveryLampIsShaded()
    {
        LocalLight[] lights = [Lamp(400_000), Lamp(100)];
        Span<int> selected = stackalloc int[4];
        Assert.Equal(2, LocalLightBudget.Select(lights, selected, LocalLightBudget.MinimumVisibleIntensity(0.05f)));
    }
}
