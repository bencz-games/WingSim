using WingSim.Engine.Settings;
using Xunit;

namespace WingSim.Tests;

public sealed class GraphicsPresetTests
{
    [Theory]
    [InlineData(QualityPreset.Low)]
    [InlineData(QualityPreset.Medium)]
    [InlineData(QualityPreset.High)]
    [InlineData(QualityPreset.Ultra)]
    public void ApplyThenDetectRoundTrips(QualityPreset preset)
    {
        var g = new GraphicsSettings();
        GraphicsPresets.Apply(g, preset);
        Assert.Equal(preset, g.Preset);
        Assert.Equal(preset, GraphicsPresets.Detect(g));
    }

    [Fact]
    public void DefaultsAreTheHighPreset()
    {
        var g = new GraphicsSettings();
        Assert.Equal(QualityPreset.High, g.Preset);
        Assert.Equal(QualityPreset.High, GraphicsPresets.Detect(g));
    }

    [Fact]
    public void ManualChangeIsCustom()
    {
        var g = new GraphicsSettings();
        g.CloudQuality = CloudQuality.Low;
        Assert.Equal(QualityPreset.Custom, GraphicsPresets.Detect(g));
    }

    [Fact]
    public void PresetSurvivesJson()
    {
        var s = new UserSettings();
        GraphicsPresets.Apply(s.Graphics, QualityPreset.Medium);
        var back = UserSettings.Parse(s.ToJson());
        Assert.Equal(QualityPreset.Medium, back.Graphics.Preset);
        Assert.Equal(TerrainDetail.Medium, back.Graphics.TerrainDetail);
        Assert.Equal(0.85f, back.Graphics.RenderScale);
    }

    [Theory]
    [InlineData(TerrainDetail.Low)]
    [InlineData(TerrainDetail.Medium)]
    [InlineData(TerrainDetail.High)]
    [InlineData(TerrainDetail.Ultra)]
    public void TerrainDensityStaysCrackFree(TerrainDetail detail)
    {
        // TerrainLod: the CDLOD morph is crack-free up to 7.7 pixels per cell at a 55° × 900-pixel view.
        Assert.InRange(GraphicsPresets.TerrainPixelsPerCell(detail), 4.0, 7.7);
    }
}
