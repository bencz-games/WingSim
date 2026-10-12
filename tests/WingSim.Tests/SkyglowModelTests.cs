using WingSim.Engine.Graphics;
using Xunit;

namespace WingSim.Tests;

/// <summary>
/// City skyglow from the night-light grid (<see cref="SkyglowModel"/>), against the night-sky atlas: Falchi et al.
/// 2016 (Sci. Adv. 2, e1600377) give 3–10 mcd/m² of artificial zenith luminance over São Paulo, whose VIIRS field
/// averages ≈ 0.5 cd/m² of upward luminance within 30 km (W2's NightLightField), and a sky brighter towards the
/// horizon and towards the city.
/// </summary>
public class SkyglowModelTests
{
    private const int Grid = 16;
    private const double Cell = 4000;

    // A uniform city of the given luminance within a radius of the grid centre (cd/m²).
    private static float[] City(double luminance, double radius, double offsetEast = 0)
    {
        var l = new float[Grid * Grid];
        for (int row = 0; row < Grid; row++)
        {
            for (int column = 0; column < Grid; column++)
            {
                double e = (column - (Grid - 1) * 0.5) * Cell - offsetEast, n = ((Grid - 1) * 0.5 - row) * Cell;
                if (e * e + n * n < radius * radius)
                    l[row * Grid + column] = (float)luminance;
            }
        }
        return l;
    }

    private static SkyglowModel Build(float[] field, double height = 10, double visibilityKm = 20)
    {
        var model = new SkyglowModel();
        double haze = 3.912 / (visibilityKm * 1000) - 1.16e-5; // Koschmieder minus Rayleigh at 550 nm
        model.Request(field, Grid, Cell, 1, 0, 0, height, haze, 1200);
        model.Complete();
        return model;
    }

    [Fact]
    public void ZenithOverSaoPauloMatchesTheAtlas()
    {
        var model = Build(City(0.5, 30_000));
        double zenith = model.Profile[^1];
        // 10.3 mcd/m² (converged in the step count): the atlas' range, to within the uncertainty of taking the
        // nadir-viewed VIIRS radiance as a Lambertian emitter (±50 %).
        Assert.True(zenith is >= 3e-3 and <= 15e-3, $"zenith {zenith * 1000:0.00} mcd/m²");
        // Brighter towards the horizon (the path through the lit air is longer), like the measured domes.
        Assert.True(model.Profile[2] > 1.5 * zenith, $"8°: {model.Profile[2] * 1000:0.0} vs zenith {zenith * 1000:0.0} mcd/m²");
    }

    [Fact]
    public void DarkGroundGivesNoGlowAndBrightnessScalesWithTheSource()
    {
        Assert.Equal(0, Build(City(0, 30_000)).Profile[^1]);
        double one = Build(City(0.5, 30_000)).Profile[^1], two = Build(City(1.0, 30_000)).Profile[^1];
        Assert.Equal(2 * one, two, 1e-9);
    }

    [Fact]
    public void DomePointsAtADistantCity()
    {
        // A city 20 km east of the viewer: the low sky is brightest towards the east.
        var model = Build(City(1.0, 10_000, offsetEast: 20_000));
        Assert.True(model.LobeGain > 0.3, $"gain {model.LobeGain:0.00}");
        Assert.True(model.LobeDirection.East > 0.9, $"direction {model.LobeDirection}");
    }
}
